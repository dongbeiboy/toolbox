using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TOfont.Core.Svd;

namespace TOfont.WinUI.Tools.SvdTool;

/// <summary>
/// CMSIS-SVD 寄存器浏览器：
/// 后台解析 SVD → 外设/寄存器/位域浏览与全局搜索 → 寄存器值按位域解码 → C 宏/初始化/读改写代码生成。
/// </summary>
public sealed partial class SvdBrowserPage : Page
{
    private const int SearchDisplayLimit = 200;
    private const string InitialHintText = "尚未加载 SVD 文件。\n点击右上角“打开 SVD 文件”开始浏览。";
    private const string DefaultDetailHint = "选择外设与寄存器后，这里会显示寄存器详情、位域表、值解码与代码生成。";

    private SvdDevice? _device;
    private SvdPeripheral? _selectedPeripheral;
    private SvdRegister? _selectedRegister;
    private SvdDecodeResult? _lastDecode;

    private bool _isLoaded;
    private bool _isLoading;
    private bool _syncingPeripheral;
    private bool _syncingRegister;
    private bool _settingSearchText;
    private bool _settingValue;

    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _searchCts;
    private DispatcherQueueTimer? _searchTimer;
    private string _pendingSearch = "";
    private int _searchVersion;

    public SvdBrowserPage()
    {
        InitializeComponent();

        _searchTimer = DispatcherQueue.CreateTimer();
        _searchTimer.Interval = TimeSpan.FromMilliseconds(250);
        _searchTimer.IsRepeating = false;
        _searchTimer.Tick += OnSearchTimerTick;

        CodeKindCombo.SelectedIndex = 0;

        Loaded += OnPageLoaded;
        Unloaded += OnPageUnloaded;
    }

    // ===== 页面生命周期 =====

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        _isLoaded = true;
        _isLoading = false;
        SetLoadingUi(false);
        StatusBar.Text = _device is null
            ? "就绪：点击“打开 SVD 文件”加载 .svd / .xml 文件。"
            : $"已加载 {_device.Name}：{_device.Peripherals.Count} 个外设。";
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        _isLoaded = false;
        _isLoading = false;
        _syncingPeripheral = false;
        _syncingRegister = false;
        _settingValue = false;

        if (_loadCts is not null)
        {
            _loadCts.Cancel();
            _loadCts = null;
        }

        CancelSearch();
        _searchTimer?.Stop();
        SearchSummary.Visibility = Visibility.Collapsed;
        ShowBrowseLists();

