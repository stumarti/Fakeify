using System.Drawing.Drawing2D;

namespace Fakeify.App;

/// <summary>
/// Toolbar button with an icon and three looks: Primary (filled), Secondary (tinted) and Quiet (text only until hovered).
/// Icons come from the Windows icon font (Segoe Fluent Icons on Windows 11, Segoe MDL2 Assets on Windows 10).
/// </summary>
internal sealed class ActionButton : Button
{
    public enum Look { Primary, Secondary, Quiet }

    private static readonly Color Accent = Color.FromArgb(124, 58, 237);
    private static readonly Color AccentDark = Color.FromArgb(91, 33, 182);
    private static readonly Color Tint = Color.FromArgb(241, 236, 254);
    private static readonly Color TintHover = Color.FromArgb(228, 219, 253);
    private static readonly Color TintBorder = Color.FromArgb(214, 200, 251);
    private static readonly Color QuietText = Color.FromArgb(70, 66, 92);

    private static readonly string? IconFontName = FindIconFont();
    private bool _hover, _pressed;
    private Font? _iconFont;

    public Look Style { get; }
    public string Glyph { get; }

    private Color? _dot;

    /// <summary>Optional status dot drawn after the text (e.g. green while the agent server runs).</summary>
    public Color? Dot
    {
        get => _dot;
        set { _dot = value; Width = GetPreferredSize(Size.Empty).Width; Invalidate(); }
    }

    public ActionButton(string text, string glyph, Look style)
    {
        Text = text;
        Glyph = glyph;
        Style = style;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Cursor = Cursors.Hand;
        AutoSize = false;
        Height = 36;
        Margin = new Padding(0, 0, 8, 0);
        UseMnemonic = false; // "&" is shown as is
        OnFontChanged(EventArgs.Empty);
    }

    protected override void OnFontChanged(EventArgs e)
    {
        _iconFont?.Dispose();
        _iconFont = IconFontName == null ? null : new Font(IconFontName, Font.SizeInPoints * 1.05f, FontStyle.Regular, GraphicsUnit.Point);
        base.OnFontChanged(e);
        Width = GetPreferredSize(Size.Empty).Width;
    }

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        Width = GetPreferredSize(Size.Empty).Width;
        Invalidate();
    }

    public override Size GetPreferredSize(Size proposedSize)
    {
        float s = DeviceDpi / 96f;
        using var f = TextFont();
        int text = TextRenderer.MeasureText(Text, f, Size.Empty, TextFormatFlags.NoPrefix).Width;
        int icon = _iconFont != null && Glyph.Length > 0 ? (int)(22 * s) : 0;
        int dot = Dot.HasValue ? (int)(14 * s) : 0;
        int pad = (int)((Style == Look.Quiet ? 10 : 16) * s);
        return new Size(pad * 2 + icon + text + dot, (int)(36 * s));
    }

    private Font TextFont() => new(Font, Style == Look.Primary ? FontStyle.Bold : FontStyle.Regular);

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = _pressed = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { _pressed = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _pressed = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Color.White);
        float s = DeviceDpi / 96f;
        var rect = new Rectangle(0, 0, Width - 1, Height - 1);

        Color back, fore, border;
        switch (Style)
        {
            case Look.Primary:
                back = _pressed ? AccentDark : _hover ? Color.FromArgb(109, 40, 217) : Accent;
                fore = Color.White;
                border = back;
                break;
            case Look.Secondary:
                back = _pressed ? TintBorder : _hover ? TintHover : Tint;
                fore = AccentDark;
                border = TintBorder;
                break;
            default:
                back = _pressed ? TintHover : _hover ? Tint : Parent?.BackColor ?? Color.White;
                fore = _hover ? AccentDark : QuietText;
                border = back;
                break;
        }
        if (!Enabled) { back = Color.FromArgb(240, 239, 244); fore = Color.FromArgb(160, 158, 172); border = back; }

        using (var path = AggressivenessButton.Rounded(rect, (int)(8 * s)))
        {
            using var b = new SolidBrush(back);
            g.FillPath(b, path);
            using var p = new Pen(border);
            g.DrawPath(p, path);
        }
        if (Focused && ShowFocusCues)
        {
            using var ring = new Pen(Color.FromArgb(160, Accent), 2);
            using var path = AggressivenessButton.Rounded(new Rectangle(1, 1, Width - 3, Height - 3), (int)(7 * s));
            g.DrawPath(ring, path);
        }

        var size = GetPreferredSize(Size.Empty);
        int x = (Width - size.Width) / 2 + (int)((Style == Look.Quiet ? 10 : 16) * s);
        if (_iconFont != null && Glyph.Length > 0)
        {
            var gsz = TextRenderer.MeasureText(g, Glyph, _iconFont, Size.Empty, TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, Glyph, _iconFont, new Point(x, (Height - gsz.Height) / 2 + 1), fore, TextFormatFlags.NoPadding);
            x += (int)(22 * s);
        }
        using var f = TextFont();
        var tsz = TextRenderer.MeasureText(Text, f, Size.Empty, TextFormatFlags.NoPrefix);
        TextRenderer.DrawText(g, Text, f, new Point(x, (Height - tsz.Height) / 2), fore, TextFormatFlags.NoPrefix);
        if (Dot is Color dot)
        {
            int d = (int)(8 * s);
            using var db = new SolidBrush(dot);
            g.FillEllipse(db, x + tsz.Width + (int)(2 * s), (Height - d) / 2, d, d);
        }
    }

    private static string? FindIconFont()
    {
        var installed = FontFamily.Families.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var name in new[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" })
            if (installed.Contains(name)) return name;
        return null;
    }

    // Glyphs shared by Segoe Fluent Icons and Segoe MDL2 Assets.
    public const string GlyphPaste = "";
    public const string GlyphRefresh = "";
    public const string GlyphCopy = "";
    public const string GlyphClear = "";
    public const string GlyphServer = "";
    public const string GlyphHelp = "";
    public const string GlyphOpen = "\uE8E5";
    public const string GlyphSave = "\uE74E";
    public const string GlyphDocument = "\uE8A5";
    public const string GlyphInfo = "";
}
