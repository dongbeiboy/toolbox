using System.Collections.ObjectModel;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using TOfont.Core.Animation;

namespace TOfont.WinUI.Tools.FontAnimationTool;

/// <summary>
/// 字模动画 / OLED 预览工作台 — 多帧 1-bit 点阵编辑、1:1 单色预览与播放、
/// 文字栅格化贴入、C 头文件（Raw / RLE）导出及工程 JSON 存取。
/// </summary>
public sealed partial class FontAnimationPage : Page
{
    private const int ThumbWidth = 64;
    private const int ThumbHeight = 48;
    private const int CustomPresetIndex = 6;

    private AnimationProject _project = new(128, 64);
    private readonly ObservableCollection<FrameListItem> _frameItems = new();
    private readonly AnimationHistory _history = new();

    private bool _ready;
    private bool _fontsLoaded;
    private bool _loaded;
    private bool _suppressSelection;
    private bool _suppressCanvasEvents;
    private bool _updatingDurationBox;
    private bool _stampBusy;

    private int _currentIndex;
    private int _zoom = 4;
    private int _effectiveZoom = 4;
    private bool _eraseMode;
    private bool _fillMode;
    private bool _boardGrid = true;
    private bool _boardInvert;
    private bool _onionSkin;
    private bool _previewInvert;

    private bool _isDrawing;
    private bool _drawErase;
    private bool _hasLastDraw;
    private uint _activePointerId;
    private int _lastDrawX;
    private int _lastDrawY;
    private byte[]? _strokeBefore;

    private DispatcherQueueTimer? _playTimer;
    private bool _isPlaying;
    private int _playFrameIndex;
    private CancellationTokenSource? _pageCts;

    private WriteableBitmap? _boardBitmap;
    private WriteableBitmap? _previewBitmap;

    public FontAnimationPage()
    {
        InitializeComponent();
        FrameList.ItemsSource = _frameItems;
        _ready = true;

        Loaded += OnPageLoaded;
        Unloaded += OnPageUnloaded;

        UpdateCanvasControls();
        RebuildFrameList();
        SyncDurationBox();
        UpdatePlaybackUi();
        RenderAll();
        _history.Reset(_project, _currentIndex);
        UpdateHistoryUi();
    }

    private AnimationFrame CurrentFrame =>
        _project.Frames[Math.Clamp(_currentIndex, 0, _project.FrameCount - 1)];

    // ========== 生命周期 ==========

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        _loaded = true;
        _pageCts?.Dispose();
        _pageCts = new CancellationTokenSource();

        if (!_fontsLoaded)
        {
            try
            {
                PopulateFonts();
                _fontsLoaded = true;
            }
            catch (Exception ex)
            {
                SetMessage($"字体列表加载失败：{ex.Message}");
            }
        }

