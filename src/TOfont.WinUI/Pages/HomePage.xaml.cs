using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using TOfont.WinUI.Framework;

namespace TOfont.WinUI.Pages;

public sealed partial class HomePage : Page
{
    public HomePage()
    {
        InitializeComponent();
        RefreshTools();
    }

    public void RefreshTools()
    {
        var visible = ToolCatalog.VisibleTools.Where(t => t.ShowInHome).ToList();
        var ordered = ToolUsageStore.OrderTools(visible);
        var items = new List<HomeToolItem>(ordered.Count);
        foreach (var tool in ordered)
            items.Add(new HomeToolItem(tool, ToolUsageStore.IsPinned(tool.Id)));
        ToolGrid.ItemsSource = items;
    }

    private void OnToolClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is HomeToolItem item)
            MainWindow.NavigateTo(item.Id);
    }

    private void OnPinButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: HomeToolItem item }) return;
        ToolUsageStore.SetPinned(item.Id, !item.IsPinned);
    }

    private void OnCardContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if (sender is not FrameworkElement { DataContext: HomeToolItem item } target) return;

        var flyout = new MenuFlyout();
        var pinItem = new MenuFlyoutItem
        {
            Text = item.IsPinned ? "取消固定" : "固定到顶部",
            Icon = new FontIcon { Glyph = item.IsPinned ? "\uE734" : "\uE735" }
        };
        var id = item.Id;
        var setPinned = !item.IsPinned;
        pinItem.Click += (_, _) => ToolUsageStore.SetPinned(id, setPinned);
        flyout.Items.Add(pinItem);

        var options = new FlyoutShowOptions();
        if (args.TryGetPosition(target, out var point))
            options.Position = point;
        flyout.ShowAt(target, options);
        args.Handled = true;
    }

    private void OnCardPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        SetCardHover(sender, 1);
    }

    private void OnCardPointerExited(object sender, PointerRoutedEventArgs e)
    {
        SetCardHover(sender, 0);
    }

    private void OnCardUnloaded(object sender, RoutedEventArgs e)
    {
        SetCardHover(sender, 0);
    }

    private static void SetCardHover(object sender, double opacity)
    {
        if (sender is not Panel panel) return;
        foreach (var child in panel.Children)
        {
            if (child is Border { Name: "CardHoverOverlay" } overlay)
            {
                overlay.Opacity = opacity;
                return;
            }
        }
    }
}

/// <summary>首页卡片视图模型：工具信息 + 固定状态。</summary>
public sealed class HomeToolItem
{
    private readonly ToolDescriptor _tool;

    public HomeToolItem(ToolDescriptor tool, bool isPinned)
    {
        _tool = tool;
        IsPinned = isPinned;
    }

    public string Id => _tool.Id;
    public string Title => _tool.Title;
    public string Glyph => _tool.Glyph;
    public bool IsPinned { get; }
    public Visibility PinnedVisibility => IsPinned ? Visibility.Visible : Visibility.Collapsed;
    public Visibility UnpinnedVisibility => IsPinned ? Visibility.Collapsed : Visibility.Visible;
    public string PinTooltip => IsPinned ? "取消固定" : "固定到顶部";
}
