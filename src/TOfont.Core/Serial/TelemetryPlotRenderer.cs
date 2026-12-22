using System.Globalization;
using SkiaSharp;

namespace TOfont.Core.Serial;

/// <summary>多通道折线图配色（UI Canvas 与 PNG 导出共用同一顺序）。</summary>
public static class TelemetryPalette
{
    public static readonly string[] HexColors =
    [
        "#4E79A7", "#F28E2B", "#59A14F", "#E15759", "#B07AA1",
        "#76B7B2", "#EDC948", "#FF9DA7", "#9C755F", "#BAB0AC",
        "#6B8E23", "#D2691E", "#4682B4", "#DC143C", "#8A2BE2"
    ];

    public static string HexAt(int index)
    {
        var n = HexColors.Length;
        return HexColors[((index % n) + n) % n];
    }

    public static SKColor SkColorAt(int index) => ParseHex(HexAt(index), SKColors.White);

    internal static SKColor ParseHex(string? hex, SKColor fallback)
    {
        if (string.IsNullOrWhiteSpace(hex)) return fallback;
        var s = hex.Trim();
        if (s.StartsWith('#')) s = s[1..];
        if (s.Length == 6 &&
            uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
        {
            return new SKColor((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255);
        }
        return fallback;
    }
}

public sealed class TelemetryPlotOptions
{
    public int Width { get; set; } = 960;
    public int Height { get; set; } = 520;
    public string Title { get; set; } = "Serial Telemetry";
    public double? MinY { get; set; }
    public double? MaxY { get; set; }
    public string BackgroundHex { get; set; } = "#1B1B1F";
    public bool ShowLegend { get; set; } = true;
}

/// <summary>
/// 基于 SkiaSharp 的遥测折线图渲染器：用于导出 PNG（网格、坐标轴刻度、多通道折线与图例）。
/// 实时界面由 WinUI Canvas 绘制，导出复用此处的 Y 轴范围计算以保证一致。
/// </summary>
public static class TelemetryPlotRenderer
{
    /// <summary>
    /// 计算 Y 轴范围：未指定 min/max 时根据数据自适应（5% 留白）；手动指定的一侧保持精确。
    /// </summary>
    public static (double Min, double Max) ComputeYRange(TelemetrySeriesSnapshot snapshot, double? minY = null, double? maxY = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var dataMin = double.PositiveInfinity;
        var dataMax = double.NegativeInfinity;
        foreach (var channel in snapshot.Channels)
        {
            foreach (var point in channel.Points)
            {
                if (!double.IsFinite(point.Value)) continue;
                if (point.Value < dataMin) dataMin = point.Value;
                if (point.Value > dataMax) dataMax = point.Value;
            }
        }
        var hasData = dataMax >= dataMin && double.IsFinite(dataMin) && double.IsFinite(dataMax);
        var manualMin = minY.HasValue && double.IsFinite(minY.Value);
        var manualMax = maxY.HasValue && double.IsFinite(maxY.Value);

        if (!hasData && !manualMin && !manualMax)
            return (0, 1);

        var lo = manualMin ? minY!.Value : (hasData ? dataMin : 0);
        var hi = manualMax ? maxY!.Value : (hasData ? dataMax : 1);

        if (hasData)
        {
            if (!manualMin && !manualMax)
            {
                var span = hi - lo;
                if (span <= 0)
                {
                    var pad = Math.Max(1, Math.Abs(lo) * 0.1);
                    lo -= pad;
                    hi += pad;
                }
                else
                {
                    lo -= span * 0.05;
                    hi += span * 0.05;
                }
            }
            else if (hi <= lo)
            {
                if (!manualMin) lo = hi - Math.Max(1, Math.Abs(hi) * 0.1);
                else if (!manualMax) hi = lo + Math.Max(1, Math.Abs(lo) * 0.1);
            }
        }

        if (!double.IsFinite(lo) || !double.IsFinite(hi)) return (0, 1);
        if (lo == hi)
        {
            var pad = Math.Max(1, Math.Abs(lo) * 0.1);
            if (!manualMin) lo -= pad;
            if (!manualMax) hi += pad;
            if (lo == hi) hi = lo + 1;
        }
        if (lo > hi) (lo, hi) = (hi, lo);
        return (lo, hi);
    }

    public static byte[] RenderPng(TelemetrySeriesSnapshot snapshot, TelemetryPlotOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        options ??= new TelemetryPlotOptions();
        if (options.Width < 64 || options.Width > 8192)
            throw new ArgumentOutOfRangeException(nameof(options), "图表宽度必须在 64 ~ 8192 之间");
        if (options.Height < 64 || options.Height > 8192)
            throw new ArgumentOutOfRangeException(nameof(options), "图表高度必须在 64 ~ 8192 之间");

        var info = new SKImageInfo(options.Width, options.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var bitmap = new SKBitmap(info);
        using var canvas = new SKCanvas(bitmap);
        Render(canvas, snapshot, options);
        canvas.Flush();

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        if (data == null) throw new InvalidOperationException("PNG 编码失败");
        return data.ToArray();
    }

    public static void Render(SKCanvas canvas, TelemetrySeriesSnapshot snapshot, TelemetryPlotOptions options)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(options);

        var width = (float)options.Width;
        var height = (float)options.Height;
        var background = TelemetryPalette.ParseHex(options.BackgroundHex, new SKColor(0x1B, 0x1B, 0x1F));
        canvas.Clear(background);

        using var typeface = CreateTypeface();
        using var titleFont = new SKFont(typeface, 15f);
        using var labelFont = new SKFont(typeface, 11f);
        using var legendFont = new SKFont(typeface, 11f);
        using var paint = new SKPaint { IsAntialias = true };

        var textColor = new SKColor(0xDD, 0xDD, 0xDD);
        var gridColor = new SKColor(0x3A, 0x3A, 0x44);
        var axisColor = new SKColor(0x77, 0x77, 0x82);
        var titleColor = new SKColor(0xF0, 0xF0, 0xF0);

        var hasTitle = !string.IsNullOrWhiteSpace(options.Title);
        var left = 64f;
        var right = width - 16f;
        var top = hasTitle ? 40f : 16f;
        var bottom = height - 30f;
        if (right - left < 16f || bottom - top < 16f) return;

        if (hasTitle)
        {
            paint.Color = titleColor;
            paint.Style = SKPaintStyle.Fill;
            canvas.DrawText(options.Title, left, 24f, SKTextAlign.Left, titleFont, paint);
        }

        var (minY, maxY) = ComputeYRange(snapshot, options.MinY, options.MaxY);
        var ySpan = maxY - minY;
        if (ySpan <= 0 || !double.IsFinite(ySpan)) { minY = 0; maxY = 1; ySpan = 1; }

        var start = snapshot.FirstTimestamp;
        var end = snapshot.LastTimestamp;
        var startMs = start?.ToUnixTimeMilliseconds() ?? 0;
        var endMs = end?.ToUnixTimeMilliseconds() ?? startMs;
        var xSpan = endMs - startMs;

        float MapX(DateTimeOffset ts)
        {
            if (xSpan <= 0) return (left + right) / 2f;
            var ratio = (ts.ToUnixTimeMilliseconds() - startMs) / (double)xSpan;
            return left + (float)Math.Clamp(ratio, 0, 1) * (right - left);
        }

        float MapY(double value)
        {
            var ratio = (value - minY) / ySpan;
            return bottom - (float)Math.Clamp(ratio, 0, 1) * (bottom - top);
        }

        // 水平网格与 Y 轴刻度
        paint.StrokeWidth = 1f;
        for (var i = 0; i <= 4; i++)
        {
            var y = top + (bottom - top) * i / 4f;
            paint.Color = gridColor;
            paint.Style = SKPaintStyle.Stroke;
            canvas.DrawLine(left, y, right, y, paint);

            var value = maxY - ySpan * i / 4.0;
            paint.Color = textColor;
            paint.Style = SKPaintStyle.Fill;
            canvas.DrawText(FormatAxis(value), left - 6f, y + 4f, SKTextAlign.Right, labelFont, paint);
        }

        // 垂直网格与时间刻度
        for (var i = 0; i <= 4; i++)
        {
            var x = left + (right - left) * i / 4f;
            paint.Color = gridColor;
            paint.Style = SKPaintStyle.Stroke;
            canvas.DrawLine(x, top, x, bottom, paint);
        }
        if (start.HasValue && end.HasValue)
        {
            paint.Color = textColor;
            paint.Style = SKPaintStyle.Fill;
            canvas.DrawText(start.Value.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                left, bottom + 16f, SKTextAlign.Left, labelFont, paint);
            canvas.DrawText(end.Value.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                right, bottom + 16f, SKTextAlign.Right, labelFont, paint);
        }

        // 坐标轴边框
        paint.Color = axisColor;
        paint.Style = SKPaintStyle.Stroke;
        paint.StrokeWidth = 1f;
        canvas.DrawRect(new SKRect(left, top, right, bottom), paint);

        // 通道折线
        for (var c = 0; c < snapshot.Channels.Count; c++)
        {
            var channel = snapshot.Channels[c];
            var points = channel.Points;
            if (points.Count == 0) continue;

            using var path = new SKPath();
            var stride = Math.Max(1, points.Count / 1200);
            var started = false;
            var drawnPoints = 0;
            float singleX = 0, singleY = 0;
            for (var i = 0; i < points.Count; i += stride)
            {
                var p = points[i];
                if (!double.IsFinite(p.Value)) continue;
                var x = MapX(p.Timestamp);
                var y = MapY(p.Value);
                if (!started)
                {
                    path.MoveTo(x, y);
                    started = true;
                }
                else
                {
                    path.LineTo(x, y);
                }
                drawnPoints++;
                singleX = x;
                singleY = y;
            }
            var last = points[^1];
            if (double.IsFinite(last.Value) && points.Count > 1 && stride > 1)
            {
                var x = MapX(last.Timestamp);
                var y = MapY(last.Value);
                if (started) path.LineTo(x, y);
                else
                {
                    path.MoveTo(x, y);
                    started = true;
                    drawnPoints++;
                    singleX = x;
                    singleY = y;
                }
            }

            if (!started) continue;
            paint.Style = SKPaintStyle.Stroke;
            paint.Color = TelemetryPalette.SkColorAt(c);
            paint.StrokeWidth = 2f;
            paint.IsAntialias = true;
            if (drawnPoints == 1)
            {
                paint.Style = SKPaintStyle.Fill;
                canvas.DrawCircle(singleX, singleY, 2.5f, paint);
            }
            else
            {
                canvas.DrawPath(path, paint);
            }
        }

        // 无数据提示
        if (snapshot.TotalPoints == 0)
        {
            paint.Color = new SKColor(0x99, 0x99, 0xA4);
            paint.Style = SKPaintStyle.Fill;
            canvas.DrawText("No numeric data", (left + right) / 2f, (top + bottom) / 2f,
                SKTextAlign.Center, labelFont, paint);
        }

        // 图例（右上角叠加）
        if (options.ShowLegend && snapshot.Channels.Count > 0 && right - left > 180f)
        {
            var maxLegend = Math.Min(snapshot.Channels.Count, 16);
            var legendWidth = 148f;
            var legendHeight = 10f + maxLegend * 16f + (snapshot.Channels.Count > maxLegend ? 16f : 0f);
            var lx = right - legendWidth - 6f;
            var ly = top + 6f;

            paint.Color = new SKColor(0x18, 0x18, 0x1E, 0xCC);
            paint.Style = SKPaintStyle.Fill;
            canvas.DrawRoundRect(new SKRect(lx, ly, lx + legendWidth, ly + legendHeight), 4f, 4f, paint);

            for (var c = 0; c < maxLegend; c++)
            {
                var rowY = ly + 8f + c * 16f;
                paint.Color = TelemetryPalette.SkColorAt(c);
                paint.Style = SKPaintStyle.Stroke;
                paint.StrokeWidth = 2.5f;
                canvas.DrawLine(lx + 6f, rowY + 5f, lx + 20f, rowY + 5f, paint);

                paint.Color = textColor;
                paint.Style = SKPaintStyle.Fill;
                var name = snapshot.Channels[c].Name;
                if (name.Length > 18) name = name[..17] + "…";
                canvas.DrawText(name, lx + 25f, rowY + 9f, SKTextAlign.Left, legendFont, paint);
            }
            if (snapshot.Channels.Count > maxLegend)
            {
                paint.Color = textColor;
                paint.Style = SKPaintStyle.Fill;
                canvas.DrawText($"+{snapshot.Channels.Count - maxLegend} more",
                    lx + 6f, ly + 8f + maxLegend * 16f + 8f, SKTextAlign.Left, legendFont, paint);
            }
        }
    }

    private static string FormatAxis(double value)
    {
        var abs = Math.Abs(value);
        if (abs >= 1_000_000 || (abs > 0 && abs < 0.001)) return value.ToString("0.##E+0", CultureInfo.InvariantCulture);
        return value.ToString("0.###", CultureInfo.InvariantCulture);
    }

    private static SKTypeface CreateTypeface()
    {
        foreach (var name in new[] { "Microsoft YaHei UI", "Microsoft YaHei", "Segoe UI", "Arial" })
        {
            var typeface = SKTypeface.FromFamilyName(name);
            if (typeface != null) return typeface;
        }
        return SKTypeface.Default;
    }
}
