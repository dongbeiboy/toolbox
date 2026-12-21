using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using ModelContextProtocol.Client;
using System.Text.Json;

namespace TOfont.WinUI.Tools.McpTool;

/// <summary>
/// MCP 管理工具 — 管理 stdio 类型 MCP Server 配置，支持启动/停止、
/// 列出并调用其暴露的工具，以及查看进程日志。
/// 典型用途：接入 DLA-16 逻辑分析仪上位机 MCP（见 wiki 对接文档）。
/// 会话经 <see cref="McpSessionHub"/> 按配置名共享。
/// </summary>
public sealed partial class McpPage : Page
{
    private McpSessionService? _session;
    private readonly HashSet<McpSessionService> _subscribed = new();

    public McpPage()
    {
        InitializeComponent();
        LoadConfigList();
    }

    private void LoadConfigList()
    {
        ConfigList.ItemsSource = null;
        ConfigList.ItemsSource = McpConfigStore.Servers;
        if (McpConfigStore.Servers.Count > 0)
            ConfigList.SelectedIndex = 0;
        else
            HideDetail();
    }

    // ---------- 配置选择 / 增删 ----------

    private void OnConfigSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ConfigList.SelectedItem is not McpServerConfig config)
        {
            HideDetail();
            return;
        }
        ShowDetail(config);
    }

    private void OnAddConfig(object sender, RoutedEventArgs e)
    {
        var baseName = "new-mcp";
        var name = baseName;
        var suffix = 2;
        while (McpConfigStore.Find(name) != null)
            name = $"{baseName}-{suffix++}";

        var config = new McpServerConfig
        {
            Name = name,
            Command = "",
            Args = new List<string>(),
            WorkingDirectory = "",
            EnvironmentVariables = new List<string>()
        };
        var error = McpConfigStore.Add(config);
        LoadConfigList();
        ConfigList.SelectedItem = config;
        ConfigList.ScrollIntoView(config);
        if (error.Length > 0)
        {
            SaveHint.Text = $"配置已加入列表，但落盘失败：{error}";
            SaveHint.Visibility = Visibility.Visible;
        }
    }

    private async void OnDeleteConfig(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: McpServerConfig config }) return;

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "删除配置",
            Content = $"确定删除 MCP 配置「{config.Name}」吗？",
            PrimaryButtonText = "删除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        var session = _session != null && _session.Config.Name == config.Name
            ? _session
            : McpSessionHub.Find(config.Name);
        if (session != null)
        {
            await session.StopAsync();
            if (ReferenceEquals(_session, session))
                _session = null;
        }
        McpConfigStore.Remove(config.Name);
        LoadConfigList();
    }

    private void OnSaveConfig(object sender, RoutedEventArgs e)
    {
        if (ConfigList.SelectedItem is not McpServerConfig config) return;
        var newName = EditName.Text.Trim();
        var command = EditCommand.Text.Trim();
        if (string.IsNullOrWhiteSpace(newName) || string.IsNullOrWhiteSpace(command))
        {
            SaveHint.Text = "名称和命令不能为空。";
            SaveHint.Visibility = Visibility.Visible;
            return;
        }

        var existing = McpConfigStore.Find(newName);
        if (existing != null && !ReferenceEquals(existing, config))
        {
            SaveHint.Text = $"已存在名为「{newName}」的配置，请换一个名称。";
            SaveHint.Visibility = Visibility.Visible;
            return;
        }

        var wasRunning = _session?.IsRunning == true && _session.Config.Name == config.Name;
        var renamed = newName != config.Name;
        if (wasRunning && renamed)
        {
            SaveHint.Text = "连接运行中，不能重命名；请先停止连接再保存。";
            SaveHint.Visibility = Visibility.Visible;
            return;
        }
        if (renamed && McpSessionHub.Find(newName) is { } other && other.IsRunning)
        {
            SaveHint.Text = $"「{newName}」的 MCP 连接正在运行，请先停止后再使用该名称。";
            SaveHint.Visibility = Visibility.Visible;
            return;
        }

        // 写入新的快照对象，不原地改写运行中会话持有的配置对象
        var updated = new McpServerConfig
        {
            Name = newName,
            Command = command,
            Args = SplitLines(EditArgs.Text),
            WorkingDirectory = EditWorkingDir.Text.Trim(),
            EnvironmentVariables = SplitLines(EditEnv.Text)
        };

        if (renamed)
            McpConfigStore.Remove(config.Name);
        var error = McpConfigStore.Upsert(updated);

        LoadConfigList();
        ConfigList.SelectedItem = updated;
        ConfigList.ScrollIntoView(updated);

        if (error.Length > 0)
        {
            SaveHint.Text = error;
        }
        else if (wasRunning)
        {
            SaveHint.Text = "已保存。连接运行中，配置修改需停止并重新启动后生效。";
        }
        else
        {
            SaveHint.Text = "已保存。";
        }
        SaveHint.Visibility = Visibility.Visible;
    }

    private static List<string> SplitLines(string text) =>
        text.Replace("\r\n", "\n").Split('\n')
            .Select(l => l.Trim()).Where(l => l.Length > 0).ToList();

    // ---------- 详情显示 ----------

    private void ShowDetail(McpServerConfig config)
    {
        DetailPanel.Visibility = Visibility.Visible;
        DetailName.Text = config.Name;
        ListToolsBtn.IsEnabled = false;
        ToolsList.Visibility = Visibility.Collapsed;
        CallPanel.Visibility = Visibility.Collapsed;
        ToolsEmptyHint.Visibility = Visibility.Visible;
        ToolsList.ItemsSource = null;

        EditName.Text = config.Name;
        EditCommand.Text = config.Command;
        EditArgs.Text = string.Join("\n", config.Args);
        EditWorkingDir.Text = config.WorkingDirectory;
        EditEnv.Text = string.Join("\n", config.EnvironmentVariables);
        SaveHint.Visibility = Visibility.Collapsed;
        LogBox.Text = "";
        if (McpConfigStore.LastLoadError is { } loadError)
            AppendLog($"[TOfont] {loadError}");

        _session = McpSessionHub.Find(config.Name);
        if (_session != null)
            EnsureSubscribed(_session);
        UpdateStatus(config);
    }

    private void HideDetail()
    {
        DetailPanel.Visibility = Visibility.Collapsed;
        _session = null;
    }

    private void RefreshSelectedStatus()
    {
        if (ConfigList.SelectedItem is McpServerConfig config)
            UpdateStatus(config);
    }

    // ---------- 会话共享 ----------

    private McpSessionService AcquireSession(McpServerConfig config)
    {
        var session = McpSessionHub.GetOrCreate(config);
        EnsureSubscribed(session);
        return session;
    }

    private void EnsureSubscribed(McpSessionService session)
    {
        if (!_subscribed.Add(session)) return;
        session.LogLine += line => DispatcherQueue.TryEnqueue(() => AppendLog(line));
        session.StateChanged += () => DispatcherQueue.TryEnqueue(RefreshSelectedStatus);
    }

    // ---------- 启停 ----------

    private async void OnStartStop(object sender, RoutedEventArgs e)
    {
        if (ConfigList.SelectedItem is not McpServerConfig config) return;

        if (_session?.IsRunning == true && _session.Config.Name == config.Name)
        {
            StartStopBtn.IsEnabled = false;
            await _session.StopAsync();
            _session = null;
            UpdateStatus(config);
            return;
        }

        // 同一配置在 hub 中已有会话则复用（例如逻辑分析仪页已连接），已运行则直接刷新状态
        var session = AcquireSession(config);
        _session = session;
        if (session.IsRunning)
        {
            UpdateStatus(config);
            return;
        }

        StartStopBtn.IsEnabled = false;
        StatusText.Text = "启动中…";
        StatusDot.Fill = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Orange);
        try
        {
            var ok = await session.StartAsync();
            if (ok) AppendLog($"[TOfont] 已连接 {config.Name}");
            else AppendLog($"[TOfont] 启动失败：{session.LastError}");
        }
        catch (OperationCanceledException)
        {
            AppendLog("[TOfont] 启动已取消");
        }
        finally
        {
            StartStopBtn.IsEnabled = true;
            UpdateStatus(config);
        }
    }

    private void UpdateStatus(McpServerConfig config)
    {
        var session = _session;
        if (session == null || session.Config.Name != config.Name)
        {
            StatusText.Text = "未启动";
            StatusDot.Fill = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Gray);
            StartStopBtn.Content = "启动";
            StartStopBtn.IsEnabled = true;
            ListToolsBtn.IsEnabled = false;
            ToolsList.Visibility = Visibility.Collapsed;
            CallPanel.Visibility = Visibility.Collapsed;
            ToolsEmptyHint.Visibility = Visibility.Visible;
            return;
        }

        switch (session.State)
        {
            case McpSessionState.Running:
                StatusText.Text = $"已连接（{session.ServerInfoText}）";
                StatusDot.Fill = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                    Microsoft.UI.ColorHelper.FromArgb(255, 76, 175, 80));
                StartStopBtn.Content = "停止";
                StartStopBtn.IsEnabled = true;
                ListToolsBtn.IsEnabled = true;
                break;
            case McpSessionState.Starting:
                StatusText.Text = "启动中…";
                StatusDot.Fill = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Orange);
                StartStopBtn.Content = "启动";
                StartStopBtn.IsEnabled = false;
                break;
            case McpSessionState.Failed:
                StatusText.Text = $"连接失败：{session.LastError}";
                StatusDot.Fill = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Red);
                StartStopBtn.Content = "重试";
                StartStopBtn.IsEnabled = true;
                ListToolsBtn.IsEnabled = false;
                break;
            default:
                StatusText.Text = "未启动";
                StatusDot.Fill = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Gray);
                StartStopBtn.Content = "启动";
                StartStopBtn.IsEnabled = true;
                ListToolsBtn.IsEnabled = false;
                ToolsList.Visibility = Visibility.Collapsed;
                CallPanel.Visibility = Visibility.Collapsed;
                ToolsEmptyHint.Visibility = Visibility.Visible;
                break;
        }
    }

    // ---------- 工具列表与调用 ----------

    private async void OnListTools(object sender, RoutedEventArgs e)
    {
        if (_session?.IsRunning != true) return;
        ListToolsBtn.IsEnabled = false;
        try
        {
            var tools = await _session.ListToolsAsync();
            ToolsList.ItemsSource = tools;
            ToolsList.Visibility = tools.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            ToolsEmptyHint.Visibility = tools.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
            CallPanel.Visibility = tools.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (tools.Count > 0) AppendLog($"[TOfont] 发现 {tools.Count} 个工具");
        }
        catch (Exception ex)
        {
            AppendLog($"[TOfont] 列工具失败：{ex.Message}");
        }
        finally
        {
            ListToolsBtn.IsEnabled = _session?.IsRunning == true;
        }
    }

    private void OnToolSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // 预留：选中工具时可在此根据输入 schema 预填参数模板
    }

    private async void OnCallTool(object sender, RoutedEventArgs e)
    {
        if (_session?.IsRunning != true) return;
        if (ToolsList.SelectedItem is not McpClientTool tool) return;

        IReadOnlyDictionary<string, object?>? args = null;
        if (!string.IsNullOrWhiteSpace(CallArgs.Text))
        {
            try
            {
                args = JsonSerializer.Deserialize<Dictionary<string, object?>>(CallArgs.Text);
            }
            catch (Exception ex)
            {
                CallResult.Text = $"参数 JSON 解析失败：{ex.Message}";
                return;
            }
        }

        try
        {
            var result = await _session.CallToolAsync(tool.Name, args);
            CallResult.Text = result;
            AppendLog($"[TOfont] 调用 {tool.Name} 成功");
        }
        catch (McpToolException ex)
        {
            // ex.Message 已包含工具返回的 Content 错误详情
            CallResult.Text = ex.Message;
        }
        catch (Exception ex)
        {
            CallResult.Text = $"调用失败：{ex.Message}";
        }
    }

    // ---------- 日志 ----------

    private void AppendLog(string line)
    {
        LogBox.Text += (LogBox.Text.Length > 0 ? "\n" : "") + line;
        LogBox.SelectionStart = LogBox.Text.Length;
        LogBox.SelectionLength = 0;
    }

    private void OnClearLog(object sender, RoutedEventArgs e)
    {
        LogBox.Text = "";
    }
}
