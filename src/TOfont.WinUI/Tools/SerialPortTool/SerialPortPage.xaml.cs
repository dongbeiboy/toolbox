using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using System.Diagnostics;
using System.Globalization;
using System.IO.Ports;
using System.Text;
using System.Text.RegularExpressions;
using TOfont.Core.Serial;
using Windows.System;

namespace TOfont.WinUI.Tools.SerialPortTool;

/// <summary>
/// 串口助手 — 参考 sucaibao/串口助手 (WinForms V1.1) 重写的 WinUI 3 版本。
/// 功能对齐原版：串口配置、HEX/文本收发、GBK/UTF-8 编码、多字节分包缓冲。
/// 内置 Shell 终端：仿真终端模式（退格/回车/ANSI 解析 + 命令历史）/ 透传模式。
/// </summary>
public sealed partial class SerialPortPage : Page
{
    private readonly SerialPort _serialPort = new();
    private bool _isOpen;

    // 接收节流 — 高频小包先累积，定时批量刷新 UI，避免仿真模式全量重设 TextBox 卡顿
    private readonly object _rxLock = new();
    private readonly List<byte> _pendingRx = new();
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _rxTimer;
    private bool _rxTimerRunning;

    // 文本解码器：跨包保持多字节字符状态（按各自所选编码），切换编码时重建
    private SerialTextCodec _debugDecoder = CreateCodec("GBK");
    private SerialTextCodec _shellDecoder = CreateCodec("GBK");

    // Shell 终端状态
    private readonly TerminalEmulator _emulator = new();
    private bool _shellPassthrough;         // true = 透传模式（原始字节原样显示）
    private bool _shellExpanded;            // true = 输入框多行展开态
    private bool _clearingShellInput;       // 防止清空输入框时递归触发
    private string _lastShellInputText = "";
    private readonly List<string> _shellHistory = new();
    private int _shellHistoryIndex = -1;
    private string _shellHistoryDraft = "";
    private int _activeTabIndex;            // 0=调试助手, 1=Shell, 2=会话录制, 3=帧解析, 4=实时绘图, 5=自动化

    // 串口写入互斥（自动化后台线程与 UI 线程共用）
    private readonly object _writeLock = new();
    private readonly Stopwatch _workbenchClock = Stopwatch.StartNew();
    private bool _pageLoaded;

    // 会话录制 / 回放
    private SerialRecorder? _recorder;
    private SerialRecording? _loadedRecording;
    private RecordingReplayer? _replayer;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _replayTimer;
    private long _lastReplayTickMs;
    private volatile bool _replaying;
    private SerialTextCodec _replayRxDecoder = CreateCodec("GBK");
    private SerialTextCodec _replayTxDecoder = CreateCodec("GBK");

    // 可配置帧解析
    private FrameParser? _frameParser;
    private SerialDirection _frameSource = SerialDirection.Rx;
    private readonly object _frameGate = new();
    private readonly Queue<string> _frameLogLines = new();
    private const int MaxFrameLogLines = 200;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _frameTimer;
    private bool _frameUiReady;

    // 实时绘图
    private readonly TelemetryParser _telemetryParser = new();
    private readonly TelemetryLineBuffer _telemetryLines = new();
    private TelemetrySeriesBuffer _plotBuffer = new(2000, TimeSpan.FromSeconds(60));
    private SerialTextCodec _telemetryCodec = CreateCodec("GBK");
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _plotTimer;
    private bool _plotDirty;
    private bool _plotPaused;
    private bool _plotUiReady;

    // 自动化脚本
    private SerialAutomationTransport? _automationTransport;
    private CancellationTokenSource? _automationCts;
    private bool _automationRunning;
    private readonly StringBuilder _autoLogBuilder = new();
    private const int MaxAutoLogChars = 40000;

    public SerialPortPage()
    {
        InitializeComponent();
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        BaudCombo.SelectedIndex = 4;        // 115200
        DataBitsCombo.SelectedIndex = 0;    // 8
        StopBitsCombo.SelectedIndex = 0;    // 1
        ParityCombo.SelectedIndex = 0;      // 无

        // 接收节流定时器：50ms 批量刷新一次
        _rxTimer = DispatcherQueue.CreateTimer();
        _rxTimer.Interval = TimeSpan.FromMilliseconds(50);
        _rxTimer.Tick += (_, _) => FlushPendingRx();

        // 工作台定时器：回放推进 / 帧解析空闲触发 / 绘图刷新
        _replayTimer = DispatcherQueue.CreateTimer();
        _replayTimer.Interval = TimeSpan.FromMilliseconds(30);
        _replayTimer.Tick += (_, _) => OnReplayTick();

        _frameTimer = DispatcherQueue.CreateTimer();
        _frameTimer.Interval = TimeSpan.FromMilliseconds(30);
        _frameTimer.Tick += (_, _) => OnFrameTimerTick();

        _plotTimer = DispatcherQueue.CreateTimer();
        _plotTimer.Interval = TimeSpan.FromMilliseconds(150);
        _plotTimer.Tick += (_, _) =>
        {
            if (_pageLoaded && !_plotPaused && _plotDirty && _activeTabIndex == 4)
                RenderPlot();
        };

        // 工作台默认选项
        ReplaySpeedCombo.SelectedIndex = 1;
        FrameModeCombo.SelectedIndex = 0;
        FrameSourceCombo.SelectedIndex = 0;
        FrameLenSizeCombo.SelectedIndex = 1;
        FrameEndianCombo.SelectedIndex = 0;
        _frameUiReady = true;
        UpdateFrameOptionPanels();
        InitializeDefaultFrameParser();

        PlotWindowCombo.SelectedIndex = 2;
        PlotMaxPointsCombo.SelectedIndex = 3;
        _plotUiReady = true;

        AutoScriptBox.Text = AutomationScriptCodec.SampleJson;

        RefreshPorts();

        // 断开时自动复位界面（USB 拔出等）
        _serialPort.PinChanged += OnPinChanged;

        Loaded += OnPageLoaded;
        Unloaded += OnPageUnloaded;
    }

    private void RefreshPorts()
    {
        try
        {
            var current = PortCombo.SelectedItem?.ToString() ?? "";
            PortCombo.Items.Clear();
            foreach (var name in SerialPort.GetPortNames())
                PortCombo.Items.Add(name);
            if (PortCombo.Items.Count > 0)
            {
                PortCombo.SelectedIndex = PortCombo.Items.IndexOf(current);
                if (PortCombo.SelectedIndex < 0) PortCombo.SelectedIndex = 0;
            }
        }
        catch
        {
            // 枚举串口失败（注册表受限等）不影响页面使用
        }
    }

    private void OnPortDropDown(object sender, object e) => RefreshPorts();

    private void OnRefreshPorts(object sender, RoutedEventArgs e) => RefreshPorts();

    private void OnTogglePort(object sender, RoutedEventArgs e)
    {
        if (_isOpen) ClosePort();
        else OpenPort();
    }

