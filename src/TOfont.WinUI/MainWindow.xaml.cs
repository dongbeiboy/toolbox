using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using System.Diagnostics;
using System.Text;
using TOfont.WinUI.Framework;
using TOfont.WinUI.Pages;
using Windows.System;
using Windows.UI.ViewManagement;

namespace TOfont.WinUI;

public sealed partial class MainWindow : Window
{
    private static MainWindow? _current;

    private const double PaneOpenWidth = 200;
    private const double PaneCompactWidth = 48;

    private bool _isActive = true;
    private bool _isDark;
    private bool _iconSet;
    private Storyboard? _paneStoryboard;
    private readonly AccessibilitySettings _accessibility = new();
    private bool _isHighContrast;
    private Microsoft.UI.Xaml.XamlRoot? _subscribedXamlRoot;
    private readonly Dictionary<string, Page> _pageCache = new();

    private HomePage? _homePage;
    private SettingsPage? _settingsPage;

    public MainWindow()
    {
        _current = this;
        InitializeComponent();
        SetWindowIcon();
        ExtendsContentIntoTitleBar = true;
        try { SystemBackdrop = new MicaBackdrop(); } catch { }

        // 从工具目录动态生成导航菜单项（仅显示当前启用的工具）
        RebuildToolNavItems();

        ContentFrame.Navigate(typeof(HomePage));
        _homePage = ContentFrame.Content as HomePage;
        NavView.SelectedItem = NavView.MenuItems[0];

        var ver = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
        var versionString = ver != null ? $"v{ver.Major}.{ver.Minor}.{ver.Build}" : "";
        TitleText.Text = $"TOfont {versionString}";

        if (Content is FrameworkElement root)
            root.ActualThemeChanged += (_, _) => { RefreshTheme(); UpdateTitleBar(); };

        try
        {
            _isHighContrast = _accessibility.HighContrast;
            _accessibility.HighContrastChanged += (_, _) =>
                DispatcherQueue.TryEnqueue(() => { RefreshTheme(); UpdateTitleBar(); });
        }
        catch { }

        UpdatePaneToggleAutomation();
        if (AppWindow != null)
            AppWindow.Changed += (_, _) => SetTitleBarDragRegion();

#if DEBUG
        // Debug 专属：按住 Ctrl+Alt 再左键点击，把控件类型链复制到剪贴板
        if (Content is FrameworkElement debugRoot)
        {
            debugRoot.AddHandler(UIElement.PointerPressedEvent,
                new PointerEventHandler(OnDebugInspect), true);
        }
#endif
        TitleBarArea.Loaded += (_, _) =>
        {
            RefreshTheme();
            UpdateTitleBar();
            UpdatePaneToggleAutomation();
            SubscribeXamlRoot();
            SetTitleBarDragRegion();
        };
        TitleBarArea.SizeChanged += (_, _) => SetTitleBarDragRegion();
        Activated += (_, args) =>
        {
            _isActive = args.WindowActivationState != Microsoft.UI.Xaml.WindowActivationState.Deactivated;
            UpdateTitleBar();
            SetWindowIcon();
        };
    }

    public static IntPtr GetHandle()
    {
        if (_current == null) return IntPtr.Zero;
        return WinRT.Interop.WindowNative.GetWindowHandle(_current);
    }

    /// <summary>功能开关变化后刷新导航与首页（隐藏/显示可选工具）。</summary>
    public static void RefreshTools()
    {
        if (_current == null) return;
        if (_current.DispatcherQueue.HasThreadAccess)
            _current.RefreshToolNavigation();
        else
            _current.DispatcherQueue.TryEnqueue(_current.RefreshToolNavigation);
    }

    private void RefreshToolNavigation()
    {
        var selectedTag = (NavView.SelectedItem as NavigationViewItem)?.Tag as string;
        if (selectedTag != null && ToolCatalog.FindById(selectedTag) != null &&
            !ToolCatalog.IsVisible(selectedTag))
        {
            NavigateTo("home");
        }
        RebuildToolNavItems();
        _homePage?.RefreshTools();
    }

    private void RebuildToolNavItems()
    {
        for (var i = NavView.MenuItems.Count - 1; i >= 0; i--)
        {
            if (NavView.MenuItems[i] is NavigationViewItem item &&
                item.Tag is string tag && ToolCatalog.FindById(tag) != null)
            {
                NavView.MenuItems.RemoveAt(i);
            }
        }
        foreach (var tool in ToolCatalog.VisibleTools)
        {
            NavView.MenuItems.Add(new NavigationViewItem
            {
                Content = tool.Title,
                Tag = tool.Id,
                Icon = new FontIcon { Glyph = tool.Glyph }
            });
        }
    }

    public static void NavigateTo(string tag)
    {
        if (_current == null) return;
        foreach (var item in _current.NavView.MenuItems)
        {
            if (item is NavigationViewItem nvi && nvi.Tag is string t && t == tag)
            {
                _current.NavView.SelectedItem = nvi;
                return;
            }
        }
        foreach (var item in _current.NavView.FooterMenuItems)
        {
            if (item is NavigationViewItem nvi && nvi.Tag is string t && t == tag)
            {
                _current.NavView.SelectedItem = nvi;
                return;
            }
        }
    }

