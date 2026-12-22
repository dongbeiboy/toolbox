using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml.Media.Imaging;

namespace TOfont.WinUI.Tools.FontAnimationTool;

/// <summary>帧列表项 — 缩略图与标题/副标题，属性变化通知绑定的 ListView 模板刷新。</summary>
public sealed class FrameListItem : INotifyPropertyChanged
{
    private WriteableBitmap? _thumbnail;
    private string _title = "";
    private string _subtitle = "";

    public WriteableBitmap? Thumbnail
    {
        get => _thumbnail;
        private set
        {
            if (ReferenceEquals(_thumbnail, value)) return;
            _thumbnail = value;
            OnPropertyChanged();
        }
    }

    public string Title
    {
        get => _title;
        private set
        {
            if (_title == value) return;
            _title = value;
            OnPropertyChanged();
        }
    }

    public string Subtitle
    {
        get => _subtitle;
        private set
        {
            if (_subtitle == value) return;
            _subtitle = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public void Update(WriteableBitmap? thumbnail, string title, string subtitle)
    {
        Thumbnail = thumbnail;
        Title = title;
        Subtitle = subtitle;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
