using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace TOfont.Core.Serial;

/// <summary>
/// 自动化脚本的字节收发抽象：由 UI 用 SerialPort 实现，测试用内存实现。
/// ReadAsync 应在有至少 1 字节可用时返回（可少于 buffer.Length），无数据时等待直到取消。
/// </summary>
public interface IAutomationTransport
{
    bool IsOpen { get; }
    ValueTask SendAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken);
    ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken);
}

public enum AutomationStepStatus
{
    Passed,
    Failed,
    Canceled
}

public sealed class AutomationStepResult
{
    public string Path { get; init; } = "";
    public string Kind { get; init; } = "";
    public string Description { get; init; } = "";
    public AutomationStepStatus Status { get; init; }
    public string? Message { get; init; }
    public string? MatchedText { get; init; }
    public double DurationMs { get; init; }
    public bool Passed => Status == AutomationStepStatus.Passed;
}

public sealed class AutomationReport
{
    public bool Success { get; init; }
    public bool Canceled { get; init; }
    public string? Error { get; init; }
    public double DurationMs { get; init; }
    public IReadOnlyList<AutomationStepResult> Results { get; init; } = [];

    public int TotalSteps => Results.Count;
    public int PassedSteps => Results.Count(r => r.Status == AutomationStepStatus.Passed);
    public int FailedSteps => Results.Count(r => r.Status == AutomationStepStatus.Failed);
    public int CanceledSteps => Results.Count(r => r.Status == AutomationStepStatus.Canceled);

    public string Summary
    {
        get
        {
            if (Success)
                return $"通过 {PassedSteps}/{TotalSteps} 步，用时 {DurationMs:F0} ms";
            if (Canceled)
                return $"已取消（通过 {PassedSteps}，失败 {FailedSteps}，用时 {DurationMs:F0} ms）";
            return $"失败 {FailedSteps} 步（通过 {PassedSteps}/{TotalSteps}，用时 {DurationMs:F0} ms）：{Error}";
        }
    }
}

/// <summary>
/// 自动化测试脚本执行器：顺序执行 send/delay/expect/loop，expect 使用正则匹配响应文本，
/// 响应文本缓冲跨读块累积（正确处理多字节字符与正则跨块匹配），并支持取消与超时。
/// 不会抛出未处理异常：所有失败都体现在返回的 <see cref="AutomationReport"/> 中。
/// </summary>
public sealed class AutomationRunner
{
    public const int MaxPendingChars = 1_000_000;

    private readonly IAutomationTransport _transport;
    private readonly AutomationScript _script;
    private readonly Action<AutomationStepResult>? _onStepCompleted;
    private readonly List<AutomationStepResult> _results = [];
    private readonly StringBuilder _pending = new();
    private readonly byte[] _readBuffer = new byte[2048];

    private SerialTextCodec? _codec;
    private int _executedSteps;

