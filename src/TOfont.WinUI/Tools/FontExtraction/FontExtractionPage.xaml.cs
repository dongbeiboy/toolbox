using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
using TOfont.Core.Models;
using TOfont.Core.Rendering;

namespace TOfont.WinUI.Tools.FontExtraction;

public sealed partial class FontExtractionPage : Page
{
    private readonly FontExtractionViewModel _vm = new();
    private ExtractionMode _mode = ExtractionMode.Text;
    private bool _isTextMode = true;
    private bool _isFontLibMode;
    private bool _isImportMode;
    private bool _fontsLoaded;
    private bool _noticeShown;
    private bool _isPageLoaded;
    private int _zoom = 8;
    private int? _presetCols;
    private int? _presetRows;
    private CancellationTokenSource? _extractCts;
    private int _renderVersion;

    public FontExtractionPage()
    {
        InitializeComponent();
        ModeSwitch.ItemsSource = new[] { "文字取模", "图片取模", "字体库", "字库导入" };
        Loaded += OnPageLoaded;
        Unloaded += OnPageUnloaded;
        ActualThemeChanged += (_, _) => _ = ReRenderAsync();
    }

    /// <summary>取模工具尚未完善，首次进入页面时弹窗提醒（仅一次）。</summary>
    private async void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        _isPageLoaded = true;
        try
        {
            if (!_fontsLoaded)
            {
                PopulateFonts();
                _fontsLoaded = true;
            }
            _ = ReRenderAsync();
            if (!_noticeShown)
            {
                _noticeShown = true;
                await ShowNotImplementedNotice();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[TOfont] 取模页加载失败：{ex.Message}");
        }
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        _isPageLoaded = false;
        CancelPendingExtraction();
    }

