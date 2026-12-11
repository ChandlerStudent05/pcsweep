using System.Drawing.Drawing2D;

namespace PCSweep;

/// A sunburst "wheel": inner ring = children of the current folder, outer rings = their contents.
public sealed class Sunburst : Control
{
    public static readonly Color[] Palette =
    {
        ColorTranslator.FromHtml("#2a78d6"), ColorTranslator.FromHtml("#eb6834"), ColorTranslator.FromHtml("#1baf7a"),
        ColorTranslator.FromHtml("#eda100"), ColorTranslator.FromHtml("#e87ba4"), ColorTranslator.FromHtml("#008300"),
        ColorTranslator.FromHtml("#6250d6"), ColorTranslator.FromHtml("#e34948"),
    };
    public static readonly Color OtherColor = ColorTranslator.FromHtml("#a8a7a2");
    public static readonly Color FreeColor = ColorTranslator.FromHtml("#e4e3df");
    public static readonly Color UnscannedColor = ColorTranslator.FromHtml("#7d7c77");
    public static readonly Color Surface = ColorTranslator.FromHtml("#fcfcfb");
    public static readonly Color TextPrimary = ColorTranslator.FromHtml("#0b0b0b");
    public static readonly Color TextSecondary = ColorTranslator.FromHtml("#52514e");

    public int Rings = 3;
    Node? _current;
    Node? _hover;
    readonly List<(Node node, int ring, float start, float sweep, Color color)> _arcs = new();
    readonly ToolTip _tip = new() { InitialDelay = 150, ReshowDelay = 50 };

    public event Action<Node>? DrillRequested;
    public event Action? UpRequested;
    public event Action<Node, Point>? ContextRequested;

    public Sunburst()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Surface;
        Font = new Font("Segoe UI", 9f);
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Node? Current
    {
        get => _current;
        set { _current = value; _hover = null; Invalidate(); }
    }

    public static long Total(Node n) => n.Children?.Sum(c => c.Size) ?? n.Size;

    /// Colour for a direct child of the current node (shared with the legend).
    public static Color ColorFor(Node child, int index) => child.Kind switch
    {
        NodeKind.FreeSpace => FreeColor,
        NodeKind.Unscanned => UnscannedColor,
        _ => index < Palette.Length ? Palette[index] : OtherColor
    };

    public static IEnumerable<(Node node, Color color)> ChildColors(Node current)
    {
        if (current.Children == null) yield break;
        int idx = 0;
        foreach (var ch in current.Children)
        {
            bool synthetic = ch.Kind is NodeKind.FreeSpace or NodeKind.Unscanned;
            yield return (ch, ColorFor(ch, synthetic ? 99 : idx));
            if (!synthetic) idx++;
        }
    }

    static Color Tint(Color c, float amt) => Color.FromArgb(
        (int)(c.R + (255 - c.R) * amt), (int)(c.G + (255 - c.G) * amt), (int)(c.B + (255 - c.B) * amt));

