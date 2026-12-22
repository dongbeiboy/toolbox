using Microsoft.UI.Xaml;
using TOfont.WinUI.Framework;

namespace TOfont.WinUI.Controls;

/// <summary>命令面板中的一项：分组标题或可执行命令（工具 / 导航页面）。</summary>
public sealed class PaletteItem
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Glyph { get; init; } = "";
    public string Category { get; init; } = "";
    public string HeaderTitle { get; init; } = "";
    public string Keywords { get; init; } = "";
    public bool IsCommand { get; init; }
    public bool IsTool { get; init; }
    public bool IsPinned { get; init; }

    public Visibility HeaderVisibility => IsCommand ? Visibility.Collapsed : Visibility.Visible;
    public Visibility CommandVisibility => IsCommand ? Visibility.Visible : Visibility.Collapsed;
    public Visibility PinnedBadgeVisibility => IsCommand && IsPinned ? Visibility.Visible : Visibility.Collapsed;
    public Visibility PinButtonVisibility => IsCommand && IsTool ? Visibility.Visible : Visibility.Collapsed;
    public string PinGlyph => IsPinned ? "\uE735" : "\uE734";
    public string PinTooltip => IsPinned ? "取消固定" : "固定到顶部";

    public static PaletteItem Header(string title) => new()
    {
        HeaderTitle = title,
        IsCommand = false
    };

    public static PaletteItem ForTool(ToolDescriptor tool, bool pinned) => new()
    {
        Id = tool.Id,
        Title = tool.Title,
        Glyph = tool.Glyph,
        Category = "工具",
        Keywords = tool.Id,
        IsCommand = true,
        IsTool = true,
        IsPinned = pinned
    };

    public static PaletteItem ForNavigation(string id, string title, string glyph, string keywords) => new()
    {
        Id = id,
        Title = title,
        Glyph = glyph,
        Category = "导航",
        Keywords = keywords,
        IsCommand = true,
        IsTool = false
    };
}
