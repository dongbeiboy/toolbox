using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Net.Http;
using System.Text.Json;
using TOfont.WinUI.Services;
using TOfont.WinUI.Tools.McpTool;

namespace TOfont.WinUI.Pages;

public sealed partial class SettingsPage : Page
{
    private const string RepoSlug = "dongbeiboy/toolbox";
    private const string CheatCode = "TOFONT-PRO";
    private static readonly string LatestReleaseUrl =
        $"https://api.github.com/repos/{RepoSlug}/releases/latest";
    private static readonly string RepoUrl = $"https://github.com/{RepoSlug}";

    private bool _loaded;
    private bool _updatingCliPort;
    private bool _syncingAdvanced;
    private bool _updatingMcpServerPort;
    private bool _updatingMcpServerToggle;
    private bool _mcpServerBusy;

    public SettingsPage()
    {
        InitializeComponent();
        ScanModeCombo.SelectedIndex = AppSettings.ScanMode;
        MsbFirstChk.IsChecked = AppSettings.MsbFirst;
        LitIs1Chk.IsChecked = AppSettings.LitIs1;
        UseHexChk.IsChecked = AppSettings.UseHex;
        AutoScrollChk.IsChecked = AppSettings.ShellAutoScroll;

        // CLI 服务子页面
        CliToggle.IsOn = AppSettings.CliEnabled;
        CliPortBox.Value = AppSettings.CliPort;
        CliPortBox.IsEnabled = !AppSettings.CliEnabled;
        CliRandomPortBtn.IsEnabled = !AppSettings.CliEnabled;
        if (App.CliStartupError is { Length: > 0 } startupError)
        {
            CliErrorText.Text = $"启动失败: {startupError}";
            CliErrorText.Visibility = Visibility.Visible;
        }
        UpdateCliStatus();

        // 高级功能
        _syncingAdvanced = true;
        McpFeatureToggle.IsOn = AppSettings.McpEnabled;
        DlaFeatureToggle.IsOn = AppSettings.LogicAnalyzerEnabled;
        if (DlaFeatureToggle.IsOn)
            McpFeatureToggle.IsOn = true;
        UpdateAdvancedToggleState();
        _syncingAdvanced = false;
        UpdateAdvancedUnlockUi();

        // TOfont MCP 服务（高级功能子页）
        _updatingMcpServerToggle = true;
        try
        {
            McpServerToggle.IsOn = AppSettings.McpServerEnabled;
        }
        finally
        {
            _updatingMcpServerToggle = false;
        }
        McpServerPortBox.Value = AppSettings.McpServerPort;
        SetMcpServerPortInputsEnabled(!AppSettings.McpServerEnabled);
        if (App.McpStartupError is { Length: > 0 } mcpStartupError)
        {
            McpServerErrorText.Text = $"启动失败: {mcpStartupError}";
            McpServerErrorText.Visibility = Visibility.Visible;
        }
        UpdateMcpServerStatus();

        AboutLink.NavigateUri = new Uri(RepoUrl);
        AboutLink.Content = $"github.com/{RepoSlug}";

        var ver = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
        var versionString = ver != null ? $"版本 v{ver.Major}.{ver.Minor}.{ver.Build}" : "";
        VersionText.Text = versionString;

        _loaded = true;
    }

