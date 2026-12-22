using System.Collections.ObjectModel;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TOfont.Core.Firmware;
using Windows.Storage.Pickers;

namespace TOfont.WinUI.Tools.FirmwareTool;

public sealed partial class FirmwareImagePage : Page
{
    private readonly ObservableCollection<string> _fileItems = [];
    private readonly List<FirmwareInputFile> _files = [];
    private IReadOnlyList<FirmwareExportTarget> _exportTargets = [];
    private CancellationTokenSource? _cts;
    private bool _busy;
    private bool _suppressSelection;
    private bool _uiReady;
    private int _lastDiffCount;

    public FirmwareImagePage()
    {
        InitializeComponent();
        FileList.ItemsSource = _fileItems;
        _uiReady = true;
        OperationCombo.SelectedIndex = 0;
        UpdateOperationPanels();
        RefreshFileUi();
        Unloaded += OnPageUnloaded;
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
    }

    // ---------- 文件加载与列表 ----------

    private async void OnAddFiles(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var hwnd = MainWindow.GetHandle();
        if (hwnd == IntPtr.Zero)
        {
            Notify("无法获取主窗口句柄，文件选择器不可用。", InfoBarSeverity.Error);
            return;
        }

        try
        {
            var picker = new FileOpenPicker
            {
                ViewMode = PickerViewMode.List,
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary
            };
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

            var picked = await picker.PickMultipleFilesAsync();
            if (picked == null || picked.Count == 0) return;

            var added = 0;
            foreach (var item in picked)
            {
                try
                {
                    var raw = await File.ReadAllBytesAsync(item.Path);
                    var format = FirmwareFile.DetectFormat(item.Path, raw);
                    _files.Add(new FirmwareInputFile
                    {
                        Path = item.Path,
                        Raw = raw,
                        Format = format
                    });
                    added++;
                    AppendLog($"已加载 {System.IO.Path.GetFileName(item.Path)}（{FirmwareFile.GetFormatName(format)}，{raw.Length} 字节）");
                }
                catch (Exception ex)
                {
                    AppendLog($"[错误] 读取 {item.Name} 失败：{ex.Message}");
                    Notify($"读取 {item.Name} 失败：{ex.Message}", InfoBarSeverity.Error);
                }
            }

            if (added > 0)
            {
                RefreshFileUi(selectIndex: _files.Count - 1);
                Notify($"已加载 {added} 个文件；选中文件后可设置基地址/偏移。", InfoBarSeverity.Success);
                StatusBar.Text = $"已加载 {_files.Count} 个文件";
            }
        }
        catch (Exception ex)
        {
            AppendLog($"[错误] 添加文件失败：{ex.Message}");
            Notify($"添加文件失败：{ex.Message}", InfoBarSeverity.Error);
        }
    }

    private void OnRemoveSelected(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var index = FileList.SelectedIndex;
        if (index < 0 || index >= _files.Count)
        {
            Notify("请先选择要移除的文件。", InfoBarSeverity.Warning);
            return;
        }

        var name = _files[index].FileName;
        _files.RemoveAt(index);
        RefreshFileUi(selectIndex: Math.Min(index, _files.Count - 1));
        AppendLog($"已移除 {name}");
        StatusBar.Text = $"已移除 {name}";
    }

    private void OnClearFiles(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (_files.Count == 0)
        {
            Notify("文件列表已为空。", InfoBarSeverity.Informational);
            return;
        }

        var count = _files.Count;
        _files.Clear();
        _exportTargets = [];
        ResultBox.Text = "";
        RefreshFileUi();
        UpdateExportState();
        AppendLog($"已清空文件列表（{count} 个文件）");
        StatusBar.Text = "就绪";
    }

