using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using System.Collections.ObjectModel;
using System.Text;
using System.Text.Json.Nodes;

namespace TOfont.WinUI.Tools.McpTool;

/// <summary>
/// 逻辑分析仪 (DLA-16) 操作页 — 通过 MCP 连接 FNIRSI DLA-16，
/// 支持连接/断开、设备信息查询、单通道采集、通道高低电平统计与 CSV/VCD 导出。
/// 会话经 <see cref="McpSessionHub"/> 共享（与「MCP 管理」页复用同一子进程）。
/// </summary>
public sealed partial class Dla16Page : Page
{
    private readonly ObservableCollection<Dla16Channel> _channels = new();
    private readonly HashSet<McpSessionService> _subscribed = new();
    private McpSessionService? _session;
    private DispatcherQueueTimer? _autoTimer;
    private int _captureInProgress;
    private CancellationTokenSource? _captureCts;
    private CancellationTokenSource? _connectCts;
    private bool _connectCancelled;
    private bool _captureCancelled;   // true=断开/离开页面主动取消（区别于超时）
    private bool _disconnecting;
    private bool _hasCapture;
    private int _lastCaptureChannel;
    private long _lastCaptureRateHz;

    public Dla16Page()
    {
        InitializeComponent();
        ChannelsList.ItemsSource = _channels;
        Loaded += OnPageLoaded;
        Unloaded += OnPageUnloaded;
        ServerInfoText.Text = FormatConfigSummary();
    }

    /// <summary>优先使用「MCP 管理」里已保存的 dla-16 配置，缺失时回退到内置预设</summary>
    private static McpServerConfig GetDla16Config() =>
        McpConfigStore.Find("dla-16") ?? McpConfigStore.PresetDla16;

    private static string FormatConfigSummary()
    {
        var config = GetDla16Config();
        return string.IsNullOrWhiteSpace(config.Command)
            ? config.Name
            : $"{config.Name} ({config.Command})";
    }

    private static string WithConfigHint(string? message) =>
        string.IsNullOrWhiteSpace(message)
            ? "连接失败，请在「MCP 管理」中检查 dla-16 配置"
            : message.Contains("MCP 管理")
                ? message
                : $"{message}（请在「MCP 管理」中检查配置）";

    private McpSessionService AcquireSession()
    {
        var session = McpSessionHub.GetOrCreate(GetDla16Config());
        EnsureSubscribed(session);
        return session;
    }

    private void EnsureSubscribed(McpSessionService session)
    {
        if (!_subscribed.Add(session)) return;
        session.LogLine += line => DispatcherQueue.TryEnqueue(() => AppendLog(line));
    }

    // ---------- 连接 / 断开 ----------

    private async void OnConnect(object sender, RoutedEventArgs e)
    {
        if (_session?.IsRunning == true) return;

        ConnectBtn.IsEnabled = false;
        DisconnectBtn.IsEnabled = true;
        StatusText.Text = "连接中…";
        StatusDot.Fill = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Orange);

        _connectCancelled = false;
        var connectCts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        _connectCts = connectCts;
        try
        {
            var session = AcquireSession();
            _session = session;
            ServerInfoText.Text = FormatConfigSummary();

            if (!session.IsRunning)
            {
                var ok = await session.StartAsync(connectCts.Token);
                if (!ok)
                {
                    var error = WithConfigHint(session.LastError);
                    StatusText.Text = "连接失败";
                    StatusDot.Fill = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Red);
                    ServerInfoText.Text = error;
                    AppendLog($"[TOfont] MCP 连接失败：{error}");
                    await StopFailedSessionAsync();
                    return;
                }
            }

            ServerInfoText.Text = session.ServerInfoText ?? "dla-16";
            AppendLog("[TOfont] MCP 已连接，正在打开设备…");

