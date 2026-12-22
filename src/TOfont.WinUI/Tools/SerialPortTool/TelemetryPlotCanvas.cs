using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using TOfont.Core.Serial;
using Windows.Foundation;
using Windows.UI;

namespace TOfont.WinUI.Tools.SerialPortTool;

/// <summary>
/// 用 WinUI Canvas + Polyline 绘制实时多通道折线图（网格、坐标轴刻度、折线、单点标记）。
/// 配色顺序与 PNG 导出（<see cref="TelemetryPlotRenderer"/>）一致。
/// </summary>
internal static class TelemetryPlotCanvas
{
    private const float LeftMargin = 54f;
    private const float RightMargin = 14f;
    private const float TopMargin = 14f;
    private const float BottomMargin = 24f;

    private static readonly SolidColorBrush GridBrush = new(Color.FromArgb(0x3A, 0x60, 0x60, 0x70));
    private static readonly SolidColorBrush AxisBrush = new(Color.FromArgb(0xCC, 0x88, 0x88, 0x98));
    private static readonly SolidColorBrush AxisTextBrush = new(Color.FromArgb(0xCC, 0xE0, 0xE0, 0xE8));
    private static readonly SolidColorBrush HintBrush = new(Color.FromArgb(0xCC, 0xA0, 0xA0, 0xB0));

