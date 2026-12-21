using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading.Tasks;
using TOfont.Core.Models;

namespace TOfont.Core.Extraction;

[SupportedOSPlatform("windows")]
public class FontExtractor
{
    public const int MinFontSize = 1;
    public const int MaxFontSize = 512;

    public int FontSize { get; set; } = 16;
    public bool Bold { get; set; }
    public bool Italic { get; set; }

    public GlyphInfo Extract(char character, string fontFamily)
    {
        ValidateFontSize(FontSize);
        using var context = new RenderContext(FontSize, Bold, Italic, fontFamily);
        return ExtractCore(context, character);
    }

    public List<GlyphInfo> ExtractRange(string characters, string fontFamily)
    {
        ValidateFontSize(FontSize);
        if (characters.Length == 0)
            return new List<GlyphInfo>();

        var size = FontSize;
        var bold = Bold;
        var italic = Italic;
        var result = new GlyphInfo[characters.Length];

        // 每线程复用位图/字体/像素缓冲，避免大字号批量取模反复分配
        Parallel.For(0, characters.Length,
            () => new RenderContext(size, bold, italic, fontFamily),
            (i, _, context) =>
            {
                result[i] = ExtractCore(context, characters[i]);
                return context;
            },
            context => context.Dispose());

        return new List<GlyphInfo>(result);
    }

    private static void ValidateFontSize(int fontSize)
    {
        if (fontSize is < MinFontSize or > MaxFontSize)
            throw new ArgumentOutOfRangeException(nameof(FontSize),
                $"字号必须在 {MinFontSize}~{MaxFontSize} 之间。");
    }

    private static GlyphInfo ExtractCore(RenderContext context, char character)
    {
        var bmpW = context.Width;
        var bmpH = context.Height;
        var stride = context.Stride;
        var raw = context.RawPixels;

        context.Graphics.Clear(Color.White);
        context.Graphics.DrawString(character.ToString(), context.Font, Brushes.Black, 0, 0, context.Format);

        var bmpData = context.Bitmap.LockBits(
            new Rectangle(0, 0, bmpW, bmpH), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            Marshal.Copy(bmpData.Scan0, raw, 0, raw.Length);
        }
        finally
        {
            context.Bitmap.UnlockBits(bmpData);
        }

        int left = bmpW, top = bmpH, right = 0, bottom = 0;
        var found = false;

        for (var y = 0; y < bmpH; y++)
        {
            var rowOff = y * stride;
            for (var x = 0; x < bmpW; x++)
            {
                var off = rowOff + x * 4;
                var b = raw[off];
                var gr = raw[off + 1];
                var r = raw[off + 2];
                if ((r + gr + b) / 3f >= 200) continue;
                if (x < left) left = x;
                if (y < top) top = y;
                if (x > right) right = x;
                if (y > bottom) bottom = y;
                found = true;
            }
        }

        if (!found)
            return new GlyphInfo { Character = character, Width = 0, Height = 0, DotData = [] };

        var width = right - left + 1;
        var height = bottom - top + 1;
        var dotMatrix = new DotMatrix(width, height);

        for (var y = 0; y < height; y++)
        {
            var rowOff = (top + y) * stride;
            for (var x = 0; x < width; x++)
            {
                var off = rowOff + (left + x) * 4;
                var sum = raw[off] + raw[off + 1] + raw[off + 2];
                if (sum / 3f < 200)
                    dotMatrix.SetPixel(x, y, true);
            }
        }

        return new GlyphInfo
        {
            Character = character,
            Width = width,
            Height = height,
            DotData = dotMatrix.Data
        };
    }

    /// <summary>单线程渲染上下文 — 复用 GDI+ 对象与像素缓冲</summary>
    private sealed class RenderContext : IDisposable
    {
        public int Width { get; }
        public int Height { get; }
        public int Stride { get; }
        public Bitmap Bitmap { get; }
        public Graphics Graphics { get; }
        public Font Font { get; }
        public StringFormat Format { get; }
        public byte[] RawPixels { get; }

        public RenderContext(int fontSize, bool bold, bool italic, string fontFamily)
        {
            Width = fontSize * 3;
            Height = fontSize * 3;
            Stride = Width * 4;
            RawPixels = new byte[Stride * Height];

            try
            {
                // FontFamily 构造对未安装字体抛 ArgumentException，避免 new Font 静默回退默认字体
                using var family = new FontFamily(fontFamily);
            }
            catch (ArgumentException)
            {
                throw new ArgumentException($"字体未安装或名称无效: {fontFamily}", nameof(fontFamily));
            }

            Bitmap = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
            Graphics = Graphics.FromImage(Bitmap);
            Graphics.Clear(Color.White);
            Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.None;
            Graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
            Graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            Font = new Font(fontFamily, fontSize,
                (bold ? FontStyle.Bold : FontStyle.Regular) |
                (italic ? FontStyle.Italic : FontStyle.Regular));
            Format = new StringFormat
            {
                Alignment = StringAlignment.Near,
                LineAlignment = StringAlignment.Near
            };
        }

        public void Dispose()
        {
            Format.Dispose();
            Font.Dispose();
            Graphics.Dispose();
            Bitmap.Dispose();
        }
    }
}
