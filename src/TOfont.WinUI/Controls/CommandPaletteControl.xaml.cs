using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using System.Diagnostics;
using TOfont.WinUI.Framework;
using Windows.System;

namespace TOfont.WinUI.Controls;

/// <summary>
/// 命令面板覆盖层：搜索并执行可见工具、主页、设置；支持固定标记与最近使用。
/// 由 MainWindow 宿主负责打开/关闭、导航和焦点恢复。
/// </summary>
public sealed partial class CommandPaletteControl : UserControl
{
    private const string HomeId = "home";
    private const string SettingsId = "settings";
    private const string HomeGlyph = "\uE80F";
    private const string SettingsGlyph = "\uE713";
    private const string HomeKeywords = "home 主页 首页 开始 start";
    private const string SettingsKeywords = "settings 设置 选项 配置 preferences options";

    private List<PaletteItem> _items = new();
    private bool _suppressRefresh;

    /// <summary>用户执行了某个命令（工具 Id / "home" / "settings"）。</summary>
    public event EventHandler<string>? CommandInvoked;

    /// <summary>请求关闭面板（Esc 或点击遮罩）。</summary>
    public event EventHandler? CloseRequested;

    public bool IsOpen => PaletteRoot.Visibility == Visibility.Visible;

    public CommandPaletteControl()
    {
        InitializeComponent();
        ResultsList.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnResultsKeyDown), true);
    }

    /// <summary>打开面板并聚焦搜索框（空查询显示固定 / 最近使用 / 工具）。</summary>
    public void Open()
    {
        ToolUsageStore.Load();
        _suppressRefresh = true;
        try
        {
            SearchBox.Text = string.Empty;
        }
        finally
        {
            _suppressRefresh = false;
        }
        IsHitTestVisible = true;
        PaletteRoot.Visibility = Visibility.Visible;
        ResultsList.SelectedItem = null;
        Refresh();
        FocusSearchBox();
    }

    /// <summary>隐藏面板（由宿主调用）。</summary>
    public void Close()
    {
        if (!IsOpen) return;
        PaletteRoot.Visibility = Visibility.Collapsed;
        IsHitTestVisible = false;
    }

    /// <summary>重新构建结果（保留当前查询，尽量保留当前选中项）。</summary>
    public void Refresh()
    {
        if (!IsOpen) return;
        BuildItems(SearchBox.Text ?? string.Empty, (ResultsList.SelectedItem as PaletteItem)?.Id);
    }

    private void FocusSearchBox()
    {
        if (!IsOpen) return;
        if (SearchBox.Focus(FocusState.Programmatic)) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (IsOpen)
                SearchBox.Focus(FocusState.Programmatic);
        });
    }

    private void BuildItems(string query, string? selectedId)
    {
        var items = new List<PaletteItem>();
        var visibleTools = ToolCatalog.VisibleTools.ToList();
        var trimmed = query.Trim();

        if (trimmed.Length == 0)
        {
            var pinned = ToolUsageStore.GetPinnedTools(visibleTools);
            var pinnedIds = new HashSet<string>(pinned.Select(t => t.Id), StringComparer.Ordinal);

            if (pinned.Count > 0)
            {
                items.Add(PaletteItem.Header("已固定"));
                foreach (var tool in pinned)
                    items.Add(PaletteItem.ForTool(tool, pinned: true));
            }

            var recent = ToolUsageStore.GetRecentTools(visibleTools)
                .Where(t => !pinnedIds.Contains(t.Id))
                .ToList();
            if (recent.Count > 0)
            {
                items.Add(PaletteItem.Header("最近使用"));
                foreach (var tool in recent)
                    items.Add(PaletteItem.ForTool(tool, pinned: false));
            }

            items.Add(PaletteItem.Header("导航"));
            items.Add(PaletteItem.ForNavigation(HomeId, "主页", HomeGlyph, HomeKeywords));
            items.Add(PaletteItem.ForNavigation(SettingsId, "设置", SettingsGlyph, SettingsKeywords));

            var shown = new HashSet<string>(pinnedIds, StringComparer.Ordinal);
            foreach (var tool in recent) shown.Add(tool.Id);
            var others = visibleTools.Where(t => !shown.Contains(t.Id)).ToList();
            if (others.Count > 0)
            {
                items.Add(PaletteItem.Header("全部工具"));
                foreach (var tool in others)
                    items.Add(PaletteItem.ForTool(tool, ToolUsageStore.IsPinned(tool.Id)));
            }
        }
        else
        {
            var terms = trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var matches = new List<(PaletteItem Item, bool Pinned, int Rank, int Order)>();
            var order = 0;

            foreach (var tool in visibleTools)
            {
                if (!MatchesTool(tool, terms)) { order++; continue; }
                var pinned = ToolUsageStore.IsPinned(tool.Id);
                var item = PaletteItem.ForTool(tool, pinned);
                matches.Add((item, pinned, MatchRank(item, trimmed), order++));
            }

            var home = PaletteItem.ForNavigation(HomeId, "主页", HomeGlyph, HomeKeywords);
            if (Matches(home, terms))
                matches.Add((home, false, MatchRank(home, trimmed), order++));
            else
                order++;

            var settings = PaletteItem.ForNavigation(SettingsId, "设置", SettingsGlyph, SettingsKeywords);
            if (Matches(settings, terms))
                matches.Add((settings, false, MatchRank(settings, trimmed), order++));

            foreach (var entry in matches
                .OrderByDescending(m => m.Pinned)
                .ThenBy(m => m.Rank)
                .ThenBy(m => m.Order))
            {
                items.Add(entry.Item);
            }
        }

        _items = items;
        ResultsList.ItemsSource = null;
        ResultsList.ItemsSource = _items;

        PaletteItem? toSelect = null;
        if (!string.IsNullOrEmpty(selectedId))
        {
            toSelect = _items.FirstOrDefault(i => i.IsCommand && i.Id == selectedId);
        }
        if (toSelect == null)
            toSelect = _items.FirstOrDefault(i => i.IsCommand);

        var hasCommand = toSelect != null;
        ResultsList.Visibility = hasCommand ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Visibility = hasCommand ? Visibility.Collapsed : Visibility.Visible;
        if (!hasCommand) return;

        ResultsList.SelectedItem = toSelect;
        try { ResultsList.ScrollIntoView(toSelect); } catch { }
    }

    private static bool MatchesTool(ToolDescriptor tool, string[] terms)
    {
        foreach (var term in terms)
        {
            if (!tool.Title.Contains(term, StringComparison.OrdinalIgnoreCase) &&
                !tool.Id.Contains(term, StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }

    private static bool Matches(PaletteItem item, string[] terms)
    {
        foreach (var term in terms)
        {
            if (!item.Title.Contains(term, StringComparison.OrdinalIgnoreCase) &&
                !item.Id.Contains(term, StringComparison.OrdinalIgnoreCase) &&
                !item.Keywords.Contains(term, StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }

    private static int MatchRank(PaletteItem item, string query)
    {
        if (item.Title.StartsWith(query, StringComparison.OrdinalIgnoreCase)) return 0;
        if (item.Id.StartsWith(query, StringComparison.OrdinalIgnoreCase)) return 1;
        return 2;
    }

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressRefresh || !IsOpen) return;
        BuildItems(SearchBox.Text ?? string.Empty, (ResultsList.SelectedItem as PaletteItem)?.Id);
    }

    private void OnSearchBoxKeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Down:
                e.Handled = true;
                MoveSelection(1);
                break;
            case VirtualKey.Up:
                e.Handled = true;
                MoveSelection(-1);
                break;
            case VirtualKey.Enter:
                e.Handled = true;
                ExecuteSelected();
                break;
            case VirtualKey.Escape:
                e.Handled = true;
                CloseRequested?.Invoke(this, EventArgs.Empty);
                break;
        }
    }

    private void OnResultsKeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Down:
                e.Handled = true;
                MoveSelection(1);
                break;
            case VirtualKey.Up:
                e.Handled = true;
                MoveSelection(-1);
                break;
            case VirtualKey.Enter:
                e.Handled = true;
                ExecuteSelected();
                break;
            case VirtualKey.Escape:
                e.Handled = true;
                CloseRequested?.Invoke(this, EventArgs.Empty);
                break;
        }
    }

    private void OnPalettePreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape) return;
        e.Handled = true;
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnBackdropPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        e.Handled = true;
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private void MoveSelection(int delta)
    {
        if (_items.Count == 0) return;
        var current = ResultsList.SelectedItem is PaletteItem selected ? _items.IndexOf(selected) : -1;
        if (current < 0)
            current = delta > 0 ? -1 : _items.Count;

        for (var step = 0; step < _items.Count; step++)
        {
            current += delta;
            if (current < 0) current = _items.Count - 1;
            if (current >= _items.Count) current = 0;
            if (!_items[current].IsCommand) continue;
            SelectItem(_items[current]);
            return;
        }
    }

    private void SelectItem(PaletteItem item)
    {
        ResultsList.SelectedItem = item;
        try { ResultsList.ScrollIntoView(item); } catch { }
    }

    private void ExecuteSelected()
    {
        if (ResultsList.SelectedItem is PaletteItem { IsCommand: true } item)
            Execute(item);
    }

    private void Execute(PaletteItem item)
    {
        if (!item.IsCommand || string.IsNullOrEmpty(item.Id)) return;
        CommandInvoked?.Invoke(this, item.Id);
    }

    private void OnResultItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is PaletteItem { IsCommand: true } item)
            Execute(item);
    }

    private void OnResultPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not FrameworkElement element ||
            element.DataContext is not PaletteItem { IsCommand: true } item)
            return;
        if (!ReferenceEquals(ResultsList.SelectedItem, item))
            ResultsList.SelectedItem = item;
    }

    private void OnPinButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: PaletteItem { IsTool: true } item })
            return;
        try
        {
            ToolUsageStore.TogglePinned(item.Id);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[TOfont] 切换固定状态失败：{ex.Message}");
        }
        Refresh();
        SearchBox.Focus(FocusState.Programmatic);
    }

    private void OnPaletteRootSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var width = e.NewSize.Width;
        var height = e.NewSize.Height;
        if (width > 0)
            PaletteCard.Width = Math.Max(240, Math.Min(620, width - 48));
        if (height > 0)
            PaletteCard.MaxHeight = Math.Max(200, Math.Min(480, height - 96));
    }
}
