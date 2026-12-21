using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TOfont.WinUI.Tools.McpTool;

/// <summary>
/// 逻辑分析仪 (DLA-16) 操作页 — 通过 MCP 连接 FNIRSI DLA-16，
/// 支持连接/断开、设备信息查询、参数化采集与 16 通道高低电平条形图展示。
/// </summary>
public sealed partial class Dla16Page : Page
{
    private McpSessionService? _session;
    private DispatcherQueueTimer? _autoTimer;
    private int _captureInProgress;
    private CancellationTokenSource? _captureCts;
    private bool _captureCancelled;   // true=断开/离开页面主动取消（区别于超时）
    private bool _disconnecting;

    public Dla16Page()
    {
        InitializeComponent();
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

    private McpSessionService CreateSession()
    {
        var session = new McpSessionService(GetDla16Config());
        session.LogLine += line => DispatcherQueue.TryEnqueue(() => AppendLog(line));
        return session;
    }

    // ---------- 连接 / 断开 ----------

    private async void OnConnect(object sender, RoutedEventArgs e)
    {
        if (_session?.IsRunning == true) return;

        ConnectBtn.IsEnabled = false;
        StatusText.Text = "连接中…";
        StatusDot.Fill = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Orange);

        try
        {
            _session ??= CreateSession();
            var ok = await _session.StartAsync();
            if (!ok)
            {
                StatusText.Text = "连接失败";
                StatusDot.Fill = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Red);
                ServerInfoText.Text = _session.LastError ?? "";
                AppendLog($"[TOfont] MCP 连接失败：{_session.LastError}");
                return;
            }

            ServerInfoText.Text = _session.ServerInfoText ?? "dla-16";
            AppendLog("[TOfont] MCP 已连接，正在打开设备…");

            // 调用 MCP connect 工具打开 DLA-16 设备（CH375OpenDevice）
            // 结果可能是 JSON（含 ok 字段）或纯文本；显式 ok=false 视为设备打开失败
            var connectNode = await _session.CallToolStructuredAsync("connect", null);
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
            StatusText.Text = "已连接";
            StatusDot.Fill = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                Microsoft.UI.ColorHelper.FromArgb(255, 76, 175, 80));
            ServerInfoText.Text = "DLA-16 已连接";
            SetControlsEnabled(true);
            AppendLog("[TOfont] 设备已就绪，可以采集");

