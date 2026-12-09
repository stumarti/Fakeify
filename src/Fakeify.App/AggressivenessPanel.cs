using System.Drawing.Drawing2D;
using Fakeify.Core;

namespace Fakeify.App;

/// <summary>Colours for the five levels, from calm green to hot red.</summary>
internal static class LevelColors
{
    public static readonly Color[] All =
    {
        Color.FromArgb(34, 197, 94),   // Light
        Color.FromArgb(132, 204, 22),  // Gentle
        Color.FromArgb(234, 179, 8),   // Balanced
        Color.FromArgb(249, 115, 22),  // Aggressive
        Color.FromArgb(239, 68, 68),   // Maximum
    };

    public static Color For(int level) => All[Math.Clamp(level, 1, 5) - 1];

    public static readonly Color Empty = Color.FromArgb(226, 224, 236);
    public static readonly Color Text = Color.FromArgb(30, 27, 46);
    public static readonly Color Muted = Color.FromArgb(100, 98, 115);
    public static readonly Color Accent = Color.FromArgb(124, 58, 237);
}

/// <summary>The toolbar button: five heat bars + level name + ▾. Opens the aggressiveness panel.</summary>
internal sealed class AggressivenessButton : Control
{
    private bool _hover;
    private int? _level = Aggressiveness.Default;

    public int? Level { get => _level; set { _level = value; Invalidate(); } }