    private void OnFileSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || _suppressSelection) return;
        LoadSelectedFileFields();
    }

    private void OnApplyFileSettings(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var index = FileList.SelectedIndex;
        if (index < 0 || index >= _files.Count)
        {
            Notify("请先选择一个文件。", InfoBarSeverity.Warning);
            return;
        }

        var baseAddress = 0UL;
        if (!string.IsNullOrWhiteSpace(BaseAddressBox.Text) &&
            !FirmwareToolService.TryParseAddress(BaseAddressBox.Text, out baseAddress))
        {
            Notify("基地址无效，请输入十进制或 0x 十六进制非负整数。", InfoBarSeverity.Error);
            return;
        }

        var offset = 0L;
        if (!string.IsNullOrWhiteSpace(OffsetBox.Text) &&
            !FirmwareToolService.TryParseSignedOffset(OffsetBox.Text, out offset))
        {
            Notify("偏移无效，请输入如 0x100、-0x40 或十进制整数。", InfoBarSeverity.Error);
            return;
        }

        var file = _files[index];
        file.BaseAddress = baseAddress;
        file.Offset = offset;
        RefreshFileUi(selectIndex: index);
        AppendLog($"文件 {file.FileName} 设置已更新：基址 0x{baseAddress:X}，偏移 {FirmwareInputFile.FormatSignedHex(offset)}");
        Notify("已应用文件设置。", InfoBarSeverity.Success);
        StatusBar.Text = $"已更新 {file.FileName}";
    }

    private void RefreshFileUi(int? selectIndex = null)
    {
        var target = selectIndex ?? FileList.SelectedIndex;
        _suppressSelection = true;
        _fileItems.Clear();
        for (var i = 0; i < _files.Count; i++)
            _fileItems.Add(_files[i].DisplayLine(i + 1));
        if (target >= _fileItems.Count) target = _fileItems.Count - 1;
        if (target < 0) target = -1;
        FileList.SelectedIndex = target;
        _suppressSelection = false;

        FileCountText.Text = _files.Count == 0
            ? "尚未加载文件"
            : $"共 {_files.Count} 个文件（选中项可在上方设置基地址/偏移）";
        RefreshDiffCombos();
        LoadSelectedFileFields();
        UpdateExportState();
    }

    private void RefreshDiffCombos()
    {
        var left = DiffLeftCombo.SelectedIndex;
        var right = DiffRightCombo.SelectedIndex;
        var labels = _files
            .Select((file, i) => $"{i + 1}. [{FirmwareFile.GetFormatName(file.Format)}] {file.FileName}")
            .ToList();
        DiffLeftCombo.ItemsSource = labels;
        DiffRightCombo.ItemsSource = labels;
        var count = labels.Count;
        var previousCount = _lastDiffCount;
        _lastDiffCount = count;
        if (count == 0)
        {
            DiffLeftCombo.SelectedIndex = -1;
            DiffRightCombo.SelectedIndex = -1;
            return;
        }
        var newLeft = Math.Clamp(left < 0 ? 0 : left, 0, count - 1);
        var newRight = right < 0
            ? (count > 1 ? 1 : 0)
            : Math.Clamp(right, 0, count - 1);
        // 从 0/1 个文件增加到至少 2 个时，避免 A/B 默认都指向第 1 个文件
        if (count > 1 && previousCount < 2 && newLeft == 0 && newRight == 0)
            newRight = 1;
        DiffLeftCombo.SelectedIndex = newLeft;
        DiffRightCombo.SelectedIndex = newRight;
    }

    private void LoadSelectedFileFields()
    {
        var index = FileList.SelectedIndex;
        if (index < 0 || index >= _files.Count)
        {
            BaseAddressBox.Text = "";
            OffsetBox.Text = "";
            BaseAddressBox.IsEnabled = false;
            OffsetBox.IsEnabled = false;
            return;
        }

        BaseAddressBox.IsEnabled = true;
        OffsetBox.IsEnabled = true;
        BaseAddressBox.Text = $"0x{_files[index].BaseAddress:X}";
        OffsetBox.Text = _files[index].Offset.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    // ---------- 操作面板与请求 ----------

    private void OnOperationChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || MergePanel == null) return;
        UpdateOperationPanels();
    }

    private void UpdateOperationPanels()
    {
        if (!_uiReady) return;
        var op = (FirmwareOperation)Math.Clamp(OperationCombo.SelectedIndex, 0, 7);
        MergePanel.Visibility = op == FirmwareOperation.Merge ? Visibility.Visible : Visibility.Collapsed;
        RelocatePanel.Visibility = op == FirmwareOperation.Relocate ? Visibility.Visible : Visibility.Collapsed;
        RangePanel.Visibility = op == FirmwareOperation.Crop ? Visibility.Visible : Visibility.Collapsed;
        FillPanel.Visibility = op is FirmwareOperation.FillHoles or FirmwareOperation.PadToLength
            ? Visibility.Visible
            : Visibility.Collapsed;
        TargetLengthBox.Visibility = op == FirmwareOperation.PadToLength ? Visibility.Visible : Visibility.Collapsed;
        DiffPanel.Visibility = op == FirmwareOperation.Diff ? Visibility.Visible : Visibility.Collapsed;
        SplitPanel.Visibility = op == FirmwareOperation.SplitRanges ? Visibility.Visible : Visibility.Collapsed;

        OperationHintText.Text = op switch
        {
            FirmwareOperation.Inspect => "解析选中文件，显示段信息、统计与 SHA-256/CRC32，并可导出。",
            FirmwareOperation.Merge => "按列表顺序合并全部文件；每个文件先应用各自的基地址与偏移。",
            FirmwareOperation.Relocate => "对选中文件整体加上指定偏移量（负偏移不能使地址小于 0）。",
            FirmwareOperation.Crop => "裁剪选中文件到 [起始地址, 结束地址) 范围，保留空洞。",
            FirmwareOperation.FillHoles => "用填充字节填补选中文件段与段之间的空洞，不扩展首尾范围。",
            FirmwareOperation.PadToLength => "从选中文件最小地址起补齐到指定总跨度，新增区域与空洞用填充字节填充。",
            FirmwareOperation.Diff => "按绝对地址比较文件 A 与文件 B，段外空洞按填充字节参与比较。",
            FirmwareOperation.SplitRanges => "按多个区间分别裁剪选中文件；导出时可选择文件夹一次保存多个文件。",
            _ => ""
        };
    }

    private FirmwareOperationRequest BuildRequest()
    {
        if (_files.Count == 0)
            throw new InvalidOperationException("尚未加载任何文件，请先点击“添加文件...”选择固件文件。");

        var op = (FirmwareOperation)Math.Clamp(OperationCombo.SelectedIndex, 0, 7);
        var files = _files.Select(file => file.Clone()).ToList();
        var selected = FileList.SelectedIndex;
        var policy = (OverlapPolicy)Math.Clamp(OverlapCombo.SelectedIndex, 0, 2);
        var delta = 0L;
        var rangeStart = 0UL;
        var rangeEnd = 0UL;
        var fillByte = (byte)0xFF;
        var targetLength = 0UL;
        var diffFill = (byte)0x00;
        IReadOnlyList<FirmwareRange> ranges = [];

        switch (op)
        {
            case FirmwareOperation.Relocate:
                if (string.IsNullOrWhiteSpace(RelocateBox.Text))
                    throw new InvalidOperationException("请输入偏移量，例如 0x100 或 -0x40。");
                if (!FirmwareToolService.TryParseSignedOffset(RelocateBox.Text, out delta))
                    throw new InvalidOperationException("偏移量无效，请输入如 0x100、-0x40 或十进制整数。");
                break;

            case FirmwareOperation.Crop:
                if (!FirmwareToolService.TryParseAddress(RangeStartBox.Text, out rangeStart))
                    throw new InvalidOperationException("起始地址无效，请输入如 0x0000 或十进制整数。");
                if (!FirmwareToolService.TryParseAddress(RangeEndBox.Text, out rangeEnd))
                    throw new InvalidOperationException("结束地址无效，请输入如 0x0100 或十进制整数。");
                if (rangeEnd <= rangeStart)
                    throw new InvalidOperationException("结束地址必须大于起始地址（结束地址不含）。");
                break;

            case FirmwareOperation.FillHoles:
                if (!FirmwareToolService.TryParseByteValue(FillByteBox.Text, out fillByte))
                    throw new InvalidOperationException("填充字节无效，请输入 0x00-0xFF 的十六进制或 0-255 的十进制数。");
                break;

            case FirmwareOperation.PadToLength:
                if (!FirmwareToolService.TryParseByteValue(FillByteBox.Text, out fillByte))
                    throw new InvalidOperationException("填充字节无效，请输入 0x00-0xFF 的十六进制或 0-255 的十进制数。");
                if (!FirmwareToolService.TryParseAddress(TargetLengthBox.Text, out targetLength))
                    throw new InvalidOperationException("目标长度无效，请输入如 0x40000 或十进制字节数。");
                if (targetLength == 0)
                    throw new InvalidOperationException("目标长度必须大于 0。");
                break;

            case FirmwareOperation.Diff:
                if (!FirmwareToolService.TryParseByteValue(DiffFillBox.Text, out diffFill))
                {
                    if (!string.IsNullOrWhiteSpace(DiffFillBox.Text))
                        throw new InvalidOperationException("空洞填充字节无效，请输入 0x00-0xFF（如 0x00）。");
                }
                break;

            case FirmwareOperation.SplitRanges:
                if (!FirmwareToolService.TryParseRangeList(SplitRangesBox.Text, out ranges, out var rangeError))
                    throw new InvalidOperationException(rangeError);
                break;
        }

        return new FirmwareOperationRequest
        {
            Operation = op,
            Files = files,
            SelectedIndex = selected,
            OverlapPolicy = policy,
            Delta = delta,
            RangeStart = rangeStart,
            RangeEnd = rangeEnd,
            FillByte = fillByte,
            TargetLength = targetLength,
            DiffLeftIndex = DiffLeftCombo.SelectedIndex,
            DiffRightIndex = DiffRightCombo.SelectedIndex,
            DiffHoleFill = diffFill,
            Ranges = ranges
        };
    }

    // ---------- 后台执行 ----------

    private async void OnExecute(object sender, RoutedEventArgs e)
    {
        if (_busy) return;

        FirmwareOperationRequest request;
        try
        {
            request = BuildRequest();
        }
        catch (Exception ex)
        {
            Notify(ex.Message, InfoBarSeverity.Error);
            AppendLog($"[错误] {ex.Message}");
            StatusBar.Text = "输入无效";
            return;
        }

        _cts?.Cancel();
        _cts?.Dispose();
        var cts = new CancellationTokenSource();
        _cts = cts;
        SetBusy(true);

        var opName = OperationCombo.SelectedItem is ComboBoxItem item
            ? item.Content?.ToString() ?? request.Operation.ToString()
            : request.Operation.ToString();
        AppendLog($"开始执行：{opName}");

        try
        {
            var outcome = await Task.Run(() => FirmwareToolService.Run(request, cts.Token), cts.Token);
            RunOnUi(() =>
            {
                if (cts.IsCancellationRequested) return;
                _exportTargets = outcome.Targets;
                ResultBox.Text = outcome.ResultText;
                AppendLog(outcome.LogMessage);
                if (!string.IsNullOrEmpty(outcome.Notice))
                    Notify(outcome.Notice, outcome.IsWarning ? InfoBarSeverity.Warning : InfoBarSeverity.Success);
                StatusBar.Text = outcome.StatusText;
                UpdateExportState();
            });
        }
        catch (OperationCanceledException)
        {
            RunOnUi(() =>
            {
                AppendLog("操作已取消");
                StatusBar.Text = "已取消";
            });
        }
        catch (Exception ex)
        {
            RunOnUi(() =>
            {
                ResultBox.Text = $"执行失败：{ex.Message}";
                AppendLog($"[错误] {ex.Message}");
                Notify(ex.Message, InfoBarSeverity.Error);
                StatusBar.Text = "执行失败";
                _exportTargets = [];
                UpdateExportState();
            });
        }
        finally
        {
            RunOnUi(() =>
            {
                if (ReferenceEquals(_cts, cts))
                {
                    _cts = null;
                    SetBusy(false);
                }
                cts.Dispose();
            });
        }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        AddFilesBtn.IsEnabled = !busy;
        OperationCombo.IsEnabled = !busy;
        ExecuteBtn.IsEnabled = !busy;
        ExecuteBtn.Content = busy ? "执行中..." : "执行";
        ExportFormatCombo.IsEnabled = !busy;
        UpdateExportState();
    }

    private void UpdateExportState()
    {
        ExportBtn.IsEnabled = !_busy && _exportTargets.Count > 0;
    }

    private void RunOnUi(Action action)
    {
        if (DispatcherQueue == null) return;
        if (DispatcherQueue.HasThreadAccess)
            action();
        else
            DispatcherQueue.TryEnqueue(() => action());
    }

    // ---------- 导出 ----------

    private async void OnExport(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (_exportTargets.Count == 0)
        {
            Notify("当前没有可导出的结果，请先执行操作。", InfoBarSeverity.Warning);
            return;
        }

        var format = ExportFormatCombo.SelectedIndex switch
        {
            1 => FirmwareFormat.IntelHex,
            2 => FirmwareFormat.SRecord,
            _ => FirmwareFormat.Binary
        };

        var fill = (byte)0xFF;
        if (format == FirmwareFormat.Binary && !FirmwareToolService.TryParseByteValue(ExportFillBox.Text, out fill))
        {
            Notify("BIN 空洞填充字节无效，请输入 0x00-0xFF（如 0xFF 或 255）。", InfoBarSeverity.Error);
            return;
        }

        foreach (var target in _exportTargets)
        {
            if (target.Image.IsEmpty)
            {
                Notify("结果包含空镜像，无法导出。", InfoBarSeverity.Warning);
                return;
            }
        }

        var hwnd = MainWindow.GetHandle();
        if (hwnd == IntPtr.Zero)
        {
            Notify("无法获取主窗口句柄，文件保存对话框不可用。", InfoBarSeverity.Error);
            return;
        }

        var extension = format switch
        {
            FirmwareFormat.IntelHex => ".hex",
            FirmwareFormat.SRecord => ".s19",
            _ => ".bin"
        };
        var formatName = FirmwareFile.GetFormatName(format);

        try
        {
            if (_exportTargets.Count == 1)
            {
                var target = _exportTargets[0];
                var picker = new FileSavePicker
                {
                    SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                    SuggestedFileName = target.Name
                };
                picker.FileTypeChoices.Add(formatName, new List<string> { extension });
                WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

                var file = await picker.PickSaveFileAsync();
                if (file == null) return;

                var path = file.Path;
                var image = target.Image;
                await Task.Run(() => FirmwareFile.Save(path, image, format, holeFill: fill));
                AppendLog($"已导出 {path}（{formatName}，{image.SegmentCount} 个段，{image.DataBytes} 字节数据）");
                Notify("导出完成。", InfoBarSeverity.Success);
                StatusBar.Text = $"已导出 | {System.IO.Path.GetFileName(path)}";
            }
            else
            {
                var picker = new FolderPicker
                {
                    SuggestedStartLocation = PickerLocationId.DocumentsLibrary
                };
                picker.FileTypeFilter.Add("*");
                WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

                var folder = await picker.PickSingleFolderAsync();
                if (folder == null) return;

                var directory = folder.Path;
                var targets = _exportTargets.ToList();
                var written = await Task.Run(() =>
                {
                    var names = new List<string>();
                    foreach (var target in targets)
                    {
                        var fileName = SanitizeFileName(target.Name) + extension;
                        FirmwareFile.Save(System.IO.Path.Combine(directory, fileName), target.Image, format, holeFill: fill);
                        names.Add(fileName);
                    }
                    return names;
                });
                AppendLog($"已导出 {written.Count} 个文件到 {directory}：{string.Join(", ", written)}");
                Notify($"已导出 {written.Count} 个文件。", InfoBarSeverity.Success);
                StatusBar.Text = $"已导出 {written.Count} 个文件";
            }
        }
        catch (Exception ex)
        {
            AppendLog($"[错误] 导出失败：{ex.Message}");
            Notify($"导出失败：{ex.Message}", InfoBarSeverity.Error);
            StatusBar.Text = "导出失败";
        }
    }

    private static string SanitizeFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "firmware";
        var invalid = System.IO.Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name)
            sb.Append(Array.IndexOf(invalid, ch) >= 0 ? '_' : ch);
        var result = sb.ToString().Trim();
        return result.Length == 0 ? "firmware" : result;
    }

    // ---------- 辅助 ----------

    private void OnCopyResult(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(ResultBox.Text))
        {
            Notify("没有可复制的结果。", InfoBarSeverity.Warning);
            return;
        }
        try
        {
            var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText(ResultBox.Text);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
            StatusBar.Text = "已复制结果到剪贴板";
        }
        catch (Exception ex)
        {
            AppendLog($"[错误] 复制失败：{ex.Message}");
        }
    }

    private void AppendLog(string message)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        var text = string.IsNullOrEmpty(LogBox.Text) ? line : LogBox.Text + Environment.NewLine + line;
        if (text.Length > 12000)
            text = text[^12000..];
        LogBox.Text = text;
    }

    private void Notify(string message, InfoBarSeverity severity)
    {
        NoticeBar.Severity = severity;
        NoticeBar.Title = severity switch
        {
            InfoBarSeverity.Error => "错误",
            InfoBarSeverity.Warning => "提示",
            InfoBarSeverity.Success => "完成",
            _ => "信息"
        };
        NoticeBar.Message = message;
        NoticeBar.IsOpen = true;
    }
}