        // 页面实例会被主窗口缓存复用：离开时恢复控件状态
        LoadProgress.IsActive = false;
        LoadProgress.Visibility = Visibility.Collapsed;
        OpenButton.IsEnabled = true;
    }

    // ===== 打开与解析 SVD =====

    private async void OnOpenFile(object sender, RoutedEventArgs e)
    {
        if (_isLoading || !_isLoaded) return;

        var hwnd = MainWindow.GetHandle();
        if (hwnd == IntPtr.Zero)
        {
            StatusBar.Text = "无法获取主窗口句柄，无法打开文件选择器。";
            return;
        }

        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        picker.FileTypeFilter.Add(".svd");
        picker.FileTypeFilter.Add(".xml");

        Windows.Storage.StorageFile? file;
        try
        {
            file = await picker.PickSingleFileAsync();
        }
        catch (Exception ex)
        {
            StatusBar.Text = $"打开文件选择器失败：{ex.Message}";
            return;
        }

        if (file is null) return;
        var path = string.IsNullOrEmpty(file.Path) ? file.Name : file.Path;
        await LoadSvdFileAsync(path, file.Name);
    }

    private async Task LoadSvdFileAsync(string path, string displayName)
    {
        _loadCts?.Cancel();
        var cts = new CancellationTokenSource();
        _loadCts = cts;
        var ct = cts.Token;

        _isLoading = true;
        SetLoadingUi(true);
        StatusBar.Text = $"正在后台解析 {displayName} …";

        try
        {
            // XML 解析放后台线程，避免大 SVD 阻塞 UI
            var device = await Task.Run(() => SvdParser.ParseFile(path, ct), ct);
            if (ct.IsCancellationRequested || !_isLoaded || !ReferenceEquals(_loadCts, cts)) return;

            ApplyDevice(device, displayName);
            StatusBar.Text = $"已加载 {displayName}：{device.Peripherals.Count} 个外设，{device.Peripherals.Sum(p => p.Registers.Count)} 个寄存器。";
        }
        catch (OperationCanceledException)
        {
            if (_isLoaded && ReferenceEquals(_loadCts, cts))
                StatusBar.Text = "已取消加载。";
        }
        catch (SvdParseException ex)
        {
            if (_isLoaded && ReferenceEquals(_loadCts, cts))
                ShowLoadError($"解析失败：{ex.Message}");
        }
        catch (Exception ex)
        {
            if (_isLoaded && ReferenceEquals(_loadCts, cts))
                ShowLoadError($"加载失败：{ex.Message}");
        }
        finally
        {
            if (ReferenceEquals(_loadCts, cts))
            {
                _loadCts = null;
                _isLoading = false;
                SetLoadingUi(false);
            }
            cts.Dispose();
        }
    }

    private void SetLoadingUi(bool loading)
    {
        LoadProgress.IsActive = loading;
        LoadProgress.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
        OpenButton.IsEnabled = !loading;
    }

    private void ShowLoadError(string message)
    {
        StatusBar.Text = message;
        if (_device is null)
        {
            PeripheralEmptyHint.Text = message;
            PeripheralEmptyHint.Visibility = Visibility.Visible;
        }
    }

    private void ApplyDevice(SvdDevice device, string fileName)
    {
        _device = device;
        _selectedPeripheral = null;
        _selectedRegister = null;
        _lastDecode = null;

        CancelSearch();
        _settingSearchText = true;
        SearchBox.Text = "";
        SearchSummary.Visibility = Visibility.Collapsed;
        _settingSearchText = false;
        ShowBrowseLists();

        var registerCount = 0;
        var fieldCount = 0;
        foreach (var p in device.Peripherals)
        {
            registerCount += p.Registers.Count;
            foreach (var r in p.Registers) fieldCount += r.Fields.Count;
        }

        var name = string.IsNullOrWhiteSpace(device.Name) ? fileName : device.Name;
        var desc = CleanInline(device.Description);
        DeviceSummary.Text =
            $"{name}{(desc.Length > 0 ? " — " + desc : "")} · {device.Peripherals.Count} 个外设 / {registerCount} 个寄存器 / {fieldCount} 个位域（{fileName}）";

        _syncingRegister = true;
        RegisterList.ItemsSource = null;
        RegisterList.SelectedIndex = -1;
        _syncingRegister = false;
        RegisterHeader.Text = "寄存器";
        RegisterEmptyHint.Text = "请选择左侧外设";
        RegisterEmptyHint.Visibility = Visibility.Visible;

        _selectedPeripheral = null;
        _selectedRegister = null;
        DetailScroll.Visibility = Visibility.Collapsed;
        DetailEmptyHint.Visibility = Visibility.Visible;
        DetailEmptyHint.Text = device.Peripherals.Count == 0
            ? "该 SVD 文件不包含任何外设。"
            : DefaultDetailHint;
        CodeBox.Text = "";

        var peripheralItems = device.Peripherals.Select(p => new PeripheralListItem(p)).ToList();
        _syncingPeripheral = true;
        PeripheralList.ItemsSource = peripheralItems;
        PeripheralList.SelectedIndex = -1;
        _syncingPeripheral = false;

        PeripheralEmptyHint.Visibility = peripheralItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (peripheralItems.Count == 0)
        {
            PeripheralEmptyHint.Text = "该 SVD 文件中不包含外设。";
            return;
        }

        PeripheralList.SelectedIndex = 0;
        // 双保险：若 ListView 未同步触发 SelectionChanged，则手动选中
        if (PeripheralList.SelectedItem is not PeripheralListItem)
        {
            _syncingPeripheral = true;
            PeripheralList.SelectedIndex = 0;
            _syncingPeripheral = false;
        }
        if (_selectedPeripheral is null)
            SelectPeripheral(peripheralItems[0].Peripheral, null);
    }

    // ===== 外设 / 寄存器浏览 =====

    private void OnPeripheralSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingPeripheral) return;
        if (PeripheralList.SelectedItem is PeripheralListItem item)
            SelectPeripheral(item.Peripheral, null);
    }

    private void OnRegisterSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingRegister) return;
        if (_selectedPeripheral is null) return;
        if (RegisterList.SelectedItem is RegisterListItem item)
            SelectRegister(_selectedPeripheral, item.Register);
    }

    private void SelectPeripheral(SvdPeripheral peripheral, SvdRegister? preferredRegister)
    {
        _selectedPeripheral = peripheral;
        var registerItems = peripheral.Registers.Select(r => new RegisterListItem(peripheral, r)).ToList();

        _syncingRegister = true;
        RegisterList.ItemsSource = registerItems;
        RegisterHeader.Text = $"{peripheral.Name} 寄存器（{registerItems.Count}）";

        if (registerItems.Count == 0)
        {
            RegisterList.SelectedIndex = -1;
            _syncingRegister = false;
            RegisterEmptyHint.Text = "该外设没有定义寄存器。";
            RegisterEmptyHint.Visibility = Visibility.Visible;
            ClearRegisterDetail();
            return;
        }

        var index = 0;
        if (preferredRegister is not null)
        {
            index = registerItems.FindIndex(x =>
                ReferenceEquals(x.Register, preferredRegister) || x.Register.Name == preferredRegister.Name);
            if (index < 0) index = 0;
        }

        RegisterList.SelectedIndex = index;
        RegisterEmptyHint.Visibility = Visibility.Collapsed;
        _syncingRegister = false;

        SelectRegister(peripheral, registerItems[index].Register);
    }

    private void ClearRegisterDetail()
    {
        _selectedRegister = null;
        _lastDecode = null;
        DetailScroll.Visibility = Visibility.Collapsed;
        DetailEmptyHint.Visibility = Visibility.Visible;
        DetailEmptyHint.Text = "该外设没有寄存器。";
        CodeBox.Text = "";
    }

    private void SelectRegister(SvdPeripheral peripheral, SvdRegister register)
    {
        if (ReferenceEquals(_selectedRegister, register) && DetailScroll.Visibility == Visibility.Visible)
            return;

        _selectedPeripheral = peripheral;
        _selectedRegister = register;
        _lastDecode = null;

        DetailEmptyHint.Visibility = Visibility.Collapsed;
        DetailScroll.Visibility = Visibility.Visible;

        DetailTitle.Text = $"{peripheral.Name} / {register.Name}";
        DetailSubtitle.Text =
            $"外设基址 {SvdNumeric.FormatAddress(peripheral.BaseAddress)} + 偏移 {SvdNumeric.FormatAddress(register.AddressOffset)}";
        DetailAddress.Text = SvdNumeric.FormatAddress(register.AbsoluteAddress);
        DetailWidth.Text = $"{register.Size} 位";
        DetailAccess.Text = string.IsNullOrWhiteSpace(register.Access) ? "—" : register.Access!;
        DetailReset.Text = register.ResetValue is null
            ? "—"
            : SvdNumeric.ToHex(register.ResetValue.Value, register.Size);
        DetailDescription.Text = string.IsNullOrWhiteSpace(register.Description)
            ? "（无描述）"
            : register.Description!;

        var fieldRows = register.Fields.Select(f => new FieldRowItem(f)).ToList();
        FieldsHeader.Text = $"位域（{fieldRows.Count}）";
        FieldList.ItemsSource = fieldRows;
        FieldList.Visibility = fieldRows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        FieldsEmptyHint.Visibility = fieldRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        SetValueText(register.ResetValue is null
            ? "0x0"
            : SvdNumeric.ToHex(register.ResetValue.Value, register.Size));
        // SetValueText 已触发 DecodeCurrentValue；UpdateCode 显式刷新，保证代码类型切换正确
        UpdateCode();
    }

    // ===== 值解码 =====

    private void OnUseResetValue(object sender, RoutedEventArgs e)
    {
        var register = _selectedRegister;
        if (register is null) return;
        SetValueText(register.ResetValue is null
            ? "0x0"
            : SvdNumeric.ToHex(register.ResetValue.Value, register.Size));
        UpdateCode();
    }

    private void OnValueTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_settingValue) return;
        DecodeCurrentValue();
        UpdateCode();
    }

    private void SetValueText(string text)
    {
        _settingValue = true;
        ValueBox.Text = text;
        _settingValue = false;
        DecodeCurrentValue();
    }

    private void DecodeCurrentValue()
    {
        var register = _selectedRegister;
        if (register is null) return;

        var result = SvdValueDecoder.TryDecode(register, ValueBox.Text, out var error);
        _lastDecode = result;

        if (result is null)
        {
            ValueError.Text = error;
            ValueError.Visibility = Visibility.Visible;
            ValueSummary.Text = "";
            DecodeList.ItemsSource = null;
            DecodeEmptyHint.Text = "输入值无效，无法按位域拆分。";
            DecodeEmptyHint.Visibility = Visibility.Visible;
            return;
        }

        ValueError.Visibility = Visibility.Collapsed;
        ValueSummary.Text =
            $"寄存器值 {SvdNumeric.ToHex(result.Value, result.Width)}（DEC {result.Value}）  二进制 {result.Binary}";

        if (register.Fields.Count == 0)
        {
            DecodeList.ItemsSource = null;
            DecodeEmptyHint.Text = "该寄存器没有定义位域，仅显示整寄存器值。";
            DecodeEmptyHint.Visibility = Visibility.Visible;
            return;
        }

        DecodeEmptyHint.Visibility = Visibility.Collapsed;
        DecodeList.ItemsSource = result.Fields.Select(d => new DecodeRowItem(d, result.Width)).ToList();
    }

    // ===== 代码生成 =====

    private void OnCodeKindChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CodeBox is null) return;
        UpdateCode();
    }

    private void UpdateCode()
    {
        if (CodeBox is null) return;
        var peripheral = _selectedPeripheral;
        var register = _selectedRegister;
        if (peripheral is null || register is null)
        {
            CodeBox.Text = "";
            return;
        }

        var kind = CodeKindCombo.SelectedIndex switch
        {
            1 => SvdCodeKind.ValueMacros,
            2 => SvdCodeKind.Initialize,
            3 => SvdCodeKind.ReadModifyWrite,
            _ => SvdCodeKind.ResetValueMacros,
        };

        if (kind == SvdCodeKind.ResetValueMacros)
        {
            CodeBox.Text = SvdCodeGenerator.GenerateResetValueMacros(peripheral, register);
            return;
        }

        if (_lastDecode is null)
        {
            CodeBox.Text = "/* 请输入有效的寄存器值 */";
            return;
        }

        CodeBox.Text = SvdCodeGenerator.Generate(peripheral, register, kind, _lastDecode.Value);
    }

    private void OnCopyCode(object sender, RoutedEventArgs e)
    {
        var text = CodeBox.Text;
        if (string.IsNullOrEmpty(text)) return;
        try
        {
            var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText(text);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
            StatusBar.Text = "已复制生成的代码到剪贴板。";
        }
        catch (Exception ex)
        {
            StatusBar.Text = $"复制失败：{ex.Message}";
        }
    }

    // ===== 全局搜索（250ms 防抖 + 后台执行 + 取消） =====

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_settingSearchText) return;
        _pendingSearch = SearchBox.Text ?? "";

        if (string.IsNullOrWhiteSpace(_pendingSearch))
        {
            CancelSearch();
            ShowBrowseLists();
            return;
        }

        if (!_isLoaded || _device is null)
        {
            CancelSearch();
            ShowBrowseLists();
            return;
        }

        _searchTimer?.Stop();
        _searchTimer?.Start();
        SearchSummary.Text = "搜索中…";
        SearchSummary.Visibility = Visibility.Visible;
    }

    private void OnSearchTimerTick(DispatcherQueueTimer sender, object args)
    {
        var query = _pendingSearch;
        if (string.IsNullOrWhiteSpace(query)) return;
        _ = RunSearchAsync(query);
    }

    private async Task RunSearchAsync(string query)
    {
        var device = _device;
        if (!_isLoaded || device is null)
        {
            ShowBrowseLists();
            return;
        }

        _searchCts?.Cancel();
        _searchCts?.Dispose();
        var cts = new CancellationTokenSource();
        _searchCts = cts;
        var version = ++_searchVersion;

        try
        {
            var response = await Task.Run(() => SvdSearch.Search(device, query, SearchDisplayLimit), cts.Token);
            if (!_isLoaded || version != _searchVersion || cts.IsCancellationRequested) return;

            var items = response.Items.Select(r => new SearchListItem(r)).ToList();
            _syncingPeripheral = true;
            SearchList.ItemsSource = items;
            SearchList.SelectedIndex = -1;
            _syncingPeripheral = false;

            SearchSummary.Text = response.TotalCount == 0
                ? $"未找到与“{response.Query}”匹配的结果"
                : response.IsTruncated
                    ? $"共 {response.TotalCount} 条结果，仅显示前 {items.Count} 条（已截断，请细化关键词）"
                    : $"共 {response.TotalCount} 条结果";
            SearchSummary.Visibility = Visibility.Visible;
            SearchList.Visibility = Visibility.Visible;
            PeripheralList.Visibility = Visibility.Collapsed;
            PeripheralEmptyHint.Visibility = Visibility.Collapsed;
        }
        catch (OperationCanceledException)
        {
            // 新输入已取消旧搜索
        }
        catch (Exception ex)
        {
            if (_isLoaded && version == _searchVersion)
                SearchSummary.Text = $"搜索失败：{ex.Message}";
        }
    }

    private void OnSearchSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingPeripheral) return;
        if (SearchList.SelectedItem is not SearchListItem item) return;

        var result = item.Result;

        // 回到浏览视图并定位到命中的外设/寄存器
        _settingSearchText = true;
        SearchBox.Text = "";
        _settingSearchText = false;
        CancelSearch();
        ShowBrowseLists();

        SyncPeripheralSelection(result.Peripheral);
        SelectPeripheral(result.Peripheral, result.Register);
        StatusBar.Text = result.Kind switch
        {
            SvdSearchKind.Peripheral => $"已定位到外设 {result.Peripheral.Name}。",
            SvdSearchKind.Register => $"已定位到寄存器 {result.Peripheral.Name} / {result.Register!.Name}。",
            _ => $"已定位到位域 {result.Peripheral.Name} / {result.Register!.Name} / {result.Field!.Name}。",
        };
    }

    private void SyncPeripheralSelection(SvdPeripheral peripheral)
    {
        if (PeripheralList.ItemsSource is not IEnumerable<PeripheralListItem> items) return;
        var match = items.FirstOrDefault(x => ReferenceEquals(x.Peripheral, peripheral));
        if (match is null) return;
        _syncingPeripheral = true;
        PeripheralList.SelectedItem = match;
        _syncingPeripheral = false;
    }

    private void CancelSearch()
    {
        _searchTimer?.Stop();
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = null;
        _searchVersion++;
    }

    private void ShowBrowseLists()
    {
        _syncingPeripheral = true;
        SearchList.Visibility = Visibility.Collapsed;
        SearchList.ItemsSource = null;
        SearchList.SelectedIndex = -1;
        _syncingPeripheral = false;
        SearchSummary.Visibility = Visibility.Collapsed;
        PeripheralList.Visibility = Visibility.Visible;

        if (_device is null)
        {
            PeripheralEmptyHint.Text = InitialHintText;
            PeripheralEmptyHint.Visibility = Visibility.Visible;
        }
        else if (_device.Peripherals.Count == 0)
        {
            PeripheralEmptyHint.Text = "该 SVD 文件中不包含外设。";
            PeripheralEmptyHint.Visibility = Visibility.Visible;
        }
        else
        {
            PeripheralEmptyHint.Visibility = Visibility.Collapsed;
        }
    }

    private static string CleanInline(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var t = text.Replace("\r", " ").Replace("\n", " ").Replace("\t", " ").Trim();
        return t;
    }
}
