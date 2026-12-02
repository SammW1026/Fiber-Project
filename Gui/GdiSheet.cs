using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace FiberBlueprint.Gui;

// ISheet that records drawing calls and replays them with GDI+.
// The editor uses it for the live preview and for PNG export, so the screen shows
// exactly what BlueprintRenderer puts in the PDF.
public class GdiSheet : ISheet
{
    readonly List<Action<Graphics>> ops = new();
    Color stroke = Color.Black, fill = Color.Black;
    float width = 1;
    float[]? dash;

    static readonly Dictionary<(float, bool), (Font font, float ascent)> Fonts = new();

    static Color C((double r, double g, double b) c) =>
        Color.FromArgb(To255(c.r), To255(c.g), To255(c.b));
    static int To255(double v) => (int)Math.Round(Math.Clamp(v, 0, 1) * 255);

    public void StrokeColor((double r, double g, double b) c) => stroke = C(c);
    public void FillColor((double r, double g, double b) c) => fill = C(c);
    public void LineWidth(double w) => width = (float)w;
    public void Dash(double on, double off) => dash = new[] { (float)on, (float)off };
    public void Solid() => dash = null;

    Pen MakePen(Color color, float w, float[]? d)
    {
        var pen = new Pen(color, w);
        // GDI+ dash lengths are multiples of the pen width; PDF dashes are in points.
        if (d != null) pen.DashPattern = d.Select(v => Math.Max(0.1f, v / w)).ToArray();
        return pen;
    }

    public void Line(double x1, double y1, double x2, double y2)
    {
        var (c, w, d) = (stroke, width, dash);
        ops.Add(g =>
        {
            using var pen = MakePen(c, w, d);
            g.DrawLine(pen, (float)x1, (float)y1, (float)x2, (float)y2);
        });
    }

    public void Rect(double x, double y, double w, double h, bool fill = false)
    {
        if (fill)
        {
            var c = this.fill;
            ops.Add(g =>
            {
                using var brush = new SolidBrush(c);
                g.FillRectangle(brush, (float)x, (float)y, (float)w, (float)h);
            });
        }
        else
        {
            var (c, pw, d) = (stroke, width, dash);
            ops.Add(g =>
            {
                using var pen = MakePen(c, pw, d);
                g.DrawRectangle(pen, (float)x, (float)y, (float)w, (float)h);
            });
        }
    }

    public void Text(double x, double y, string text, double size, bool bold = false)
    {
        var c = fill;
        var (font, ascent) = FontFor((float)size, bold);
        ops.Add(g =>
        {
            using var brush = new SolidBrush(c);
            // (x, y) is the baseline in PDF terms; GDI+ draws from the top of the text.
            g.DrawString(text, font, brush, (float)x, (float)(y - ascent), StringFormat.GenericTypographic);
        });
    }

    // Arial has the same metrics as the PDF's Helvetica. Unit = 1 "pixel" = 1 point here.
    static (Font, float) FontFor(float size, bool bold)
    {
        lock (Fonts)
        {
            if (!Fonts.TryGetValue((size, bold), out var f))
            {
                var style = bold ? FontStyle.Bold : FontStyle.Regular;
                var font = new Font("Arial", size, style, GraphicsUnit.Pixel);
                var fam = font.FontFamily;
                float ascent = size * fam.GetCellAscent(style) / fam.GetEmHeight(style);
                Fonts[(size, bold)] = f = (font, ascent);
            }
            return f;
        }
    }

    // Draws the sheet with its top-left corner at (x, y), scaled from points.
    public void Paint(Graphics g, float scale, float x = 0, float y = 0)
    {
        var state = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.TranslateTransform(x, y);
        g.ScaleTransform(scale, scale);
        g.FillRectangle(Brushes.White, 0, 0, (float)BlueprintRenderer.PageW, (float)BlueprintRenderer.PageH);
        foreach (var op in ops) op(g);
        g.Restore(state);
    }

    public void SavePng(string path, float scale = 2)
    {
        int w = (int)Math.Ceiling(BlueprintRenderer.PageW * scale);
        int h = (int)Math.Ceiling(BlueprintRenderer.PageH * scale);
        using var bmp = new Bitmap(w, h);
        using (var g = Graphics.FromImage(bmp)) Paint(g, scale);
        bmp.Save(path, ImageFormat.Png);
    }

    // Renders a whole network to on-screen sheets.
    public static (List<GdiSheet> sheets, List<SheetInfo> info) RenderAll(Network net, RenderOptions opts)
    {
        var sheets = new List<GdiSheet>();
        var info = BlueprintRenderer.Draw(net, opts, () => { var s = new GdiSheet(); sheets.Add(s); return s; });
        return (sheets, info);
    }
}