    public AggressivenessButton()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        Cursor = Cursors.Hand;
        Size = new Size(150, 26);
        TabStop = true;
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Enter or Keys.Space or Keys.Down) { OnClick(EventArgs.Empty); e.Handled = true; }
        base.OnKeyDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using (var path = Rounded(rect, 6))
        {
            using var fill = new SolidBrush(_hover ? Color.FromArgb(243, 240, 255) : Color.White);
            g.FillPath(fill, path);
            using var border = new Pen(Focused ? LevelColors.Accent : Color.FromArgb(210, 206, 226));
            g.DrawPath(border, path);
        }

        float scale = DeviceDpi / 96f;
        int x = (int)(9 * scale);
        int barW = (int)(7 * scale), barH = (int)(12 * scale), gap = (int)(3 * scale);
        int y = (Height - barH) / 2;
        for (int i = 1; i <= 5; i++)
        {
            bool filled = _level.HasValue && i <= _level.Value;
            var color = _level.HasValue ? (filled ? LevelColors.For(i) : LevelColors.Empty) : (i <= 3 ? Color.FromArgb(167, 139, 250) : LevelColors.Empty);
            using var b = new SolidBrush(color);
            using var bar = Rounded(new Rectangle(x, y + (int)((5 - i) * 1.2 * scale), barW, barH - (int)((5 - i) * 1.2 * scale)), 2);
            g.FillPath(b, bar);
            x += barW + gap;
        }

        string name = _level.HasValue ? Aggressiveness.Levels[_level.Value - 1].Name : "Custom";
        x += (int)(6 * scale);
        using var bold = new Font(Font, FontStyle.Bold);
        TextRenderer.DrawText(g, name, bold, new Point(x, (Height - bold.Height) / 2), LevelColors.Text);
        TextRenderer.DrawText(g, "▾", Font, new Point(Width - (int)(18 * scale), (Height - Font.Height) / 2), LevelColors.Muted);
    }

    internal static GraphicsPath Rounded(Rectangle r, int radius)
    {
        var p = new GraphicsPath();
        int d = Math.Max(1, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}

/// <summary>Five stops on a line, Light → Maximum. Click, drag or use the arrow keys.</summary>
internal sealed class LevelPicker : Control
{
    private int? _level = Aggressiveness.Default;
    private bool _dragging;

    public event EventHandler? LevelChanged;

    public int? Level
    {
        get => _level;
        set { if (_level != value) { _level = value; Invalidate(); } }
    }

    public LevelPicker()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        Height = 62;
        Cursor = Cursors.Hand;
        TabStop = true;
    }

    private float Pad => 34 * DeviceDpi / 96f;
    private float StopX(int level) => Pad + (Width - 2 * Pad) * (level - 1) / 4f;
    private float LineY => 20 * DeviceDpi / 96f;

    private int LevelAt(int x) => Math.Clamp((int)Math.Round((x - Pad) / ((Width - 2 * Pad) / 4f)) + 1, 1, 5);

    private void Pick(int level)
    {
        if (_level == level) return;
        _level = level;
        Invalidate();
        LevelChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnMouseDown(MouseEventArgs e) { Focus(); _dragging = true; Pick(LevelAt(e.X)); base.OnMouseDown(e); }
    protected override void OnMouseMove(MouseEventArgs e) { if (_dragging) Pick(LevelAt(e.X)); base.OnMouseMove(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _dragging = false; base.OnMouseUp(e); }

    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Left or Keys.Right or Keys.Home or Keys.End || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        int current = _level ?? Aggressiveness.Default;
        if (e.KeyCode == Keys.Left) Pick(Math.Max(1, current - 1));
        else if (e.KeyCode == Keys.Right) Pick(Math.Min(5, current + 1));
        else if (e.KeyCode == Keys.Home) Pick(1);
        else if (e.KeyCode == Keys.End) Pick(5);
        base.OnKeyDown(e);
    }

    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float s = DeviceDpi / 96f;
        float y = LineY;

        // Track: grey, then coloured up to the selected level.
        using (var track = new Pen(LevelColors.Empty, 4 * s) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawLine(track, StopX(1), y, StopX(5), y);
        if (_level is int lv && lv > 1)
        {
            using var grad = new LinearGradientBrush(new PointF(StopX(1), y), new PointF(StopX(5), y), LevelColors.For(1), LevelColors.For(5));
            var blend = new ColorBlend { Colors = LevelColors.All, Positions = new[] { 0f, .25f, .5f, .75f, 1f } };
            grad.InterpolationColors = blend;
            using var active = new Pen(grad, 4 * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLine(active, StopX(1), y, StopX(lv), y);
        }

        for (int i = 1; i <= 5; i++)
        {
            float x = StopX(i);
            bool selected = _level == i;
            bool reached = _level.HasValue && i <= _level.Value;
            float r = (selected ? 9 : 6) * s;
            using (var fill = new SolidBrush(reached ? LevelColors.For(i) : Color.White))
                g.FillEllipse(fill, x - r, y - r, 2 * r, 2 * r);
            using (var ring = new Pen(reached ? LevelColors.For(i) : Color.FromArgb(200, 196, 214), selected ? 3 * s : 1.5f * s))
                g.DrawEllipse(ring, x - r, y - r, 2 * r, 2 * r);
            if (selected)
            {
                using var halo = new Pen(Color.FromArgb(70, LevelColors.For(i)), 4 * s);
                g.DrawEllipse(halo, x - r - 3 * s, y - r - 3 * s, 2 * r + 6 * s, 2 * r + 6 * s);
            }

            string label = Aggressiveness.Levels[i - 1].Name;
            using var f = new Font(Font, selected ? FontStyle.Bold : FontStyle.Regular);
            var size = TextRenderer.MeasureText(label, f);
            TextRenderer.DrawText(g, label, f, new Point((int)(x - size.Width / 2f), (int)(y + 16 * s)), selected ? LevelColors.Text : LevelColors.Muted);
        }

        if (Focused) ControlPaint.DrawFocusRectangle(g, new Rectangle(2, 2, Width - 4, Height - 4));
    }
}

/// <summary>An on/off pill switch.</summary>
internal sealed class ToggleSwitch : CheckBox
{
    public ToggleSwitch()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        Size = new Size(36, 20);
        Cursor = Cursors.Hand;
        Text = "";
    }

    public Color OnColor { get; set; } = LevelColors.Accent;

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Color.White);
        var r = new Rectangle(1, 1, Width - 3, Height - 3);
        using (var path = AggressivenessButton.Rounded(r, r.Height / 2))
        using (var b = new SolidBrush(Checked ? OnColor : Color.FromArgb(203, 200, 216)))
            g.FillPath(b, path);
        int d = r.Height - 4;
        int x = Checked ? r.Right - d - 2 : r.X + 2;
        using (var knob = new SolidBrush(Color.White)) g.FillEllipse(knob, x, r.Y + 2, d, d);
        if (Focused) using (var pen = new Pen(Color.FromArgb(120, OnColor), 2)) g.DrawPath(pen, AggressivenessButton.Rounded(new Rectangle(0, 0, Width - 1, Height - 1), Height / 2));
    }
}

