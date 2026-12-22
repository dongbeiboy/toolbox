using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using System.Diagnostics;
using TOfont.WinUI.Services;
using TOfont.WinUI.Tools.McpTool;

namespace TOfont.WinUI;

public partial class App : Application
{
    private const string SingleInstanceKey = "TOfont.WinUI.main";
    private Window _window = null!;
    private AppInstance? _mainInstance;

    /// <summary>CLI 模式 HTTP 服务（全局单例）。</summary>
    public static CliServer? CliServer { get; private set; }

    /// <summary>上次启动时自动开启 CLI 服务失败的原因（供设置页展示）</summary>
    public static string? CliStartupError { get; private set; }

    /// <summary>TOfont MCP 回环 HTTP 服务（全局单例）。</summary>
    public static McpLoopbackServer? McpServer { get; private set; }

    /// <summary>上次启动时自动开启 MCP 服务失败的原因（供设置页展示）</summary>
    public static string? McpStartupError { get; private set; }

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) => CrashLogger.Log("Application.UnhandledException", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            CrashLogger.Log("AppDomain.UnhandledException", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            CrashLogger.Log("TaskScheduler.UnobservedTaskException", e.Exception);
            e.SetObserved();
        };
    }

    /// <summary>启动 CLI 服务。返回空串表示成功，否则返回错误信息。</summary>
    public static string StartCliServer()
    {
        StopCliServer();
        CliServer = new CliServer(AppSettings.CliPort);
        var error = CliServer.Start();
        if (error.Length > 0)
        {
            CliServer.Dispose();
            CliServer = null;
        }
        return error;
    }

    public static void StopCliServer()
    {
        if (CliServer != null)
        {
            CliServer.Dispose();
            CliServer = null;
        }
    }

    public static void ClearCliStartupError() => CliStartupError = null;

    /// <summary>启动 TOfont MCP 回环 HTTP 服务。返回空串表示成功，否则返回错误信息。</summary>
    public static string StartMcpServer()
    {
        StopMcpServer();
        McpServer = new McpLoopbackServer(AppSettings.McpServerPort);
        var error = McpServer.Start();
        if (error.Length > 0)
        {
            McpServer.Dispose();
            McpServer = null;
        }
        return error;
    }

    public static void StopMcpServer()
    {
        if (McpServer != null)
        {
            McpServer.Dispose();
            McpServer = null;
        }
    }

    public static void ClearMcpStartupError() => McpStartupError = null;

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        SettingsStore.Load();

        // 单实例保护：重复启动时激活已有实例并退出本进程
        try
        {
            var current = AppInstance.GetCurrent();
            _mainInstance = AppInstance.FindOrRegisterForKey(SingleInstanceKey);
            if (!_mainInstance.IsCurrent)
            {
                await _mainInstance.RedirectActivationToAsync(current.GetActivatedEventArgs());
                Process.GetCurrentProcess().Kill();
                return;
            }
            _mainInstance.Activated += OnMainInstanceActivated;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[TOfont] 单实例注册失败，继续启动：{ex.Message}");
        }

        // 仅在启用了 MCP / 逻辑分析仪等高级功能时才初始化 MCP 配置存储
        if (AppSettings.McpEnabled || AppSettings.LogicAnalyzerEnabled)
            _ = McpConfigStore.Servers;

        _window = new MainWindow();
        _window.Closed += OnWindowClosed;
        _window.Activate();

        // 持久化的 CLI 服务开关：上次为开启状态则自动启动，失败回退为关闭
        if (AppSettings.CliEnabled)
        {
            var error = StartCliServer();
            if (error.Length > 0)
            {
                AppSettings.CliEnabled = false;
                CliStartupError = error;
                SettingsStore.RequestSave();
                Debug.WriteLine($"[TOfont] 自动启动 CLI 服务失败：{error}");
            }
        }

        // 持久化的 TOfont MCP 服务开关：上次为开启状态则自动启动，失败回退为关闭
        if (AppSettings.McpServerEnabled)
        {
            var error = StartMcpServer();
            if (error.Length > 0)
            {
                AppSettings.McpServerEnabled = false;
                McpStartupError = error;
                SettingsStore.RequestSave();
                Debug.WriteLine($"[TOfont] 自动启动 MCP 服务失败：{error}");
            }
        }
    }

    private void OnMainInstanceActivated(object? sender, AppActivationArguments args)
    {
        // 回调可能来自其他线程，切回 UI 线程激活窗口
        _window?.DispatcherQueue.TryEnqueue(() =>
        {
            try { _window?.Activate(); }
            catch { }
        });
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        SettingsStore.Save();
        try
        {
            // 在后台线程等待 MCP 会话停止，避免 UI 线程同步等待死锁
            Task.Run(() => McpSessionHub.StopAllAsync()).Wait(TimeSpan.FromSeconds(5));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[TOfont] 停止 MCP 会话失败：{ex.Message}");
        }

        try
        {
            // 停止 MCP 回环服务（释放端口与串口），在后台线程等待避免 UI 死锁
            Task.Run(() => StopMcpServer()).Wait(TimeSpan.FromSeconds(5));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[TOfont] 停止 MCP 服务失败：{ex.Message}");
        }
    }
}
