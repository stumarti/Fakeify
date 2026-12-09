using System.Text.RegularExpressions;
using Fakeify.Core;

namespace Fakeify.App;

public sealed class MainForm : Form
{
    private static readonly Color Accent = Color.FromArgb(124, 58, 237);
    private static readonly Color AccentDark = Color.FromArgb(91, 33, 182);
    private static readonly Color Surface = Color.FromArgb(248, 247, 252);
    private static readonly Color Border = Color.FromArgb(226, 224, 236);
    private static readonly Color Muted = Color.FromArgb(100, 98, 115);

    private readonly TextBox _input;
    private readonly TextBox _output;
    private readonly ComboBox _format;
    private readonly CheckBox _consistent;
    private readonly CheckBox _autoCopy;
    private readonly ToolStripStatusLabel _status;
    private readonly ToolStripStatusLabel _detected;
    private readonly ToolTip _tips = new();
    private readonly List<DataFormat> _formats = FakeEngine.DisplayNames.Keys.ToList();

    public MainForm()
    {
        Text = "Fakeify — real data in, fake data out";
        Icon = LoadIcon();
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96F, 96F);
        Size = new Size(1180, 720);
        MinimumSize = new Size(760, 420);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Surface;
        Font = new Font("Segoe UI", 9.75F);
        KeyPreview = true;

        var mono = PickMonoFont();