    private async Task ShowNotImplementedNotice()
    {
        try
        {
            if (!_isPageLoaded || XamlRoot == null) return;
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = "提示",
                Content = "取模工具还没写好，部分功能可能不可用或结果有误，请谨慎使用。",
                CloseButtonText = "知道了",
                DefaultButton = ContentDialogButton.Close,
            };
            await dialog.ShowAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[TOfont] 取模提示弹窗未显示：{ex.Message}");
        }
    }

    private void PopulateFonts()
    {
        foreach (var family in System.Drawing.FontFamily.Families)
            FontCombo.Items.Add(family.Name);

        FontCombo.SelectedIndex = FontCombo.Items.IndexOf("Microsoft YaHei");
        if (FontCombo.SelectedIndex < 0) FontCombo.SelectedIndex = 0;
    }

    private void OnSizeChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (SizeWarning != null)
            SizeWarning.Visibility = args.NewValue <= 6 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void OnCanvasPresetChanged(object sender, SelectionChangedEventArgs e)
    {
        var preset = (CanvasPreset.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "自由";
        if (preset == "自由")
        {
            _presetCols = null;
            _presetRows = null;
        }
        else
        {
            var parts = preset.Split('×');
            _presetCols = int.Parse(parts[0]);
            _presetRows = int.Parse(parts[1]);
        }
        if (PreviewImage == null) return;
        PreviewImage.Opacity = 0;
        await ReRenderAsync();
        if (PreviewImage == null) return;
        var anim = new DoubleAnimation
        {
            From = 0,
            To = 1,
            Duration = new Duration(TimeSpan.FromMilliseconds(250)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(anim, PreviewImage);
        Storyboard.SetTargetProperty(anim, "Opacity");
        var sb = new Storyboard();
        sb.Children.Add(anim);
        sb.Begin();
    }

    private void OnModeChanged(object sender, SelectionChangedEventArgs e)
    {
        var idx = ModeSwitch.SelectedIndex;
        _isTextMode = idx == 0;
        _isFontLibMode = idx == 2;
        _isImportMode = idx == 3;
        _mode = idx switch
        {
            0 => ExtractionMode.Text,
            1 => ExtractionMode.Image,
            2 => ExtractionMode.FontLib,
            _ => ExtractionMode.Import
        };

        if (TextPanel == null) return;

        // 取消进行中的提取，避免旧模式结果覆盖新模式
        CancelPendingExtraction();

        TextPanel.Visibility = _isTextMode ? Visibility.Visible : Visibility.Collapsed;
        ImagePanel.Visibility = idx == 1 ? Visibility.Visible : Visibility.Collapsed;
        FontLibPanel.Visibility = _isFontLibMode ? Visibility.Visible : Visibility.Collapsed;
        FontImportPanel.Visibility = _isImportMode ? Visibility.Visible : Visibility.Collapsed;
        var saveVisible = _isFontLibMode || _isImportMode;
        SavePathPanel.Visibility = saveVisible ? Visibility.Visible : Visibility.Collapsed;
        SaveBtn.Visibility = saveVisible ? Visibility.Visible : Visibility.Collapsed;

        OutputBox.Text = "";
        StatusBar.Text = "就绪";
        _vm.ResetForMode(_mode);
        _ = ReRenderAsync();
    }

    private void OnGoSettings(object sender, RoutedEventArgs e)
    {
        MainWindow.NavigateTo("settings");
    }

    private async void OnExtract(object sender, RoutedEventArgs e)
    {
        if (_extractCts != null) return;
        var cts = new CancellationTokenSource();
        _extractCts = cts;
        ExtractBtn.IsEnabled = false;
        try
        {
            SyncVmFromControls();
            var result = await _vm.ExtractAsync(cts.Token);
            if (cts.IsCancellationRequested) return;
            OutputBox.Text = result.OutputText;
            StatusBar.Text = result.StatusBarText;
            if (result.Success)
                await ReRenderAsync();
        }
        catch (OperationCanceledException)
        {
            if (!cts.IsCancellationRequested)
                StatusBar.Text = "取模已取消";
        }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested)
            {
                OutputBox.Text = $"错误: {ex.Message}";
                StatusBar.Text = "取模失败";
            }
        }
        finally
        {
            if (ReferenceEquals(_extractCts, cts))
                _extractCts = null;
            cts.Dispose();
            ExtractBtn.IsEnabled = true;
        }
    }

    private void CancelPendingExtraction()
    {
        var cts = _extractCts;
        if (cts == null) return;
        try { cts.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private void SyncVmFromControls()
    {
        _vm.Mode = _mode;
        _vm.Text = InputTextBox.Text;
        _vm.FontName = FontCombo.SelectedItem?.ToString() ?? "Microsoft YaHei";
        _vm.FontSize = ReadNumber(SizeBox, 16, 4, 256);
        _vm.Bold = BoldChk.IsChecked == true;
        _vm.Italic = ItalicChk.IsChecked == true;

        _vm.ImagePath = ImagePathBox.Text;
        _vm.Threshold = ReadNumber(ThresholdBox, 128, 0, 255);
        _vm.CropX = ReadNumber(CropXBox, 0, 0, 1_000_000);
        _vm.CropY = ReadNumber(CropYBox, 0, 0, 1_000_000);
        _vm.CropWidth = ReadNullableNumber(CropWBox, 0, 1_000_000);
        _vm.CropHeight = ReadNullableNumber(CropHBox, 0, 1_000_000);
        _vm.ScaleWidth = ReadNullableNumber(ScaleWBox, 1, 8192);
        _vm.ScaleHeight = ReadNullableNumber(ScaleHBox, 1, 8192);

        _vm.FontFilePath = FontFileBox.Text;
        _vm.ImportWidth = ReadNumber(FontWidthBox, 16, 4, 256);
        _vm.ImportHeight = ReadNumber(FontHeightBox, 16, 4, 256);
        _vm.ImportOffset = ReadNumber(FileOffsetBox, 0, 0, 1_048_576);

        _vm.ScanMode = (ScanMode)AppSettings.ScanMode;
        _vm.MsbFirst = AppSettings.MsbFirst;
        _vm.LitIs1 = AppSettings.LitIs1;
        _vm.UseHex = AppSettings.UseHex;
    }

    private static int ReadNumber(NumberBox box, int fallback, int min, int max)
    {
        var value = box.Value;
        if (double.IsNaN(value)) return fallback;
        return Math.Clamp((int)Math.Round(value), min, max);
    }

    private static int? ReadNullableNumber(NumberBox box, int min, int max)
    {
        var value = box.Value;
        if (double.IsNaN(value)) return null;
        return Math.Clamp((int)Math.Round(value), min, max);
    }

    // ========== Bitmap-based rendering ==========

    private async Task ReRenderAsync()
    {
        var version = ++_renderVersion;
        var zoom = _zoom;
        var presetCols = _presetCols;
        var presetRows = _presetRows;
        var dark = ActualTheme == ElementTheme.Dark;
        var glyphs = _vm.LastGlyphs;
        var matrix = _vm.LastMatrix;

        DotPreviewResult result;
        try
        {
            result = await Task.Run(() => BuildPreview(zoom, presetCols, presetRows, dark, glyphs, matrix));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[TOfont] 渲染预览失败：{ex.Message}");
            return;
        }
        if (version != _renderVersion) return;
        ApplyPreviewResult(result);
    }

    private static DotPreviewResult BuildPreview(int zoom, int? presetCols, int? presetRows, bool dark,
        IReadOnlyList<GlyphInfo>? glyphs, DotMatrix? matrix)
    {
        var options = new DotPreviewOptions
        {
            Zoom = zoom,
            PresetCols = presetCols,
            PresetRows = presetRows,
            Background = dark ? (byte)40 : (byte)255,
            Dot = dark ? (byte)255 : (byte)0,
            Border = DotPreviewRenderer.BorderGray
        };
        if (glyphs is { Count: > 0 })
            return DotPreviewRenderer.RenderGlyphs(glyphs, options);
        if (matrix != null)
            return DotPreviewRenderer.RenderMatrix(matrix, options);
        return DotPreviewRenderer.RenderEmptyGrid(presetCols ?? 80, presetRows ?? 60, options);
    }

    private void ApplyPreviewResult(DotPreviewResult result)
    {
        if (result.EffectiveZoom != _zoom)
        {
            _zoom = result.EffectiveZoom;
            ZoomLabel.Text = $"{_zoom}px";
            StatusBar.Text = $"画布过大，缩放已限制为 {_zoom}px";
        }
        FlushBitmap(result.PixelWidth, result.PixelHeight, result.Pixels);
        PreviewScroll?.ChangeView(0, 0, null);
    }

    private void FlushBitmap(int w, int h, byte[] pixels)
    {
        var wb = new WriteableBitmap(w, h);
        using var stream = wb.PixelBuffer.AsStream();
        stream.Write(pixels, 0, pixels.Length);
        wb.Invalidate();
        PreviewImage.Source = wb;
        PreviewImage.Width = w;
        PreviewImage.Height = h;
    }

    private void OnZoomIn(object sender, RoutedEventArgs e)
    {
        _zoom = Math.Min(_zoom * 2, 64);
        ZoomLabel.Text = $"{_zoom}px";
        _ = ReRenderAsync();
    }

    private void OnZoomOut(object sender, RoutedEventArgs e)
    {
        _zoom = Math.Max(_zoom / 2, 4);
        ZoomLabel.Text = $"{_zoom}px";
        _ = ReRenderAsync();
    }

    private void OnCopyOutput(object sender, RoutedEventArgs e)
    {
        Windows.ApplicationModel.DataTransfer.DataPackage pkg = new();
        pkg.SetText(OutputBox.Text);
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(pkg);
    }

    private async void OnBrowseImage(object sender, RoutedEventArgs e)
    {
        var hwnd = MainWindow.GetHandle();
        if (hwnd == IntPtr.Zero) return;

        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        picker.FileTypeFilter.Add(".bmp");
        picker.FileTypeFilter.Add(".png");
        picker.FileTypeFilter.Add(".jpg");
        picker.FileTypeFilter.Add(".jpeg");

        var file = await picker.PickSingleFileAsync();
        if (file != null)
            ImagePathBox.Text = file.Path;
    }

    private async void OnBrowseFontFile(object sender, RoutedEventArgs e)
    {
        var hwnd = MainWindow.GetHandle();
        if (hwnd == IntPtr.Zero) return;

        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        picker.FileTypeFilter.Add("*");

        var file = await picker.PickSingleFileAsync();
        if (file != null)
            FontFileBox.Text = file.Path;
    }

    private async void OnBrowsePtl(object sender, RoutedEventArgs e)
    {
        var hwnd = MainWindow.GetHandle();
        if (hwnd == IntPtr.Zero) return;

        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        picker.FileTypeFilter.Add(".ptl");

        var file = await picker.PickSingleFileAsync();
        if (file != null)
        {
            PtlPathBox.Text = file.Path;
            LoadPtl(file.Path);
        }
    }

    private void LoadPtl(string path)
    {
        try
        {
            PtlCharCount.Text = _vm.LoadPtl(path);
        }
        catch (Exception ex)
        {
            PtlCharCount.Text = $"加载失败: {ex.Message}";
        }
    }

    private async Task PickOutputFileAsync()
    {
        var hwnd = MainWindow.GetHandle();
        if (hwnd == IntPtr.Zero) return;

        var picker = new Windows.Storage.Pickers.FileSavePicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        picker.FileTypeChoices.Add("C Header", [".h"]);
        picker.FileTypeChoices.Add("C Source", [".c"]);
        picker.SuggestedFileName = "font_data.h";

        var file = await picker.PickSaveFileAsync();
        if (file != null)
            OutputPathBox.Text = file.Path;
    }

    private async void OnBrowseOutput(object sender, RoutedEventArgs e)
    {
        await PickOutputFileAsync();
    }

    private async void OnSaveOutput(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(OutputBox.Text)) return;

        if (string.IsNullOrEmpty(OutputPathBox.Text))
        {
            await PickOutputFileAsync();
            if (string.IsNullOrEmpty(OutputPathBox.Text)) return;
        }

        try
        {
            System.IO.File.WriteAllText(OutputPathBox.Text, OutputBox.Text);
            StatusBar.Text = $"已保存: {OutputPathBox.Text}";
        }
        catch (Exception ex)
        {
            OutputBox.Text = $"保存失败: {ex.Message}";
        }
    }
}
