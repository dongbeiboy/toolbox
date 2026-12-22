using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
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
        ToolGrid.ItemsSource = ToolCatalog.VisibleTools.Where(t => t.ShowInHome).ToList();
    }

    private void OnToolClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is ToolDescriptor tool)
            MainWindow.NavigateTo(tool.Id);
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