        // ── Toolbar ───────────────────────────────────────────────
        var toolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(10, 10, 10, 6),
            WrapContents = true,
            BackColor = Color.White,
        };

        var pasteFake = MakeButton("Paste && Fakeify", primary: true);
        pasteFake.Click += (_, _) => PasteAndFakeify();
        _tips.SetToolTip(pasteFake, "Paste from the clipboard, fakeify it and copy the result (Ctrl+Shift+V)");

        var fake = MakeButton("Fakeify");
        fake.Click += (_, _) => RunFakeify();
        _tips.SetToolTip(fake, "Fakeify the input again — new random values each time (Ctrl+Enter)");

        var copy = MakeButton("Copy result");
        copy.Click += (_, _) => CopyOutput(showStatus: true);
        _tips.SetToolTip(copy, "Copy the fake data to the clipboard (Ctrl+Shift+C)");

        var clear = MakeButton("Clear");
        clear.Click += (_, _) => { _input!.Clear(); _output!.Clear(); SetStatus("Cleared."); _detected!.Text = ""; };

        var fmtLabel = new Label { Text = "Format", AutoSize = true, ForeColor = Muted, Margin = new Padding(16, 9, 4, 0) };
        _format = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 230, Margin = new Padding(0, 5, 8, 0), FlatStyle = FlatStyle.System };
        foreach (var f in _formats) _format.Items.Add(FakeEngine.DisplayNames[f]);
        _format.SelectedIndex = 0;
        _format.SelectedIndexChanged += (_, _) => { if (_input!.TextLength > 0) RunFakeify(); };

        _consistent = new CheckBox { Text = "Consistent values", Checked = true, AutoSize = true, Margin = new Padding(8, 8, 4, 0) };
        _tips.SetToolTip(_consistent, "The same real value always becomes the same fake value, so IDs and emails still match across rows.");
        _consistent.CheckedChanged += (_, _) => { if (_input!.TextLength > 0) RunFakeify(); };

        _autoCopy = new CheckBox { Text = "Auto-copy result", Checked = true, AutoSize = true, Margin = new Padding(8, 8, 4, 0) };
        _tips.SetToolTip(_autoCopy, "Put the fake data on the clipboard as soon as it is generated.");

        toolbar.Controls.AddRange(new Control[] { pasteFake, fake, copy, clear, fmtLabel, _format, _consistent, _autoCopy });

        var toolbarLine = new Panel { Dock = DockStyle.Top, Height = 1, BackColor = Border };

        // ── Editors ───────────────────────────────────────────────
        _input = MakeEditor(mono, readOnly: false);
        _input.TextChanged += (_, _) => UpdateCounts();
        _output = MakeEditor(mono, readOnly: true);

        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Vertical,
            SplitterWidth = 8,
            BackColor = Surface,
            Padding = new Padding(10, 8, 10, 8),
        };
        split.Panel1.Controls.Add(WrapEditor(_input, "REAL DATA", "Paste JSON, CSV, XML, YAML, SQL, HTML, logs… or drop a file here"));
        split.Panel2.Controls.Add(WrapEditor(_output, "FAKE DATA", "Same structure and types — safe to share with AI agents"));
        Load += (_, _) => split.SplitterDistance = split.Width / 2 - 4;
        Resize += (_, _) => { if (split.Width > 100) split.SplitterDistance = Math.Max(100, split.Width / 2 - 4); };

        // ── Status bar ───────────────────────────────────────────
        var statusStrip = new StatusStrip { BackColor = Color.White, SizingGrip = true };
        _status = new ToolStripStatusLabel("Paste some data and press Paste & Fakeify.") { Spring = true, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Muted };
        _detected = new ToolStripStatusLabel("") { ForeColor = AccentDark, Font = new Font(Font, FontStyle.Bold) };
        statusStrip.Items.AddRange(new ToolStripItem[] { _status, _detected });

        Controls.Add(split);
        Controls.Add(toolbarLine);
        Controls.Add(toolbar);
        Controls.Add(statusStrip);

        // ── Drag & drop a file onto the window ───────────────────
        AllowDrop = true;
        _input.AllowDrop = true;
        DragEnter += OnDragEnter;
        DragDrop += OnDragDrop;
        _input.DragEnter += OnDragEnter;
        _input.DragDrop += OnDragDrop;

        KeyDown += OnKeyDown;
        Shown += (_, _) => { _input.Select(0, 0); _input.Focus(); };
    }

    // ───────────────────────────── actions ─────────────────────────────

    private void PasteAndFakeify()
    {
        if (!Clipboard.ContainsText())
        {
            SetStatus("The clipboard doesn't contain any text.", error: true);
            return;
        }
        _input.Text = NormalizeNewlines(Clipboard.GetText());
        RunFakeify();
    }

    private void RunFakeify(int? seed = null)
    {
        if (_input.TextLength == 0)
        {
            SetStatus("Nothing to fakeify — paste or type some data on the left.", error: true);
            return;
        }

        var format = _formats[Math.Max(0, _format.SelectedIndex)];
        var options = new FakeOptions { ConsistentValues = _consistent.Checked, Seed = seed };
        FakeResult result;
        try
        {
            Cursor = Cursors.WaitCursor;
            result = FakeEngine.Fakeify(_input.Text, format, options);
        }
        catch (Exception ex)
        {
            SetStatus($"Couldn't read the input as {FakeEngine.DisplayNames[format]}: {ex.Message}", error: true);
            return;
        }
        finally { Cursor = Cursors.Default; }

        _output.Text = NormalizeNewlines(result.Output);
        _input.Select(0, 0);
        _output.Select(0, 0);
        _detected.Text = FakeEngine.DisplayNames[result.Format] + (format == DataFormat.Auto ? " (detected)" : "");

        string msg = $"Replaced {result.ReplacedCount:N0} value{(result.ReplacedCount == 1 ? "" : "s")}.";
        if (_autoCopy.Checked && CopyOutput(showStatus: false)) msg += " Copied to clipboard.";
        if (result.Warning != null) msg += " " + result.Warning;
        SetStatus(msg, error: result.Warning != null);
    }

    private bool CopyOutput(bool showStatus)
    {
        if (_output.TextLength == 0)
        {
            if (showStatus) SetStatus("Nothing to copy yet.", error: true);
            return false;
        }
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                Clipboard.SetText(_output.Text);
                if (showStatus) SetStatus("Fake data copied to clipboard.");
                return true;
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                Thread.Sleep(60); // clipboard briefly locked by another app
            }
        }
        if (showStatus) SetStatus("Couldn't open the clipboard — another app is using it. Try again.", error: true);
        return false;
    }

    internal void LoadDemo()
    {
        _input.Text = NormalizeNewlines(DemoData);
        _autoCopy.Checked = false;   // don't touch the clipboard when rendering the README screenshot
        RunFakeify(seed: 7);
        _autoCopy.Checked = true;
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Control && e.KeyCode == Keys.Enter) { RunFakeify(); e.SuppressKeyPress = true; }
        else if (e.Control && e.Shift && e.KeyCode == Keys.V) { PasteAndFakeify(); e.SuppressKeyPress = true; }
        else if (e.Control && e.Shift && e.KeyCode == Keys.C) { CopyOutput(showStatus: true); e.SuppressKeyPress = true; }
        else if (e.Control && e.KeyCode == Keys.A && ActiveControl is TextBox tb) { tb.SelectAll(); e.SuppressKeyPress = true; }
    }

    private void OnDragEnter(object? sender, DragEventArgs e)
    {
        if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true || e.Data?.GetDataPresent(DataFormats.UnicodeText) == true)
            e.Effect = DragDropEffects.Copy;
    }

    private void OnDragDrop(object? sender, DragEventArgs e)
    {
        try
        {
            if (e.Data?.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files)
            {
                var info = new FileInfo(files[0]);
                if (info.Length > 20 * 1024 * 1024)
                {
                    SetStatus("That file is over 20 MB — Fakeify is meant for samples. Paste a smaller excerpt.", error: true);
                    return;
                }
                _input.Text = NormalizeNewlines(File.ReadAllText(files[0]));
                SetStatus($"Loaded {info.Name}.");
            }
            else if (e.Data?.GetData(DataFormats.UnicodeText) is string text)
            {
                _input.Text = NormalizeNewlines(text);
            }
            RunFakeify();
        }
        catch (Exception ex)
        {
            SetStatus("Couldn't read that file: " + ex.Message, error: true);
        }
    }

    // ───────────────────────────── UI helpers ─────────────────────────────

    private void UpdateCounts()
    {
        if (_input.TextLength == 0) return;
        int lines = _input.Lines.Length;
        _status.ForeColor = Muted;
        _status.Text = $"{lines:N0} line{(lines == 1 ? "" : "s")}, {_input.TextLength:N0} characters — press Ctrl+Enter to fakeify.";
    }

    private void SetStatus(string text, bool error = false)
    {
        _status.Text = text;
        _status.ForeColor = error ? Color.FromArgb(185, 28, 28) : Muted;
    }

    private static string NormalizeNewlines(string s) => Regex.Replace(s, @"\r\n|\r|\n", "\r\n");

    private Button MakeButton(string text, bool primary = false)
    {
        var b = new Button
        {
            Text = text,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(10, 3, 10, 3),
            Margin = new Padding(0, 0, 6, 0),
            FlatStyle = FlatStyle.Flat,
            Cursor = Cursors.Hand,
            BackColor = primary ? Accent : Color.White,
            ForeColor = primary ? Color.White : Color.FromArgb(40, 38, 52),
            Font = primary ? new Font(Font, FontStyle.Bold) : Font,
            UseVisualStyleBackColor = false,
        };
        b.FlatAppearance.BorderColor = primary ? Accent : Border;
        b.FlatAppearance.MouseOverBackColor = primary ? AccentDark : Color.FromArgb(243, 240, 255);
        b.FlatAppearance.MouseDownBackColor = primary ? AccentDark : Color.FromArgb(233, 228, 255);
        return b;
    }

    private static TextBox MakeEditor(Font font, bool readOnly) => new()
    {
        Multiline = true,
        ScrollBars = ScrollBars.Both,
        WordWrap = false,
        AcceptsTab = true,
        AcceptsReturn = true,
        MaxLength = 0,
        Font = font,
        Dock = DockStyle.Fill,
        BorderStyle = BorderStyle.None,
        ReadOnly = readOnly,
        BackColor = Color.White,
        ForeColor = Color.FromArgb(30, 30, 40),
        HideSelection = false,
    };

    private Control WrapEditor(TextBox editor, string title, string subtitle)
    {
        var card = new Panel { Dock = DockStyle.Fill, BackColor = Border, Padding = new Padding(1) };
        var inner = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Padding = new Padding(10, 4, 4, 4) };
        var header = new Panel { Dock = DockStyle.Top, Height = 44, BackColor = Color.White };
        var t = new Label { Text = title, AutoSize = true, Location = new Point(0, 6), Font = new Font(Font.FontFamily, 8.5F, FontStyle.Bold), ForeColor = AccentDark };
        var s = new Label { Text = subtitle, AutoSize = true, Location = new Point(0, 24), ForeColor = Muted, Font = new Font(Font.FontFamily, 8.5F) };
        header.Controls.Add(t);
        header.Controls.Add(s);
        inner.Controls.Add(editor);
        inner.Controls.Add(header);
        card.Controls.Add(inner);
        return card;
    }

    private static Font PickMonoFont()
    {
        string[] preferred = { "Cascadia Mono", "Cascadia Code", "Consolas", "Courier New" };
        var installed = FontFamily.Families.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var name = preferred.FirstOrDefault(installed.Contains) ?? FontFamily.GenericMonospace.Name;
        return new Font(name, 10F);
    }

    private static Icon? LoadIcon()
    {
        using var stream = typeof(MainForm).Assembly.GetManifestResourceStream("Fakeify.App.fakeify.ico");
        return stream == null ? null : new Icon(stream);
    }

    private const string DemoData = """
        {
          "customer": {
            "id": 1042,
            "first_name": "Sarah",
            "last_name": "Connor",
            "email": "sarah.connor@cyberdyne.com",
            "phone": "+1 (555) 201-8842",
            "address": {
              "street": "1984 Tech Blvd",
              "city": "Los Angeles",
              "state": "CA",
              "zip": "90012"
            },
            "created_at": "2024-03-15T09:42:17Z",
            "balance": 2450.75,
            "is_active": true,
            "status": "active",
            "card": "4111 1111 1111 1111",
            "ip": "203.0.113.45",
            "session": "3f1c2a9e-7b4d-4e2a-9c1f-5d8e2b7a6c10"
          }
        }
        """;
}
