using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TOfont.Core.DataTools;
using Windows.ApplicationModel.DataTransfer;

namespace TOfont.WinUI.Tools.DataToolsTool;

/// <summary>离线「数据与校验」工具：CRC、校验和/变换、进制与位域、HEX Dump / C 数组。</summary>
public sealed partial class DataToolsPage : Page
{
    private const int MaxInputBytes = 16 * 1024;

    private readonly List<CrcPreset> _crcPresets = [.. CrcPresets.All];
    private bool _isLoaded;
    private bool _updatingCrc;
    private CancellationTokenSource? _runCts;
    private int _runVersion;

    public DataToolsPage()
    {
        InitializeComponent();

        _updatingCrc = true;
        foreach (var preset in _crcPresets)
            CrcPresetCombo.Items.Add(preset.Name);
        CrcPresetCombo.Items.Add("自定义参数");
        var defaultIndex = _crcPresets.FindIndex(p => p.Id == "crc32");
        CrcPresetCombo.SelectedIndex = defaultIndex >= 0 ? defaultIndex : 0;
        _updatingCrc = false;
        ApplyCrcPresetSelection();

        TransformGroupBox.Visibility = Visibility.Collapsed;
        BitFieldWriteBox.IsEnabled = false;
        UpdateInputSummary();

        Loaded += OnPageLoaded;
        Unloaded += OnPageUnloaded;
    }

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        _isLoaded = true;
        UpdateInputSummary();
        SetBusy(false, null);
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        _isLoaded = false;
        CancelPending();
    }

    // ========== 输入区 ==========

    private void OnInputModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (EncodingCombo == null || InputBox == null) return;
        var isText = InputModeCombo.SelectedIndex == 1;
        EncodingCombo.Visibility = isText ? Visibility.Visible : Visibility.Collapsed;
        InputBox.PlaceholderText = isText
            ? "输入任意文本，将按所选编码转换为字节"
            : "例如：01 03 00 00 00 0A 或 0x01,0x03,...";
        ErrorBar.IsOpen = false;
        UpdateInputSummary();
    }

    private void OnEncodingChanged(object sender, SelectionChangedEventArgs e) => UpdateInputSummary();

    private void OnInputTextChanged(object sender, TextChangedEventArgs e) => UpdateInputSummary();

    private void OnClearInput(object sender, RoutedEventArgs e)
    {
        InputBox.Text = "";
        ErrorBar.IsOpen = false;
        UpdateInputSummary();
    }

    private void UpdateInputSummary()
    {
        if (InputSummary == null || InputBox == null || InputModeCombo == null) return;
        var text = InputBox.Text ?? "";
        if (text.Length > MaxInputBytes * 12)
        {
            InputSummary.Text = $"输入过长（超过单次上限 {MaxInputBytes / 1024} KiB）";
            return;
        }
        try
        {
            var bytes = ParseInputBytes(text);
            InputSummary.Text = bytes.Length > MaxInputBytes
                ? $"{bytes.Length} 字节 · 超过上限 {MaxInputBytes / 1024} KiB"
                : DataInput.Summarize(bytes);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            InputSummary.Text = $"输入错误：{ex.Message}";
        }
    }

    private byte[] ParseInputBytes(string text)
    {
        var kind = InputModeCombo.SelectedIndex == 1 ? DataInputKind.Text : DataInputKind.Hex;
        var encoding = (TextEncodingKind)Math.Clamp(EncodingCombo?.SelectedIndex ?? 0, 0, 3);
        return DataInput.Parse(text, kind, encoding);
    }

    private byte[]? TryGetInputBytes()
    {
        try
        {
            var bytes = ParseInputBytes(InputBox.Text ?? "");
            if (bytes.Length == 0)
                throw new FormatException("请先在左侧输入数据（当前为空）");
            if (bytes.Length > MaxInputBytes)
                throw new FormatException(
                    $"输入数据 {bytes.Length} 字节，超过单次处理上限 {MaxInputBytes / 1024} KiB，请减少输入");
            return bytes;
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or ArgumentOutOfRangeException)
        {
            ShowError(ex.Message);
            return null;
        }
    }

    // ========== CRC ==========

    private void OnCrcPresetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingCrc) return;
        ApplyCrcPresetSelection();
    }

    private void ApplyCrcPresetSelection()
    {
        if (CrcWidthBox == null || CrcPresetCombo == null) return;
        var index = CrcPresetCombo.SelectedIndex;
        if (index >= 0 && index < _crcPresets.Count)
        {
            var p = _crcPresets[index].Parameters;
            var digits = (p.Width + 3) / 4;
            _updatingCrc = true;
            CrcWidthBox.Value = p.Width;
            CrcPolyBox.Text = "0x" + p.Polynomial.ToString("X" + digits);
            CrcInitBox.Text = "0x" + p.InitialValue.ToString("X" + digits);
            CrcXorOutBox.Text = "0x" + p.XorOutput.ToString("X" + digits);
            CrcRefInChk.IsChecked = p.ReflectInput;
            CrcRefOutChk.IsChecked = p.ReflectOutput;
            _updatingCrc = false;
            SetCrcFieldsEnabled(false);
        }
        else if (index == _crcPresets.Count)
        {
            SetCrcFieldsEnabled(true);
        }
    }

    private void SetCrcFieldsEnabled(bool enabled)
    {
        CrcWidthBox.IsEnabled = enabled;
        CrcPolyBox.IsEnabled = enabled;
        CrcInitBox.IsEnabled = enabled;
        CrcXorOutBox.IsEnabled = enabled;
        CrcRefInChk.IsEnabled = enabled;
        CrcRefOutChk.IsEnabled = enabled;
    }

    private CrcParameters ReadCrcParameters(out string displayName)
    {
        var index = CrcPresetCombo.SelectedIndex;
        if (index >= 0 && index < _crcPresets.Count)
        {
            displayName = _crcPresets[index].Name;
            return _crcPresets[index].Parameters;
        }

        displayName = "自定义参数";
        var widthValue = CrcWidthBox.Value;
        if (double.IsNaN(widthValue))
            throw new FormatException("CRC 宽度不能为空");
        var width = (int)Math.Round(widthValue);
        if (width < 1 || width > 64)
            throw new FormatException("CRC 宽度必须在 1~64 位之间");

        var parameters = new CrcParameters(
            width,
            ParseFieldValue(CrcPolyBox.Text, "多项式"),
            ParseFieldValue(CrcInitBox.Text, "初值"),
            ParseFieldValue(CrcXorOutBox.Text, "结果异或"),
            CrcRefInChk.IsChecked == true,
            CrcRefOutChk.IsChecked == true);
        try
        {
            parameters.Validate();
        }
        catch (ArgumentOutOfRangeException ex)
        {
            throw new FormatException(ex.Message);
        }
        return parameters;
    }

    private static ulong ParseFieldValue(string? text, string label)
    {
        try
        {
            return RadixConverter.Parse(text);
        }
        catch (FormatException ex)
        {
            throw new FormatException($"{label}: {ex.Message}");
        }
    }

    private async void OnCrcRun(object sender, RoutedEventArgs e)
    {
        CrcParameters parameters;
        string presetName;
        try
        {
            parameters = ReadCrcParameters(out presetName);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            ShowError(ex.Message);
            return;
        }

        var input = TryGetInputBytes();
        if (input == null) return;
        var mode = Math.Clamp(CrcModeCombo.SelectedIndex, 0, 4);

        await RunWorkerAsync(
            () => BuildCrcOutput(input, parameters, presetName, mode),
            text =>
            {
                CrcOutputBox.Text = text;
                StatusText.Text = mode >= 3 ? "CRC 校验完成" : "CRC 计算完成";
            },
            "正在计算 CRC…");
    }

    private static string BuildCrcOutput(byte[] input, CrcParameters p, string presetName, int mode)
    {
        var crc = CrcCalculator.Compute(input, p);
        var sb = new StringBuilder();
        sb.Append("算法: ").AppendLine(presetName);
        sb.Append("参数: 宽度=").Append(p.Width).Append(" 位, 多项式=")
            .Append(CrcCalculator.FormatHex(p.Polynomial, p.Width))
            .Append(", 初值=").Append(CrcCalculator.FormatHex(p.InitialValue, p.Width))
            .Append(", 结果异或=").Append(CrcCalculator.FormatHex(p.XorOutput, p.Width))
            .Append(", 输入反射=").Append(p.ReflectInput ? "是" : "否")
            .Append(", 输出反射=").Append(p.ReflectOutput ? "是" : "否").AppendLine();
        sb.Append("输入: ").AppendLine(DataInput.Summarize(input));
        sb.AppendLine();

        switch (mode)
        {
            case 1:
            case 2:
            {
                var bigEndian = mode == 1;
                var crcBytes = CrcCalculator.GetCrcBytes(crc, p.Width, bigEndian);
                var appended = CrcCalculator.Append(input, p, bigEndian);
                sb.Append("CRC: ").Append(CrcCalculator.FormatHex(crc, p.Width))
                    .Append(" (DEC ").Append(crc).AppendLine(")");
                sb.Append("CRC 字节（").Append(bigEndian ? "大端" : "小端").Append("）: ")
                    .AppendLine(DataInput.FormatHex(crcBytes));
                sb.Append("附加后数据（").Append(appended.Length).Append(" 字节）: ")
                    .AppendLine(FormatPreview(appended, 512));
                break;
            }
            case 3:
            case 4:
            {
                var bigEndian = mode == 3;
                var ok = CrcCalculator.Verify(input, p, bigEndian, out var expected, out var computed);
                var payloadLength = input.Length - CrcCalculator.WidthBytes(p.Width);
                sb.Append("输出方式: 校验末尾 CRC（").Append(bigEndian ? "大端" : "小端").AppendLine("）");
                sb.Append("校验结果: ").AppendLine(ok ? "一致" : "不一致");
                sb.Append("末尾期望 CRC: ").AppendLine(CrcCalculator.FormatHex(expected, p.Width));
                sb.Append("计算 CRC（前 ").Append(payloadLength).Append(" 字节）: ")
                    .AppendLine(CrcCalculator.FormatHex(computed, p.Width));
                sb.Append("内容 HEX: ").AppendLine(FormatPreview(input.AsSpan(0, payloadLength), 256));
                break;
            }
            default:
                sb.Append("CRC: ").Append(CrcCalculator.FormatHex(crc, p.Width))
                    .Append(" (DEC ").Append(crc).AppendLine(")");
                break;
        }
        return sb.ToString().TrimEnd();
    }

    // ========== 校验与变换 ==========

    private void OnTransformOpChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TransformGroupBox == null || TransformOpCombo == null) return;
        TransformGroupBox.Visibility = TransformOpCombo.SelectedIndex == 5
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private async void OnTransformRun(object sender, RoutedEventArgs e)
    {
        var input = TryGetInputBytes();
        if (input == null) return;

        int groupSize;
        try
        {
            groupSize = ReadNumber(TransformGroupBox, "分组字节数");
            if (groupSize < 1)
                throw new FormatException("分组字节数必须大于 0");
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            ShowError(ex.Message);
            return;
        }

        var op = Math.Clamp(TransformOpCombo.SelectedIndex, 0, 11);
        await RunWorkerAsync(
            () => BuildTransformOutput(op, groupSize, input),
            text =>
            {
                TransformOutputBox.Text = text;
                StatusText.Text = "校验/变换完成";
            },
            "正在计算校验/变换…");
    }

    private static string BuildTransformOutput(int op, int groupSize, byte[] input)
    {
        var sb = new StringBuilder();
        switch (op)
        {
            case 0:
            case 1:
            case 2:
            {
                var bits = op == 0 ? 8 : op == 1 ? 16 : 32;
                var value = ChecksumCalculator.Sum(input, bits);
                sb.Append("操作: 求和校验（").Append(bits).AppendLine(" 位）");
                sb.Append("输入: ").AppendLine(DataInput.Summarize(input));
                sb.Append("结果: 0x").Append(value.ToString(bits == 8 ? "X2" : bits == 16 ? "X4" : "X8"))
                    .Append(" (DEC ").Append(value).AppendLine(")");
                break;
            }
            case 3:
            {
                var value = ChecksumCalculator.Xor(input);
                sb.AppendLine("操作: XOR 校验");
                sb.Append("输入: ").AppendLine(DataInput.Summarize(input));
                sb.Append("结果: 0x").Append(value.ToString("X2"))
                    .Append(" (DEC ").Append(value).AppendLine(")");
                break;
            }
            case 4:
            {
                var value = ChecksumCalculator.Lrc(input);
                sb.AppendLine("操作: LRC（Modbus，二补码负和）");
                sb.Append("输入: ").AppendLine(DataInput.Summarize(input));
                sb.Append("结果: 0x").Append(value.ToString("X2"))
                    .Append(" (DEC ").Append(value).AppendLine(")");
                break;
            }
            default:
            {
                byte[] result;
                string description;
                switch (op)
                {
                    case 5:
                        result = DataTransforms.ReverseByteOrder(input, groupSize);
                        description = $"字节序翻转（{groupSize} 字节/组）";
                        break;
                    case 6:
                        result = DataTransforms.ReverseBitsPerByte(input);
                        description = "按字节位反转";
                        break;
                    case 7:
                        result = DataTransforms.ReverseBitsPerGroup(input, 2);
                        description = "按 16 位字位反转";
                        break;
                    case 8:
                        result = DataTransforms.ReverseBitsPerGroup(input, 4);
                        description = "按 32 位字位反转";
                        break;
                    case 9:
                        result = DataTransforms.BitwiseNot(input);
                        description = "按位取反（反码）";
                        break;
                    case 10:
                        result = DataTransforms.NegateTwosComplement(input, bigEndian: true);
                        description = "二补码取负（大端）";
                        break;
                    default:
                        result = DataTransforms.NegateTwosComplement(input, bigEndian: false);
                        description = "二补码取负（小端）";
                        break;
                }
                sb.Append("操作: ").AppendLine(description);
                sb.Append("输入: ").AppendLine(DataInput.Summarize(input));
                sb.Append("结果（").Append(result.Length).Append(" 字节）: ")
                    .AppendLine(FormatPreview(result, 4096));
                break;
            }
        }
        return sb.ToString().TrimEnd();
    }

    // ========== 进制与位域 ==========

    private void OnRadixRun(object sender, RoutedEventArgs e)
    {
        try
        {
            var value = RadixConverter.Parse(RadixInputBox.Text);
            var sb = new StringBuilder();
            sb.Append("输入: ").AppendLine(RadixInputBox.Text?.Trim() ?? "");
            sb.Append("BIN: ").AppendLine(RadixConverter.Format(value, NumericBase.Binary, withPrefix: true));
            sb.Append("BIN (64 位): ")
                .AppendLine(RadixConverter.GroupBinary(RadixConverter.ToBinary(value, 64), 4));
            sb.Append("OCT: ").AppendLine(RadixConverter.Format(value, NumericBase.Octal, withPrefix: true));
            sb.Append("DEC: ").AppendLine(RadixConverter.Format(value, NumericBase.Decimal));
            sb.Append("HEX: ").AppendLine(RadixConverter.Format(value, NumericBase.Hexadecimal, withPrefix: true));
            RadixOutputBox.Text = sb.ToString().TrimEnd();
            ErrorBar.IsOpen = false;
            StatusText.Text = "进制转换完成";
        }
        catch (FormatException ex)
        {
            ShowError(ex.Message);
        }
    }

    private void OnBitFieldModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (BitFieldWriteBox == null || BitFieldModeCombo == null) return;
        BitFieldWriteBox.IsEnabled = BitFieldModeCombo.SelectedIndex == 1;
    }

    private void OnBitFieldRun(object sender, RoutedEventArgs e)
    {
        try
        {
            var value = RadixConverter.Parse(BitFieldValueBox.Text);
            var offset = ReadNumber(BitOffsetBox, "偏移");
            var width = ReadNumber(BitWidthBox, "宽度");
            var writeMode = BitFieldModeCombo.SelectedIndex == 1;

            var sb = new StringBuilder();
            sb.Append("目标值: ").Append(RadixConverter.Format(value, NumericBase.Hexadecimal, true))
                .Append(" (DEC ").Append(value).AppendLine(")");
            sb.Append("偏移: ").Append(offset).Append(" 位，宽度: ").Append(width).AppendLine(" 位");

            if (!writeMode)
            {
                var field = BitField.Extract(value, offset, width);
                sb.AppendLine("操作: 提取位域");
                sb.Append("结果: ").Append(RadixConverter.FormatFixedHex(field, width))
                    .Append(" (DEC ").Append(field).AppendLine(")");
                sb.Append("BIN: 0b").AppendLine(BitField.FormatBinary(field, width));
            }
            else
            {
                var fieldValue = RadixConverter.Parse(BitFieldWriteBox.Text);
                var result = BitField.Write(value, offset, width, fieldValue);
                sb.AppendLine("操作: 写入位域");
                sb.Append("写入值: ").Append(RadixConverter.FormatFixedHex(fieldValue, width))
                    .Append(" (DEC ").Append(fieldValue).AppendLine(")");
                sb.Append("结果: 0x").Append(result.ToString("X"))
                    .Append(" (DEC ").Append(result).AppendLine(")");
                sb.Append("BIN (64 位): ")
                    .AppendLine(RadixConverter.GroupBinary(RadixConverter.ToBinary(result, 64), 4));
            }
            BitFieldOutputBox.Text = sb.ToString().TrimEnd();
            ErrorBar.IsOpen = false;
            StatusText.Text = writeMode ? "位域写入完成" : "位域提取完成";
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            ShowError(ex.Message);
        }
    }

    // ========== HEX Dump / C 数组 ==========

    private async void OnDumpRun(object sender, RoutedEventArgs e)
    {
        var input = TryGetInputBytes();
        if (input == null) return;

        int bytesPerLine;
        int cPerLine;
        ulong startAddress;
        string name;
        try
        {
            bytesPerLine = ReadNumber(DumpBytesPerLineBox, "Dump 每行字节数");
            cPerLine = ReadNumber(CArrayPerLineBox, "C 每行元素数");
            startAddress = RadixConverter.Parse(DumpStartAddrBox.Text);
            name = CArrayNameBox.Text?.Trim() ?? "";
            CArrayFormatter.ValidateIdentifier(name);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or ArgumentOutOfRangeException)
        {
            ShowError(ex.Message);
            return;
        }

        var showAscii = DumpAsciiChk.IsChecked == true;
        var includeLength = CArrayLengthChk.IsChecked == true;

        await RunWorkerAsync<(string Dump, string CArray)>(
            () => (HexDumpFormatter.Format(input, bytesPerLine, startAddress, showAscii),
                   CArrayFormatter.Format(input, name, cPerLine, includeLength)),
            result =>
            {
                DumpOutputBox.Text = result.Dump;
                CArrayOutputBox.Text = result.CArray;
                StatusText.Text = "已生成 HEX Dump 与 C 数组";
            },
            "正在生成 HEX Dump 与 C 数组…");
    }

    // ========== 异步执行基础设施 ==========

    private async Task RunWorkerAsync<T>(Func<T> work, Action<T> apply, string busyText)
    {
        CancelPending();
        var cts = new CancellationTokenSource();
        _runCts = cts;
        var token = cts.Token;
        var version = ++_runVersion;
        SetBusy(true, busyText);

        var hasResult = false;
        T? result = default;
        string? error = null;
        try
        {
            result = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                return work();
            }, token);
            hasResult = true;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            error = ex is FormatException or ArgumentException or ArgumentOutOfRangeException
                ? ex.Message
                : $"计算失败：{ex.Message}";
        }

        var isCurrent = ReferenceEquals(_runCts, cts);
        if (isCurrent) _runCts = null;
        cts.Dispose();
        if (!isCurrent) return;

        void Complete()
        {
            if (!_isLoaded || token.IsCancellationRequested || version != _runVersion) return;
            SetBusy(false, null);
            if (error != null)
            {
                ShowError(error);
            }
            else if (hasResult)
            {
                try
                {
                    apply(result!);
                    ErrorBar.IsOpen = false;
                }
                catch (Exception ex)
                {
                    ShowError(ex.Message);
                }
            }
        }

        if (DispatcherQueue.HasThreadAccess)
            Complete();
        else
            DispatcherQueue.TryEnqueue(Complete);
    }

    private void CancelPending()
    {
        var cts = _runCts;
        if (cts == null) return;
        _runCts = null;
        _runVersion++;
        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void SetBusy(bool busy, string? status)
    {
        if (BusyRing != null)
        {
            BusyRing.IsActive = busy;
            BusyRing.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        }
        if (CrcRunBtn != null) CrcRunBtn.IsEnabled = !busy;
        if (TransformRunBtn != null) TransformRunBtn.IsEnabled = !busy;
        if (RadixRunBtn != null) RadixRunBtn.IsEnabled = !busy;
        if (BitFieldRunBtn != null) BitFieldRunBtn.IsEnabled = !busy;
        if (DumpRunBtn != null) DumpRunBtn.IsEnabled = !busy;
        if (StatusText != null && (!busy || status != null))
            StatusText.Text = status ?? "就绪";
    }

    private void ShowError(string message)
    {
        ErrorBar.Title = "错误";
        ErrorBar.Message = message;
        ErrorBar.IsOpen = true;
        StatusText.Text = $"错误：{message}";
    }

    private static int ReadNumber(NumberBox box, string label)
    {
        var value = box.Value;
        if (double.IsNaN(value))
            throw new FormatException($"{label}不能为空");
        if (value < int.MinValue || value > int.MaxValue)
            throw new FormatException($"{label}超出有效范围");
        return (int)Math.Round(value);
    }

    private static string FormatPreview(ReadOnlySpan<byte> bytes, int maxBytes)
    {
        if (bytes.Length == 0) return "";
        if (bytes.Length <= maxBytes) return DataInput.FormatHex(bytes);
        return DataInput.FormatHex(bytes[..maxBytes]) + $" …（共 {bytes.Length} 字节，仅显示前 {maxBytes} 字节）";
    }

    // ========== 复制 / 保存 ==========

    private void CopyText(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            StatusText.Text = "没有可复制的结果";
            return;
        }
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
        StatusText.Text = "已复制到剪贴板";
    }

    private async Task SaveTextAsync(string? content, string suggestedName, string extension, string description)
    {
        if (string.IsNullOrEmpty(content))
        {
            StatusText.Text = "没有可保存的结果";
            return;
        }
        try
        {
            var hwnd = MainWindow.GetHandle();
            if (hwnd == IntPtr.Zero)
            {
                ShowError("无法获取主窗口句柄，保存失败");
                return;
            }
            var picker = new Windows.Storage.Pickers.FileSavePicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
            picker.FileTypeChoices.Add(description, [extension]);
            picker.SuggestedFileName = suggestedName;
            var file = await picker.PickSaveFileAsync();
            if (file == null) return;
            await File.WriteAllTextAsync(file.Path, content);
            ErrorBar.IsOpen = false;
            StatusText.Text = $"已保存: {file.Path}";
        }
        catch (Exception ex)
        {
            ShowError($"保存失败：{ex.Message}");
        }
    }

    private void OnCrcCopy(object sender, RoutedEventArgs e) => CopyText(CrcOutputBox.Text);

    private async void OnCrcSave(object sender, RoutedEventArgs e) =>
        await SaveTextAsync(CrcOutputBox.Text, "crc_result", ".txt", "文本文件");

    private void OnTransformCopy(object sender, RoutedEventArgs e) => CopyText(TransformOutputBox.Text);

    private async void OnTransformSave(object sender, RoutedEventArgs e) =>
        await SaveTextAsync(TransformOutputBox.Text, "transform_result", ".txt", "文本文件");

    private void OnRadixCopy(object sender, RoutedEventArgs e) => CopyText(RadixOutputBox.Text);

    private async void OnRadixSave(object sender, RoutedEventArgs e) =>
        await SaveTextAsync(RadixOutputBox.Text, "radix_result", ".txt", "文本文件");

    private void OnBitFieldCopy(object sender, RoutedEventArgs e) => CopyText(BitFieldOutputBox.Text);

    private async void OnBitFieldSave(object sender, RoutedEventArgs e) =>
        await SaveTextAsync(BitFieldOutputBox.Text, "bitfield_result", ".txt", "文本文件");

    private void OnDumpCopy(object sender, RoutedEventArgs e) => CopyText(DumpOutputBox.Text);

    private void OnCArrayCopy(object sender, RoutedEventArgs e) => CopyText(CArrayOutputBox.Text);

    private async void OnDumpSave(object sender, RoutedEventArgs e)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrEmpty(DumpOutputBox.Text))
            sb.AppendLine("; HEX Dump").AppendLine(DumpOutputBox.Text).AppendLine();
        if (!string.IsNullOrEmpty(CArrayOutputBox.Text))
            sb.AppendLine("; ANSI C Array").AppendLine(CArrayOutputBox.Text);
        await SaveTextAsync(sb.ToString().TrimEnd(), "data_dump", ".txt", "文本文件");
    }
}