        UpdatePlaybackUi();
        RenderAll();
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        _loaded = false;
        StopTimer();
        _isPlaying = false;
        CancelStroke();
        try { _pageCts?.Cancel(); } catch (ObjectDisposedException) { }
    }

    private void PopulateFonts()
    {
        foreach (var family in System.Drawing.FontFamily.Families)
            FontCombo.Items.Add(family.Name);
        var idx = FontCombo.Items.IndexOf("Microsoft YaHei");
        FontCombo.SelectedIndex = idx >= 0 ? idx : (FontCombo.Items.Count > 0 ? 0 : -1);
    }

    // ========== 状态/消息 ==========

    private void SetMessage(string text)
    {
        if (MessageText != null)
            MessageText.Text = text;
    }

    private void UpdateStatus()
    {
        if (!_ready || _project.FrameCount == 0) return;
        var frame = CurrentFrame;
        StatusText.Text =
            $"帧 {_currentIndex + 1}/{_project.FrameCount} · {_project.Width}×{_project.Height} · " +
            $"总时长 {_project.TotalDurationMs} ms · 当前帧 {frame.DurationMs} ms · 缩放 {_effectiveZoom}x";
        var toolHint = _fillMode
            ? "填充工具：左键填充连通区域 · 右键填充擦除"
            : _eraseMode
                ? "橡皮工具：左键/右键擦除"
                : "画笔工具：左键绘制 · 右键擦除 · 按住拖动连续落点";
        BoardHintText.Text =
            $"{toolHint} · 每格 {_effectiveZoom}×{_effectiveZoom} 像素 · 当前帧点亮 {frame.CountLitPixels()} 像素" +
            (_onionSkin && _currentIndex > 0 ? " · 洋葱皮：显示上一帧" : "");
    }

    private void RecordHistory(string description)
    {
        _history.Record(_project, _currentIndex, description);
        InvalidateExport();
        UpdateHistoryUi();
    }

    private void InvalidateExport()
    {
        if (ExportBox == null) return;
        if (ExportBox.Text.Length > 0)
        {
            ExportBox.Text = "";
            ExportSummaryText.Text = "内容已变化，点击「生成」刷新导出";
        }
    }

    private void UpdateHistoryUi()
    {
        if (!_ready) return;
        var editing = !_isPlaying && !_stampBusy && !_isDrawing;
        UndoBtn.IsEnabled = editing && _history.CanUndo;
        RedoBtn.IsEnabled = editing && _history.CanRedo;
    }

    private void OnUndo(object sender, RoutedEventArgs e) => TryUndo();

    private void OnRedo(object sender, RoutedEventArgs e) => TryRedo();

    private void OnUndoAccelerator(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (TryUndo()) args.Handled = true;
    }

    private void OnRedoAccelerator(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (TryRedo()) args.Handled = true;
    }

    private bool TryUndo()
    {
        if (!_ready || _isPlaying || _stampBusy || _isDrawing || !_history.CanUndo)
            return false;
        var label = _history.UndoDescription ?? "操作";
        var state = _history.Undo();
        if (state == null)
        {
            UpdateHistoryUi();
            return false;
        }
        ApplyHistoryState(state, $"已撤销：{label}");
        return true;
    }

    private bool TryRedo()
    {
        if (!_ready || _isPlaying || _stampBusy || _isDrawing || !_history.CanRedo)
            return false;
        var label = _history.RedoDescription ?? "操作";
        var state = _history.Redo();
        if (state == null)
        {
            UpdateHistoryUi();
            return false;
        }
        ApplyHistoryState(state, $"已重做：{label}");
        return true;
    }

    private void ApplyHistoryState(AnimationHistoryState state, string message)
    {
        _strokeBefore = null;
        _project = state.Project;
        // 保留用户当前正在查看的帧（撤销/重做时不会无故跳到别的帧），仅按恢复后的帧数收敛
        _currentIndex = Math.Clamp(_currentIndex, 0, _project.FrameCount - 1);
        ExportBox.Text = "";
        ExportSummaryText.Text = "工程已更改，点击「生成」刷新导出";
        UpdateCanvasControls();
        RebuildFrameList();
        SyncDurationBox();
        UpdatePlaybackUi();
        RenderAll();
        SetMessage(message);
    }

    private void RenderAll()
    {
        RenderBoard();
        RenderPreview();
        UpdateStatus();
    }

    // ========== 帧列表 ==========

    private void RebuildFrameList()
    {
        _suppressSelection = true;
        try
        {
            _frameItems.Clear();
            for (var i = 0; i < _project.FrameCount; i++)
                _frameItems.Add(CreateFrameItem(i));
            _currentIndex = Math.Clamp(_currentIndex, 0, Math.Max(0, _frameItems.Count - 1));
            FrameList.SelectedIndex = _currentIndex;
        }
        finally
        {
            _suppressSelection = false;
        }
    }

    private FrameListItem CreateFrameItem(int index)
    {
        var frame = _project.Frames[index];
        var item = new FrameListItem();
        item.Update(CreateThumbnail(frame), $"帧 {index + 1}", $"{frame.DurationMs} ms · {frame.Width}×{frame.Height}");
        return item;
    }

    private void RefreshFrameItem(int index)
    {
        if (index < 0 || index >= _frameItems.Count || index >= _project.FrameCount) return;
        var frame = _project.Frames[index];
        _frameItems[index].Update(CreateThumbnail(frame), $"帧 {index + 1}", $"{frame.DurationMs} ms · {frame.Width}×{frame.Height}");
    }

    private static WriteableBitmap? CreateThumbnail(AnimationFrame frame)
    {
        try
        {
            var img = AnimationFrameRenderer.RenderThumbnail(frame, ThumbWidth, ThumbHeight);
            var wb = new WriteableBitmap(img.Width, img.Height);
            using (var stream = wb.PixelBuffer.AsStream())
                stream.Write(img.Pixels, 0, img.Pixels.Length);
            wb.Invalidate();
            return wb;
        }
        catch
        {
            return null;
        }
    }

    private void SyncFrameSelection()
    {
        _suppressSelection = true;
        try { FrameList.SelectedIndex = _currentIndex; }
        finally { _suppressSelection = false; }
    }

    private void OnFrameSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _suppressSelection) return;
        var idx = FrameList.SelectedIndex;
        if (idx < 0 || idx >= _project.FrameCount || idx == _currentIndex) return;
        _currentIndex = idx;
        SyncDurationBox();
        RenderAll();
    }

    private void AfterFramesChanged(string message)
    {
        _currentIndex = Math.Clamp(_currentIndex, 0, Math.Max(0, _project.FrameCount - 1));
        RebuildFrameList();
        SyncDurationBox();
        RenderAll();
        SetMessage(message);
    }

    // ========== 帧操作 ==========

    private void OnAddFrame(object sender, RoutedEventArgs e)
    {
        if (!_ready || _isPlaying) return;
        try
        {
            _project.AddFrame(CurrentFrame.DurationMs);
            _currentIndex = _project.FrameCount - 1;
            AfterFramesChanged($"已新增帧 {_currentIndex + 1}");
            RecordHistory("新增帧");
        }
        catch (Exception ex)
        {
            SetMessage(ex.Message);
        }
    }

    private void OnDuplicateFrame(object sender, RoutedEventArgs e)
    {
        if (!_ready || _isPlaying) return;
        try
        {
            var source = _currentIndex;
            _project.DuplicateFrame(_currentIndex);
            _currentIndex = source + 1;
            AfterFramesChanged($"已复制帧 {source + 1} → 帧 {_currentIndex + 1}");
            RecordHistory("复制帧");
        }
        catch (Exception ex)
        {
            SetMessage(ex.Message);
        }
    }

    private void OnDeleteFrame(object sender, RoutedEventArgs e)
    {
        if (!_ready || _isPlaying) return;
        if (!_project.RemoveFrame(_currentIndex))
        {
            SetMessage("至少保留一帧，无法删除");
            return;
        }
        if (_currentIndex >= _project.FrameCount)
            _currentIndex = _project.FrameCount - 1;
        AfterFramesChanged("已删除当前帧");
        RecordHistory("删除帧");
    }

    private void OnMoveFrameUp(object sender, RoutedEventArgs e)
    {
        if (!_ready || _isPlaying) return;
        if (_project.MoveFrameUp(_currentIndex))
        {
            _currentIndex--;
            AfterFramesChanged("当前帧已上移");
            RecordHistory("上移帧");
        }
        else
        {
            SetMessage("已经是第一帧");
        }
    }

    private void OnMoveFrameDown(object sender, RoutedEventArgs e)
    {
        if (!_ready || _isPlaying) return;
        if (_project.MoveFrameDown(_currentIndex))
        {
            _currentIndex++;
            AfterFramesChanged("当前帧已下移");
            RecordHistory("下移帧");
        }
        else
        {
            SetMessage("已经是最后一帧");
        }
    }

    private void OnClearFrames(object sender, RoutedEventArgs e)
    {
        if (!_ready || _isPlaying) return;
        _project.ResetFrames();
        _currentIndex = 0;
        AfterFramesChanged("已清空帧列表（保留一帧空白帧）");
        RecordHistory("清空帧列表");
    }

    private void OnClearFrame(object sender, RoutedEventArgs e)
    {
        if (!_ready || _isPlaying || _stampBusy) return;
        if (CurrentFrame.CountLitPixels() == 0)
        {
            SetMessage("当前帧已经是空白");
            return;
        }
        FrameEditor.Clear(CurrentFrame);
        RefreshFrameItem(_currentIndex);
        RenderAll();
        RecordHistory("清空当前帧");
        SetMessage("已清空当前帧像素");
    }

    // ========== 画布尺寸 ==========

    private void UpdateCanvasControls()
    {
        _suppressCanvasEvents = true;
        try
        {
            CanvasWidthBox.Value = _project.Width;
            CanvasHeightBox.Value = _project.Height;
            CanvasPresetCombo.SelectedIndex = FindPresetIndex(_project.Width, _project.Height);
        }
        finally
        {
            _suppressCanvasEvents = false;
        }
    }

    private static int FindPresetIndex(int width, int height) => (width, height) switch
    {
        (128, 64) => 0,
        (128, 32) => 1,
        (128, 128) => 2,
        (96, 16) => 3,
        (64, 48) => 4,
        (160, 128) => 5,
        _ => CustomPresetIndex
    };

    private void OnCanvasPresetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _suppressCanvasEvents) return;
        if (CanvasPresetCombo.SelectedItem is not ComboBoxItem { Tag: string tag } || tag == "custom") return;
        var parts = tag.Split('x');
        if (parts.Length != 2 || !int.TryParse(parts[0], out var w) || !int.TryParse(parts[1], out var h)) return;
        _suppressCanvasEvents = true;
        try
        {
            CanvasWidthBox.Value = w;
            CanvasHeightBox.Value = h;
        }
        finally
        {
            _suppressCanvasEvents = false;
        }
        ApplyCanvasSize(w, h);
    }

    private void OnCanvasSizeBoxChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (!_ready || _suppressCanvasEvents) return;
        // 手动修改宽高 → 预设切换为「自定义」
        _suppressCanvasEvents = true;
        try { CanvasPresetCombo.SelectedIndex = CustomPresetIndex; }
        finally { _suppressCanvasEvents = false; }
    }

    private void OnApplyCanvasSize(object sender, RoutedEventArgs e)
    {
        if (!_ready || _isPlaying) return;
        var w = ReadClampedNumber(CanvasWidthBox, _project.Width, AnimationProject.MinSize, AnimationProject.MaxSize);
        var h = ReadClampedNumber(CanvasHeightBox, _project.Height, AnimationProject.MinSize, AnimationProject.MaxSize);
        ApplyCanvasSize(w, h);
    }

    private static int ReadClampedNumber(NumberBox box, int fallback, int min, int max)
    {
        var value = box.Value;
        if (double.IsNaN(value)) return fallback;
        return Math.Clamp((int)Math.Round(value), min, max);
    }

    private void ApplyCanvasSize(int width, int height)
    {
        if (_isPlaying)
        {
            SetMessage("播放中不能调整画布");
            UpdateCanvasControls();
            return;
        }
        width = Math.Clamp(width, AnimationProject.MinSize, AnimationProject.MaxSize);
        height = Math.Clamp(height, AnimationProject.MinSize, AnimationProject.MaxSize);
        if (width == _project.Width && height == _project.Height)
        {
            UpdateCanvasControls();
            return;
        }
        _project.Resize(width, height);
        UpdateCanvasControls();
        RebuildFrameList();
        SyncDurationBox();
        RenderAll();
        RecordHistory("调整画布尺寸");
        SetMessage($"画布已调整为 {width}×{height}（保留左上重叠区域）");
    }

    // ========== 画板渲染 ==========

    private static int ComputeEffectiveZoom(int width, int height, int requestedZoom)
    {
        var zoom = Math.Clamp(requestedZoom, AnimationFrameRenderer.MinScale, AnimationFrameRenderer.MaxScale);
        while (zoom > 1 && (long)width * zoom * height * zoom > AnimationFrameRenderer.MaxPixels)
            zoom--;
        return zoom;
    }

    private static void FlushBitmap(ref WriteableBitmap? target, Image image, BgraImage img)
    {
        if (target == null || target.PixelWidth != img.Width || target.PixelHeight != img.Height)
            target = new WriteableBitmap(img.Width, img.Height);
        using (var stream = target.PixelBuffer.AsStream())
            stream.Write(img.Pixels, 0, img.Pixels.Length);
        target.Invalidate();
        image.Source = target;
        image.Width = img.Width;
        image.Height = img.Height;
    }

    private void RenderBoard()
    {
        if (!_ready || _project.FrameCount == 0) return;
        var frame = CurrentFrame;
        _effectiveZoom = ComputeEffectiveZoom(frame.Width, frame.Height, _zoom);
        ZoomLabel.Text = _effectiveZoom == _zoom ? $"{_effectiveZoom}x" : $"{_zoom}x→{_effectiveZoom}x";
        try
        {
            var img = AnimationFrameRenderer.Render(frame, new FrameRenderOptions
            {
                Scale = _effectiveZoom,
                Invert = _boardInvert,
                Background = 18,
                Foreground = 255,
                Grid = (byte)(_boardInvert ? 150 : 72),
                ShowGrid = _boardGrid,
                OnionFrame = _onionSkin && _currentIndex > 0 ? _project.Frames[_currentIndex - 1] : null,
                OnionSkin = (byte)(_boardInvert ? 150 : 96)
            });
            FlushBitmap(ref _boardBitmap, BoardImage, img);
        }
        catch (Exception ex)
        {
            SetMessage($"画板渲染失败：{ex.Message}");
        }
    }

    private void RenderPreview()
    {
        if (!_ready || _project.FrameCount == 0) return;
        var index = Math.Clamp(_isPlaying ? _playFrameIndex : _currentIndex, 0, _project.FrameCount - 1);
        var frame = _project.Frames[index];
        try
        {
            var img = AnimationFrameRenderer.Render(frame, new FrameRenderOptions
            {
                Scale = 1,
                Invert = _previewInvert,
                Background = 0,
                Foreground = 255,
                ShowGrid = false
            });
            FlushBitmap(ref _previewBitmap, PreviewImage, img);
        }
        catch (Exception ex)
        {
            SetMessage($"预览渲染失败：{ex.Message}");
        }
        PlayFrameLabel.Text = _isPlaying
            ? $"播放 {index + 1}/{_project.FrameCount}"
            : $"帧 {index + 1}/{_project.FrameCount}";
    }

    private void OnZoomChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (!_ready) return;
        var zoom = Math.Clamp((int)Math.Round(e.NewValue), AnimationFrameRenderer.MinScale, AnimationFrameRenderer.MaxScale);
        if (zoom == _zoom) return;
        _zoom = zoom;
        RenderBoard();
        UpdateStatus();
    }

    private void OnBoardOptionChanged(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        _boardGrid = BoardGridChk.IsChecked == true;
        _boardInvert = BoardInvertChk.IsChecked == true;
        _onionSkin = OnionSkinChk.IsChecked == true;
        RenderBoard();
        UpdateStatus();
    }

    private void OnEraseToggled(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        _eraseMode = EraseToggle.IsChecked == true;
        if (_eraseMode)
        {
            _fillMode = false;
            FillToggle.IsChecked = false;
        }
        UpdateStatus();
        SetMessage(_eraseMode ? "橡皮模式：左键擦除，右键擦除" : "画笔模式：左键绘制，右键擦除");
    }

    private void OnFillToggled(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        _fillMode = FillToggle.IsChecked == true;
        if (_fillMode)
        {
            _eraseMode = false;
            EraseToggle.IsChecked = false;
        }
        UpdateStatus();
        SetMessage(_fillMode ? "填充模式：左键填充连通区域，右键填充擦除" : "画笔模式：左键绘制，右键擦除");
    }

    private void OnFitZoom(object sender, RoutedEventArgs e)
    {
        if (!_ready || _isPlaying) return;
        var availableWidth = BoardScroll.ViewportWidth - 28;
        var availableHeight = BoardScroll.ViewportHeight - 28;
        if (availableWidth <= 0 || availableHeight <= 0)
        {
            SetMessage("窗口区域不可用，无法计算适应缩放");
            return;
        }
        var fit = Math.Min(availableWidth / _project.Width, availableHeight / _project.Height);
        var requested = Math.Clamp((int)Math.Floor(fit), AnimationFrameRenderer.MinScale, AnimationFrameRenderer.MaxScale);
        var effective = ComputeEffectiveZoom(_project.Width, _project.Height, requested);
        if (effective == _zoom)
        {
            RenderBoard();
            UpdateStatus();
        }
        else
        {
            ZoomSlider.Value = effective;
        }
        SetMessage($"已适应窗口：缩放 {effective}x");
    }

    // ========== 指针绘制 ==========

    private bool TryGetCell(Windows.Foundation.Point position, out int gx, out int gy)
    {
        var zoom = Math.Max(1, _effectiveZoom);
        gx = (int)Math.Floor(position.X / zoom);
        gy = (int)Math.Floor(position.Y / zoom);
        return gx >= 0 && gy >= 0 && gx < _project.Width && gy < _project.Height;
    }

    private void OnBoardPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!_ready || _isPlaying || _stampBusy || _isDrawing || _project.FrameCount == 0) return;
        var point = e.GetCurrentPoint(BoardImage);
        var isMouse = e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse;

        if (_fillMode)
        {
            bool fillValue;
            if (isMouse)
            {
                if (point.Properties.IsRightButtonPressed) fillValue = false;
                else if (point.Properties.IsLeftButtonPressed) fillValue = true;
                else return;
            }
            else
            {
                fillValue = true;
            }
            if (!TryGetCell(point.Position, out var fx, out var fy)) return;
            e.Handled = true;
            var changed = FrameEditor.FloodFill(CurrentFrame, fx, fy, fillValue);
            if (changed == 0)
            {
                SetMessage("目标区域已是相同状态");
                return;
            }
            RefreshFrameItem(_currentIndex);
            RenderBoard();
            RenderPreview();
            UpdateStatus();
            RecordHistory(fillValue ? "填充" : "填充擦除");
            SetMessage(fillValue ? $"已填充 {changed} 个像素" : $"已填充擦除 {changed} 个像素");
            return;
        }

        bool erase;
        if (isMouse)
        {
            if (point.Properties.IsRightButtonPressed)
                erase = true;
            else if (point.Properties.IsLeftButtonPressed)
                erase = _eraseMode;
            else
                return;
        }
        else
        {
            erase = _eraseMode;
        }

        if (!TryGetCell(point.Position, out var gx, out var gy)) return;
        e.Handled = true;
        if (!BoardImage.CapturePointer(e.Pointer)) return;

        _activePointerId = e.Pointer.PointerId;
        _isDrawing = true;
        _drawErase = erase;
        _hasLastDraw = true;
        _lastDrawX = gx;
        _lastDrawY = gy;
        _strokeBefore = (byte[])CurrentFrame.Bitmap.Data.Clone();
        FrameEditor.DrawLine(CurrentFrame, gx, gy, gx, gy, !erase);
        RenderBoard();
        UpdateStatus();
    }

    private void OnBoardPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDrawing || !_ready || e.Pointer.PointerId != _activePointerId) return;
        if (_isPlaying)
        {
            CancelStroke();
            return;
        }
        var position = e.GetCurrentPoint(BoardImage).Position;
        // 拖出画布范围时跳过，不改变最后落点；回到画布后从最后落点连续补线
        if (!TryGetCell(position, out var gx, out var gy)) return;
        e.Handled = true;

        if (!_hasLastDraw)
        {
            FrameEditor.DrawLine(CurrentFrame, gx, gy, gx, gy, !_drawErase);
            _lastDrawX = gx;
            _lastDrawY = gy;
            _hasLastDraw = true;
        }
        else if (gx != _lastDrawX || gy != _lastDrawY)
        {
            FrameEditor.DrawLine(CurrentFrame, _lastDrawX, _lastDrawY, gx, gy, !_drawErase);
            _lastDrawX = gx;
            _lastDrawY = gy;
        }
        else
        {
            return;
        }
        RenderBoard();
        UpdateStatus();
    }

    private void OnBoardPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDrawing || e.Pointer.PointerId != _activePointerId) return;
        e.Handled = true;
        EndStroke();
    }

    private void OnBoardPointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerId != _activePointerId) return;
        CancelStroke();
    }

    private void OnBoardPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDrawing || e.Pointer.PointerId != _activePointerId) return;
        CancelStroke();
    }

    private void CancelStroke()
    {
        if (!_isDrawing) return;
        _isDrawing = false;
        _hasLastDraw = false;
        _activePointerId = 0;
        try { BoardImage.ReleasePointerCaptures(); } catch { }
        CommitStroke();
    }

    private void EndStroke()
    {
        _isDrawing = false;
        _hasLastDraw = false;
        _activePointerId = 0;
        try { BoardImage.ReleasePointerCaptures(); } catch { }
        CommitStroke();
    }

    private void CommitStroke()
    {
        if (!_ready) return;
        var before = _strokeBefore;
        _strokeBefore = null;
        if (before != null && !CurrentFrame.Bitmap.Data.AsSpan().SequenceEqual(before))
            RecordHistory(_drawErase ? "擦除" : "绘制");
        RefreshFrameItem(_currentIndex);
        RenderBoard();
        RenderPreview();
        UpdateStatus();
    }

    // ========== 帧时长 ==========

    private void SyncDurationBox()
    {
        if (DurationBox == null) return;
        _updatingDurationBox = true;
        try { DurationBox.Value = CurrentFrame.DurationMs; }
        finally { _updatingDurationBox = false; }
    }

    private void OnDurationChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (!_ready || _updatingDurationBox || _isPlaying || _stampBusy) return;
        if (double.IsNaN(args.NewValue))
        {
            SyncDurationBox();
            return;
        }
        var value = Math.Clamp((int)Math.Round(args.NewValue),
            AnimationFrame.MinDurationMs, AnimationFrame.MaxDurationMs);
        if (value == CurrentFrame.DurationMs)
        {
            if (Math.Abs(DurationBox.Value - value) > 0.001)
            {
                _updatingDurationBox = true;
                try { DurationBox.Value = value; }
                finally { _updatingDurationBox = false; }
            }
            return;
        }
        CurrentFrame.DurationMs = value;
        RefreshFrameItem(_currentIndex);
        if (Math.Abs(DurationBox.Value - value) > 0.001)
        {
            _updatingDurationBox = true;
            try { DurationBox.Value = value; }
            finally { _updatingDurationBox = false; }
        }
        UpdateStatus();
        RecordHistory("修改帧时长");
        SetMessage($"当前帧时长：{value} ms");
    }

    private void OnApplyDurationAll(object sender, RoutedEventArgs e)
    {
        if (!_ready || _isPlaying || _stampBusy) return;
        var value = CurrentFrame.DurationMs;
        var changed = false;
        foreach (var frame in _project.Frames)
        {
            if (frame.DurationMs == value) continue;
            frame.DurationMs = value;
            changed = true;
        }
        if (!changed)
        {
            SetMessage($"所有帧已经是 {value} ms");
            return;
        }
        RebuildFrameList();
        SyncDurationBox();
        UpdateStatus();
        RecordHistory("批量设置帧时长");
        SetMessage($"已将全部 {_project.FrameCount} 帧时长设为 {value} ms");
    }

    // ========== 播放 ==========

    private void UpdatePlaybackUi()
    {
        if (!_ready) return;
        PlayPauseBtn.Content = _isPlaying ? "暂停" : "播放";
        StopBtn.IsEnabled = _isPlaying;

        var editing = !_isPlaying && !_stampBusy;
        FrameList.IsEnabled = editing;
        DurationBox.IsEnabled = editing;
        EraseToggle.IsEnabled = editing;
        FillToggle.IsEnabled = editing;
        StampBtn.IsEnabled = editing;
        ApplyDurationAllBtn.IsEnabled = editing;
        PrevFrameBtn.IsEnabled = editing && _project.FrameCount > 1;
        NextFrameBtn.IsEnabled = editing && _project.FrameCount > 1;
        AddFrameBtn.IsEnabled = editing;
        DuplicateFrameBtn.IsEnabled = editing;
        DeleteFrameBtn.IsEnabled = editing;
        MoveUpBtn.IsEnabled = editing;
        MoveDownBtn.IsEnabled = editing;
        ClearFramesBtn.IsEnabled = editing;
        ClearFrameBtn.IsEnabled = editing;
        ApplyCanvasBtn.IsEnabled = editing;
        CanvasPresetCombo.IsEnabled = editing;
        CanvasWidthBox.IsEnabled = editing;
        CanvasHeightBox.IsEnabled = editing;
        SaveProjectBtn.IsEnabled = editing;
        LoadProjectBtn.IsEnabled = editing;
        ExportPngBtn.IsEnabled = editing;
        ExportGifBtn.IsEnabled = editing;
        OnionSkinChk.IsEnabled = !_isPlaying;
        UpdateHistoryUi();
    }

    private void OnPlayPause(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        if (_isPlaying)
            PausePlayback();
        else
            StartPlayback();
    }

    private void StartPlayback()
    {
        if (_project.FrameCount == 0) return;
        CancelStroke();
        StopTimer();
        _isPlaying = true;
        _playFrameIndex = Math.Clamp(_currentIndex, 0, _project.FrameCount - 1);

        var timer = DispatcherQueue.CreateTimer();
        timer.IsRepeating = false;
        timer.Tick += OnPlayTick;
        _playTimer = timer;

        UpdatePlaybackUi();
        RenderPreview();
        ScheduleNextTick();
        SetMessage($"开始播放（{(_project.FrameCount == 1 ? "单帧" : (_loopEnabled() ? "循环" : "单次"))}）");
    }

    private bool _loopEnabled() => LoopChk.IsChecked == true;

    private void ScheduleNextTick()
    {
        var timer = _playTimer;
        if (timer == null || !_isPlaying) return;
        if (_playFrameIndex < 0 || _playFrameIndex >= _project.FrameCount)
        {
            FinishPlayback();
            return;
        }
        var duration = _project.Frames[_playFrameIndex].DurationMs;
        timer.Stop();
        timer.Interval = TimeSpan.FromMilliseconds(Math.Max(AnimationFrame.MinDurationMs, duration));
        timer.Start();
    }

    private void OnPlayTick(DispatcherQueueTimer sender, object args)
    {
        if (!_isPlaying || _project.FrameCount == 0)
        {
            StopTimer();
            return;
        }
        try
        {
            var loop = _loopEnabled();
            var next = AnimationTimeline.AdvanceFrame(_playFrameIndex, _project.FrameCount, 1, loop);
            if (!loop && next <= _playFrameIndex)
            {
                // 非循环播放到末帧：停留末帧后结束
                _playFrameIndex = _project.FrameCount - 1;
                FinishPlayback();
                return;
            }
            _playFrameIndex = next;
            RenderPreview();
            ScheduleNextTick();
        }
        catch (Exception ex)
        {
            StopTimer();
            _isPlaying = false;
            UpdatePlaybackUi();
            RenderPreview();
            SetMessage($"播放出错：{ex.Message}");
        }
    }

    private void FinishPlayback()
    {
        StopTimer();
        _isPlaying = false;
        _currentIndex = Math.Clamp(_playFrameIndex, 0, Math.Max(0, _project.FrameCount - 1));
        SyncFrameSelection();
        SyncDurationBox();
        UpdatePlaybackUi();
        RenderAll();
        SetMessage("播放结束");
    }

    private void PausePlayback()
    {
        if (!_isPlaying) return;
        StopTimer();
        _isPlaying = false;
        _currentIndex = Math.Clamp(_playFrameIndex, 0, Math.Max(0, _project.FrameCount - 1));
        SyncFrameSelection();
        SyncDurationBox();
        UpdatePlaybackUi();
        RenderAll();
        SetMessage($"已暂停在帧 {_currentIndex + 1}");
    }

    private void OnStop(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        if (_isPlaying)
        {
            StopTimer();
            _isPlaying = false;
            UpdatePlaybackUi();
            RenderPreview();
            SetMessage("已停止");
        }
        else
        {
            RenderPreview();
        }
    }

    private void StopTimer()
    {
        var timer = _playTimer;
        _playTimer = null;
        if (timer == null) return;
        try
        {
            timer.Stop();
            timer.Tick -= OnPlayTick;
        }
        catch
        {
            // 页面卸载后定时器可能已失效，忽略
        }
    }

    private void StepFrame(int delta)
    {
        if (!_ready || _isPlaying || _project.FrameCount == 0) return;
        var next = AnimationTimeline.AdvanceFrame(_currentIndex, _project.FrameCount, delta, true);
        if (next == _currentIndex) return;
        _currentIndex = next;
        SyncFrameSelection();
        SyncDurationBox();
        RenderAll();
        SetMessage($"帧 {_currentIndex + 1}/{_project.FrameCount}");
    }

    private void OnPrevFrame(object sender, RoutedEventArgs e) => StepFrame(-1);

    private void OnNextFrame(object sender, RoutedEventArgs e) => StepFrame(1);

    private void OnPreviewOptionChanged(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        _previewInvert = PreviewInvertChk.IsChecked == true;
        RenderPreview();
    }

    // ========== 文字贴入 ==========

    private async void OnStampText(object sender, RoutedEventArgs e)
    {
        if (!_ready || _isPlaying || _stampBusy) return;
        var text = StampTextBox.Text ?? "";
        if (text.Length == 0)
        {
            SetMessage("请输入要贴入的文字");
            return;
        }
        var font = FontCombo.SelectedItem?.ToString();
        if (string.IsNullOrWhiteSpace(font))
        {
            SetMessage("请先选择字体");
            return;
        }
        var fontSize = ReadClampedNumber(StampSizeBox, 24, AnimationTextStamper.MinFontSize, AnimationTextStamper.MaxFontSize);
        var bold = StampBoldChk.IsChecked == true;
        var italic = StampItalicChk.IsChecked == true;
        var clear = StampClearChk.IsChecked == true;
        var center = StampCenterChk.IsChecked == true;
        var offsetX = ReadClampedNumber(StampOffsetXBox, 0, -512, 512);
        var offsetY = ReadClampedNumber(StampOffsetYBox, 0, -512, 512);

        var frameIndex = _currentIndex;
        var width = _project.Width;
        var height = _project.Height;
        var token = _pageCts?.Token ?? CancellationToken.None;

        _stampBusy = true;
        UpdatePlaybackUi();
        SetMessage("正在栅格化文字…");
        try
        {
            // 后台线程渲染到临时帧，完成后在 UI 线程校验并拷贝，避免与编辑/播放竞争；
            // 不清空当前帧时以现有位图为底，保证贴字叠加在原内容上而不是覆盖整帧
            var temp = clear ? new AnimationFrame(width, height) : CurrentFrame.Clone();
            var count = await Task.Run(() => center
                ? AnimationTextStamper.StampCentered(temp, text, font, fontSize, bold, italic,
                    offsetX, offsetY, clear, 1)
                : AnimationTextStamper.Stamp(temp, text, font, fontSize, bold, italic,
                    offsetX, offsetY, clear), token);

            if (token.IsCancellationRequested || !_loaded) return;
            if (_isPlaying || _currentIndex != frameIndex ||
                _project.Width != width || _project.Height != height || frameIndex >= _project.FrameCount)
            {
                SetMessage("帧或画布已变化，已取消贴入");
                return;
            }
            Buffer.BlockCopy(temp.Bitmap.Data, 0, _project.Frames[frameIndex].Bitmap.Data, 0, temp.Bitmap.Data.Length);
            RefreshFrameItem(frameIndex);
            RenderAll();
            RecordHistory(center ? "居中贴字" : "贴字");
            SetMessage($"已{(center ? "居中" : "")}贴入 {count} 个字符（{font} {fontSize}px）");
        }
        catch (OperationCanceledException)
        {
            // 页面卸载取消，忽略
        }
        catch (Exception ex)
        {
            if (_loaded) SetMessage($"贴字失败：{ex.Message}");
        }
        finally
        {
            _stampBusy = false;
            if (_ready) UpdatePlaybackUi();
        }
    }

    // ========== 导出与工程存取 ==========

    private AnimationCodeFormat SelectedExportFormat =>
        (ExportFormatCombo.SelectedItem as ComboBoxItem)?.Tag as string == "raw"
            ? AnimationCodeFormat.Raw
            : AnimationCodeFormat.Rle;

    private string SelectedSymbolPrefix => AnimationCodeExporter.SanitizeIdentifier(SymbolPrefixBox.Text);

    private string GenerateExport()
    {
        var format = SelectedExportFormat;
        var prefix = SelectedSymbolPrefix;
        var text = AnimationCodeExporter.ExportHeader(_project, new AnimationCodeExportOptions
        {
            SymbolPrefix = prefix,
            Format = format,
            IncludeDecoder = true
        });
        ExportBox.Text = text;

        var frameBytes = FramePacking.GetFrameByteCount(_project.Width, _project.Height);
        var rawTotal = frameBytes * _project.FrameCount;
        if (format == AnimationCodeFormat.Rle)
        {
            long compressedTotal = 0;
            var totalBytes = 0;
            foreach (var frame in _project.Frames)
            {
                var size = DotMatrixRle.CompressFrame(frame).Length;
                compressedTotal += size;
                totalBytes += FramePacking.GetFrameByteCount(frame.Width, frame.Height);
            }
            var ratio = DotMatrixRle.CompressionRatio(totalBytes, (int)compressedTotal) * 100;
            ExportSummaryText.Text =
                $"RLE 头文件：{_project.FrameCount} 帧，原始 {rawTotal} 字节 → 压缩 {compressedTotal} 字节（{ratio:0.0}%），" +
                $"头文件 {text.Length} 字符";
        }
        else
        {
            ExportSummaryText.Text =
                $"未压缩头文件：{_project.FrameCount} 帧 × {frameBytes} 字节 = {rawTotal} 字节，头文件 {text.Length} 字符";
        }
        return text;
    }

    private void OnExportFormatChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        if (ExportBox.Text.Length == 0) return;
        try
        {
            GenerateExport();
        }
        catch (Exception ex)
        {
            SetMessage($"生成导出代码失败：{ex.Message}");
        }
    }

    private void OnGenerateExport(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        try
        {
            GenerateExport();
            SetMessage("已生成 C 头文件");
        }
        catch (Exception ex)
        {
            SetMessage($"生成失败：{ex.Message}");
        }
    }

    private void OnCopyExport(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        try
        {
            var text = string.IsNullOrEmpty(ExportBox.Text) ? GenerateExport() : ExportBox.Text;
            var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText(text);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
            try { Windows.ApplicationModel.DataTransfer.Clipboard.Flush(); } catch { }
            SetMessage("C 头文件已复制到剪贴板");
        }
        catch (Exception ex)
        {
            SetMessage($"复制失败：{ex.Message}");
        }
    }

    private async void OnSaveExport(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        var hwnd = MainWindow.GetHandle();
        if (hwnd == IntPtr.Zero) return;
        try
        {
            var picker = new Windows.Storage.Pickers.FileSavePicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
            picker.FileTypeChoices.Add("C 头文件", [".h"]);
            picker.SuggestedFileName = $"{SelectedSymbolPrefix}_animation";
            var file = await picker.PickSaveFileAsync();
            if (file == null || !_loaded) return;
            var text = string.IsNullOrEmpty(ExportBox.Text) ? GenerateExport() : ExportBox.Text;
            await Windows.Storage.FileIO.WriteTextAsync(file, text);
            if (_loaded) SetMessage($"头文件已保存：{file.Path}");
        }
        catch (Exception ex)
        {
            if (_loaded) SetMessage($"保存失败：{ex.Message}");
        }
    }

    private int SelectedPngScale
    {
        get
        {
            if (PngScaleCombo.SelectedItem is ComboBoxItem { Tag: string tag } &&
                int.TryParse(tag, out var scale) &&
                scale is >= AnimationImageExporter.MinPngScale and <= AnimationImageExporter.MaxPngScale)
                return scale;
            return 4;
        }
    }

    private async void OnExportPng(object sender, RoutedEventArgs e)
    {
        if (!_ready || _isPlaying || _stampBusy) return;
        var hwnd = MainWindow.GetHandle();
        if (hwnd == IntPtr.Zero) return;
        try
        {
            var picker = new Windows.Storage.Pickers.FileSavePicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
            picker.FileTypeChoices.Add("PNG 图片", [".png"]);
            picker.SuggestedFileName = $"{SelectedSymbolPrefix}_f{_currentIndex + 1:D3}";
            var file = await picker.PickSaveFileAsync();
            if (file == null || !_loaded) return;

            var scale = SelectedPngScale;
            var invert = _previewInvert;
            var frame = CurrentFrame.Clone();
            var bytes = await Task.Run(() => AnimationImageExporter.EncodePng(frame, scale, invert));
            if (!_loaded) return;
            await Windows.Storage.FileIO.WriteBytesAsync(file, bytes);
            var summary = $"{frame.Width * scale}×{frame.Height * scale}，倍率 {scale}×{(invert ? "，反色" : "")}，{bytes.Length} 字节";
            ImageExportSummaryText.Text = $"PNG 已导出：{summary}";
            SetMessage($"已导出当前帧 PNG：{file.Path}");
        }
        catch (Exception ex)
        {
            if (_loaded) SetMessage($"导出 PNG 失败：{ex.Message}");
        }
    }

    private async void OnExportGif(object sender, RoutedEventArgs e)
    {
        if (!_ready || _isPlaying || _stampBusy) return;
        var hwnd = MainWindow.GetHandle();
        if (hwnd == IntPtr.Zero) return;
        try
        {
            var picker = new Windows.Storage.Pickers.FileSavePicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
            picker.FileTypeChoices.Add("GIF 动画", [".gif"]);
            picker.SuggestedFileName = $"{SelectedSymbolPrefix}_animation";
            var file = await picker.PickSaveFileAsync();
            if (file == null || !_loaded) return;

            var snapshot = _project.Clone();
            var invert = _previewInvert;
            var loop = _loopEnabled();
            var bytes = await Task.Run(() => AnimationImageExporter.EncodeGif(snapshot, invert, loop));
            if (!_loaded) return;
            await Windows.Storage.FileIO.WriteBytesAsync(file, bytes);
            var summary = $"{snapshot.FrameCount} 帧，总时长 {snapshot.TotalDurationMs} ms，" +
                $"{(loop ? "循环播放" : "单次播放")}，{snapshot.Width}×{snapshot.Height}{(invert ? "，反色" : "")}，{bytes.Length} 字节";
            ImageExportSummaryText.Text = $"GIF 已导出：{summary}";
            SetMessage($"已导出动画 GIF：{file.Path}");
        }
        catch (Exception ex)
        {
            if (_loaded) SetMessage($"导出 GIF 失败：{ex.Message}");
        }
    }

    private async void OnSaveProject(object sender, RoutedEventArgs e)
    {
        if (!_ready || _isPlaying || _stampBusy) return;
        var hwnd = MainWindow.GetHandle();
        if (hwnd == IntPtr.Zero) return;
        try
        {
            var picker = new Windows.Storage.Pickers.FileSavePicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
            picker.FileTypeChoices.Add("字模动画工程", [".json"]);
            picker.SuggestedFileName = "font_animation";
            var file = await picker.PickSaveFileAsync();
            if (file == null || !_loaded) return;
            var json = AnimationProjectSerializer.Serialize(_project);
            await Windows.Storage.FileIO.WriteTextAsync(file, json);
            if (_loaded) SetMessage($"工程已保存：{file.Path}");
        }
        catch (Exception ex)
        {
            if (_loaded) SetMessage($"保存工程失败：{ex.Message}");
        }
    }

    private async void OnLoadProject(object sender, RoutedEventArgs e)
    {
        if (!_ready || _isPlaying || _stampBusy) return;
        var hwnd = MainWindow.GetHandle();
        if (hwnd == IntPtr.Zero) return;
        try
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
            picker.FileTypeFilter.Add(".json");
            var file = await picker.PickSingleFileAsync();
            if (file == null || !_loaded) return;
            var json = await Windows.Storage.FileIO.ReadTextAsync(file);
            if (!_loaded) return;
            var loaded = AnimationProjectSerializer.Deserialize(json);
            ReplaceProject(loaded);
            SetMessage($"已加载工程：{loaded.FrameCount} 帧，{loaded.Width}×{loaded.Height}");
        }
        catch (Exception ex)
        {
            if (_loaded) SetMessage($"加载工程失败：{ex.Message}");
        }
    }

    private void ReplaceProject(AnimationProject project)
    {
        _strokeBefore = null;
        _project = project;
        _currentIndex = 0;
        ExportBox.Text = "";
        ExportSummaryText.Text = "工程已更换，点击「生成」刷新导出";
        _history.Reset(_project, _currentIndex);
        UpdateCanvasControls();
        RebuildFrameList();
        SyncDurationBox();
        UpdatePlaybackUi();
        RenderAll();
    }
}