    private void OpenPort()
    {
        try
        {
            _serialPort.PortName = PortCombo.SelectedItem?.ToString() ?? "";
            _serialPort.BaudRate = int.Parse((BaudCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "115200");
            _serialPort.DataBits = int.Parse((DataBitsCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "8");
            _serialPort.StopBits = StopBitsCombo.SelectedIndex switch
            {
                1 => StopBits.OnePointFive,
                2 => StopBits.Two,
                _ => StopBits.One
            };
            _serialPort.Parity = ParityCombo.SelectedIndex switch
            {
                1 => Parity.Odd,
                2 => Parity.Even,
                _ => Parity.None
            };

            _serialPort.DataReceived -= OnDataReceived;
            _serialPort.DataReceived += OnDataReceived;
            _serialPort.Open();
            _isOpen = true;

            OpenBtn.Content = "关闭串口";
            PortStatus.Text = $"已连接: {_serialPort.PortName} @ {_serialPort.BaudRate}";
            StatusBar.Text = $"串口 {_serialPort.PortName} 已打开";
            SetConfigEnabled(false);
        }
        catch (Exception ex)
        {
            StatusBar.Text = $"打开失败: {ex.Message}";
        }
    }

    private void ClosePort()
    {
        if (_automationRunning) AbortAutomation();
        try
        {
            _serialPort.DataReceived -= OnDataReceived;
            lock (_writeLock)
            {
                if (_serialPort.IsOpen) _serialPort.Close();
            }
        }
        catch { }
        ResetWorkbenchStreamState();
        _isOpen = false;
        OpenBtn.Content = "打开串口";
        PortStatus.Text = "未连接";
        StatusBar.Text = "串口已关闭";
        SetConfigEnabled(true);
        RefreshPorts();
    }

    private void ResetWorkbenchStreamState()
    {
        lock (_frameGate) _frameParser?.Reset();
        _telemetryLines.Reset();
        _telemetryCodec.Reset();
        _debugDecoder.Reset();
        _shellDecoder.Reset();
        ResetReplayDecoders();
    }

    /// <summary>
    /// USB 拔出等引脚变化时，若串口已不可用（SerialPort 不会自动置 IsOpen=false）则自动关闭复位
    /// </summary>
    private void OnPinChanged(object sender, SerialPinChangedEventArgs e)
    {
        if (_isOpen && (!_serialPort.IsOpen || !PortStillExists(_serialPort.PortName)))
            DispatcherQueue.TryEnqueue(ClosePort);
    }

    private static bool PortStillExists(string? portName)
    {
        if (string.IsNullOrEmpty(portName)) return false;
        try
        {
            foreach (var name in SerialPort.GetPortNames())
            {
                if (string.Equals(name, portName, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }
        catch
        {
            return true;
        }
    }

    private void SetConfigEnabled(bool enabled)
    {
        PortCombo.IsEnabled = enabled;
        BaudCombo.IsEnabled = enabled;
        DataBitsCombo.IsEnabled = enabled;
        StopBitsCombo.IsEnabled = enabled;
        ParityCombo.IsEnabled = enabled;
    }

    private void OnDataReceived(object sender, SerialDataReceivedEventArgs e)
    {
        try
        {
            if (!_serialPort.IsOpen) return;

            var count = _serialPort.BytesToRead;
            var data = new byte[count];
            var read = _serialPort.Read(data, 0, count);
            if (read <= 0) return;

            // 自动化脚本使用独立 RX 队列（跨块累积，立即获得原始字节）
            _automationTransport?.FeedRx(data.AsSpan(0, read));

            // 串口回调在线程池执行；DispatcherQueueTimer 只能从 UI 线程启动。
            lock (_rxLock)
            {
                for (var i = 0; i < read; i++) _pendingRx.Add(data[i]);
                if (!_rxTimerRunning && _rxTimer != null)
                {
                    _rxTimerRunning = true;
                    if (!DispatcherQueue.TryEnqueue(() => _rxTimer?.Start()))
                        _rxTimerRunning = false;
                }
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            // 设备被拔出等导致读取失败：复位串口并刷新端口列表
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_isOpen) ClosePort();
                StatusBar.Text = $"接收失败，串口已关闭: {ex.Message}";
            });
        }
    }

    /// <summary>定时器触发：取走累积字节，一次性更新 UI。</summary>
    private void FlushPendingRx()
    {
        byte[] batch;
        lock (_rxLock)
        {
            _rxTimerRunning = false;
            _rxTimer?.Stop();
            batch = _pendingRx.ToArray();
            _pendingRx.Clear();
        }
        if (batch.Length == 0) return;
        RecordFlow(SerialDirection.Rx, batch, batch.Length);
        FeedFrameBytes(SerialDirection.Rx, batch, batch.Length);
        FeedTelemetry(batch);
        AppendReceive(batch, batch.Length);
    }

    private void AppendReceive(byte[] data, int count)
    {
        if (_activeTabIndex == 1) // Shell 终端：原始字节经增量解码器转文本
        {
            var text = _shellDecoder.Decode(data, 0, count);
            if (text.Length > 0) AppendShellOutput(text);
        }
        else if (ReceiveModeCombo.SelectedIndex == 0) // HEX
        {
            ReceiveBox.Text += SerialHex.Format(data, 0, count);
        }
        else // 文本（跨包保持多字节字符状态）
        {
            ReceiveBox.Text += _debugDecoder.Decode(data, 0, count);
        }
        if (ReceiveBox.Text.Length > 50000)
            ReceiveBox.Text = ReceiveBox.Text[^25000..];
    }

    // ========== 字节流转换 ==========

    /// <summary>读取编码下拉框当前项名称（默认 GBK）。</summary>
    private static string SelectedCodingName(ComboBox combo) =>
        (combo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "GBK";

    private static SerialTextCodec CreateCodec(string codingName) =>
        new(SerialTextCodec.Resolve(codingName) ?? Encoding.UTF8);

    private void OnReceiveCodingChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox combo)
        {
            var coding = SelectedCodingName(combo);
            _debugDecoder = CreateCodec(coding);
            _telemetryCodec = CreateCodec(coding);
            _replayRxDecoder = CreateCodec(coding);
            _telemetryLines.Reset();
        }
    }

    private void OnSendCodingChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox combo)
            _replayTxDecoder = CreateCodec(SelectedCodingName(combo));
    }