    private void OnNavSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SettingsPanel == null || SerialPanel == null || CliPanel == null ||
            AdvancedPanel == null || AboutPanel == null) return;
        if (NavList.SelectedItem is ListViewItem item && item.Tag is string tag)
        {
            SettingsPanel.Visibility = tag == "settings" ? Visibility.Visible : Visibility.Collapsed;
            SerialPanel.Visibility = tag == "serial" ? Visibility.Visible : Visibility.Collapsed;
            CliPanel.Visibility = tag == "cli" ? Visibility.Visible : Visibility.Collapsed;
            AdvancedPanel.Visibility = tag == "advanced" && AppSettings.AdvancedUnlocked
                ? Visibility.Visible : Visibility.Collapsed;
            AboutPanel.Visibility = tag == "about" ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void OnSettingChanged(object sender, RoutedEventArgs e)
    {
        if (!_loaded) return;
        AppSettings.ScanMode = ScanModeCombo.SelectedIndex;
        AppSettings.MsbFirst = MsbFirstChk.IsChecked == true;
        AppSettings.LitIs1 = LitIs1Chk.IsChecked == true;
        AppSettings.UseHex = UseHexChk.IsChecked == true;
        AppSettings.ShellAutoScroll = AutoScrollChk.IsChecked == true;
        SettingsStore.RequestSave();
    }

    // ========== 高级功能 ==========

    private void OnUnlockCheatCode(object sender, RoutedEventArgs e)
    {
        var input = CheatCodeBox.Text.Trim();
        if (!string.Equals(input, CheatCode, StringComparison.OrdinalIgnoreCase))
        {
            CheatCodeHint.Text = "作弊码不正确。";
            CheatCodeHint.Visibility = Visibility.Visible;
            return;
        }

        AppSettings.AdvancedUnlocked = true;
        SettingsStore.RequestSave();
        CheatCodeHint.Visibility = Visibility.Collapsed;
        CheatCodeBox.Text = "";
        UpdateAdvancedUnlockUi();
        NavList.SelectedItem = NavAdvanced;
    }

    private void UpdateAdvancedUnlockUi()
    {
        var unlocked = AppSettings.AdvancedUnlocked;
        NavAdvanced.Visibility = unlocked ? Visibility.Visible : Visibility.Collapsed;
        CheatCodeRow.Visibility = unlocked ? Visibility.Collapsed : Visibility.Visible;
        CheatUnlockedText.Visibility = unlocked ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnMcpFeatureToggled(object sender, RoutedEventArgs e)
    {
        if (!_loaded || _syncingAdvanced) return;
        if (!McpFeatureToggle.IsOn && DlaFeatureToggle.IsOn)
        {
            // 逻辑分析仪依赖 MCP 管理，不能单独关闭
            SetToggle(McpFeatureToggle, true);
            return;
        }
        if (!McpFeatureToggle.IsOn)
            AdvancedHintText.Visibility = Visibility.Collapsed;
        ApplyAdvancedFeatures();
    }

    private void OnDlaFeatureToggled(object sender, RoutedEventArgs e)
    {
        if (!_loaded || _syncingAdvanced) return;
        if (DlaFeatureToggle.IsOn)
        {
            // 逻辑分析仪依赖 MCP 管理：自动启用 MCP 并同步添加 dla-16 配置（不覆盖已有配置）
            SetToggle(McpFeatureToggle, true);
            var error = McpConfigStore.EnsurePreset(McpConfigStore.PresetDla16);
            ShowAdvancedHint(error.Length > 0
                ? $"已启用逻辑分析仪，但写入 dla-16 MCP 配置失败：{error}"
                : "已启用逻辑分析仪，并在 MCP 管理中同步了 dla-16 配置（已有配置不会被覆盖）。");
        }
        else
        {
            AdvancedHintText.Visibility = Visibility.Collapsed;
        }
        ApplyAdvancedFeatures();
    }

    private void SetToggle(ToggleSwitch toggle, bool value)
    {
        _syncingAdvanced = true;
        try { toggle.IsOn = value; }
        finally { _syncingAdvanced = false; }
    }

    private void ShowAdvancedHint(string text)
    {
        AdvancedHintText.Text = text;
        AdvancedHintText.Visibility = Visibility.Visible;
    }

    private void ApplyAdvancedFeatures()
    {
        AppSettings.LogicAnalyzerEnabled = DlaFeatureToggle.IsOn;
        AppSettings.McpEnabled = McpFeatureToggle.IsOn || DlaFeatureToggle.IsOn;
        if (!AppSettings.McpEnabled)
            _ = McpSessionHub.StopAllAsync();
        SettingsStore.RequestSave();
        UpdateAdvancedToggleState();
        MainWindow.RefreshTools();
    }

    private void UpdateAdvancedToggleState()
    {
        // 逻辑分析仪启用期间 MCP 开关保持开启并锁定
        McpFeatureToggle.IsEnabled = !DlaFeatureToggle.IsOn;
    }

    // ========== TOfont MCP 服务 ==========

    private async void OnMcpServerToggled(object sender, RoutedEventArgs e)
    {
        if (!_loaded || _updatingMcpServerToggle || _mcpServerBusy) return;
        var enable = McpServerToggle.IsOn;
        App.ClearMcpStartupError();
        McpServerErrorText.Visibility = Visibility.Collapsed;
        AppSettings.McpServerEnabled = enable;
        SetMcpServerPortInputsEnabled(!enable);
        _mcpServerBusy = true;
        McpServerToggle.IsEnabled = false;
        try
        {
            if (enable)
            {
                var error = await Task.Run(() => App.StartMcpServer());
                if (error.Length > 0)
                {
                    AppSettings.McpServerEnabled = false;
                    _updatingMcpServerToggle = true;
                    try { McpServerToggle.IsOn = false; }
                    finally { _updatingMcpServerToggle = false; }
                    SetMcpServerPortInputsEnabled(true);
                    McpServerErrorText.Text = $"启动失败: {error}";
                    McpServerErrorText.Visibility = Visibility.Visible;
                    return;
                }
            }
            else
            {
                await Task.Run(() => App.StopMcpServer());
            }
        }
        catch (Exception ex)
        {
            if (enable)
            {
                AppSettings.McpServerEnabled = false;
                _updatingMcpServerToggle = true;
                try { McpServerToggle.IsOn = false; }
                finally { _updatingMcpServerToggle = false; }
                SetMcpServerPortInputsEnabled(true);
                McpServerErrorText.Text = $"启动失败: {ex.Message}";
                McpServerErrorText.Visibility = Visibility.Visible;
            }
        }
        finally
        {
            _mcpServerBusy = false;
            if (McpServerToggle != null) McpServerToggle.IsEnabled = true;
            UpdateMcpServerStatus();
            SettingsStore.RequestSave();
        }
    }

    private void SetMcpServerPortInputsEnabled(bool enabled)
    {
        McpServerPortBox.IsEnabled = enabled;
        McpServerRandomPortBtn.IsEnabled = enabled;
    }

    private void OnMcpServerPortChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (!_loaded || _updatingMcpServerPort || double.IsNaN(args.NewValue)) return;
        var raw = args.NewValue;
        var rounded = Math.Round(raw);
        if (rounded < 1024 || rounded > 65535 || Math.Abs(raw - rounded) > 1e-9)
        {
            _updatingMcpServerPort = true;
            McpServerPortBox.Value = AppSettings.McpServerPort;
            _updatingMcpServerPort = false;
            return;
        }
        AppSettings.McpServerPort = (int)rounded;
        SettingsStore.RequestSave();
        UpdateMcpServerStatus();
    }

    private void OnMcpServerRandomPort(object sender, RoutedEventArgs e)
    {
        if (McpServerPortBox == null || App.McpServer?.IsRunning == true) return;
        var port = FindFreePort();
        _updatingMcpServerPort = true;
        McpServerPortBox.Value = port;
        _updatingMcpServerPort = false;
        if (AppSettings.McpServerPort != port)
        {
            AppSettings.McpServerPort = port;
            SettingsStore.RequestSave();
            UpdateMcpServerStatus();
        }
    }

    private void UpdateMcpServerStatus()
    {
        if (McpServerStatusText == null) return;
        var running = App.McpServer?.IsRunning == true;
        var port = App.McpServer?.Port ?? AppSettings.McpServerPort;
        McpServerStatusText.Text = running
            ? $"监听 http://127.0.0.1:{port}/mcp（{App.McpServer!.Handler.Registry.Tools.Count} 个工具）"
            : "未运行";
        if (McpServerEndpointText != null)
            McpServerEndpointText.Text =
                $"端点: http://127.0.0.1:{port}/mcp   （健康检查: http://127.0.0.1:{port}/health）";
    }

    // ========== CLI 服务 ==========

    private void OnCliToggled(object sender, RoutedEventArgs e)
    {
        if (!_loaded) return;
        App.ClearCliStartupError();
        CliErrorText.Visibility = Visibility.Collapsed;
        AppSettings.CliEnabled = CliToggle.IsOn;
        SetCliPortInputsEnabled(!CliToggle.IsOn);

        if (CliToggle.IsOn)
        {
            var error = App.StartCliServer();
            if (error.Length > 0)
            {
                AppSettings.CliEnabled = false;
                CliToggle.IsOn = false;
                SetCliPortInputsEnabled(true);
                CliErrorText.Text = $"启动失败: {error}";
                CliErrorText.Visibility = Visibility.Visible;
                UpdateCliStatus();
                SettingsStore.RequestSave();
                return;
            }
        }
        else
        {
            App.StopCliServer();
        }
        UpdateCliStatus();
        SettingsStore.RequestSave();
    }

    private void SetCliPortInputsEnabled(bool enabled)
    {
        CliPortBox.IsEnabled = enabled;
        CliRandomPortBtn.IsEnabled = enabled;
    }

    private void OnCliPortChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (!_loaded || _updatingCliPort || double.IsNaN(args.NewValue)) return;
        var raw = args.NewValue;
        var rounded = Math.Round(raw);
        if (rounded < 1024 || rounded > 65535 || Math.Abs(raw - rounded) > 1e-9)
        {
            // 非 1024~65535 的整数：回退显示到当前有效端口
            _updatingCliPort = true;
            CliPortBox.Value = AppSettings.CliPort;
            _updatingCliPort = false;
            return;
        }
        AppSettings.CliPort = (int)rounded;
        SettingsStore.RequestSave();
    }

    /// <summary>随机探测一个本机空闲端口填入端口框（1024~65535）。</summary>
    private void OnCliRandomPort(object sender, RoutedEventArgs e)
    {
        if (CliPortBox == null || AppSettings.CliEnabled) return;
        var port = FindFreePort();
        CliPortBox.Value = port;
        if (AppSettings.CliPort != port)
        {
            AppSettings.CliPort = port;
            SettingsStore.RequestSave();
        }
    }

    private static int FindFreePort()
    {
        for (int attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
                listener.Start();
                var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
                if (port is >= 1024 and <= 65535)
                    return port;
            }
            catch (System.Net.Sockets.SocketException)
            {
            }
        }
        return Random.Shared.Next(1024, 65536);
    }

    private void UpdateCliStatus()
    {
        if (CliStatusText == null) return;
        if (App.CliServer?.IsRunning == true)
            CliStatusText.Text = $"监听 http://127.0.0.1:{App.CliServer.Port}";
        else
            CliStatusText.Text = "未运行";
    }

    // ========== 检查更新 ==========

    /// <summary>当前版本字符串，如 "v1.0.2"。</summary>
    private static string CurrentVersion()
    {
        var ver = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
        return ver != null ? $"v{ver.Major}.{ver.Minor}.{ver.Build}" : "v0.0.0";
    }

    private async void OnCheckUpdate(object sender, RoutedEventArgs e)
    {
        CheckUpdateBtn.IsEnabled = false;
        UpdateStatusText.Text = "检查中...";
        try
        {
            using var http = new HttpClient();
            http.Timeout = TimeSpan.FromSeconds(10);
            http.DefaultRequestHeaders.UserAgent.ParseAdd("TOfont");
            http.DefaultRequestHeaders.Accept.Add(
                new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

            var json = await http.GetStringAsync(LatestReleaseUrl);

            string tag = "", url = "";
            using (var doc = JsonDocument.Parse(json))
            {
                var root = doc.RootElement;
                if (root.TryGetProperty("tag_name", out var t)) tag = t.GetString() ?? "";
                if (root.TryGetProperty("html_url", out var u)) url = u.GetString() ?? "";
            }

            var cur = CurrentVersion();
            if (string.IsNullOrEmpty(tag))
            {
                UpdateStatusText.Text = "获取版本信息失败";
                return;
            }

            if (CompareVersion(tag, cur) > 0)
            {
                UpdateStatusText.Text = $"发现新版本 {tag}（当前 {cur}）";
                var dlg = new ContentDialog
                {
                    Title = "发现新版本",
                    Content = $"最新版本 {tag}，当前 {cur}。\n是否前往 GitHub 下载？",
                    PrimaryButtonText = "去下载",
                    CloseButtonText = "取消",
                    XamlRoot = XamlRoot
                };
                var res = await dlg.ShowAsync();
                if (res == ContentDialogResult.Primary && !string.IsNullOrEmpty(url))
                {
                    try { await Windows.System.Launcher.LaunchUriAsync(new Uri(url)); }
                    catch { UpdateStatusText.Text = "无法打开浏览器"; }
                }
            }
            else
            {
                UpdateStatusText.Text = $"已是最新版本（{cur}）";
            }
        }
        catch (Exception ex)
        {
            UpdateStatusText.Text = $"检查失败：{ex.Message}";
        }
        finally
        {
            CheckUpdateBtn.IsEnabled = true;
        }
    }

    /// <summary>比较两个版本字符串（如 v1.2.3），返回 &gt;0 表示 a 更新。</summary>
    private static int CompareVersion(string a, string b)
    {
        var pa = ParseVersion(a);
        var pb = ParseVersion(b);
        for (var i = 0; i < 3; i++)
        {
            if (pa[i] != pb[i]) return pa[i].CompareTo(pb[i]);
        }
        return 0;

        static int[] ParseVersion(string v)
        {
            var s = v.TrimStart('v', 'V');
            var parts = s.Split('.');
            var arr = new int[3];
            for (var i = 0; i < 3 && i < parts.Length; i++)
                int.TryParse(parts[i], out arr[i]);
            return arr;
        }
    }
}
