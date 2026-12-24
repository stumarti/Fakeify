using Fakeify.Core;
using Fakeify.Documents;

namespace Fakeify.App;

/// <summary>
/// "Fake a file": open a PDF, Word, Excel or PowerPoint file, see what changes, and save a fake copy.
/// The original file is never changed.
/// </summary>
internal sealed class DocumentForm : Form
{
    private static readonly Color Accent = Color.FromArgb(124, 58, 237);
    private static readonly Color AccentDark = Color.FromArgb(91, 33, 182);
    private static readonly Color Surface = Color.FromArgb(248, 247, 252);
    private static readonly Color Border = Color.FromArgb(226, 224, 236);
    private static readonly Color Muted = Color.FromArgb(100, 98, 115);
    private static readonly Color RealHighlight = Color.FromArgb(255, 214, 214);
    private static readonly Color FakeHighlight = Color.FromArgb(196, 241, 210);
    private static readonly Color WarnBack = Color.FromArgb(255, 246, 229);
    private static readonly Color WarnText = Color.FromArgb(138, 83, 0);

    private readonly Func<FakeOptions> _options;
    private readonly AppSettings _settings;
    private readonly Label _fileLabel = new() { AutoSize = true, Font = new Font("Segoe UI Semibold", 12F), ForeColor = Color.FromArgb(30, 30, 40) };
    private readonly Label _summary = new() { AutoSize = true, ForeColor = Color.FromArgb(22, 101, 52), Font = new Font("Segoe UI", 9.75F, FontStyle.Bold), MaximumSize = new Size(1100, 0) };
    private readonly FlowLayoutPanel _messages = new() { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Color.White, Padding = new Padding(16, 0, 16, 8) };
    private readonly CheckBox _watermark;
    private readonly CheckBox _totals;
    private readonly CheckBox _images;
    private readonly HighlightBox _original;
    private readonly HighlightBox _fake;
    private readonly ActionButton _save;
    private readonly ActionButton _again;
    private readonly ActionButton _open;
    private readonly ToolStripStatusLabel _status = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Muted };

    private string? _path;
    private byte[]? _data;
    private string? _password;
    private DocumentResult? _result;
    private bool _busy;

    public DocumentForm(Func<FakeOptions> options, AppSettings settings, Icon? icon)
    {
        _options = options;
        _settings = settings;
        Text = "Fake a file — Fakeify";
        Icon = icon;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96F, 96F);
        Size = new Size(1180, 780);
        MinimumSize = new Size(760, 480);
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Surface;
        Font = new Font("Segoe UI", 9.75F);
        AllowDrop = true;
        KeyPreview = true;

        // ── Top: file and actions ──
        var top = new Panel { Dock = DockStyle.Top, Height = 64, BackColor = Color.White, Padding = new Padding(16, 12, 16, 10) };
        var left = new FlowLayoutPanel { Dock = DockStyle.Left, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, BackColor = Color.White };
        _open = new ActionButton("Open a file…", ActionButton.GlyphOpen, ActionButton.Look.Secondary) { Margin = new Padding(0, 0, 14, 0) };
        _open.Click += (_, _) => ChooseFile();
        _fileLabel.Margin = new Padding(0, 8, 0, 0);
        left.Controls.AddRange(new Control[] { _open, _fileLabel });

        var right = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, BackColor = Color.White };
        _again = new ActionButton("New fake values", ActionButton.GlyphRefresh, ActionButton.Look.Secondary) { Enabled = false };
        _again.Click += async (_, _) => await RunAsync();
        _save = new ActionButton("Save fake copy…", ActionButton.GlyphSave, ActionButton.Look.Primary) { Enabled = false, Margin = new Padding(0) };
        _save.Click += (_, _) => SaveCopy();
        right.Controls.AddRange(new Control[] { _again, _save });
        top.Controls.Add(left);
        top.Controls.Add(right);

        // ── Options ──
        var optionsBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Color.FromArgb(244, 242, 250), Padding = new Padding(16, 6, 16, 6) };
        _watermark = Check("Mark as FAKE DATA", settings.DocumentWatermark, "Stamp each PDF page with a light FAKE DATA mark and a note at the bottom, and add a note to Word files.");
        _totals = Check("Keep totals adding up", settings.DocumentKeepTotals, "Scale every amount by the same hidden factor so balances, subtotals and totals still add up. Off: new random digits.");
        _images = Check("Remove pictures", settings.DocumentRemoveImages, "Blank logos, signatures and photos. Pictures on scanned pages are always removed, because they show the real values.");
        foreach (var c in new[] { _watermark, _totals, _images }) c.CheckedChanged += async (_, _) => { SaveChoices(); if (_data != null) await RunAsync(); };
        var levelNote = new Label { AutoSize = true, ForeColor = Muted, Margin = new Padding(14, 4, 0, 0), Text = "Aggressiveness: as set in the main window." };
        optionsBar.Controls.AddRange(new Control[] { _watermark, _totals, _images, levelNote });

        // ── Summary and warnings ──
        var summaryPanel = new Panel { Dock = DockStyle.Top, AutoSize = true, BackColor = Color.White, Padding = new Padding(16, 10, 16, 4) };
        summaryPanel.Controls.Add(_summary);

        // ── Preview ──
        _original = Editor(RealHighlight);
        _fake = Editor(FakeHighlight);
        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical, SplitterWidth = 8, BackColor = Surface, Padding = new Padding(10, 8, 10, 8) };
        split.Panel1.Controls.Add(Card(_original, "ORIGINAL TEXT", "What the file says now — this file is not changed", " replaced ", RealHighlight));
        split.Panel2.Controls.Add(Card(_fake, "FAKE COPY", "Read back from the new file", " fake value ", FakeHighlight));
        Load += (_, _) => split.SplitterDistance = Math.Max(100, split.Width / 2 - 4);
        Resize += (_, _) => { if (split.Width > 200) split.SplitterDistance = Math.Max(100, split.Width / 2 - 4); };

        var status = new StatusStrip { BackColor = Color.White, SizingGrip = true };
        status.Items.Add(_status);

        Controls.Add(split);
        Controls.Add(_messages);
        Controls.Add(summaryPanel);
        Controls.Add(new Panel { Dock = DockStyle.Top, Height = 1, BackColor = Border });
        Controls.Add(optionsBar);
        Controls.Add(new Panel { Dock = DockStyle.Top, Height = 1, BackColor = Border });
        Controls.Add(top);
        Controls.Add(status);

        ShowIntro();
        DragEnter += (_, e) => { if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true) e.Effect = DragDropEffects.Copy; };
        DragDrop += async (_, e) =>
        {
            if (e.Data?.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files) await OpenAsync(files[0]);
        };
        KeyDown += (_, e) =>
        {
            if (e.Control && e.KeyCode == Keys.O) { ChooseFile(); e.SuppressKeyPress = true; }
            else if (e.Control && e.KeyCode == Keys.S && _save.Enabled) { SaveCopy(); e.SuppressKeyPress = true; }
            else if (e.KeyCode == Keys.F8) { (ActiveControl as HighlightBox ?? _fake).GoToChange(!e.Shift); e.SuppressKeyPress = true; }
            else if (e.KeyCode == Keys.Escape) Close();
        };
    }

    /// <summary>Open a file straight away (from the main window's drop or the command line).</summary>
    public Task OpenAsync(string path) => OpenFileAsync(path);

    private void ShowIntro()
    {
        _fileLabel.Text = "No file open";
        _summary.Text = "Open or drop a PDF, Word (.docx), Excel (.xlsx) or PowerPoint (.pptx) file. Fakeify makes a copy with fake names, numbers, IBANs, card numbers, addresses and dates; the layout stays the same.";
        _summary.ForeColor = Muted;
        _status.Text = "Your file is read on this computer only and is never changed.";
    }

    private void ChooseFile()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "Choose a document to fake",
            Filter = DocumentFakeifier.FileFilter + "|All files (*.*)|*.*",
            InitialDirectory = Directory.Exists(_settings.LastDocumentFolder) ? _settings.LastDocumentFolder : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dlg.ShowDialog(this) == DialogResult.OK) _ = OpenFileAsync(dlg.FileName);
    }

    private async Task OpenFileAsync(string path)
    {
        if (_busy) return;
        try
        {
            var info = new FileInfo(path);
            if (info.Length > 100L * 1024 * 1024) { SetStatus("That file is over 100 MB, which is more than Fakeify handles.", true); return; }
            var data = await File.ReadAllBytesAsync(path);
            if (DocumentFakeifier.Detect(data, path) == DocumentKind.Unknown)
            {
                SetStatus($"{info.Name} is not a PDF, Word, Excel or PowerPoint file. Text files (CSV, JSON …) can be dropped on the main window.", true);
                return;
            }
            _path = path;
            _data = data;
            _password = null;
            _settings.LastDocumentFolder = info.DirectoryName ?? "";
            _fileLabel.Text = info.Name;
            await RunAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus("Couldn't read that file: " + ex.Message, true);
        }
    }

    private async Task RunAsync()
    {
        if (_data == null || _busy) return;
        _busy = true;
        _save.Enabled = _again.Enabled = _open.Enabled = false;
        UseWaitCursor = true;
        SetStatus("Making the fake copy…");
        var options = _options();
        options.Seed = Random.Shared.Next();
        var docOptions = new DocumentOptions { Watermark = _watermark.Checked, KeepTotals = _totals.Checked, RemoveImages = _images.Checked };
        var data = _data;
        var name = _path;
        try
        {
            while (true)
            {
                var password = _password;
                try
                {
                    _result = await Task.Run(() => DocumentFakeifier.Fakeify(data, name, options, docOptions, password));
                    break;
                }
                catch (InvalidDataException ex) when (ex.Message.Contains("password", StringComparison.OrdinalIgnoreCase))
                {
                    var pw = AskPassword(Path.GetFileName(name) ?? "the PDF", _password != null);
                    if (pw == null) { SetStatus("The PDF is password protected.", true); _result = null; return; }
                    _password = pw;
                }
            }
            ShowResult(_result);
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or InvalidOperationException or IOException or System.Xml.XmlException)
        {
            _result = null;
            _summary.Text = "Fakeify could not make a fake copy of this file.";
            _summary.ForeColor = WarnText;
            ShowMessages(new[] { ex.Message }, Array.Empty<string>());
            SetStatus(ex.Message, true);
        }
        finally
        {
            _busy = false;
            UseWaitCursor = false;
            _open.Enabled = true;
            _again.Enabled = _data != null;
            _save.Enabled = _result != null;
        }
    }

    private void ShowResult(DocumentResult r)
    {
        _summary.Text = r.Summary() + (r.Pages > 0 && r.Kind == DocumentKind.Pdf ? $"  ·  {r.Pages} page{(r.Pages == 1 ? "" : "s")}" : "");
        _summary.ForeColor = r.Replaced > 0 ? Color.FromArgb(22, 101, 52) : WarnText;
        ShowMessages(r.Warnings, r.Notes);

        string before = HighlightBox.Normalize(r.OriginalText), after = HighlightBox.Normalize(r.FakeText);
        if (before.Length + after.Length < 3_000_000)
        {
            var (a, b) = ChangeDiff.Compute(before, after);
            _original.SetContent(before, a);
            _fake.SetContent(after, b);
        }
        else
        {
            _original.SetContent(before, null);
            _fake.SetContent(after, null);
        }
        SetStatus(r.Warnings.Count > 0 ? "Check the notes above, then save the fake copy (Ctrl+S)." : "Ready — save the fake copy (Ctrl+S). F8 jumps between changes.");
    }

    private void ShowMessages(IEnumerable<string> warnings, IEnumerable<string> notes)
    {
        _messages.SuspendLayout();
        _messages.Controls.Clear();
        int width = Math.Max(300, ClientSize.Width - 48);
        foreach (var w in warnings)
            _messages.Controls.Add(new Label { Text = "⚠  " + w, AutoSize = true, MaximumSize = new Size(width, 0), BackColor = WarnBack, ForeColor = WarnText, Padding = new Padding(8, 5, 8, 5), Margin = new Padding(0, 0, 0, 4) });
        foreach (var n in notes)
            _messages.Controls.Add(new Label { Text = n, AutoSize = true, MaximumSize = new Size(width, 0), ForeColor = Muted, Margin = new Padding(0, 0, 0, 2) });
        _messages.ResumeLayout();
    }

    private void SaveCopy()
    {
        if (_result == null || _path == null) return;
        using var dlg = new SaveFileDialog
        {
            Title = "Save the fake copy",
            FileName = Path.GetFileName(DocumentFakeifier.FakeFileName(_path, _result.Extension)),
            InitialDirectory = Path.GetDirectoryName(_path),
            Filter = _result.Kind switch
            {
                DocumentKind.Pdf => "PDF (*.pdf)|*.pdf",
                DocumentKind.Word => "Word document (*.docx)|*.docx",
                DocumentKind.Excel => "Excel workbook (*.xlsx)|*.xlsx",
                _ => "PowerPoint presentation (*.pptx)|*.pptx",
            },
            OverwritePrompt = true,
            AddExtension = true,
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        if (string.Equals(Path.GetFullPath(dlg.FileName), Path.GetFullPath(_path), StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, "Choose a different name: Fakeify never overwrites the original file.", "Fakeify", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        try
        {
            File.WriteAllBytes(dlg.FileName, _result.Output);
            SetStatus("Saved " + Path.GetFileName(dlg.FileName) + ".");
            var answer = MessageBox.Show(this, $"Saved the fake copy as {Path.GetFileName(dlg.FileName)}.\n\nOpen it now?", "Fakeify", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
            if (answer == DialogResult.Yes) AboutForm.OpenUrl(dlg.FileName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus("Couldn't save: " + ex.Message, true);
        }
    }

    private string? AskPassword(string fileName, bool retry)
    {
        using var dlg = new Form
        {
            Text = "Password",
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = false,
            MaximizeBox = false,
            ShowInTaskbar = false,
            AutoScaleMode = AutoScaleMode.Dpi,
            ClientSize = new Size(380, 140),
            Font = Font,
        };
        var label = new Label { Text = (retry ? "That password didn't work. " : "") + $"{fileName} is password protected. The fake copy will have no password.", Location = new Point(14, 12), Size = new Size(352, 40) };
        var box = new TextBox { UseSystemPasswordChar = true, Location = new Point(14, 58), Width = 352 };
        var ok = new Button { Text = "Open", DialogResult = DialogResult.OK, Location = new Point(210, 98), Width = 75 };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(291, 98), Width = 75 };
        dlg.Controls.AddRange(new Control[] { label, box, ok, cancel });
        dlg.AcceptButton = ok;
        dlg.CancelButton = cancel;
        return dlg.ShowDialog(this) == DialogResult.OK ? box.Text : null;
    }

    private void SaveChoices()
    {
        _settings.DocumentWatermark = _watermark.Checked;
        _settings.DocumentKeepTotals = _totals.Checked;
        _settings.DocumentRemoveImages = _images.Checked;
    }

    private void SetStatus(string text, bool error = false)
    {
        _status.Text = text;
        _status.ForeColor = error ? Color.FromArgb(185, 28, 28) : Muted;
    }

    private CheckBox Check(string text, bool on, string tip)
    {
        var c = new CheckBox { Text = text, Checked = on, AutoSize = true, Margin = new Padding(0, 3, 16, 0), BackColor = Color.Transparent };
        new ToolTip().SetToolTip(c, tip);
        return c;
    }

    private static HighlightBox Editor(Color highlight) => new()
    {
        Font = new Font(FontFamily.Families.Any(f => f.Name == "Cascadia Mono") ? "Cascadia Mono" : "Consolas", 9.5F),
        Dock = DockStyle.Fill,
        ReadOnly = true,
        BackColor = Color.White,
        HighlightColor = highlight,
        WordWrap = true,
    };

    private Control Card(HighlightBox editor, string title, string subtitle, string legend, Color legendColor)
    {
        var card = new Panel { Dock = DockStyle.Fill, BackColor = Border, Padding = new Padding(1) };
        var inner = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Padding = new Padding(10, 4, 4, 4) };
        var header = new Panel { Dock = DockStyle.Top, Height = 44, BackColor = Color.White };
        var t = new Label { Text = title, AutoSize = true, Location = new Point(0, 6), Font = new Font(Font.FontFamily, 8.5F, FontStyle.Bold), ForeColor = AccentDark };
        var s = new Label { Text = subtitle, AutoSize = true, Location = new Point(0, 24), ForeColor = Muted, Font = new Font(Font.FontFamily, 8.5F) };
        var l = new Label { Text = legend, AutoSize = true, BackColor = legendColor, ForeColor = Color.FromArgb(30, 30, 40), Font = new Font(Font.FontFamily, 8F), Anchor = AnchorStyles.Top | AnchorStyles.Right };
        header.Controls.Add(t);
        header.Controls.Add(s);
        header.Controls.Add(l);
        header.Layout += (_, _) => l.Location = new Point(header.Width - l.Width - 8, 6);
        inner.Controls.Add(editor);
        inner.Controls.Add(header);
        card.Controls.Add(inner);
        return card;
    }

    /// <summary>Used by the documentation screenshots: show a finished result without any dialogs.</summary>
    internal async Task LoadForScreenshotAsync(string path)
    {
        await OpenFileAsync(path);
    }
}