    private void OnShellCodingChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox combo)
            _shellDecoder = CreateCodec(SelectedCodingName(combo));
    }

    private byte[] TextToBytes(string str) =>
        CreateCodec(SelectedCodingName(SendCodingCombo)).Encode(str);

    private static byte[] HexToBytes(string str)
    {
        var hex = Regex.Replace(str, "[^A-Fa-f0-9]", ""); // 清除非法字符
        if (hex.Length == 0) return [];

        var count = (hex.Length + 1) / 2;
        var bytes = new byte[count];
        for (var i = 0; i < count; i++)
        {
            var chunk = hex.Length >= (i + 1) * 2
                ? hex.Substring(i * 2, 2)
                : hex.Substring(i * 2, 1);
            bytes[i] = byte.Parse(chunk, System.Globalization.NumberStyles.HexNumber);
        }
        return bytes;
    }

    // ========== 事件 ==========

    private void OnSend(object sender, RoutedEventArgs e)
    {
        if (!_serialPort.IsOpen)
        {
            StatusBar.Text = "请先打开串口";
            return;
        }

        var text = SendBox.Text;
        if (string.IsNullOrEmpty(text)) return;

        try
        {
            var data = SendModeCombo.SelectedIndex == 0 ? HexToBytes(text) : TextToBytes(text);
            if (data.Length == 0) return;
            lock (_writeLock)
                _serialPort.Write(data, 0, data.Length);
            RecordFlow(SerialDirection.Tx, data, data.Length);
            FeedFrameBytes(SerialDirection.Tx, data, data.Length);
            StatusBar.Text = $"已发送 {data.Length} 字节";
        }
        catch (Exception ex)
        {
            StatusBar.Text = $"发送失败: {ex.Message}";
        }
    }

    private void OnClearReceive(object sender, RoutedEventArgs e)
    {
        ReceiveBox.Text = "";
        _debugDecoder.Reset();
    }

    private void OnClearSend(object sender, RoutedEventArgs e) => SendBox.Text = "";

    private void OnReceiveModeChanged(object sender, SelectionChangedEventArgs e)
    {
        // 切换模式时重置解码器，避免残留字节按新模式解码串码
        _debugDecoder.Reset();
        if (ReceiveCodingCombo != null)
            ReceiveCodingCombo.IsEnabled = ReceiveModeCombo.SelectedIndex == 1;
    }

    private void OnSendModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SendCodingCombo != null)
            SendCodingCombo.IsEnabled = SendModeCombo.SelectedIndex == 1;
    }

    // ========== Shell 终端（类 PuTTY） ==========

    /// <summary>
    /// Tab 切换 — 新标签页内容上滑淡入（首次打开不触发）
    /// </summary>
    private bool _tabInitialized;

    private void OnModeTabChanged(object sender, SelectionChangedEventArgs e)
    {
        _activeTabIndex = ModeTabView.SelectedIndex;

        // 首次加载（页面打开）不淡入，只做后续切换时淡入
        if (_tabInitialized && ModeTabView.SelectedItem is TabViewItem tvi &&
            tvi.Content is UIElement content)
        {
            // 上滑 + 淡入组合动画
            var translate = content.RenderTransform as TranslateTransform ?? new TranslateTransform();
            content.RenderTransform = translate;

            var storyboard = new Storyboard();

            var opacityAnim = new DoubleAnimation
            {
                From = 0,
                To = 1,
                Duration = new Duration(TimeSpan.FromMilliseconds(220)),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(opacityAnim, content);
            Storyboard.SetTargetProperty(opacityAnim, "Opacity");
            storyboard.Children.Add(opacityAnim);

            var slideAnim = new DoubleAnimation
            {
                From = 24,
                To = 0,
                Duration = new Duration(TimeSpan.FromMilliseconds(220)),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(slideAnim, translate);
            Storyboard.SetTargetProperty(slideAnim, "Y");
            storyboard.Children.Add(slideAnim);

            // 先复位再启动，避免切换时序问题
            content.Opacity = 0;
            translate.Y = 24;
            storyboard.Begin();
        }
        else if (!_tabInitialized)
        {
            _tabInitialized = true;
        }

        if (_activeTabIndex == 1 && ShellInputBox != null)
            ShellInputBox.Focus(FocusState.Programmatic);

        if (_activeTabIndex == 4 && _plotUiReady)
            RenderPlot();
    }

    private void OnShellModeChanged(object sender, SelectionChangedEventArgs e)
    {
        _shellPassthrough = ShellModeCombo.SelectedIndex == 1;
        _lastShellInputText = "";
        _shellHistoryIndex = -1;
        // 模式切换时重置仿真器，避免行状态串扰
        _emulator.Clear();
        // Pivot 懒加载：ShellInputBox 可能尚未创建，判空保护
        if (ShellInputBox == null) return;
        _clearingShellInput = true;
        ShellInputBox.Text = "";
        _clearingShellInput = false;
        ShellInputBox.PlaceholderText = _shellPassthrough
            ? "透传模式：输入即发送（仅远端回显）"
            : "仿真终端：输入命令，Enter 发送（↑↓ 历史）";
    }

    private void OnShellInputKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_shellPassthrough)
        {
            // 透传模式：Enter 不产生文本变化（TextChanged 捕不到），这里直接发 \r
            if (e.Key == VirtualKey.Enter)
            {
                SendShellBytes("\r");
                e.Handled = true;
            }
            return;
        }

        if (e.Key == VirtualKey.Enter)
        {
            // 多行模式：Enter 换行，Ctrl+Enter 发送
            var ctrl = (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
                & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0;
            if (_shellExpanded && !ctrl) return; // 不拦截，让文本框插入换行
            SendShellLine();
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Up)
        {
            if (_shellHistory.Count > 0)
            {
                if (_shellHistoryIndex == -1)
                    _shellHistoryDraft = ShellInputBox.Text;
                _shellHistoryIndex = Math.Min(_shellHistoryIndex + 1, _shellHistory.Count - 1);
                ShellInputBox.Text = _shellHistory[_shellHistory.Count - 1 - _shellHistoryIndex];
                ShellInputBox.SelectionStart = ShellInputBox.Text.Length;
            }
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Down)
        {
            if (_shellHistoryIndex >= 0)
            {
                _shellHistoryIndex--;
                ShellInputBox.Text = _shellHistoryIndex >= 0
                    ? _shellHistory[_shellHistory.Count - 1 - _shellHistoryIndex]
                    : _shellHistoryDraft;
                ShellInputBox.SelectionStart = ShellInputBox.Text.Length;
            }
            e.Handled = true;
        }
    }

    /// <summary>
    /// 字符直通模式：输入即发送，发送后立即清空输入框
    /// </summary>
    private void OnShellInputChanged(object sender, TextChangedEventArgs e)
    {
        if (!_shellPassthrough || _clearingShellInput) return;

        var text = ShellInputBox.Text;
        if (text.Length > _lastShellInputText.Length)
        {
            var added = text[_lastShellInputText.Length..];
            SendShellBytes(added);
        }
        _lastShellInputText = text;

        // 输入即发即清
        _clearingShellInput = true;
        ShellInputBox.Text = "";
        _clearingShellInput = false;
        _lastShellInputText = "";
    }

    private void OnShellSend(object sender, RoutedEventArgs e) => SendShellLine();

    /// <summary>
    /// 行模式发送：命令回显到终端 + 发送整行 + 回车（嵌入式 CLI 普遍识别 CR）
    /// </summary>
    private void SendShellLine()
    {
        var line = ShellInputBox.Text;
        if (string.IsNullOrEmpty(line)) return;

        // 回显命令（终端风格提示符）
        AppendShellOutput($"> {line}\r\n");

        SendShellBytes(line + "\r");

        if (_shellHistory.Count == 0 || _shellHistory[^1] != line)
            _shellHistory.Add(line);
        if (_shellHistory.Count > 50) _shellHistory.RemoveAt(0);
        _shellHistoryIndex = -1;

        _clearingShellInput = true;
        ShellInputBox.Text = "";
        _clearingShellInput = false;
        _lastShellInputText = "";
    }

    /// <summary>
    /// 向终端输出区追加文本并自动滚动到底部。
    /// 仿真终端模式：过 TerminalEmulator 处理退格/回车/ANSI。
    ///   纯追加走增量（只追加新增段），改写（回车覆盖/退格/清屏）才全量重设，避免高频流卡顿。
    /// 透传模式：原始文本原样追加。
    /// </summary>
    private void AppendShellOutput(string text)
    {
        if (_shellPassthrough)
        {
            ShellOutputBox.Text += text;
            if (ShellOutputBox.Text.Length > 50000)
                ShellOutputBox.Text = ShellOutputBox.Text[^25000..];
        }
        else
        {
            // 增量：纯追加只拼新增段；退格/回车覆盖/清屏等改写才全量
            if (_emulator.Feed(text))
                ShellOutputBox.Text = _emulator.Text;
            else
                ShellOutputBox.Text += _emulator.TakeAppend();
        }

        // 自动滚动开关（设置 → 串口助手 → Shell 终端自动滚动）
        if (AppSettings.ShellAutoScroll)
        {
            ShellOutputBox.SelectionStart = ShellOutputBox.Text.Length;
            ShellOutputBox.SelectionLength = 0;
        }
    }

    private void SendShellBytes(string text)
    {
        if (!_serialPort.IsOpen)
        {
            StatusBar.Text = "请先打开串口";
            return;
        }
        try
        {
            var data = _shellDecoder.Encode(text);
            lock (_writeLock)
                _serialPort.Write(data, 0, data.Length);
            RecordFlow(SerialDirection.Tx, data, data.Length);
            FeedFrameBytes(SerialDirection.Tx, data, data.Length);
        }
        catch (Exception ex)
        {
            StatusBar.Text = $"发送失败: {ex.Message}";
        }
    }

    private void OnClearShell(object sender, RoutedEventArgs e)
    {
        _emulator.Clear();
        ShellOutputBox.Text = "";
    }

    // ========== 信号发送（终端中断/EOF 等） ==========

    private void OnShellSendCtrlC(object sender, RoutedEventArgs e) => SendShellBytes("\x03");
    private void OnShellSendCtrlD(object sender, RoutedEventArgs e) => SendShellBytes("\x04");
    private void OnShellSendCtrlZ(object sender, RoutedEventArgs e) => SendShellBytes("\x1a");
    private void OnShellSendEnter(object sender, RoutedEventArgs e) => SendShellBytes("\r");

    /// <summary>展开/收起输入框为多行模式。</summary>
    private void OnShellToggleExpand(object sender, RoutedEventArgs e)
    {
        _shellExpanded = !_shellExpanded;
        if (_shellExpanded)
        {
            // 多行：铺满剩余高度，AcceptsReturn 允许换行，Ctrl+Enter 发送
            ShellInputBox.AcceptsReturn = true;
            ShellInputBox.TextWrapping = TextWrapping.Wrap;
            ShellInputBox.Height = double.NaN;
            ShellInputBox.VerticalContentAlignment = VerticalAlignment.Top;
            ShellInputBox.Padding = new Thickness(26, 8, 8, 8);
            ShellInputBox.MinHeight = 120;
            ShellInputBox.PlaceholderText = "多行输入（Enter 换行，Ctrl+Enter 发送）";
            ShellSendBtn.Visibility = Visibility.Visible;
            ShellExpandGlyph.Glyph = "\uE70E"; // ChevronUp
        }
        else
        {
            // 单行：Enter 发送，↑↓ 历史
            ShellInputBox.AcceptsReturn = false;
            ShellInputBox.TextWrapping = TextWrapping.NoWrap;
            ShellInputBox.Height = 40;
            ShellInputBox.MinHeight = 0;
            ShellInputBox.VerticalContentAlignment = VerticalAlignment.Center;
            ShellInputBox.Padding = new Thickness(26, 12, 8, 12);
            ShellInputBox.PlaceholderText = _shellPassthrough
                ? "透传模式：输入即发送（仅远端回显）"
                : "输入命令，Enter 发送（↑↓ 历史）";
            ShellSendBtn.Visibility = Visibility.Collapsed;
            ShellExpandGlyph.Glyph = "\uE70D"; // ChevronDown
        }
        ShellInputBox.Focus(FocusState.Programmatic);
    }

    // ========== 页面生命周期 ==========

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        RefreshPorts();
        _pageLoaded = true;
        _frameTimer?.Start();
        _plotTimer?.Start();
        if (_activeTabIndex == 4 && _plotUiReady) RenderPlot();
    }

    /// <summary>离开页面时释放串口与接收缓冲（页面实例被 MainWindow 永久缓存复用）</summary>
    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        _pageLoaded = false;
        if (_automationRunning) AbortAutomation();
        if (_isOpen) ClosePort();

        _replayTimer?.Stop();
        _replaying = false;
        _replayer?.Reset();
        _frameTimer?.Stop();
        _plotTimer?.Stop();
        StopRecording();

        _rxTimer?.Stop();
        lock (_rxLock)
        {
            _rxTimerRunning = false;
            _pendingRx.Clear();
        }
        ResetWorkbenchStreamState();
        if (ReplayPlayBtn != null) ReplayPlayBtn.Content = "播放";
        if (ReplayProgressText != null) ReplayProgressText.Text = FormatReplayProgress(_replayer);
    }

    // ========== 文件选择辅助 ==========

    private static async Task<string?> PickOpenFileAsync(string description, string extension)
    {
        var hwnd = MainWindow.GetHandle();
        if (hwnd == IntPtr.Zero) return null;
        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        picker.FileTypeFilter.Add(extension);
        var file = await picker.PickSingleFileAsync();
        return file?.Path;
    }

    private static async Task<string?> PickSaveFileAsync(string description, string extension, string suggestedName)
    {
        var hwnd = MainWindow.GetHandle();
        if (hwnd == IntPtr.Zero) return null;
        var picker = new Windows.Storage.Pickers.FileSavePicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        picker.FileTypeChoices.Add(description, [extension]);
        picker.SuggestedFileName = suggestedName;
        var file = await picker.PickSaveFileAsync();
        return file?.Path;
    }

    // ========== 会话录制 / 回放 ==========

    private void RecordFlow(SerialDirection direction, byte[] data, int count)
    {
        if (_replaying || count <= 0) return;
        var recorder = _recorder;
        if (recorder == null || !recorder.IsRecording) return;
        recorder.Record(direction, data.AsSpan(0, count));
    }

    private void SetRecordStatus(string text)
    {
        if (RecordStatusText != null) RecordStatusText.Text = text;
    }

    private async void OnBrowseRecordPath(object sender, RoutedEventArgs e)
    {
        try
        {
            var path = await PickSaveFileAsync("串口会话录制", ".jsonl",
                $"serial-{DateTime.Now:yyyyMMdd-HHmmss}");
            if (!string.IsNullOrEmpty(path)) RecordPathBox.Text = path;
        }
        catch (Exception ex)
        {
            SetRecordStatus($"选择文件失败: {ex.Message}");
        }
    }

    private void OnToggleRecord(object sender, RoutedEventArgs e)
    {
        if (_recorder?.IsRecording == true) StopRecording();
        else StartRecording();
    }

    private void StartRecording()
    {
        if (_recorder?.IsRecording == true) return;

        var path = RecordPathBox.Text.Trim();
        if (string.IsNullOrEmpty(path))
        {
            SetRecordStatus("请先选择录制文件路径");
            StatusBar.Text = "录制：请先选择 .jsonl 保存路径";
            return;
        }

        if (!int.TryParse(RecordSplitKbBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture,
                out var segmentKb) || segmentKb < 1 || segmentKb > 256 * 1024)
        {
            SetRecordStatus("分卷大小无效（1 ~ 262144 KB）");
            StatusBar.Text = "录制：分卷大小无效";
            return;
        }

        var recorder = new SerialRecorder();
        try
        {
            recorder.Start(path, segmentKb * 1024);
        }
        catch (Exception ex)
        {
            recorder.Dispose();
            SetRecordStatus($"开始录制失败: {ex.Message}");
            StatusBar.Text = $"开始录制失败: {ex.Message}";
            return;
        }

        _recorder = recorder;
        RecordToggleBtn.Content = "停止录制";
        SetRecordStatus($"录制中: {recorder.CurrentFilePath}（分卷 {segmentKb} KB）");
        StatusBar.Text = "开始录制串口会话";
    }

    private void StopRecording()
    {
        var recorder = _recorder;
        _recorder = null;
        if (recorder != null)
        {
            var chunks = recorder.RecordedChunks;
            var bytes = recorder.RecordedDataBytes;
            var fileCount = recorder.SegmentFiles.Count;
            var lastError = recorder.LastError;
            try { recorder.Stop(); } catch { }
            try { recorder.Dispose(); } catch { }
            var message = $"已停止录制：{chunks} 块 / {bytes} 字节，{fileCount} 个文件";
            if (!string.IsNullOrEmpty(lastError)) message += $"（警告: {lastError}）";
            SetRecordStatus(message);
            if (_pageLoaded) StatusBar.Text = message;
        }
        if (RecordToggleBtn != null) RecordToggleBtn.Content = "开始录制";
    }

    private async void OnOpenReplay(object sender, RoutedEventArgs e)
    {
        try
        {
            var path = await PickOpenFileAsync("串口会话录制", ".jsonl");
            if (string.IsNullOrEmpty(path)) return;

            ReplayFileText.Text = "正在加载录制文件...";
            var recording = await Task.Run(() => SerialRecordingFormat.Load(path));
            LoadReplayRecording(recording, path);
        }
        catch (Exception ex)
        {
            ReplayFileText.Text = $"加载失败: {ex.Message}";
            StatusBar.Text = $"打开录制失败: {ex.Message}";
        }
    }

    private void LoadReplayRecording(SerialRecording recording, string path)
    {
        _replayTimer?.Stop();
        _replaying = false;
        _loadedRecording = recording;
        _replayer = new RecordingReplayer(recording.Chunks);
        ApplyReplaySpeedFromCombo();
        _replayer.Reset();
        ResetReplayDecoders();

        ReplayPlayBtn.Content = "播放";
        ReplayFileText.Text = $"{Path.GetFileName(path)} · {recording.Chunks.Count} 块 · {recording.DurationMs:F0} ms";
        ReplayProgressText.Text = FormatReplayProgress(_replayer);
        ReplayInfoBox.Text = BuildReplayInfo(recording, path);
        StatusBar.Text = $"已打开录制文件：{recording.Chunks.Count} 块（RX {recording.RxChunkCount} / TX {recording.TxChunkCount}）";
    }

    private static string BuildReplayInfo(SerialRecording recording, string path)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"文件: {path}");
        sb.AppendLine($"格式: {recording.Format} v{recording.Version}");
        sb.AppendLine($"开始: {recording.StartedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss.fff}" +
                      $"  结束: {(recording.EndedAt.HasValue ? recording.EndedAt.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff") : "-")}");
        sb.AppendLine($"数据块: {recording.Chunks.Count}（RX {recording.RxChunkCount} / TX {recording.TxChunkCount}），" +
                      $"数据 {recording.TotalDataBytes} 字节，时长 {recording.DurationMs:F0} ms");
        if (recording.Files.Count > 1)
            sb.AppendLine($"分卷文件 ({recording.Files.Count}): {string.Join(", ", recording.Files.Select(Path.GetFileName))}");
        if (recording.SkippedLines > 0)
            sb.AppendLine($"已跳过损坏行: {recording.SkippedLines}");
        sb.AppendLine(new string('-', 60));

        const int maxLines = 300;
        for (var i = 0; i < recording.Chunks.Count && i < maxLines; i++)
        {
            var chunk = recording.Chunks[i];
            var dir = chunk.Direction == SerialDirection.Rx ? "RX" : "TX";
            var hex = chunk.Data.Length <= 32
                ? SerialHex.Format(chunk.Data)
                : SerialHex.Format(chunk.Data, 0, 32) + $" …(+{chunk.Data.Length - 32}B)";
            sb.AppendLine($"#{i + 1:D4}  +{chunk.TimeMs,8:F1} ms  {dir}  {chunk.Data.Length,4}B  {hex}");
        }
        if (recording.Chunks.Count > maxLines)
            sb.AppendLine($"... 其余 {recording.Chunks.Count - maxLines} 块未显示");
        return sb.ToString();
    }

    private void OnReplayPlayToggle(object sender, RoutedEventArgs e)
    {
        var replayer = _replayer;
        if (replayer == null || _replayTimer == null)
        {
            StatusBar.Text = "请先打开录制文件";
            return;
        }

        if (_replayTimer.IsRunning)
        {
            _replayTimer.Stop();
            replayer.IsPaused = true;
            _replaying = false;
            ReplayPlayBtn.Content = "继续";
            StatusBar.Text = "回放已暂停";
            return;
        }

        if (replayer.IsFinished)
        {
            replayer.Reset();
            ResetReplayDecoders();
            ReplayProgressText.Text = FormatReplayProgress(replayer);
        }

        ApplyReplaySpeedFromCombo();
        replayer.IsPaused = false;
        _replaying = true;
        _lastReplayTickMs = _workbenchClock.ElapsedMilliseconds;
        _replayTimer.Start();
        ReplayPlayBtn.Content = "暂停";
        StatusBar.Text = "开始回放";
    }

    private void OnReplayStep(object sender, RoutedEventArgs e)
    {
        var replayer = _replayer;
        if (replayer == null)
        {
            StatusBar.Text = "请先打开录制文件";
            return;
        }

        if (_replayTimer?.IsRunning == true)
        {
            _replayTimer.Stop();
            replayer.IsPaused = true;
            ReplayPlayBtn.Content = "继续";
        }
        _replaying = false;

        var chunk = replayer.StepNext();
        if (chunk == null)
        {
            StatusBar.Text = "回放已到末尾";
            return;
        }
        ApplyReplayChunk(chunk);
        ReplayProgressText.Text = FormatReplayProgress(replayer);
        StatusBar.Text = $"单步回放 #{replayer.NextIndex}";
    }

    private void OnReplayReset(object sender, RoutedEventArgs e)
    {
        _replayTimer?.Stop();
        _replaying = false;
        _replayer?.Reset();
        ResetReplayDecoders();
        ReplayPlayBtn.Content = "播放";
        ReplayProgressText.Text = FormatReplayProgress(_replayer);
        StatusBar.Text = "回放已重置";
    }

    private void OnReplaySpeedChanged(object sender, SelectionChangedEventArgs e) => ApplyReplaySpeedFromCombo();

    private void ApplyReplaySpeedFromCombo()
    {
        if (_replayer == null || ReplaySpeedCombo.SelectedItem is not ComboBoxItem item) return;
        var text = item.Content?.ToString()?.Trim().TrimEnd('x', 'X');
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var speed) && speed > 0)
            _replayer.Speed = speed;
    }

    private void OnReplayTick()
    {
        var replayer = _replayer;
        if (replayer == null || _replayTimer == null) return;

        var now = _workbenchClock.ElapsedMilliseconds;
        var delta = Math.Max(0, now - _lastReplayTickMs);
        _lastReplayTickMs = now;

        var due = replayer.Advance(delta);
        foreach (var chunk in due) ApplyReplayChunk(chunk);

        ReplayProgressText.Text = FormatReplayProgress(replayer);
        if (replayer.IsFinished)
        {
            _replayTimer.Stop();
            _replaying = false;
            ReplayPlayBtn.Content = "播放";
            StatusBar.Text = "回放完成";
        }
    }

    private static string FormatReplayProgress(RecordingReplayer? replayer)
    {
        if (replayer == null) return "0 / 0 ms (0%)";
        return $"{replayer.PositionMs:F0} / {replayer.DurationMs:F0} ms ({replayer.Progress * 100:F0}%)";
    }

    private void ResetReplayDecoders()
    {
        _replayRxDecoder = CreateCodec(SelectedCodingName(ReceiveCodingCombo));
        _replayTxDecoder = CreateCodec(SelectedCodingName(SendCodingCombo));
    }

    private void ApplyReplayChunk(SerialRecordChunk chunk)
    {
        if (chunk.Data.Length == 0) return;
        var hexMode = ReceiveModeCombo.SelectedIndex == 0;
        var isRx = chunk.Direction == SerialDirection.Rx;
        var tag = isRx ? "RX" : "TX";
        var sentNote = "";

        if (!isRx)
        {
            if (_isOpen && _serialPort.IsOpen)
            {
                try
                {
                    lock (_writeLock)
                        _serialPort.Write(chunk.Data, 0, chunk.Data.Length);
                }
                catch (Exception ex)
                {
                    sentNote = $" [写入失败: {ex.Message}]";
                    StatusBar.Text = $"回放 TX 写入失败: {ex.Message}";
                }
            }
            else
            {
                sentNote = " [离线]";
            }
        }

        string body;
        if (hexMode)
        {
            body = SerialHex.Format(chunk.Data);
        }
        else
        {
            body = isRx
                ? _replayRxDecoder.Decode(chunk.Data, 0, chunk.Data.Length)
                : _replayTxDecoder.Decode(chunk.Data, 0, chunk.Data.Length);
        }

        var line = $"[{tag} +{chunk.TimeMs:F1}ms]{sentNote} {body}";
        if (!line.EndsWith('\n')) line += "\n";
        AppendReplayText(line);
    }

    private void AppendReplayText(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        ReceiveBox.Text += text;
        if (ReceiveBox.Text.Length > 50000)
            ReceiveBox.Text = ReceiveBox.Text[^25000..];
    }

    // ========== 可配置帧解析 ==========

    private void UpdateFrameOptionPanels()
    {
        if (FrameDelimiterPanel == null) return;
        var mode = FrameModeCombo.SelectedIndex;
        FrameDelimiterPanel.Visibility = mode == 0 ? Visibility.Visible : Visibility.Collapsed;
        FrameFixedPanel.Visibility = mode == 1 ? Visibility.Visible : Visibility.Collapsed;
        FrameLengthFieldPanel.Visibility = mode == 2 ? Visibility.Visible : Visibility.Collapsed;
        FrameIdlePanel.Visibility = mode is 3 or 4 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static int ParseIntField(string? text, string label)
    {
        if (!int.TryParse(text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            throw new ArgumentException($"{label} 必须是整数");
        return value;
    }

    private static double ParseDoubleField(string? text, string label)
    {
        if (!double.TryParse(text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ||
            !double.IsFinite(value))
            throw new ArgumentException($"{label} 必须是有效数字");
        return value;
    }

    private static int ParseSelectedInt(ComboBox combo, string label)
    {
        var text = (combo.SelectedItem as ComboBoxItem)?.Content?.ToString();
        return ParseIntField(text, label);
    }

    private FrameParserConfig BuildFrameConfigFromUi()
    {
        return FrameModeCombo.SelectedIndex switch
        {
            0 => FrameParserConfig.CreateDelimiter(FrameDelimiterBox.Text),
            1 => FrameParserConfig.CreateFixedLength(ParseIntField(FrameFixedLenBox.Text, "固定长度")),
            2 => FrameParserConfig.CreateLengthField(
                ParseIntField(FrameLenOffsetBox.Text, "长度字段偏移"),
                ParseSelectedInt(FrameLenSizeCombo, "长度字段宽度"),
                FrameEndianCombo.SelectedIndex == 1,
                FrameLenHeaderCheck.IsChecked == true,
                ParseIntField(FrameLenAdjustBox.Text, "长度修正")),
            3 => FrameParserConfig.CreateIdleGap(ParseDoubleField(FrameIdleMsBox.Text, "空闲间隔")),
            4 => FrameParserConfig.CreateModbusRtu(ParseDoubleField(FrameIdleMsBox.Text, "空闲间隔")),
            _ => throw new ArgumentException("未知的帧解析模式")
        };
    }

    private void InitializeDefaultFrameParser()
    {
        UpdateFrameOptionPanels();
        try
        {
            var config = BuildFrameConfigFromUi();
            var parser = new FrameParser(config);
            lock (_frameGate) _frameParser = parser;
            FrameConfigSummaryText.Text = "当前配置: " + config.Describe();
            FrameStatusText.Text = "已应用: " + config.Describe();
        }
        catch (ArgumentException ex)
        {
            FrameStatusText.Text = "配置错误: " + ex.Message;
        }
    }

    private void OnFrameModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_frameUiReady) return;
        UpdateFrameOptionPanels();
        FrameStatusText.Text = "配置已修改，点击应用生效";
    }

    private void OnFrameSourceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_frameUiReady) return;
        _frameSource = FrameSourceCombo.SelectedIndex == 1 ? SerialDirection.Tx : SerialDirection.Rx;
        lock (_frameGate) _frameParser?.Reset();
        StatusBar.Text = _frameSource == SerialDirection.Rx ? "帧解析数据源: 接收 (RX)" : "帧解析数据源: 发送 (TX)";
    }

    private void OnApplyFrameConfig(object sender, RoutedEventArgs e)
    {
        try
        {
            var config = BuildFrameConfigFromUi();
            var parser = new FrameParser(config);
            lock (_frameGate) _frameParser = parser;
            _frameLogLines.Clear();
            FrameLogBox.Text = "";
            FrameConfigSummaryText.Text = "当前配置: " + config.Describe();
            FrameStatusText.Text = "已应用: " + config.Describe();
            StatusBar.Text = "帧解析配置已应用";
        }
        catch (ArgumentException ex)
        {
            FrameStatusText.Text = "配置错误: " + ex.Message;
            StatusBar.Text = "帧解析配置错误: " + ex.Message;
        }
    }

    private void OnClearParsedFrames(object sender, RoutedEventArgs e)
    {
        _frameLogLines.Clear();
        FrameLogBox.Text = "";
        lock (_frameGate) _frameParser?.Reset();
        StatusBar.Text = "已清空解析帧";
    }

    private void FeedFrameBytes(SerialDirection direction, byte[] data, int count)
    {
        if (count <= 0 || direction != _frameSource) return;
        var parser = _frameParser;
        if (parser == null) return;

        List<ParsedFrame>? frames = null;
        var now = _workbenchClock.Elapsed.TotalMilliseconds;
        lock (_frameGate)
        {
            var produced = parser.Feed(data.AsSpan(0, count), now);
            if (produced.Count > 0) frames = [.. produced];
        }
        if (frames != null) PostParsedFrames(direction, frames);
    }

    private void OnFrameTimerTick()
    {
        var parser = _frameParser;
        if (parser == null) return;

        List<ParsedFrame>? frames = null;
        var now = _workbenchClock.Elapsed.TotalMilliseconds;
        lock (_frameGate)
        {
            var produced = parser.Tick(now);
            if (produced.Count > 0) frames = [.. produced];
        }
        if (frames != null) AppendParsedFrames(_frameSource, frames);
    }

    private void PostParsedFrames(SerialDirection direction, List<ParsedFrame> frames)
    {
        if (DispatcherQueue.HasThreadAccess)
        {
            AppendParsedFrames(direction, frames);
        }
        else if (!DispatcherQueue.TryEnqueue(() => AppendParsedFrames(direction, frames)))
        {
            // 队列不可用时忽略（页面正在关闭）
        }
    }

    private void AppendParsedFrames(SerialDirection direction, List<ParsedFrame> frames)
    {
        if (FrameLogBox == null || frames.Count == 0) return;
        var dirText = direction == SerialDirection.Rx ? "RX" : "TX";
        foreach (var frame in frames)
        {
            var time = DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
            var hex = frame.Raw.Length <= 48
                ? SerialHex.Format(frame.Raw)
                : SerialHex.Format(frame.Raw, 0, 48) + $" …(+{frame.Raw.Length - 48}B)";
            var status = frame.Valid && frame.ChecksumValid != false ? "OK" : "ERR";
            var detail = string.IsNullOrEmpty(frame.Detail) ? "" : "  " + frame.Detail;
            var error = string.IsNullOrEmpty(frame.Error) ? "" : "  " + frame.Error;
            _frameLogLines.Enqueue($"{time}  {dirText}  {frame.Raw.Length,4}B  [{status}]  {hex}{detail}{error}");
            while (_frameLogLines.Count > MaxFrameLogLines) _frameLogLines.Dequeue();
        }
        FrameLogBox.Text = string.Join(Environment.NewLine, _frameLogLines);
        FrameLogBox.SelectionStart = FrameLogBox.Text.Length;
    }

    // ========== 实时绘图 ==========

    private void FeedTelemetry(byte[] data)
    {
        if (data.Length == 0 || !_pageLoaded || _plotPaused) return;
        if (PlotEnabledCheck == null || PlotEnabledCheck.IsChecked != true) return;

        var text = _telemetryCodec.Decode(data, 0, data.Length);
        if (text.Length == 0) return;
        var lines = _telemetryLines.Feed(text);
        if (lines.Count == 0) return;

        var now = DateTimeOffset.Now;
        foreach (var line in lines)
        {
            var samples = _telemetryParser.Parse(line, now);
            if (samples.Count == 0) continue;
            _plotBuffer.AddRange(samples);
            _plotDirty = true;
        }
    }

    private void OnPlotEnabledChanged(object sender, RoutedEventArgs e)
    {
        StatusBar.Text = PlotEnabledCheck.IsChecked == true ? "实时绘图采集已启用" : "实时绘图采集已停用";
    }

    private void OnPlotPauseToggle(object sender, RoutedEventArgs e)
    {
        _plotPaused = !_plotPaused;
        PlotPauseBtn.Content = _plotPaused ? "继续" : "暂停";
        if (!_plotPaused) _plotDirty = true;
        StatusBar.Text = _plotPaused ? "实时绘图已暂停" : "实时绘图已继续";
    }

    private void OnPlotClear(object sender, RoutedEventArgs e)
    {
        _plotBuffer.Clear();
        _plotDirty = true;
        RenderPlot();
        StatusBar.Text = "绘图数据已清空";
    }

    private void OnPlotWindowChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_plotUiReady) return;
        var window = PlotWindowCombo.SelectedIndex switch
        {
            0 => TimeSpan.FromSeconds(10),
            1 => TimeSpan.FromSeconds(30),
            2 => TimeSpan.FromSeconds(60),
            3 => TimeSpan.FromSeconds(120),
            _ => TimeSpan.Zero
        };
        _plotBuffer.TimeWindow = window;
        _plotDirty = true;
        if (_activeTabIndex == 4) RenderPlot();
    }

    private void OnPlotMaxPointsChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_plotUiReady) return;
        var max = PlotMaxPointsCombo.SelectedIndex switch
        {
            0 => 200,
            1 => 500,
            2 => 1000,
            _ => 2000
        };
        _plotBuffer.MaxPointsPerChannel = max;
        _plotDirty = true;
        if (_activeTabIndex == 4) RenderPlot();
    }

    private void OnPlotAutoScaleChanged(object sender, RoutedEventArgs e)
    {
        if (!_plotUiReady) return;
        var auto = PlotAutoScaleCheck.IsChecked == true;
        PlotMinYBox.IsEnabled = !auto;
        PlotMaxYBox.IsEnabled = !auto;
        if (auto)
        {
            PlotMinYBox.Text = "";
            PlotMaxYBox.Text = "";
        }
        _plotDirty = true;
        RenderPlot();
    }

    private void OnPlotApplyY(object sender, RoutedEventArgs e)
    {
        if (!_plotUiReady) return;
        if (PlotAutoScaleCheck.IsChecked != true)
        {
            var minText = PlotMinYBox.Text.Trim();
            var maxText = PlotMaxYBox.Text.Trim();
            var hasMin = minText.Length > 0;
            var hasMax = maxText.Length > 0;
            if (hasMin && !TryParseFinite(minText, out _))
            {
                StatusBar.Text = "Y 最小值不是有效数字";
                return;
            }
            if (hasMax && !TryParseFinite(maxText, out _))
            {
                StatusBar.Text = "Y 最大值不是有效数字";
                return;
            }
            if (hasMin && hasMax && TryParseFinite(minText, out var mn) &&
                TryParseFinite(maxText, out var mx) && mn > mx)
            {
                StatusBar.Text = "Y 最小值不能大于最大值";
                return;
            }
        }
        _plotDirty = true;
        RenderPlot();
        StatusBar.Text = "已更新 Y 轴范围";
    }

    private void OnPlotCanvasSizeChanged(object sender, SizeChangedEventArgs e)
    {
        _plotDirty = true;
        if (_pageLoaded && _plotUiReady && _activeTabIndex == 4) RenderPlot();
    }

    private static bool TryParseFinite(string? text, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        return double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
               double.IsFinite(value);
    }

    private void RenderPlot()
    {
        if (!_plotUiReady || PlotCanvas == null) return;
        var snapshot = _plotBuffer.Snapshot();
        double? minY = null;
        double? maxY = null;
        if (PlotAutoScaleCheck.IsChecked != true)
        {
            if (TryParseFinite(PlotMinYBox.Text, out var parsedMin)) minY = parsedMin;
            if (TryParseFinite(PlotMaxYBox.Text, out var parsedMax)) maxY = parsedMax;
        }

        TelemetryPlotCanvas.Render(PlotCanvas, snapshot, minY, maxY);
        UpdatePlotLegend(snapshot);
        PlotStatsText.Text = $"通道 {snapshot.Channels.Count} · 点数 {snapshot.TotalPoints} · 窗口 {DescribePlotWindow()}";
        _plotDirty = false;
    }

    private string DescribePlotWindow()
    {
        return PlotWindowCombo.SelectedIndex switch
        {
            0 => "10s",
            1 => "30s",
            2 => "60s",
            3 => "120s",
            _ => "不限"
        };
    }

    private void UpdatePlotLegend(TelemetrySeriesSnapshot snapshot)
    {
        if (PlotLegendPanel == null) return;
        PlotLegendPanel.Children.Clear();
        if (snapshot.Channels.Count == 0)
        {
            PlotLegendPanel.Children.Add(new TextBlock
            {
                Text = "暂无通道",
                FontSize = 12,
                Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0x99, 0x80, 0x80, 0x80))
            });
            return;
        }

        const int maxShow = 20;
        for (var i = 0; i < snapshot.Channels.Count && i < maxShow; i++)
        {
            var channel = snapshot.Channels[i];
            var item = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            item.Children.Add(new Border
            {
                Width = 10,
                Height = 10,
                CornerRadius = new CornerRadius(2),
                Background = new SolidColorBrush(TelemetryPlotCanvas.ColorAt(i)),
                VerticalAlignment = VerticalAlignment.Center
            });
            var value = channel.Count > 0
                ? " " + channel.LastValue.ToString("0.###", CultureInfo.InvariantCulture)
                : "";
            item.Children.Add(new TextBlock
            {
                Text = channel.Name + value,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center
            });
            PlotLegendPanel.Children.Add(item);
        }
        if (snapshot.Channels.Count > maxShow)
        {
            PlotLegendPanel.Children.Add(new TextBlock
            {
                Text = $"+{snapshot.Channels.Count - maxShow}",
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center
            });
        }
    }

    private async void OnExportPlotCsv(object sender, RoutedEventArgs e)
    {
        try
        {
            var path = await PickSaveFileAsync("CSV 文件", ".csv", "serial-telemetry");
            if (string.IsNullOrEmpty(path)) return;
            var csv = _plotBuffer.ExportCsv();
            await File.WriteAllTextAsync(path, csv, new UTF8Encoding(true));
            StatusBar.Text = $"已导出 CSV: {path}";
        }
        catch (Exception ex)
        {
            StatusBar.Text = $"导出 CSV 失败: {ex.Message}";
        }
    }

    private async void OnExportPlotPng(object sender, RoutedEventArgs e)
    {
        try
        {
            var path = await PickSaveFileAsync("PNG 图像", ".png", "serial-plot");
            if (string.IsNullOrEmpty(path)) return;

            var snapshot = _plotBuffer.Snapshot();
            double? minY = null;
            double? maxY = null;
            if (PlotAutoScaleCheck.IsChecked != true)
            {
                if (TryParseFinite(PlotMinYBox.Text, out var parsedMin)) minY = parsedMin;
                if (TryParseFinite(PlotMaxYBox.Text, out var parsedMax)) maxY = parsedMax;
            }
            var options = new TelemetryPlotOptions
            {
                Width = 1200,
                Height = 640,
                Title = "Serial Telemetry",
                MinY = minY,
                MaxY = maxY
            };
            var png = await Task.Run(() => TelemetryPlotRenderer.RenderPng(snapshot, options));
            await File.WriteAllBytesAsync(path, png);
            StatusBar.Text = $"已导出 PNG: {path}";
        }
        catch (Exception ex)
        {
            StatusBar.Text = $"导出 PNG 失败: {ex.Message}";
        }
    }

    // ========== 自动化脚本 ==========

    private async void OnAutoLoad(object sender, RoutedEventArgs e)
    {
        if (_automationRunning)
        {
            AutoStatusText.Text = "脚本运行中，请先停止";
            return;
        }
        try
        {
            var path = await PickOpenFileAsync("自动化脚本", ".json");
            if (string.IsNullOrEmpty(path)) return;
            var text = await File.ReadAllTextAsync(path, Encoding.UTF8);
            var script = AutomationScriptCodec.Parse(text);
            AutoScriptBox.Text = text;
            AutoStatusText.Text = $"已加载: {Path.GetFileName(path)}" +
                                  (string.IsNullOrEmpty(script.Name) ? "" : $"（{script.Name}）");
            StatusBar.Text = AutoStatusText.Text;
        }
        catch (Exception ex)
        {
            AutoStatusText.Text = $"加载失败: {ex.Message}";
            StatusBar.Text = AutoStatusText.Text;
        }
    }

    private async void OnAutoSave(object sender, RoutedEventArgs e)
    {
        if (_automationRunning)
        {
            AutoStatusText.Text = "脚本运行中，请先停止";
            return;
        }
        try
        {
            var script = AutomationScriptCodec.Parse(AutoScriptBox.Text);
            var path = await PickSaveFileAsync("自动化脚本", ".json", "serial-script");
            if (string.IsNullOrEmpty(path)) return;
            await File.WriteAllTextAsync(path, AutomationScriptCodec.Serialize(script), new UTF8Encoding(false));
            AutoStatusText.Text = $"已保存: {Path.GetFileName(path)}";
            StatusBar.Text = AutoStatusText.Text;
        }
        catch (FormatException ex)
        {
            AutoStatusText.Text = $"脚本格式错误: {ex.Message}";
            StatusBar.Text = AutoStatusText.Text;
        }
        catch (Exception ex)
        {
            AutoStatusText.Text = $"保存失败: {ex.Message}";
            StatusBar.Text = AutoStatusText.Text;
        }
    }

    private void OnAutoSample(object sender, RoutedEventArgs e)
    {
        if (_automationRunning)
        {
            AutoStatusText.Text = "脚本运行中，请先停止";
            return;
        }
        AutoScriptBox.Text = AutomationScriptCodec.SampleJson;
        AutoStatusText.Text = "已载入示例脚本";
        StatusBar.Text = AutoStatusText.Text;
    }

    private async void OnAutoRun(object sender, RoutedEventArgs e)
    {
        if (_automationRunning) return;

        if (!_serialPort.IsOpen)
        {
            AutoStatusText.Text = "无法运行：串口未打开，请先打开串口";
            AutoStatsText.Text = "通过 0 / 失败 0 / 共 0";
            StatusBar.Text = AutoStatusText.Text;
            return;
        }

        AutomationScript script;
        try
        {
            script = AutomationScriptCodec.Parse(AutoScriptBox.Text);
        }
        catch (FormatException ex)
        {
            AutoStatusText.Text = $"脚本格式错误: {ex.Message}";
            StatusBar.Text = AutoStatusText.Text;
            return;
        }

        _automationRunning = true;
        _autoLogBuilder.Clear();
        AutoLogBox.Text = "";
        AutoRunBtn.IsEnabled = false;
        AutoStopBtn.IsEnabled = true;
        AutoStatsText.Text = "";
        AutoStatusText.Text = $"运行中: {(string.IsNullOrEmpty(script.Name) ? "未命名脚本" : script.Name)}";
        StatusBar.Text = "自动化脚本运行中";

        var cts = new CancellationTokenSource();
        _automationCts = cts;
        var transport = new SerialAutomationTransport(_serialPort, _writeLock, sent =>
        {
            RecordFlow(SerialDirection.Tx, sent, sent.Length);
            FeedFrameBytes(SerialDirection.Tx, sent, sent.Length);
        });
        _automationTransport = transport;

        try
        {
            var runner = new AutomationRunner(transport, script, result =>
            {
                DispatcherQueue.TryEnqueue(() => AppendAutoLog(result));
            });
            var report = await Task.Run(() => runner.RunAsync(cts.Token));
            AppendAutoLogSummary(report);
            AutoStatsText.Text = $"通过 {report.PassedSteps} / 失败 {report.FailedSteps} / 共 {report.TotalSteps}";
            AutoStatusText.Text = report.Success
                ? $"运行成功：{report.Summary}"
                : report.Canceled
                    ? $"已取消：{report.Summary}"
                    : $"运行失败：{report.Error}";
            StatusBar.Text = AutoStatusText.Text;
        }
        catch (Exception ex)
        {
            AutoStatusText.Text = $"运行异常: {ex.Message}";
            StatusBar.Text = AutoStatusText.Text;
        }
        finally
        {
            if (ReferenceEquals(_automationTransport, transport)) _automationTransport = null;
            try { transport.Complete(new IOException("运行结束")); } catch { }
            if (ReferenceEquals(_automationCts, cts)) _automationCts = null;
            cts.Dispose();
            _automationRunning = false;
            if (AutoRunBtn != null)
            {
                AutoRunBtn.IsEnabled = true;
                AutoStopBtn.IsEnabled = false;
            }
        }
    }

    private void OnAutoStop(object sender, RoutedEventArgs e)
    {
        if (!_automationRunning) return;
        AutoStatusText.Text = "正在停止...";
        StatusBar.Text = "正在停止自动化脚本";
        var cts = _automationCts;
        try { cts?.Cancel(); } catch (ObjectDisposedException) { }
    }

    private void AbortAutomation()
    {
        var cts = _automationCts;
        try { cts?.Cancel(); } catch (ObjectDisposedException) { }
        try { _automationTransport?.Complete(new IOException("串口已关闭")); } catch { }
    }

    private void AppendAutoLog(AutomationStepResult result)
    {
        if (AutoLogBox == null) return;
        var status = result.Status switch
        {
            AutomationStepStatus.Passed => "PASS",
            AutomationStepStatus.Failed => "FAIL",
            _ => "CANCEL"
        };
        var message = string.IsNullOrEmpty(result.Message) ? "" : "  " + result.Message;
        _autoLogBuilder.AppendLine($"[{status}] #{result.Path} {result.Kind} {result.Description} ({result.DurationMs:F0} ms){message}");
        TrimAutoLog();
        AutoLogBox.Text = _autoLogBuilder.ToString();
        AutoLogBox.SelectionStart = AutoLogBox.Text.Length;
    }

    private void AppendAutoLogSummary(AutomationReport report)
    {
        if (AutoLogBox == null) return;
        _autoLogBuilder.AppendLine(new string('-', 50));
        _autoLogBuilder.AppendLine(report.Canceled
            ? $"已取消：通过 {report.PassedSteps}/{report.TotalSteps}，失败 {report.FailedSteps}，用时 {report.DurationMs:F0} ms"
            : report.Success
                ? $"成功：通过 {report.PassedSteps}/{report.TotalSteps}，用时 {report.DurationMs:F0} ms"
                : $"失败：通过 {report.PassedSteps}/{report.TotalSteps}，失败 {report.FailedSteps}，用时 {report.DurationMs:F0} ms，{report.Error}");
        TrimAutoLog();
        AutoLogBox.Text = _autoLogBuilder.ToString();
        AutoLogBox.SelectionStart = AutoLogBox.Text.Length;
    }

    private void TrimAutoLog()
    {
        if (_autoLogBuilder.Length <= MaxAutoLogChars) return;
        _autoLogBuilder.Remove(0, _autoLogBuilder.Length - MaxAutoLogChars / 2);
    }
}