            // 调用 MCP connect 工具打开 DLA-16 设备（CH375OpenDevice）
            // 结果可能是 JSON（含 ok 字段）或纯文本；显式 ok=false 视为设备打开失败
            var connectNode = await session.CallToolStructuredAsync("connect", null, connectCts.Token);
            AppendLog($"[TOfont] connect: {connectNode?.ToJsonString() ?? "(已调用)"}");
            var connectError = GetResultError(connectNode);
            if (connectError != null)
            {
                StatusText.Text = "设备打开失败";
                StatusDot.Fill = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Red);
                ServerInfoText.Text = connectError;
                AppendLog($"[TOfont] 设备打开失败：{connectError}");
                await StopFailedSessionAsync();
                return;
            }
            SetConnectedUi(session.ServerInfoText);
            AppendLog("[TOfont] 设备已就绪，可以采集");

            // 尝试加载服务器支持的采样率档位（get_supported_rates 工具）
            await LoadSupportedRates(connectCts.Token);
        }
        catch (OperationCanceledException)
        {
            if (_connectCancelled)
            {
                AppendLog("[TOfont] 连接已取消");
            }
            else
            {
                StatusText.Text = "连接超时";
                StatusDot.Fill = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Red);
                AppendLog("[TOfont] 连接超时（45 秒），请在「MCP 管理」中检查 dla-16 配置");
            }
            await StopFailedSessionAsync();
        }
        catch (McpToolException ex)
        {
            // MCP 连上了但设备打开失败（未插 USB 等）
            StatusText.Text = "设备打开失败";
            StatusDot.Fill = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Red);
            ServerInfoText.Text = ex.Message;
            AppendLog($"[TOfont] 设备打开失败：{ex.Message}");
            await StopFailedSessionAsync();
        }
        catch (Exception ex)
        {
            StatusText.Text = "连接异常";
            StatusDot.Fill = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Red);
            ServerInfoText.Text = WithConfigHint(ex.Message);
            AppendLog($"[TOfont] 连接异常：{WithConfigHint(ex.Message)}");
            await StopFailedSessionAsync();
        }
        finally
        {
            if (ReferenceEquals(_connectCts, connectCts))
                _connectCts = null;
            connectCts.Dispose();
            if (!_disconnecting)
            {
                ConnectBtn.IsEnabled = _session?.IsRunning != true;
                DisconnectBtn.IsEnabled = _session?.IsRunning == true;
            }
        }
    }

    private void SetConnectedUi(string? serverInfo)
    {
        StatusText.Text = "已连接";
        StatusDot.Fill = new Microsoft.UI.Xaml.Media.SolidColorBrush(
            Microsoft.UI.ColorHelper.FromArgb(255, 76, 175, 80));
        ServerInfoText.Text = string.IsNullOrWhiteSpace(serverInfo)
            ? "DLA-16 已连接"
            : $"{serverInfo} · DLA-16 已连接";
        SetControlsEnabled(true);
    }

    private async void OnDisconnect(object sender, RoutedEventArgs e)
    {
        if (_disconnecting) return;
        _disconnecting = true;
        DisconnectBtn.IsEnabled = false;
        try
        {
            // 先取消进行中的连接/采集，再关闭设备并释放进程
            _connectCancelled = true;
            try { _connectCts?.Cancel(); } catch { }
            StopAutoRefresh();
            if (_captureCts != null)
            {
                _captureCancelled = true;
                _captureCts.Cancel();
            }

            var session = _session;
            if (session != null)
            {
                if (session.IsRunning)
                {
                    try
                    {
                        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                        var result = await session.CallToolAsync("disconnect", null, cts.Token);
                        AppendLog($"[TOfont] disconnect: {result}");
                    }
                    catch (Exception ex)
                    {
                        AppendLog($"[TOfont] disconnect 调用失败：{ex.Message}");
                    }
                }
                await session.StopAsync();
                AppendLog("[TOfont] 已断开");
            }
            ResetToDisconnected();
        }
        finally
        {
            _disconnecting = false;
            if (_session?.IsRunning == true && !_disconnecting)
                DisconnectBtn.IsEnabled = true;
            ConnectBtn.IsEnabled = _session?.IsRunning != true;
        }
    }

    private void ResetToDisconnected()
    {
        _hasCapture = false;
        StatusText.Text = "未连接";
        StatusDot.Fill = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Gray);
        ServerInfoText.Text = FormatConfigSummary();
        ConnectBtn.IsEnabled = true;
        SetControlsEnabled(false);
        CaptureInfoText.Text = "";
    }

    private void SetControlsEnabled(bool enabled)
    {
        DisconnectBtn.IsEnabled = enabled;
        PingBtn.IsEnabled = enabled;
        InfoBtn.IsEnabled = enabled;
        StatusBtn.IsEnabled = enabled;
        CaptureBtn.IsEnabled = enabled;
        UpdateExportButtons(enabled);
        if (!enabled)
        {
            ChannelsList.Visibility = Visibility.Collapsed;
            LegendPanel.Visibility = Visibility.Collapsed;
            ChannelsEmptyHint.Visibility = Visibility.Visible;
            ChannelsEmptyHint.Text = "点击「采集」后，通道高低电平占比将显示在这里。";
            _channels.Clear();
        }
    }

    private void UpdateExportButtons(bool? connectedOverride = null)
    {
        var connected = connectedOverride ?? _session?.IsRunning == true;
        var canExport = connected && _hasCapture;
        ExportCsvBtn.IsEnabled = canExport;
        ExportVcdBtn.IsEnabled = canExport;
    }

    // ---------- 设备信息 ----------

    private async void OnPing(object sender, RoutedEventArgs e) =>
        await RunDeviceQuery("ping", null);

    private async void OnDeviceInfo(object sender, RoutedEventArgs e) =>
        await RunDeviceQuery("get_device_info", null);

    private async void OnStatus(object sender, RoutedEventArgs e) =>
        await RunDeviceQuery("get_status", null);

    private async Task RunDeviceQuery(string tool, IReadOnlyDictionary<string, object?>? args)
    {
        if (_session?.IsRunning != true) return;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var result = await _session.CallToolAsync(tool, args, cts.Token);
            InfoBox.Text = result;
        }
        catch (OperationCanceledException)
        {
            InfoBox.Text = $"{tool} 查询超时（15 秒）";
        }
        catch (McpToolException ex)
        {
            InfoBox.Text = ex.Message;
        }
        catch (Exception ex)
        {
            InfoBox.Text = $"查询失败：{ex.Message}";
        }
    }

    // ---------- 采集 ----------

    private void OnCaptureParamChanged(object sender, SelectionChangedEventArgs e)
    {
        // 参数变化时若在自动刷新，定时器读取当前选中值，无需额外处理
    }

    private async void OnCapture(object sender, RoutedEventArgs e)
    {
        if (_session?.IsRunning != true) return;
        await DoCapture();
    }

    /// <summary>
    /// 按服务器 _block_wait_s 公式估算采集超时：
    /// 服务端每块需等待 min(max(1_048_576/rate*1.2, 0.01), 120) 秒，
    /// 未满时最多重试 10 次，且可能需要两轮 _read_full_block。
    /// </summary>
    private static TimeSpan ComputeCaptureTimeout(long rateHz)
    {
        var rate = rateHz > 0 ? rateHz : 10_000_000;
        var blockWaitS = Math.Min(Math.Max(1_048_576.0 / rate * 1.2, 0.01), 120.0);
        var worstSeconds = 2 * 11 * blockWaitS + 60.0;
        return TimeSpan.FromSeconds(worstSeconds);
    }

    private async Task DoCapture()
    {
        if (Interlocked.Exchange(ref _captureInProgress, 1) != 0)
            return;
        _captureCancelled = false;

        var rate = GetSelectedTagLong(RateCombo) ?? 10_000_000;
        var timeUs = GetSelectedTagLong(TimeCombo) ?? 500;
        var channel = GetSelectedChannel();

        CaptureBtn.IsEnabled = false;
        using var cts = new CancellationTokenSource(ComputeCaptureTimeout(rate));
        _captureCts = cts;
        try
        {
            var args = new Dictionary<string, object?>
            {
                ["sample_rate_hz"] = rate,
                ["time_us"] = timeUs,
                ["channels_enabled"] = new[] { channel }
            };
            var node = await _session!.CallToolStructuredAsync("capture", args, cts.Token);
            var result = ParseCapture(node);
            if (!result.Ok)
            {
                var error = string.IsNullOrWhiteSpace(result.Error) ? "服务器返回 ok=false" : result.Error;
                CaptureInfoText.Text = $"采集失败：{error}";
                AppendLog($"[TOfont] 采集失败：{error}");
                return;
            }
            RenderChannels(result);
            _hasCapture = true;
            _lastCaptureChannel = channel;
            _lastCaptureRateHz = rate;
            UpdateExportButtons();

            var rateText = FormatRate(rate);
            CaptureInfoText.Text = result.Samples > 0
                ? $"本次采集：CH{channel} @ {rateText} × {timeUs} µs → {result.Samples} 样本，{result.Bytes} 字节"
                : $"采集完成：CH{channel} @ {rateText} × {timeUs} µs";
        }
        catch (OperationCanceledException)
        {
            if (_captureCancelled)
            {
                CaptureInfoText.Text = "采集已取消";
                AppendLog("[TOfont] 采集已取消");
            }
            else
            {
                CaptureInfoText.Text = $"采集超时（{FormatRate(rate)} 下等待较长，可降低档位或稍后重试）";
                AppendLog("[TOfont] 采集超时");
            }
        }
        catch (McpToolException ex)
        {
            CaptureInfoText.Text = $"采集失败：{ex.Message}";
            AppendLog($"[TOfont] 采集失败：{ex.Message}");
        }
        catch (Exception ex)
        {
            CaptureInfoText.Text = $"采集异常：{ex.Message}";
            AppendLog($"[TOfont] 采集异常：{ex.Message}");
        }
        finally
        {
            if (ReferenceEquals(_captureCts, cts))
                _captureCts = null;
            Interlocked.Exchange(ref _captureInProgress, 0);
            CaptureBtn.IsEnabled = _session?.IsRunning == true;
        }
    }

    /// <summary>解析 capture 返回 JSON 为通道模型列表（安全取值，兼容 result 嵌套）</summary>
    private static Dla16CaptureResult ParseCapture(JsonNode? node)
    {
        var result = new Dla16CaptureResult();
        node = McpJson.Unwrap(node);
        if (node is not JsonObject obj)
        {
            result.Error = "服务器未返回可解析的采集结果";
            return result;
        }

        // 未带 ok 字段时按成功处理，仅显式 ok=false 判失败
        result.Ok = McpJson.GetBool(obj, "ok", true);
        result.Error = McpJson.GetFirstString(obj, "error", "err", "message") ?? "";
        result.Samples = McpJson.GetInt(obj, "samples");
        result.Bytes = McpJson.GetLong(obj, "bytes");
        result.NonzeroBytes = McpJson.GetLong(obj, "nonzero_bytes");
        result.Type = McpJson.GetString(obj, "type") ?? "";
        result.ActualSampleRateHz = McpJson.GetLong(obj, "actual_sample_rate_hz");
        result.DurationUs = McpJson.GetLong(obj, "duration_us");

        if (obj["channels"] is JsonArray channels)
        {
            foreach (var item in channels)
            {
                if (item is not JsonObject ch) continue;
                var channel = McpJson.GetInt(ch, "channel", -1);
                if (channel is < 0 or > 15) continue;
                result.Channels.Add(new Dla16Channel
                {
                    Channel = channel,
                    HighSamples = McpJson.GetLong(ch, "high_samples"),
                    LowSamples = McpJson.GetLong(ch, "low_samples")
                });
            }
        }
        return result;
    }

    private void RenderChannels(Dla16CaptureResult result)
    {
        if (result.Channels.Count == 0)
        {
            _channels.Clear();
            ChannelsList.Visibility = Visibility.Collapsed;
            LegendPanel.Visibility = Visibility.Collapsed;
            ChannelsEmptyHint.Visibility = Visibility.Visible;
            ChannelsEmptyHint.Text = string.IsNullOrWhiteSpace(result.Type)
                ? "采集返回中没有通道数据。"
                : $"采集类型 {result.Type} 未包含通道统计。";
            return;
        }

        // 只显示服务器实际返回的通道；原地更新既有行，避免自动刷新时每秒重绑列表
        var active = result.Channels
            .GroupBy(c => c.Channel)
            .ToDictionary(g => g.Key, g => g.Last());
        var ordered = active.Values.OrderBy(c => c.Channel).ToList();

        for (int i = _channels.Count - 1; i >= 0; i--)
        {
            if (!active.ContainsKey(_channels[i].Channel))
                _channels.RemoveAt(i);
        }
        for (int target = 0; target < ordered.Count; target++)
        {
            var incoming = ordered[target];
            var index = -1;
            for (int j = target; j < _channels.Count; j++)
            {
                if (_channels[j].Channel == incoming.Channel)
                {
                    index = j;
                    break;
                }
            }
            if (index < 0)
            {
                _channels.Insert(target, new Dla16Channel
                {
                    Channel = incoming.Channel,
                    HighSamples = incoming.HighSamples,
                    LowSamples = incoming.LowSamples
                });
            }
            else
            {
                if (index != target)
                    _channels.Move(index, target);
                _channels[target].HighSamples = incoming.HighSamples;
                _channels[target].LowSamples = incoming.LowSamples;
            }
        }

        ChannelsList.Visibility = Visibility.Visible;
        LegendPanel.Visibility = Visibility.Visible;
        ChannelsEmptyHint.Visibility = Visibility.Collapsed;
    }

    // ---------- 导出 ----------

    private async void OnExportCsv(object sender, RoutedEventArgs e) =>
        await ExportAsync("csv", ".csv", "CSV");

    private async void OnExportVcd(object sender, RoutedEventArgs e) =>
        await ExportAsync("vcd", ".vcd", "VCD");

    private async Task ExportAsync(string format, string extension, string typeLabel)
    {
        if (_session?.IsRunning != true) return;
        if (!_hasCapture)
        {
            CaptureInfoText.Text = "请先成功采集一次，再导出波形数据。";
            return;
        }

        var hwnd = MainWindow.GetHandle();
        if (hwnd == IntPtr.Zero) return;
        var picker = new Windows.Storage.Pickers.FileSavePicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        picker.FileTypeChoices.Add(typeLabel, new List<string> { extension });
        picker.SuggestedFileName = $"dla16_ch{_lastCaptureChannel}_{DateTime.Now:yyyyMMdd_HHmmss}";
        var file = await picker.PickSaveFileAsync();
        if (file == null) return;

        var channel = _lastCaptureChannel;
        var rate = _lastCaptureRateHz > 0 ? _lastCaptureRateHz : 10_000_000;
        ExportCsvBtn.IsEnabled = false;
        ExportVcdBtn.IsEnabled = false;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var args = new Dictionary<string, object?>
            {
                ["format"] = format,
                ["channel"] = channel,
                ["sample_rate_hz"] = rate
            };
            var node = await _session.CallToolStructuredAsync("export", args, cts.Token);
            var error = GetResultError(node);
            if (error != null)
            {
                CaptureInfoText.Text = $"导出失败：{error}";
                AppendLog($"[TOfont] 导出失败：{error}");
                return;
            }
            var content = McpJson.GetString(node, "content");
            if (content == null)
            {
                CaptureInfoText.Text = "导出失败：服务器未返回导出内容";
                AppendLog("[TOfont] 导出失败：服务器未返回导出内容");
                return;
            }
            await Task.Run(() => File.WriteAllText(file.Path, content, new UTF8Encoding(false)), cts.Token);
            var lines = McpJson.GetLong(node, "lines");
            CaptureInfoText.Text = $"已导出 {typeLabel}（CH{channel}，{lines} 行）：{file.Path}";
            AppendLog($"[TOfont] 已导出 {typeLabel} 到 {file.Path}");
        }
        catch (OperationCanceledException)
        {
            CaptureInfoText.Text = "导出超时（30 秒）";
            AppendLog("[TOfont] 导出超时");
        }
        catch (McpToolException ex)
        {
            CaptureInfoText.Text = $"导出失败：{ex.Message}";
            AppendLog($"[TOfont] 导出失败：{ex.Message}");
        }
        catch (Exception ex)
        {
            CaptureInfoText.Text = $"导出失败：{ex.Message}";
            AppendLog($"[TOfont] 导出失败：{ex.Message}");
        }
        finally
        {
            UpdateExportButtons();
        }
    }

    // ---------- 自动刷新 ----------

    private void OnAutoRefreshToggled(object sender, RoutedEventArgs e)
    {
        if (AutoRefreshCheck.IsChecked == true)
            StartAutoRefresh();
        else
            StopAutoRefresh();
    }

    private void StartAutoRefresh()
    {
        if (_autoTimer != null) return;
        if (_session?.IsRunning != true)
        {
            AutoRefreshCheck.IsChecked = false;
            return;
        }
        _autoTimer = DispatcherQueue.CreateTimer();
        _autoTimer.Interval = TimeSpan.FromSeconds(1);
        _autoTimer.Tick += async (_, _) =>
        {
            if (_session?.IsRunning != true)
            {
                StopAutoRefresh();
                return;
            }
            await DoCapture();
        };
        _autoTimer.Start();
        AppendLog("[TOfont] 自动刷新已开启（每秒采集一次）");
    }

    private void StopAutoRefresh()
    {
        var timer = _autoTimer;
        _autoTimer = null;
        timer?.Stop();

        // 同步复位复选框：断开/离开页面时自动刷新已停止，UI 不应继续显示勾选。
        // 置 false 会触发 Unchecked → 重入本方法，此时 _autoTimer 已为 null，安全返回。
        if (AutoRefreshCheck.IsChecked == true)
            AutoRefreshCheck.IsChecked = false;

        if (timer != null)
            AppendLog("[TOfont] 自动刷新已关闭");
    }

    /// <summary>检查工具 JSON 结果是否显式返回 ok=false；是则返回错误文本，否则返回 null</summary>
    private static string? GetResultError(JsonNode? node) => McpJson.GetExplicitError(node);

    // ---------- 工具方法 ----------

    private static long? GetSelectedTagLong(ComboBox combo) =>
        combo.SelectedItem is ComboBoxItem { Tag: string s } && long.TryParse(s, out var v) ? v : null;

    private int GetSelectedChannel()
    {
        var value = GetSelectedTagLong(ChannelCombo);
        return value is >= 0 and <= 15 ? (int)value.Value : 0;
    }

    private static string FormatRate(long hz) => hz switch
    {
        >= 1_000_000 => $"{hz / 1_000_000.0:0.#} MHz",
        >= 1_000 => $"{hz / 1_000.0:0.#} kHz",
        _ => $"{hz} Hz"
    };

    /// <summary>
    /// 调用 get_supported_rates 并用服务器档位动态重建采样率下拉。
    /// 只开放 verified=true 的经过真机验证的档位（未验证档位需显式 select_hz_index，不在此处提供）。
    /// 失败时保留静态档位并记录警告。
    /// </summary>
    private async Task LoadSupportedRates(CancellationToken connectToken)
    {
        if (_session?.IsRunning != true) return;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(connectToken);
            cts.CancelAfter(TimeSpan.FromSeconds(15));
            var node = await _session.CallToolStructuredAsync("get_supported_rates", null, cts.Token);
            node = McpJson.Unwrap(node);
            if (node is not JsonObject obj)
            {
                AppendLog("[TOfont] 采样率列表返回无法解析，保留静态档位");
                return;
            }
            var apiError = McpJson.GetExplicitError(obj);
            if (apiError != null)
            {
                AppendLog($"[TOfont] 获取采样率列表失败（保留静态档位）：{apiError}");
                return;
            }
            if (obj["sample_rates"] is not JsonArray rates || rates.Count == 0)
            {
                AppendLog("[TOfont] 服务器未返回采样率列表，保留静态档位");
                return;
            }

            var current = GetSelectedTagLong(RateCombo);
            var items = new List<ComboBoxItem>();
            foreach (var item in rates)
            {
                if (item is not JsonObject r) continue;
                var hz = McpJson.GetLong(r, "rate_hz");
                if (hz <= 0) continue;
                // 只开放真机验证的档位（未验证档位需显式 select_hz_index 才可采集）
                if (!McpJson.GetBool(r, "verified")) continue;
                var label = McpJson.GetString(r, "label") ?? FormatRate(hz);
                items.Add(new ComboBoxItem
                {
                    Content = label,
                    Tag = hz.ToString()
                });
            }
            if (items.Count == 0)
            {
                AppendLog("[TOfont] 服务器没有已验证的采样率档位，保留静态档位");
                return;
            }

            RateCombo.Items.Clear();
            foreach (var it in items) RateCombo.Items.Add(it);
            // 尽量保留用户当前选择，否则选第一项（默认即已验证的 10 MHz）
            var selected = -1;
            for (int i = 0; i < RateCombo.Items.Count; i++)
            {
                if (RateCombo.Items[i] is ComboBoxItem { Tag: string s }
                    && long.TryParse(s, out var v) && v == current)
                {
                    selected = i;
                    break;
                }
            }
            RateCombo.SelectedIndex = selected >= 0 ? selected : 0;
            AppendLog($"[TOfont] 已加载 {items.Count} 个已验证采样率档位（get_supported_rates）");
        }
        catch (OperationCanceledException) when (connectToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppendLog($"[TOfont] 加载采样率档位失败（保留静态档位）：{ex.Message}");
        }
    }

    private void AppendLog(string line)
    {
        LogBox.Text += (LogBox.Text.Length > 0 ? "\n" : "") + line;
        LogBox.SelectionStart = LogBox.Text.Length;
        LogBox.SelectionLength = 0;
    }

    private void OnClearLog(object sender, RoutedEventArgs e) => LogBox.Text = "";

    private async Task StopFailedSessionAsync()
    {
        if (_session == null) return;
        await _session.StopAsync();
        SetControlsEnabled(false);
    }

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        if (_session?.IsRunning != true)
            ServerInfoText.Text = FormatConfigSummary();
    }

    private async void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        StopAutoRefresh();
        _connectCancelled = true;
        try { _connectCts?.Cancel(); } catch { }
        if (_captureCts != null)
        {
            _captureCancelled = true;
            _captureCts.Cancel();
        }
        var session = _session;
        _session = null;
        if (session != null)
        {
            try
            {
                await session.StopAsync();
            }
            catch (Exception ex)
            {
                AppendLog($"[TOfont] 停止会话失败：{ex.Message}");
            }
        }
        ResetToDisconnected();
    }
}

/// <summary>把 0~100 的占比转为星号宽度，让通道条形随容器宽度按比例铺满</summary>
public sealed class PercentToStarConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) =>
        new GridLength(value is double percent && percent > 0 ? percent : 0, GridUnitType.Star);

    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        throw new NotSupportedException();
}
