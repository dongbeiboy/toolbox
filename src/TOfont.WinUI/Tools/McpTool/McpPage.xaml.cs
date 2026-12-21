using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using ModelContextProtocol.Client;
using System.Text.Json;

namespace TOfont.WinUI.Tools.McpTool;

/// <summary>
/// MCP 管理工具 — 管理 stdio 类型 MCP Server 配置，支持启动/停止、
/// 列出并调用其暴露的工具，以及查看进程日志。
/// 典型用途：接入 DLA-16 逻辑分析仪上位机 MCP（见 wiki 对接文档）。
/// </summary>
public sealed partial class McpPage : Page
{
    private McpSessionService? _session;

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
        var config = new McpServerConfig
        {
            Name = "new-mcp",
            Command = "",
            Args = new List<string>(),
            WorkingDirectory = "",
            EnvironmentVariables = new List<string>()
        };
        McpConfigStore.Servers.Add(config);
        LoadConfigList();
        ConfigList.SelectedItem = config;
        ConfigList.ScrollIntoView(config);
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

        if (_session != null && _session.Config.Name == config.Name)
        {
            await _session.StopAsync();
            _session = null;
        }
        McpConfigStore.Remove(config.Name);
        LoadConfigList();
    }

    private void OnSaveConfig(object sender, RoutedEventArgs e)
    {
        if (ConfigList.SelectedItem is not McpServerConfig config) return;
        if (string.IsNullOrWhiteSpace(EditName.Text) || string.IsNullOrWhiteSpace(EditCommand.Text))
        {
            SaveHint.Text = "名称和命令不能为空。";
            SaveHint.Visibility = Visibility.Visible;
            return;
        }

        var isRunning = _session?.IsRunning == true;
        if (isRunning && _session!.Config.Name != EditName.Text.Trim())
        {
            SaveHint.Text = "连接运行中，重命名后需重启才能生效。";
            SaveHint.Visibility = Visibility.Visible;
        }
        else
        {
            SaveHint.Visibility = Visibility.Collapsed;
        }

        config.Name = EditName.Text.Trim();
        config.Command = EditCommand.Text.Trim();
        config.Args = SplitLines(EditArgs.Text);
        config.WorkingDirectory = EditWorkingDir.Text.Trim();
        config.EnvironmentVariables = SplitLines(EditEnv.Text);

        McpConfigStore.Upsert(config);
        LoadConfigList();
        ConfigList.SelectedItem = config;
        SaveHint.Text = "已保存。";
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
        StatusText.Text = "未启动";
        StatusDot.Fill = new Microsoft.UI.Xaml.Media.SolidColorBrush(
            Microsoft.UI.Colors.Gray);
        StartStopBtn.Content = "启动";
        StartStopBtn.IsEnabled = true;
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
    }

    private void HideDetail()
    {
        DetailPanel.Visibility = Visibility.Collapsed;
    }

    // ---------- 启停 ----------

    private async void OnStartStop(object sender, RoutedEventArgs e)
    {
        if (ConfigList.SelectedItem is not McpServerConfig config) return;

        if (_session?.IsRunning == true)
        {
            StartStopBtn.IsEnabled = false;

            if (_session.Config.Name == config.Name)
            {
                await _session.StopAsync();
                _session = null;
                UpdateStatus(config);
                return;
            }

            // 运行中的是另一个配置：先停掉旧会话，再继续为当前选中配置创建并启动
            await _session.StopAsync();
            _session = null;
        }

        if (_session == null || _session.Config.Name != config.Name)
        {
            if (_session != null)
                await _session.DisposeAsync();
            _session = new McpSessionService(config);
            _session.LogLine += line => DispatcherQueue.TryEnqueue(() => AppendLog(line));
            _session.StateChanged += () => DispatcherQueue.TryEnqueue(() => UpdateStatus(config));
        }

        StartStopBtn.IsEnabled = false;
        StatusText.Text = "启动中…";
        var ok = await _session.StartAsync();
        StartStopBtn.IsEnabled = true;
        if (ok) AppendLog($"[TOfont] 已连接 {config.Name}");
        else AppendLog($"[TOfont] 启动失败：{_session.LastError}");
        UpdateStatus(config);
    }

    private void UpdateStatus(McpServerConfig config)
    {
        if (_session == null || _session.Config.Name != config.Name)
        {
            StatusText.Text = "未启动";
            StatusDot.Fill = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Gray);
            StartStopBtn.Content = "启动";
            ListToolsBtn.IsEnabled = false;
            ToolsList.Visibility = Visibility.Collapsed;
            CallPanel.Visibility = Visibility.Collapsed;
            ToolsEmptyHint.Visibility = Visibility.Visible;
            return;
        }

        switch (_session.State)
        {
            case McpSessionState.Running:
                StatusText.Text = $"已连接（{_session.ServerInfoText}）";
                StatusDot.Fill = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                    Microsoft.UI.ColorHelper.FromArgb(255, 76, 175, 80));
                StartStopBtn.Content = "停止";
                StartStopBtn.IsEnabled = true;
                ListToolsBtn.IsEnabled = true;
                break;
            case McpSessionState.Starting:
                StatusText.Text = "启动中…";
                StatusDot.Fill = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Orange);
                break;
            case McpSessionState.Failed:
                StatusText.Text = $"连接失败：{_session.LastError}";
                StatusDot.Fill = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Red);
                StartStopBtn.Content = "重试";
                StartStopBtn.IsEnabled = true;
                break;
            default:
                StatusText.Text = "未启动";
                StatusDot.Fill = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Gray);
                StartStopBtn.Content = "启动";
                StartStopBtn.IsEnabled = true;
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
            ListToolsBtn.IsEnabled = true;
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
            CallResult.Text = ex.Result.StructuredContent?.ToString() ?? ex.Message;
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