    private bool IsDark => _isDark;

#if DEBUG
    /// <summary>
    /// Debug 专属控件检视：按住 Ctrl+Alt 左键点击，把控件类型链 + 运行时实际属性复制到剪贴板。
    /// </summary>
    private void OnDebugInspect(object sender, PointerRoutedEventArgs e)
    {
        if ((e.KeyModifiers & VirtualKeyModifiers.Control) == 0 ||
            (e.KeyModifiers & VirtualKeyModifiers.Menu) == 0)
            return;

        if (e.OriginalSource is not DependencyObject source) return;

        var sb = new StringBuilder();
        var node = source;
        var depth = 0;
        while (node != null && depth < 15)
        {
            var typeName = node.GetType().Name;
            var info = new StringBuilder(typeName);

            if (node is FrameworkElement fe)
            {
                var name = fe.Name;
                if (!string.IsNullOrEmpty(name)) info.Append($"  x:Name=\"{name}\"");

                // 运行时实际布局属性：真实尺寸、位置、可见性
                var pos = fe.TransformToVisual(null)?.TransformPoint(new Windows.Foundation.Point(0, 0));
                info.Append($"  size=({fe.ActualWidth:0.#}x{fe.ActualHeight:0.#})");
                if (pos != null)
                    info.Append($"  pos=({pos.Value.X:0.#},{pos.Value.Y:0.#})");
                info.Append($"  vis={fe.Visibility}");
                info.Append($"  opacity={fe.Opacity:0.##}");
            }
            else
            {
                var autoName = AutomationProperties.GetName(node);
                if (!string.IsNullOrEmpty(autoName)) info.Append($"  AutomationName=\"{autoName}\"");
            }

            sb.AppendLine($"{new string(' ', depth * 2)}{info}");
            node = VisualTreeHelper.GetParent(node);
            depth++;
        }

        var text = sb.ToString().TrimEnd();
        try
        {
            var pkg = new Windows.ApplicationModel.DataTransfer.DataPackage();
            pkg.SetText(text);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(pkg);
            Debug.WriteLine($"[DEBUG] 控件信息已复制到剪贴板:\n{text}");
        }
        catch { }

        e.Handled = true;
    }
#endif

    private void RefreshTheme()
    {
        try
        {
            _isDark = (Content as FrameworkElement)?.ActualTheme == ElementTheme.Dark;
            _isHighContrast = _accessibility.HighContrast;
        }
        catch { }
    }

    private void SubscribeXamlRoot()
    {
        var xamlRoot = TitleBarArea.XamlRoot;
        if (xamlRoot == null || ReferenceEquals(xamlRoot, _subscribedXamlRoot)) return;
        _subscribedXamlRoot = xamlRoot;
        xamlRoot.Changed += (_, _) => SetTitleBarDragRegion();
    }

    private void UpdatePaneToggleAutomation(bool? isOpen = null)
    {
        if (PaneToggleBtn == null || NavView == null) return;
        var open = isOpen ?? NavView.IsPaneOpen;
        AutomationProperties.SetName(PaneToggleBtn, open ? "折叠导航栏" : "展开导航栏");
        AutomationProperties.SetHelpText(PaneToggleBtn, open ? "左侧导航栏已展开，点击折叠" : "左侧导航栏已折叠，点击展开");
    }