            // 尝试加载服务器支持的采样率档位（get_supported_rates 工具）
            await LoadSupportedRates();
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
            AppendLog($"[TOfont] 连接异常：{ex.Message}");
            await StopFailedSessionAsync();
        }
        finally
        {
            ConnectBtn.IsEnabled = _session?.IsRunning != true;
        }
    }

    private async void OnDisconnect(object sender, RoutedEventArgs e)
    {
        if (_disconnecting) return;
        _disconnecting = true;
        DisconnectBtn.IsEnabled = false;
        try
        {
            StopAutoRefresh();
            if (_captureCts != null)
            {
                _captureCancelled = true;
                _captureCts.Cancel();
            }
            if (_session?.IsRunning == true)
            {
                try
                {
                    // 先通知 MCP 关闭设备，再停进程
                    var result = await _session.CallToolAsync("disconnect", null);
                    AppendLog($"[TOfont] disconnect: {result}");
                }
                catch (Exception ex)
                {
                    AppendLog($"[TOfont] disconnect 调用失败：{ex.Message}");
                }
                await _session.StopAsync();
                AppendLog("[TOfont] 已断开");
            }
            else if (_session != null)
            {
                await _session.StopAsync();
            }
            ResetToDisconnected();
        }
        finally
        {
            _disconnecting = false;
            if (_session?.IsRunning == true)
                DisconnectBtn.IsEnabled = true;
        }
    }

    private void ResetToDisconnected()
    {
        StatusText.Text = "未连接";
        StatusDot.Fill = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Gray);
        ServerInfoText.Text = FormatConfigSummary();
        ConnectBtn.IsEnabled = true;
        SetControlsEnabled(false);
    }

    private void SetControlsEnabled(bool enabled)
    {
        DisconnectBtn.IsEnabled = enabled;
        PingBtn.IsEnabled = enabled;
        InfoBtn.IsEnabled = enabled;
        StatusBtn.IsEnabled = enabled;
        CaptureBtn.IsEnabled = enabled;
        if (!enabled)
        {
            ChannelsList.Visibility = Visibility.Collapsed;
            LegendPanel.Visibility = Visibility.Collapsed;
            ChannelsEmptyHint.Visibility = Visibility.Visible;
        }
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
            var result = await _session.CallToolAsync(tool, args);
            InfoBox.Text = result;
        }
        catch (McpToolException ex)
        {
            InfoBox.Text = ex.Result.StructuredContent?.ToString() ?? ex.Message;
        }
        catch (Exception ex)
        {
            InfoBox.Text = $"查询失败：{ex.Message}";
        }
    }

    // ---------- 采集 ----------

    private void OnCaptureParamChanged(object sender, SelectionChangedEventArgs e)
    {
        // 参数变化时若在自动刷新，无需额外处理（定时器读取当前选中值）
    }

    private async void OnCapture(object sender, RoutedEventArgs e)
    {
        if (_session?.IsRunning != true) return;
        await DoCapture();
    }

    private async Task DoCapture()
    {
        if (Interlocked.Exchange(ref _captureInProgress, 1) != 0)
            return;
        _captureCancelled = false;

        var rate = GetSelectedTagLong(RateCombo) ?? 100_000_000;
        var timeUs = GetSelectedTagLong(TimeCombo) ?? 500;

        CaptureBtn.IsEnabled = false;
        // 低采样率采集等待时间长（8192/rate × 1.2 秒，10kHz≈1s、1kHz≈10s），
        // 用 60 秒超时兜底，避免被 SDK 默认超时掐掉
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        _captureCts = cts;
        try
        {
            var args = new Dictionary<string, object?>
            {
                ["sample_rate_hz"] = rate,
                ["time_us"] = timeUs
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

            var rateText = FormatRate(rate);
            CaptureInfoText.Text = result.Samples > 0
                ? $"本次采集：{rateText} × {timeUs} µs → {result.Samples} 样本，{result.Bytes} 字节"
                : $"采集完成：{rateText} × {timeUs} µs";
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
                CaptureInfoText.Text = $"采集超时（{FormatRate(rate)} 下窗口等待较长，请耐心或降低档位）";
                AppendLog("[TOfont] 采集超时");
            }
        }
        catch (McpToolException ex)
        {
            CaptureInfoText.Text = $"采集失败：{ex.Message}";
            var sc = ex.Result.StructuredContent;
            AppendLog($"[TOfont] 采集失败：{(sc is { } v && v.ValueKind != System.Text.Json.JsonValueKind.Undefined ? v.ToString() : ex.Message)}");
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

    /// <summary>解析 capture 返回 JSON 为通道模型列表（兼容 result 嵌套）</summary>
    private static Dla16CaptureResult ParseCapture(JsonNode? node)
    {
        var result = new Dla16CaptureResult();
        if (node is not JsonObject obj)
        {
            result.Error = "服务器未返回可解析的采集结果";
            return result;
        }

        // 兼容 {"result": "<json>"} 嵌套（MCP 框架 structuredContent 格式）
        if (obj["result"]?.GetValueKind() == JsonValueKind.String
            && obj["channels"] is null
            && obj.TryParseResult(out var inner))
        {
            obj = inner;
        }

        // 未带 ok 字段时按成功处理，仅显式 ok=false 判失败
        result.Ok = obj["ok"]?.GetValue<bool>() ?? true;
        result.Error = obj["error"]?.ToString() ?? "";
        result.Samples = obj["samples"]?.GetValue<int>() ?? 0;
        result.Bytes = obj["bytes"]?.GetValue<long>() ?? 0;
        result.NonzeroBytes = obj["nonzero_bytes"]?.GetValue<long>() ?? 0;
        result.Type = obj["type"]?.GetValue<string>() ?? "";
        result.ActualSampleRateHz = obj["actual_sample_rate_hz"]?.GetValue<long>() ?? 0;
        result.DurationUs = obj["duration_us"]?.GetValue<long>() ?? 0;

        if (obj["channels"] is JsonArray channels)
        {
            foreach (var item in channels)
            {
                if (item is not JsonObject ch) continue;
                result.Channels.Add(new Dla16Channel
                {
                    Channel = ch["channel"]?.GetValue<int>() ?? 0,
                    HighSamples = ch["high_samples"]?.GetValue<long>() ?? 0,
                    LowSamples = ch["low_samples"]?.GetValue<long>() ?? 0
                });
            }
        }
        return result;
    }

    private void RenderChannels(Dla16CaptureResult result)
    {
        if (result.Channels.Count == 0)
        {
            ChannelsList.Visibility = Visibility.Collapsed;
            LegendPanel.Visibility = Visibility.Collapsed;
            ChannelsEmptyHint.Visibility = Visibility.Visible;
            ChannelsEmptyHint.Text = "采集返回中没有通道数据。";
            return;
        }

        // 补齐缺失通道（确保 16 通道都显示）
        var byChannel = result.Channels
            .Where(c => c.Channel is >= 0 and < 16)
            .GroupBy(c => c.Channel)
            .ToDictionary(group => group.Key, group => group.Last());
        var all = new List<Dla16Channel>();
        for (int i = 0; i < 16; i++)
        {
            if (byChannel.TryGetValue(i, out var c)) all.Add(c);
            else all.Add(new Dla16Channel { Channel = i, HighSamples = 0, LowSamples = 0 });
        }

        ChannelsList.ItemsSource = all;
        ChannelsList.Visibility = Visibility.Visible;
        LegendPanel.Visibility = Visibility.Visible;
        ChannelsEmptyHint.Visibility = Visibility.Collapsed;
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
            if (_session?.IsRunning != true) return;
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
    private static string? GetResultError(JsonNode? node)
    {
        if (node is not JsonObject obj) return null;
        if (obj["result"]?.GetValueKind() == JsonValueKind.String
            && obj["ok"] is null && obj["error"] is null
            && obj.TryParseResult(out var inner))
        {
            obj = inner;
        }
        if (obj["ok"] is { } ok && ok.GetValueKind() == JsonValueKind.False)
            return obj["error"]?.ToString() ?? "服务器返回 ok=false";
        return null;
    }

    // ---------- 工具方法 ----------

    private static long? GetSelectedTagLong(ComboBox combo) =>
        combo.SelectedItem is ComboBoxItem { Tag: string s } && long.TryParse(s, out var v) ? v : null;

    private static string FormatRate(long hz) => hz switch
    {
        >= 1_000_000 => $"{hz / 1_000_000.0:0.#} MHz",
        >= 1_000 => $"{hz / 1_000.0:0.#} kHz",
        _ => $"{hz} Hz"
    };

    /// <summary>
    /// 调用 get_supported_rates 并用服务器档位动态重建采样率下拉。
    /// 按对接文档建议：只开放 verified=true 的真机验证档位（100M/10M/1M/100k/10k）。
    /// 失败时保留静态档位（静默）。
    /// </summary>
    private async Task LoadSupportedRates()
    {
        if (_session?.IsRunning != true) return;
        try
        {
            var node = await _session.CallToolStructuredAsync("get_supported_rates", null);
            if (node is not JsonObject obj) return;
            if (obj["result"]?.GetValueKind() == JsonValueKind.String && obj["sample_rates"] is null)
            {
                if (!obj.TryParseResult(out var inner)) return;
                obj = inner;
            }
            if (obj["sample_rates"] is not JsonArray rates || rates.Count == 0) return;

            var current = GetSelectedTagLong(RateCombo);
            var items = new List<ComboBoxItem>();
            foreach (var item in rates)
            {
                if (item is not JsonObject r) continue;
                var hz = r["rate_hz"]?.GetValue<long>();
                var label = r["label"]?.GetValue<string>() ?? FormatRate(hz ?? 0);
                var verified = r["verified"]?.GetValue<bool>() ?? false;
                if (hz is null or <= 0) continue;
                // 只开放真机验证的档位（文档建议），未验证的跳过
                if (!verified) continue;
                items.Add(new ComboBoxItem
                {
                    Content = label,
                    Tag = hz.ToString()
                });
            }
            if (items.Count == 0)
            {
                AppendLog("[TOfont] 服务器没有已验证档位，保留默认下拉");
                return;
            }

            RateCombo.Items.Clear();
            foreach (var it in items) RateCombo.Items.Add(it);
            // 尽量保留用户当前选择
            for (int i = 0; i < RateCombo.Items.Count; i++)
            {
                if (RateCombo.Items[i] is ComboBoxItem { Tag: string s }
                    && long.TryParse(s, out var v) && v == current)
                {
                    RateCombo.SelectedIndex = i;
                    break;
                }
            }
            if (RateCombo.SelectedIndex < 0) RateCombo.SelectedIndex = 0;
            AppendLog($"[TOfont] 已加载 {items.Count} 个已验证采样率档位（get_supported_rates）");
        }
        catch (Exception ex)
        {
            AppendLog($"[TOfont] 加载采样率档位失败（保留默认）：{ex.Message}");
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

    private async void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        StopAutoRefresh();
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
                await session.DisposeAsync();
            }
            catch (Exception ex)
            {
                AppendLog($"[TOfont] 释放会话失败：{ex.Message}");
            }
        }
    }
}

/// <summary>JSON 嵌套解包扩展 — 处理 MCP 框架的 {"result": "&lt;json&gt;"} 格式</summary>
internal static class JsonResultExtensions
{
    /// <summary>
    /// 若 obj 含 result 字符串字段且能解析为 JSON 对象，则输出并返回 true。
    /// </summary>
    public static bool TryParseResult(this JsonObject obj, out JsonObject inner)
    {
        inner = null!;
        try
        {
            if (obj["result"]?.GetValueKind() != JsonValueKind.String) return false;
            var parsed = JsonNode.Parse(obj["result"]!.GetValue<string>());
            if (parsed is JsonObject o)
            {
                inner = o;
                return true;
            }
            return false;
        }
        catch
        {
            return false;
        }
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