    public AutomationRunner(IAutomationTransport transport, AutomationScript script,
        Action<AutomationStepResult>? onStepCompleted = null)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(script);
        _transport = transport;
        _script = script;
        _onStepCompleted = onStepCompleted;
    }

    public async Task<AutomationReport> RunAsync(CancellationToken cancellationToken = default)
    {
        var runWatch = Stopwatch.StartNew();
        _results.Clear();
        _pending.Clear();
        _executedSteps = 0;
        _codec = null;

        try
        {
            var encoding = SerialTextCodec.Resolve(_script.EncodingName);
            if (encoding == null)
                return FailedReport(runWatch, $"不支持的编码: {_script.EncodingName}");
            _codec = new SerialTextCodec(encoding);

            if (!_transport.IsOpen)
            {
                var step = new AutomationStepResult
                {
                    Path = "-",
                    Kind = "script",
                    Description = "检查串口状态",
                    Status = AutomationStepStatus.Failed,
                    Message = "串口未打开，无法运行自动化脚本",
                    DurationMs = 0
                };
                Record(step);
                return FailedReport(runWatch, step.Message);
            }

            var completed = await ExecuteListAsync(_script.Steps, "", cancellationToken);
            var canceled = cancellationToken.IsCancellationRequested ||
                           _results.Any(r => r.Status == AutomationStepStatus.Canceled);
            var failed = _results.FirstOrDefault(r => r.Status == AutomationStepStatus.Failed);
            string? error = null;
            if (!completed)
                error = canceled ? "已取消" : failed?.Message ?? "步骤执行失败";

            runWatch.Stop();
            return new AutomationReport
            {
                Success = completed && !canceled,
                Canceled = canceled,
                Error = error,
                DurationMs = runWatch.Elapsed.TotalMilliseconds,
                Results = _results.ToArray()
            };
        }
        catch (OperationCanceledException)
        {
            runWatch.Stop();
            return new AutomationReport
            {
                Success = false,
                Canceled = true,
                Error = "已取消",
                DurationMs = runWatch.Elapsed.TotalMilliseconds,
                Results = _results.ToArray()
            };
        }
        catch (Exception ex)
        {
            runWatch.Stop();
            return FailedReport(runWatch, $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    private AutomationReport FailedReport(Stopwatch runWatch, string error)
    {
        runWatch.Stop();
        return new AutomationReport
        {
            Success = false,
            Canceled = false,
            Error = error,
            DurationMs = runWatch.Elapsed.TotalMilliseconds,
            Results = _results.ToArray()
        };
    }

    /// <summary>执行步骤列表；返回 true 表示全部通过，false 表示失败/取消/超过上限。</summary>
    private async Task<bool> ExecuteListAsync(IReadOnlyList<AutomationStep> steps, string prefix,
        CancellationToken ct)
    {
        for (var i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            var path = prefix.Length == 0 ? (i + 1).ToString() : $"{prefix}.{i + 1}";

            if (ct.IsCancellationRequested)
            {
                Record(new AutomationStepResult
                {
                    Path = path,
                    Kind = KindName(step.Kind),
                    Description = Describe(step),
                    Status = AutomationStepStatus.Canceled,
                    Message = "已取消"
                });
                return false;
            }

            if (_executedSteps >= _script.MaxTotalSteps)
            {
                Record(new AutomationStepResult
                {
                    Path = path,
                    Kind = "limit",
                    Description = "步骤数上限检查",
                    Status = AutomationStepStatus.Failed,
                    Message = $"执行步骤数超过上限 {_script.MaxTotalSteps}"
                });
                return false;
            }

            if (step.Kind == AutomationStepKind.Loop)
            {
                var count = Math.Max(1, step.Count);
                for (var iteration = 0; iteration < count; iteration++)
                {
                    var childPrefix = $"{path}[{iteration + 1}]";
                    if (!await ExecuteListAsync(step.Steps, childPrefix, ct))
                        return false;
                }
                continue;
            }

            _executedSteps++;
            var result = await ExecuteLeafAsync(step, path, ct);
            Record(result);
            if (result.Status != AutomationStepStatus.Passed)
                return false;
        }
        return true;
    }

    private async Task<AutomationStepResult> ExecuteLeafAsync(AutomationStep step, string path,
        CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        switch (step.Kind)
        {
            case AutomationStepKind.Send:
            {
                try
                {
                    if (!_transport.IsOpen)
                        return Fail(path, step, "串口未打开，无法发送", watch);
                    var data = BuildSendBytes(step);
                    await _transport.SendAsync(data, ct);
                    watch.Stop();
                    return new AutomationStepResult
                    {
                        Path = path,
                        Kind = "send",
                        Description = Describe(step),
                        Status = AutomationStepStatus.Passed,
                        Message = $"已发送 {data.Length} 字节",
                        DurationMs = watch.Elapsed.TotalMilliseconds
                    };
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return Canceled(path, step, watch);
                }
                catch (Exception ex)
                {
                    return Fail(path, step, $"发送失败: {ex.Message}", watch);
                }
            }
            case AutomationStepKind.Delay:
            {
                try
                {
                    await Task.Delay(Math.Max(0, step.DelayMs), ct);
                    watch.Stop();
                    return new AutomationStepResult
                    {
                        Path = path,
                        Kind = "delay",
                        Description = Describe(step),
                        Status = AutomationStepStatus.Passed,
                        Message = $"已延时 {step.DelayMs} ms",
                        DurationMs = watch.Elapsed.TotalMilliseconds
                    };
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return Canceled(path, step, watch);
                }
                catch (Exception ex)
                {
                    return Fail(path, step, $"延时失败: {ex.Message}", watch);
                }
            }
            case AutomationStepKind.Expect:
                return await RunExpectAsync(step, path, watch, ct);
            default:
                return Fail(path, step, $"不支持的步骤类型: {step.Kind}", watch);
        }
    }

    private async Task<AutomationStepResult> RunExpectAsync(AutomationStep step, string path,
        Stopwatch watch, CancellationToken ct)
    {
        var timeoutMs = step.TimeoutMs > 0 ? step.TimeoutMs : _script.DefaultTimeoutMs;
        Regex regex;
        try
        {
            regex = new Regex(step.Pattern ?? "",
                RegexOptions.CultureInvariant | (step.IgnoreCase ? RegexOptions.IgnoreCase : RegexOptions.None),
                TimeSpan.FromSeconds(2));
        }
        catch (ArgumentException ex)
        {
            return Fail(path, step, $"正则表达式无效: {ex.Message}", watch);
        }

        while (true)
        {
            bool matched;
            string matchedText;
            try
            {
                matched = TryMatchPending(regex, out matchedText);
            }
            catch (RegexMatchTimeoutException)
            {
                return Fail(path, step, "正则表达式匹配超时", watch);
            }

            if (matched)
            {
                watch.Stop();
                return new AutomationStepResult
                {
                    Path = path,
                    Kind = "expect",
                    Description = Describe(step),
                    Status = AutomationStepStatus.Passed,
                    Message = $"匹配到: {EscapeForLog(matchedText)}",
                    MatchedText = matchedText,
                    DurationMs = watch.Elapsed.TotalMilliseconds
                };
            }

            if (ct.IsCancellationRequested)
                return Canceled(path, step, watch);

            if (!_transport.IsOpen)
                return Fail(path, step, "串口已关闭，无法继续等待响应", watch);

            var remaining = timeoutMs - watch.ElapsedMilliseconds;
            if (remaining <= 0)
                return Fail(path, step,
                    $"等待响应超时（{timeoutMs} ms），未匹配 /{step.Pattern}/；已接收: {PreviewPending()}", watch);

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linked.CancelAfter(TimeSpan.FromMilliseconds(Math.Max(1, remaining)));

            int read;
            try
            {
                read = await _transport.ReadAsync(_readBuffer, linked.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return Fail(path, step,
                    $"等待响应超时（{timeoutMs} ms），未匹配 /{step.Pattern}/；已接收: {PreviewPending()}", watch);
            }
            catch (OperationCanceledException)
            {
                return Canceled(path, step, watch);
            }
            catch (Exception ex)
            {
                return Fail(path, step, $"读取响应失败: {ex.Message}", watch);
            }

            if (read <= 0)
            {
                try
                {
                    await Task.Delay(10, linked.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    // 交给循环顶部检查超时
                }
                catch (OperationCanceledException)
                {
                    return Canceled(path, step, watch);
                }
                continue;
            }

            if (read > _readBuffer.Length) read = _readBuffer.Length;
            var text = _codec!.Decode(_readBuffer, 0, read);
            _pending.Append(text);
            if (_pending.Length > MaxPendingChars)
            {
                return Fail(path, step,
                    $"响应缓冲超过上限 {MaxPendingChars} 字符，未匹配 /{step.Pattern}/", watch);
            }
        }
    }

    private bool TryMatchPending(Regex regex, out string matchedText)
    {
        matchedText = "";
        if (_pending.Length == 0) return false;
        var text = _pending.ToString();
        var match = regex.Match(text);
        if (!match.Success) return false;
        matchedText = match.Value;
        // 消费到匹配结束位置，保留其后的数据供后续 expect 使用
        _pending.Remove(0, match.Index + match.Length);
        return true;
    }

    private byte[] BuildSendBytes(AutomationStep step)
    {
        var mode = (step.Mode ?? "hex").Trim().ToLowerInvariant();
        if (mode == "hex")
        {
            var data = SerialHex.Parse(step.Data);
            if (data.Length == 0) throw new InvalidOperationException("HEX 发送内容为空或无效");
            return data;
        }
        if (mode == "text")
        {
            if (string.IsNullOrEmpty(step.Data)) throw new InvalidOperationException("文本发送内容为空");
            return _codec!.Encode(step.Data);
        }
        throw new InvalidOperationException($"未知发送模式: {step.Mode}");
    }

    private string PreviewPending()
    {
        if (_pending.Length == 0) return "(空)";
        var pending = _pending.ToString();
        var take = Math.Min(pending.Length, 120);
        var start = pending.Length - take;
        var sb = new StringBuilder(take + 8);
        if (start > 0) sb.Append("…");
        for (var i = start; i < pending.Length; i++)
        {
            var c = pending[i];
            switch (c)
            {
                case '\r': sb.Append("\\r"); break;
                case '\n': sb.Append("\\n"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < 0x20) sb.Append($"\\x{(int)c:X2}");
                    else sb.Append(c);
                    break;
            }
        }
        return sb.ToString();
    }

    private static string EscapeForLog(string text)
    {
        var sb = new StringBuilder(Math.Min(text.Length, 160));
        var limit = Math.Min(text.Length, 120);
        for (var i = 0; i < limit; i++)
        {
            var c = text[i];
            switch (c)
            {
                case '\r': sb.Append("\\r"); break;
                case '\n': sb.Append("\\n"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < 0x20) sb.Append($"\\x{(int)c:X2}");
                    else sb.Append(c);
                    break;
            }
        }
        if (text.Length > limit) sb.Append('…');
        return sb.ToString();
    }

    private static string KindName(AutomationStepKind kind) => kind switch
    {
        AutomationStepKind.Send => "send",
        AutomationStepKind.Delay => "delay",
        AutomationStepKind.Expect => "expect",
        AutomationStepKind.Loop => "loop",
        _ => kind.ToString()
    };

    private string Describe(AutomationStep step)
    {
        var desc = step.Kind switch
        {
            AutomationStepKind.Send => $"发送 {(string.Equals(step.Mode, "text", StringComparison.OrdinalIgnoreCase) ? "文本" : "HEX")} " +
                                       EscapeForLog(string.Equals(step.Mode, "text", StringComparison.OrdinalIgnoreCase)
                                           ? step.Data ?? "" : step.Data ?? ""),
            AutomationStepKind.Delay => $"延时 {step.DelayMs} ms",
            AutomationStepKind.Expect => $"等待 /{step.Pattern}/（超时 {(step.TimeoutMs > 0 ? step.TimeoutMs : _script.DefaultTimeoutMs)} ms）",
            AutomationStepKind.Loop => $"循环 {step.Count} 次",
            _ => step.Kind.ToString()
        };
        return string.IsNullOrEmpty(step.Name) ? desc : $"[{step.Name}] {desc}";
    }

    private AutomationStepResult Fail(string path, AutomationStep step, string message, Stopwatch watch)
    {
        watch.Stop();
        return new AutomationStepResult
        {
            Path = path,
            Kind = KindName(step.Kind),
            Description = Describe(step),
            Status = AutomationStepStatus.Failed,
            Message = message,
            DurationMs = watch.Elapsed.TotalMilliseconds
        };
    }

    private AutomationStepResult Canceled(string path, AutomationStep step, Stopwatch watch)
    {
        watch.Stop();
        return new AutomationStepResult
        {
            Path = path,
            Kind = KindName(step.Kind),
            Description = Describe(step),
            Status = AutomationStepStatus.Canceled,
            Message = "已取消",
            DurationMs = watch.Elapsed.TotalMilliseconds
        };
    }

    private void Record(AutomationStepResult result)
    {
        _results.Add(result);
        try
        {
            _onStepCompleted?.Invoke(result);
        }
        catch
        {
            // UI 回调异常不影响执行器
        }
    }
}