    (PointF center, float inner, float ringW) Geometry()
    {
        float size = Math.Min(Width, Height) - 20;
        float inner = size * 0.17f;
        float ringW = (size / 2 - inner) / Rings;
        return (new PointF(Width / 2f, Height / 2f), inner, ringW);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        g.Clear(Surface);
        _arcs.Clear();
        if (_current == null)
        {
            TextRenderer.DrawText(g, "Choose a drive or folder and press Scan", Font, ClientRectangle, TextSecondary,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        var (c, inner, ringW) = Geometry();
        long total = Total(_current);
        if (total <= 0) return;

        float start = -90;
        foreach (var (ch, col) in ChildColors(_current))
        {
            float sweep = (float)(360.0 * ch.Size / total);
            LayoutArc(ch, 0, start, sweep, col);
            start += sweep;
        }

        using var gapPen = new Pen(Surface, 2f);
        foreach (var a in _arcs)
        {
            if (a.sweep < 0.25f) continue;
            float r0 = inner + a.ring * ringW, r1 = r0 + ringW;
            using var path = Arc(c, r0, r1, a.start, a.sweep);
            var col = a.node == _hover ? Color.FromArgb(Math.Max(0, a.color.R - 35), Math.Max(0, a.color.G - 35), Math.Max(0, a.color.B - 35)) : a.color;
            using var b = new SolidBrush(col);
            g.FillPath(b, path);
            g.DrawPath(gapPen, path);
        }

        // Percent labels on the inner ring
        using var labelFont = new Font("Segoe UI Semibold", 9f);
        foreach (var a in _arcs.Where(a => a.ring == 0 && a.sweep >= 14))
        {
            double mid = (a.start + a.sweep / 2) * Math.PI / 180;
            float r = inner + ringW * 0.5f;
            var p = new PointF(c.X + (float)Math.Cos(mid) * r, c.Y + (float)Math.Sin(mid) * r);
            string s = $"{100.0 * a.node.Size / total:0.#}%";
            var sz = TextRenderer.MeasureText(s, labelFont);
            var rect = new Rectangle((int)(p.X - sz.Width / 2), (int)(p.Y - sz.Height / 2), sz.Width, sz.Height);
            var bg = Luma(a.color) > 0.6 ? TextPrimary : Color.White;
            TextRenderer.DrawText(g, s, labelFont, rect, bg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        // Centre: current folder name + size
        var centerRect = new RectangleF(c.X - inner + 6, c.Y - inner + 6, (inner - 6) * 2, (inner - 6) * 2);
        using (var cb = new SolidBrush(_hover == null ? Color.FromArgb(244, 244, 241) : Color.FromArgb(244, 244, 241)))
            g.FillEllipse(cb, c.X - inner + 2, c.Y - inner + 2, (inner - 2) * 2, (inner - 2) * 2);
        string title = _current.Parent == null ? (Path.GetFileName(_current.FullPath.TrimEnd((char)92)) is { Length: > 0 } fn ? fn : _current.FullPath) : _current.Name;
        using var titleFont = new Font("Segoe UI Semibold", 10f);
        using var bigFont = new Font("Segoe UI", 15f, FontStyle.Bold);
        var tr = Rectangle.Round(centerRect);
        int h = tr.Height / 3;
        TextRenderer.DrawText(g, Ellipsize(title, 22), titleFont, new Rectangle(tr.X, tr.Y, tr.Width, h), TextSecondary, TextFormatFlags.HorizontalCenter | TextFormatFlags.Bottom | TextFormatFlags.EndEllipsis);
        TextRenderer.DrawText(g, Fmt.Size(_current.Size), bigFont, new Rectangle(tr.X, tr.Y + h, tr.Width, h), TextPrimary, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        if (_current.Parent != null)
            TextRenderer.DrawText(g, "click to go up", Font, new Rectangle(tr.X, tr.Y + 2 * h, tr.Width, h / 2 + 4), TextSecondary, TextFormatFlags.HorizontalCenter | TextFormatFlags.Top);
    }

    static string Ellipsize(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
    static double Luma(Color c) => (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255;

    void LayoutArc(Node n, int ring, float start, float sweep, Color col)
    {
        if (sweep < 0.25f) return;
        _arcs.Add((n, ring, start, sweep, col));
        if (ring + 1 >= Rings || n.Children == null || !n.IsDir || n.Size <= 0) return;
        float s = start;
        foreach (var ch in n.Children)
        {
            float sw = (float)((double)sweep * ch.Size / n.Size);
            if (sw < 0.25f) break; // sorted descending, rest are smaller
            LayoutArc(ch, ring + 1, s, sw, Tint(col, ch.Kind == NodeKind.SmallFiles ? 0.65f : 0.3f + 0.12f * ring));
            s += sw;
        }
    }

    static GraphicsPath Arc(PointF c, float r0, float r1, float start, float sweep)
    {
        var p = new GraphicsPath();
        if (sweep >= 359.99f)
        {
            p.AddEllipse(c.X - r1, c.Y - r1, r1 * 2, r1 * 2);
            p.AddEllipse(c.X - r0, c.Y - r0, r0 * 2, r0 * 2);
            return p;
        }
        p.AddArc(c.X - r1, c.Y - r1, r1 * 2, r1 * 2, start, sweep);
        p.AddArc(c.X - r0, c.Y - r0, r0 * 2, r0 * 2, start + sweep, -sweep);
        p.CloseFigure();
        return p;
    }

    Node? HitTest(Point pt, out bool center)
    {
        center = false;
        if (_current == null) return null;
        var (c, inner, ringW) = Geometry();
        float dx = pt.X - c.X, dy = pt.Y - c.Y;
        double r = Math.Sqrt(dx * dx + dy * dy);
        if (r < inner) { center = true; return null; }
        int ring = (int)((r - inner) / ringW);
        double ang = Math.Atan2(dy, dx) * 180 / Math.PI;
        foreach (var a in _arcs)
        {
            if (a.ring != ring) continue;
            double rel = ((ang - a.start) % 360 + 360) % 360;
            if (rel <= a.sweep) return a.node;
        }
        return null;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var n = HitTest(e.Location, out bool center);
        Cursor = (n != null && n.IsDir && n.Children != null) || (center && _current?.Parent != null) ? Cursors.Hand : Cursors.Default;
        if (n == _hover) return;
        _hover = n;
        Invalidate();
        if (n == null) { _tip.Hide(this); return; }
        long total = Total(_current!);
        var parentShare = n.Parent != null && n.Parent != _current && n.Parent.Size > 0 ? $"  ({100.0 * n.Size / n.Parent.Size:0.#}% of {n.Parent.Name})" : "";
        string where = n.Kind switch
        {
            NodeKind.FreeSpace => "Free space on drive",
            NodeKind.Unscanned => "Space used by Windows files this app can't read without admin (page file, restore points, etc.)",
            NodeKind.SmallFiles => $"{n.Name} in {n.FullPath}",
            _ => n.FullPath
        };
        _tip.Show($"{where}\n{Fmt.Size(n.Size)} — {100.0 * n.Size / total:0.#}% of this view{parentShare}", this, e.X + 16, e.Y + 16);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = null; _tip.Hide(this); Invalidate();
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        var n = HitTest(e.Location, out bool center);
        if (e.Button == MouseButtons.Left)
        {
            if (center) UpRequested?.Invoke();
            else if (n != null && n.IsDir && n.Children != null) DrillRequested?.Invoke(n);
        }
        else if (e.Button == MouseButtons.Right && n != null && n.IsReal)
            ContextRequested?.Invoke(n, e.Location);
    }
}