    public static Color ColorAt(int index)
    {
        var hex = TelemetryPalette.HexAt(index).TrimStart('#');
        if (hex.Length == 6 &&
            uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
            return Color.FromArgb(0xFF, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        return Color.FromArgb(0xFF, 0x4E, 0x79, 0xA7);
    }

    public static SolidColorBrush BrushAt(int index) => new(ColorAt(index));

    public static void Render(Canvas canvas, TelemetrySeriesSnapshot snapshot, double? manualMinY, double? manualMaxY)
    {
        canvas.Children.Clear();

        var width = canvas.ActualWidth;
        var height = canvas.ActualHeight;
        if (double.IsNaN(width) || width < 80) width = 640;
        if (double.IsNaN(height) || height < 60) height = 300;
        canvas.Clip = new RectangleGeometry { Rect = new Rect(0, 0, width, height) };

        var left = LeftMargin;
        var right = (float)width - RightMargin;
        var top = TopMargin;
        var bottom = (float)height - BottomMargin;
        if (right - left < 20 || bottom - top < 20) return;

        var (minY, maxY) = TelemetryPlotRenderer.ComputeYRange(snapshot, manualMinY, manualMaxY);
        var ySpan = maxY - minY;
        if (!double.IsFinite(ySpan) || ySpan <= 0)
        {
            minY = 0;
            maxY = 1;
            ySpan = 1;
        }

        var start = snapshot.FirstTimestamp;
        var end = snapshot.LastTimestamp;
        var startMs = start?.ToUnixTimeMilliseconds() ?? 0;
        var endMs = end?.ToUnixTimeMilliseconds() ?? startMs;
        var xSpan = endMs - startMs;

        double MapX(DateTimeOffset ts)
        {
            if (xSpan <= 0) return (left + right) / 2.0;
            var ratio = (ts.ToUnixTimeMilliseconds() - startMs) / (double)xSpan;
            return left + Math.Clamp(ratio, 0, 1) * (right - left);
        }

        double MapY(double value)
        {
            var ratio = (value - minY) / ySpan;
            return bottom - Math.Clamp(ratio, 0, 1) * (bottom - top);
        }

        // 水平网格线与 Y 轴刻度
        for (var i = 0; i <= 4; i++)
        {
            var y = top + (bottom - top) * i / 4f;
            canvas.Children.Add(new Line
            {
                X1 = left, Y1 = y, X2 = right, Y2 = y,
                Stroke = GridBrush, StrokeThickness = 1, IsHitTestVisible = false
            });

            var value = maxY - ySpan * i / 4.0;
            var label = new TextBlock
            {
                Text = FormatAxis(value),
                FontSize = 10,
                Foreground = AxisTextBrush,
                Width = left - 8,
                TextAlignment = TextAlignment.Right,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(label, 0);
            Canvas.SetTop(label, y - 8);
            canvas.Children.Add(label);
        }

        // 垂直网格线与时间刻度
        for (var i = 0; i <= 4; i++)
        {
            var x = left + (right - left) * i / 4f;
            canvas.Children.Add(new Line
            {
                X1 = x, Y1 = top, X2 = x, Y2 = bottom,
                Stroke = GridBrush, StrokeThickness = 1, IsHitTestVisible = false
            });
        }
        if (start.HasValue && end.HasValue)
        {
            AddBottomLabel(canvas, start.Value.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture), left, bottom,
                TextAlignment.Left);
            AddBottomLabel(canvas, end.Value.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture), right, bottom,
                TextAlignment.Right);
        }

        // 坐标轴边框
        canvas.Children.Add(new Line
        {
            X1 = left, Y1 = bottom, X2 = right, Y2 = bottom,
            Stroke = AxisBrush, StrokeThickness = 1, IsHitTestVisible = false
        });
        canvas.Children.Add(new Line
        {
            X1 = left, Y1 = top, X2 = left, Y2 = bottom,
            Stroke = AxisBrush, StrokeThickness = 1, IsHitTestVisible = false
        });

        // 通道折线
        for (var c = 0; c < snapshot.Channels.Count; c++)
        {
            var points = snapshot.Channels[c].Points;
            if (points.Count == 0) continue;

            var brush = BrushAt(c);
            if (points.Count == 1)
            {
                var p = points[0];
                if (!double.IsFinite(p.Value)) continue;
                var dot = new Ellipse
                {
                    Width = 5, Height = 5, Fill = brush, IsHitTestVisible = false
                };
                Canvas.SetLeft(dot, MapX(p.Timestamp) - 2.5);
                Canvas.SetTop(dot, MapY(p.Value) - 2.5);
                canvas.Children.Add(dot);
                continue;
            }

            var polyline = new Polyline
            {
                Stroke = brush,
                StrokeThickness = 1.6,
                StrokeLineJoin = PenLineJoin.Round,
                IsHitTestVisible = false
            };
            var stride = Math.Max(1, points.Count / 1200);
            var lastDrawn = -1;
            for (var i = 0; i < points.Count; i += stride)
            {
                var p = points[i];
                if (!double.IsFinite(p.Value)) continue;
                polyline.Points.Add(new Point(MapX(p.Timestamp), MapY(p.Value)));
                lastDrawn = i;
            }
            if (lastDrawn >= 0 && lastDrawn != points.Count - 1)
            {
                var last = points[^1];
                if (double.IsFinite(last.Value))
                    polyline.Points.Add(new Point(MapX(last.Timestamp), MapY(last.Value)));
            }
            if (polyline.Points.Count > 0) canvas.Children.Add(polyline);
        }

        if (snapshot.TotalPoints == 0)
        {
            var hint = new TextBlock
            {
                Text = "等待数值数据：key=value / CSV / JSON 行",
                FontSize = 12,
                Foreground = HintBrush,
                Width = right - left,
                TextAlignment = TextAlignment.Center,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(hint, left);
            Canvas.SetTop(hint, (top + bottom) / 2 - 10);
            canvas.Children.Add(hint);
        }
    }

    private static void AddBottomLabel(Canvas canvas, string text, double x, double bottom, TextAlignment alignment)
    {
        var label = new TextBlock
        {
            Text = text,
            FontSize = 10,
            Foreground = AxisTextBrush,
            Width = 80,
            TextAlignment = alignment,
            IsHitTestVisible = false
        };
        Canvas.SetLeft(label, alignment == TextAlignment.Right ? x - 80 : x);
        Canvas.SetTop(label, bottom + 5);
        canvas.Children.Add(label);
    }

    private static string FormatAxis(double value)
    {
        var abs = Math.Abs(value);
        if (abs >= 1_000_000 || (abs > 0 && abs < 0.001))
            return value.ToString("0.##E+0", CultureInfo.InvariantCulture);
        return value.ToString("0.###", CultureInfo.InvariantCulture);
    }
}