    private void OnNavSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is NavigationViewItem item && item.Tag is string tag)
        {
            Page? target = null;
            switch (tag)
            {
                case "home":
                    _homePage ??= new HomePage();
                    target = _homePage;
                    break;
                case "settings":
                    _settingsPage ??= new SettingsPage();
                    target = _settingsPage;
                    break;
                default:
                    // 工具页：从 ToolCatalog 查找，按需懒加载并缓存实例
                    var tool = ToolCatalog.FindById(tag);
                    if (tool != null)
                    {
                        if (!_pageCache.TryGetValue(tool.Id, out var page))
                        {
                            page = (Page)Activator.CreateInstance(tool.PageType)!;
                            _pageCache[tool.Id] = page;
                        }
                        target = page;
                    }
                    break;
            }
            if (target != null && !ReferenceEquals(ContentFrame.Content, target))
                ContentFrame.Content = target;
        }
    }

    private void SetTitleBarDragRegion()
    {
        if (AppWindow == null) return;
        var xamlRoot = TitleBarArea.XamlRoot;
        if (xamlRoot == null) return;
        var scale = xamlRoot.RasterizationScale;
        var w = (int)(TitleBarArea.ActualWidth * scale);
        var h = (int)(TitleBarArea.ActualHeight * scale);
        if (w <= 0 || h <= 0) return;

        var leftInset = AppWindow.TitleBar.LeftInset;
        var rightInset = AppWindow.TitleBar.RightInset;
        var start = Math.Max(leftInset, (int)(60 * scale));
        var end = w - rightInset;
        if (end <= start) return;
        var colEnd = Math.Clamp((int)(NavView.OpenPaneLength * scale), start, end);

        var rects = new List<Windows.Graphics.RectInt32>(2);
        if (colEnd > start)
            rects.Add(new Windows.Graphics.RectInt32(start, 0, colEnd - start, h));
        if (end > colEnd)
            rects.Add(new Windows.Graphics.RectInt32(colEnd, 0, end - colEnd, h));
        if (rects.Count == 0) return;
        try { AppWindow.TitleBar.SetDragRectangles(rects.ToArray()); }
        catch { }
    }

    /// <summary>标题栏汉堡按钮：折叠/展开左侧导航。</summary>
    private void OnTogglePane(object sender, RoutedEventArgs e)
    {
        var open = !NavView.IsPaneOpen;
        NavView.IsPaneOpen = open;
        AnimatePaneWidth(open ? PaneOpenWidth : PaneCompactWidth);
        UpdatePaneToggleAutomation(open);
        SetTitleBarDragRegion();
    }

    /// <summary>
    /// 与 NavigationView 内部侧栏动画同步调整占位列宽度。
    /// WinUI SplitView 的 Inline 收起动画会先把内容按最终宽度布局再整体位移，
    /// 导致右侧控件临时溢出并被裁剪；让内容随列宽逐帧重排可避免这种弹跳。
    /// </summary>
    private void AnimatePaneWidth(double targetWidth)
    {
        var currentWidth = PaneSizer.ActualWidth;
        _paneStoryboard?.Stop();
        if (currentWidth <= 0)
            currentWidth = PaneSizer.Width;
        PaneSizer.Width = targetWidth;

        var keySpline = new KeySpline();
        keySpline.ControlPoint1 = new Windows.Foundation.Point(0.0, 0.35);
        keySpline.ControlPoint2 = new Windows.Foundation.Point(0.15, 1.0);

        var animation = new DoubleAnimationUsingKeyFrames
        {
            EnableDependentAnimation = true,
            FillBehavior = FillBehavior.Stop,
        };
        animation.KeyFrames.Add(new DiscreteDoubleKeyFrame
        {
            KeyTime = TimeSpan.Zero,
            Value = currentWidth,
        });
        animation.KeyFrames.Add(new SplineDoubleKeyFrame
        {
            KeyTime = TimeSpan.FromSeconds(0.2),
            Value = targetWidth,
            KeySpline = keySpline,
        });

        Storyboard.SetTarget(animation, PaneSizer);
        Storyboard.SetTargetProperty(animation, "Width");
        var storyboard = new Storyboard();
        storyboard.Children.Add(animation);
        storyboard.Completed += (_, _) =>
        {
            if (ReferenceEquals(_paneStoryboard, storyboard))
                _paneStoryboard = null;
        };
        _paneStoryboard = storyboard;
        storyboard.Begin();
    }

    private void SetWindowIcon()
    {
        if (_iconSet || AppWindow == null) return;
        try
        {
            // 设置窗口与任务栏图标；可执行文件本身的图标由 ApplicationIcon 嵌入
            var iconPath = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "icon.ico");
            if (!System.IO.File.Exists(iconPath)) return;
            AppWindow.SetIcon(iconPath);
            _iconSet = true;
        }
        catch { }
    }

    private void UpdateTitleBar()
    {
        if (AppWindow == null) return;
        if (_isHighContrast)
        {
            // 高对比度主题下不覆盖系统标题栏颜色
            AppWindow.TitleBar.BackgroundColor = null;
            AppWindow.TitleBar.InactiveBackgroundColor = null;
            AppWindow.TitleBar.ButtonBackgroundColor = null;
            AppWindow.TitleBar.ButtonInactiveBackgroundColor = null;
            AppWindow.TitleBar.ButtonForegroundColor = null;
            AppWindow.TitleBar.ButtonHoverForegroundColor = null;
            AppWindow.TitleBar.ButtonHoverBackgroundColor = null;
            AppWindow.TitleBar.ButtonInactiveForegroundColor = null;
            return;
        }
        var isDark = IsDark;
        var fg = isDark ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black;
        var hoverBg = isDark
            ? Windows.UI.Color.FromArgb(255, 60, 60, 60)
            : Windows.UI.Color.FromArgb(255, 220, 220, 220);
        var transparent = Windows.UI.Color.FromArgb(0, 0, 0, 0);
        AppWindow.TitleBar.BackgroundColor = transparent;
        AppWindow.TitleBar.InactiveBackgroundColor = transparent;
        AppWindow.TitleBar.ButtonBackgroundColor = transparent;
        AppWindow.TitleBar.ButtonInactiveBackgroundColor = transparent;
        AppWindow.TitleBar.ButtonForegroundColor = fg;
        AppWindow.TitleBar.ButtonHoverForegroundColor = fg;
        AppWindow.TitleBar.ButtonHoverBackgroundColor = hoverBg;
        AppWindow.TitleBar.ButtonInactiveForegroundColor = isDark ? Microsoft.UI.Colors.Gray : Microsoft.UI.Colors.DimGray;
    }
}