/// <summary>A small before/after sample, with the changed values highlighted.</summary>
internal sealed class PreviewBox : Control
{
    private string _real = "", _fake = "";
    private IReadOnlyList<Fakeify.Core.TextSpan> _realSpans = Array.Empty<Fakeify.Core.TextSpan>(), _fakeSpans = Array.Empty<Fakeify.Core.TextSpan>();
    private readonly Font _mono;

    public PreviewBox()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        string mono = FontFamily.Families.Any(f => f.Name == "Cascadia Mono") ? "Cascadia Mono" : "Consolas";
        _mono = new Font(mono, 8.5F);
    }

    public void Show(string real, string fake)
    {
        _real = real.Replace("\r\n", "\n");
        _fake = fake.Replace("\r\n", "\n");
        (_realSpans, _fakeSpans) = Fakeify.Core.ChangeDiff.Compute(_real, _fake);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Color.White);
        using (var path = AggressivenessButton.Rounded(new Rectangle(0, 0, Width - 1, Height - 1), 8))
        {
            using var back = new SolidBrush(Color.FromArgb(248, 247, 252));
            g.FillPath(back, path);
            using var border = new Pen(Color.FromArgb(230, 227, 240));
            g.DrawPath(border, path);
        }
        float s = DeviceDpi / 96f;
        int pad = (int)(12 * s);
        int y = (int)(8 * s);
        using var small = new Font(Font.FontFamily, 7.5F, FontStyle.Bold);
        int half = (Height - (int)(4 * s)) / 2;
        Block("REAL", _real, _realSpans, Color.FromArgb(255, 214, 214), pad, y);
        Block("FAKE", _fake, _fakeSpans, Color.FromArgb(196, 241, 210), pad, y + half);

        void Block(string label, string text, IReadOnlyList<Fakeify.Core.TextSpan> spans, Color highlight, int x, int top)
        {
            TextRenderer.DrawText(g, label, small, new Point(x - 2, top), LevelColors.Muted);
            const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
            int lineH = _mono.Height + (int)(3 * s);
            int ly = top + (int)(18 * s);
            int offset = 0;
            using var hb = new SolidBrush(highlight);
            int Measure(string t) => t.Length == 0 ? 0 : TextRenderer.MeasureText(g, t, _mono, new Size(int.MaxValue, lineH), flags).Width;
            foreach (var line in text.Split('\n'))
            {
                foreach (var sp in spans)
                {
                    int a = Math.Max(sp.Start, offset) - offset, b = Math.Min(sp.End, offset + line.Length) - offset;
                    if (b > a)
                    {
                        // Measure the real text up to each end so the highlight sits exactly behind the value.
                        int x1 = x + Measure(line[..a]), x2 = x + Measure(line[..b]);
                        g.FillRectangle(hb, x1, ly, x2 - x1, _mono.Height + (int)(1 * s));
                    }
                }
                var clip = new Rectangle(x, ly, Width - x - pad / 2, lineH);
                TextRenderer.DrawText(g, line, _mono, clip, LevelColors.Text, flags | TextFormatFlags.EndEllipsis);
                ly += lineH;
                offset += line.Length + 1;
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _mono.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>
/// The aggressiveness drop-down. Left: level picker, what the level does and a live preview.
/// Right: the switches, grouped under the level that turns them on.
/// </summary>
internal sealed class AggressivenessPanel : UserControl
{
    // One-line versions of the switch descriptions (the full text is in the tooltip).
    private static readonly Dictionary<string, string> Short = new()
    {
        ["replaceEnums"] = "active → pending, high → low",
        ["replaceBooleans"] = "true / false, yes / no get random values",
        ["replaceSmallNumbers"] = "0/1 flags and counts up to 10 change too",
        ["differentEveryTime"] = "Repeated values no longer match each other",
        ["replaceAllWords"] = "Sentences lose their wording, not just names",
        ["replaceCodePrefixes"] = "ORD-2024-0017 → XKR-5127-5172",
        ["replaceUrlShape"] = "/api/v2/users → /maple/q7/lunar",
        ["datesAnywhere"] = "Any date 1970–2035, not just ±2 years",
        ["fakeDataKeys"] = "{\"sarah@corp.com\": …} keys are faked too",
        ["renameAllKeys"] = "first_name → maple_river, headers too",
    };

    private const string SampleJson = """
        {
          "name": "Sarah Connor",
          "status": "active",
          "vip": true,
          "items": 2,
          "order": "ORD-2024-0017",
          "greeting": "Thanks Sarah, see you on Monday"
        }
        """;

    private readonly LevelPicker _picker;
    private readonly Label _levelName;
    private readonly Label _description;
    private readonly PreviewBox _preview;
    private readonly List<(FakeSwitch sw, ToggleSwitch toggle)> _toggles = new();
    private bool _updating;

    /// <summary>The current switches. Changes are made in place.</summary>
    public FakeOptions Options { get; }

    public event EventHandler? OptionsChanged;

    public AggressivenessPanel(FakeOptions options)
    {
        Options = options;
        BackColor = Color.White;
        Font = new Font("Segoe UI", 9.75F);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96F, 96F);

        const int left = 20, leftW = 340, right = 392, rightW = 350;
        Width = right + rightW + 18;

        // ── Left column ────────────────────────────────────────
        var title = new Label { Text = "How aggressive?", AutoSize = true, Font = new Font(Font.FontFamily, 12.5F, FontStyle.Bold), ForeColor = LevelColors.Text, Location = new Point(left, 16) };
        var hint = new Label
        {
            Text = "Pick a level, or flip any switch on the right to make your own mix.",
            AutoSize = false, Size = new Size(leftW, 36), ForeColor = LevelColors.Muted, Location = new Point(left, 44), Font = new Font(Font.FontFamily, 8.75F),
        };
        _picker = new LevelPicker { Location = new Point(left - 12, 80), Width = leftW + 24 };
        _picker.LevelChanged += (_, _) =>
        {
            if (_picker.Level is int l) { Aggressiveness.Apply(Options, l); Changed(); }
        };
        _levelName = new Label { AutoSize = true, Location = new Point(left, 148), Font = new Font(Font.FontFamily, 10.5F, FontStyle.Bold) };
        _description = new Label { AutoSize = false, Size = new Size(leftW, 64), Location = new Point(left, 172), ForeColor = Color.FromArgb(60, 58, 74) };
        var previewLabel = new Label { Text = "Preview", AutoSize = true, Location = new Point(left, 244), Font = new Font(Font, FontStyle.Bold), ForeColor = LevelColors.Text };
        _preview = new PreviewBox { Location = new Point(left, 268), Size = new Size(leftW, 266), Font = Font };
        Controls.AddRange(new Control[] { title, hint, _picker, _levelName, _description, previewLabel, _preview });

        // ── Right column: switches by level ────────────────────
        var tips = new ToolTip { AutoPopDelay = 20000, InitialDelay = 400 };
        var divider = new Panel { BackColor = Color.FromArgb(236, 234, 244), Location = new Point(right - 18, 18), Size = new Size(1, 540) };
        Controls.Add(divider);
        int y = 16;
        for (int level = 2; level <= 5; level++)
        {
            var group = Aggressiveness.Switches.Where(sw => Enumerable.Range(1, 5).First(n => Aggressiveness.IsOnAt(sw.Id, n)) == level).ToList();
            if (group.Count == 0) continue;
            var dot = new Panel { Location = new Point(right, y + 7), Size = new Size(9, 9), BackColor = LevelColors.For(level) };
            dot.Paint += (_, e) =>
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                e.Graphics.Clear(Color.White);
                using var b = new SolidBrush(((Panel)dot).Tag is Color c ? c : Color.Gray);
                e.Graphics.FillEllipse(b, 0, 0, dot.Width - 1, dot.Height - 1);
            };
            dot.Tag = LevelColors.For(level);
            dot.BackColor = Color.White;
            var header = new Label
            {
                Text = Aggressiveness.Levels[level - 1].Name.ToUpperInvariant() + (level == 5 ? "" : "  and above"),
                AutoSize = true, Location = new Point(right + 16, y + 2), Font = new Font(Font.FontFamily, 8F, FontStyle.Bold), ForeColor = LevelColors.Muted,
            };
            Controls.AddRange(new Control[] { dot, header });
            y += 26;

            foreach (var sw in group)
            {
                var toggle = new ToggleSwitch { Location = new Point(right, y + 4), OnColor = LevelColors.For(level) };
                var label = new Label { Text = sw.Label, AutoSize = true, Location = new Point(right + 46, y), ForeColor = LevelColors.Text, Cursor = Cursors.Hand };
                var desc = new Label
                {
                    Text = Short.TryGetValue(sw.Id, out var sh) ? sh : sw.Description,
                    AutoSize = false, Size = new Size(rightW - 46, 17), Location = new Point(right + 46, y + 19),
                    ForeColor = LevelColors.Muted, Font = new Font(Font.FontFamily, 8.25F), Cursor = Cursors.Hand, AutoEllipsis = true,
                };
                foreach (var c in new Control[] { toggle, label, desc }) tips.SetToolTip(c, sw.Description);
                toggle.CheckedChanged += (_, _) =>
                {
                    if (_updating) return;
                    sw.Set(Options, toggle.Checked);
                    Changed();
                };
                label.Click += (_, _) => toggle.Checked = !toggle.Checked;
                desc.Click += (_, _) => toggle.Checked = !toggle.Checked;
                Controls.AddRange(new Control[] { toggle, label, desc });
                _toggles.Add((sw, toggle));
                y += 40;
            }
            y += 6;
        }

        int bottom = Math.Max(y, 262 + 272 + 8);
        var reset = new LinkLabel { Text = "Reset to Balanced", AutoSize = true, Location = new Point(left, bottom + 4), LinkColor = LevelColors.Accent };
        reset.LinkClicked += (_, _) => { Aggressiveness.Apply(Options, Aggressiveness.Default); Changed(); };
        var close = new Label { Text = "Esc closes · your choice is remembered", AutoSize = true, Location = new Point(right, bottom + 4), ForeColor = LevelColors.Muted, Font = new Font(Font.FontFamily, 8.25F) };
        Controls.AddRange(new Control[] { reset, close });
        divider.Height = bottom - 18;
        Height = bottom + 32;
        Sync();
    }

    private void Changed()
    {
        Sync();
        OptionsChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Sync()
    {
        _updating = true;
        try
        {
            int? level = Aggressiveness.LevelOf(Options);
            _picker.Level = level;
            _levelName.Text = level is int l ? $"{l} · {Aggressiveness.Levels[l - 1].Name}" : "Custom mix";
            _levelName.ForeColor = level is int l2 ? LevelColors.For(l2) : LevelColors.Accent;
            _description.Text = level is int l3
                ? Aggressiveness.Levels[l3 - 1].Description
                : "Your own mix of the switches on the right. Pick a level to go back to a preset.";
            foreach (var (sw, toggle) in _toggles) toggle.Checked = sw.Get(Options);
            UpdatePreview();
        }
        finally { _updating = false; }
    }

    private void UpdatePreview()
    {
        string real = Inner(SampleJson);
        string fake = real;
        // Pick a seed where every switched-on change actually shows (a random true can stay true).
        for (int seed = 1; seed <= 40; seed++)
        {
            var o = new FakeOptions { Seed = seed };
            foreach (var sw in Aggressiveness.Switches) sw.Set(o, sw.Get(Options));
            try { fake = Inner(FakeEngine.Fakeify(SampleJson, DataFormat.Json, o).Output); }
            catch { fake = real; break; }
            bool flagsOk = !o.ReplaceBooleans || !fake.Contains(": true");
            bool numbersOk = !o.ReplaceSmallNumbers || !fake.Contains(": 2,");
            bool enumsOk = !o.ReplaceEnums || !fake.Contains("\"active\"");
            if (flagsOk && numbersOk && enumsOk) break;
        }
        _preview.Show(real, fake);

        static string Inner(string json)
        {
            var lines = json.Replace("\r\n", "\n").Split('\n').Where(l => l.Trim() is not ("{" or "}" or "")).Select(l => l.Trim());
            return string.Join("\n", lines);
        }
    }
}
