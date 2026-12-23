using Fakeify.Core;
using Fakeify.Proxy;

namespace Fakeify.App;

public sealed class MainForm : Form
{
    private static readonly Color Accent = Color.FromArgb(124, 58, 237);
    private static readonly Color AccentDark = Color.FromArgb(91, 33, 182);
    private static readonly Color Surface = Color.FromArgb(248, 247, 252);
    private static readonly Color Border = Color.FromArgb(226, 224, 236);
    private static readonly Color Muted = Color.FromArgb(100, 98, 115);
    private static readonly Color OptionsBack = Color.FromArgb(244, 242, 250);
    private static readonly Color RealHighlight = Color.FromArgb(255, 214, 214);
    private static readonly Color FakeHighlight = Color.FromArgb(196, 241, 210);

    /// <summary>Above this size, change highlighting is skipped to keep the app responsive.</summary>
    private const int MaxHighlightChars = 3_000_000;

    /// <summary>Above this size, live fakeify while typing is paused (pasting still works).</summary>
    private const int MaxLiveTypingChars = 500_000;

    internal const string RepoUrl = "https://github.com/stumarti/Fakeify";
    internal const string ManualUrl = RepoUrl + "/blob/main/docs/MANUAL.md";

    private enum Trigger { Button, Paste, Typing }

    private static readonly string[] ViewNames = { "Side by side", "Real data only", "Fake data only" };

    private readonly HighlightBox _input;
    private readonly HighlightBox _output;
    private readonly SplitContainer _editors;
    private readonly SplitContainer _main;
    private readonly ServerPanel _server;
    private readonly ComboBox _format;
    private readonly ComboBox _view;
    private readonly CheckBox _highlight;
    private readonly FakeOptions _fakeOptions;
    private readonly AggressivenessButton _aggressiveness;
    private readonly CheckBox _autoCopy;
    private readonly CheckBox _live;

    private readonly System.Windows.Forms.Timer _liveTimer = new() { Interval = 400 };
    private int _sessionSeed = Random.Shared.Next();
    private readonly ActionButton _serverToggle;
    private readonly ToolStripStatusLabel _status;
    private readonly ToolStripStatusLabel _detected;
    private readonly ToolStripStatusLabel _updateLink;
    private UpdateInfo? _update;
    private readonly ToolTip _tips = new();
    private readonly System.Windows.Forms.Timer _scrollSync = new() { Interval = 80 };
    private readonly List<DataFormat> _formats = FakeEngine.DisplayNames.Keys.ToList();
    private readonly bool _demo;
    private readonly AppSettings _settings;
    private int _lastInputLine, _lastOutputLine;
    private bool _closing;

    public MainForm() : this(demo: false) { }

    internal MainForm(bool demo)
    {
        _demo = demo;
        _settings = demo ? new AppSettings() : AppSettings.Load();

        Text = "Fakeify — real data in, fake data out";
        Icon = LoadIcon();
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96F, 96F);
        Size = new Size(1220, 780);
        MinimumSize = new Size(820, 480);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Surface;
        Font = new Font("Segoe UI", 9.75F);
        KeyPreview = true;

        var mono = PickMonoFont();

        // ── Action bar: the main paste → fakeify → copy flow ─────
        var actionBar = new Panel { Dock = DockStyle.Top, Height = 58, BackColor = Color.White, Padding = new Padding(12, 11, 12, 11) };
        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Left,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            BackColor = Color.White,
        };
        var actionsRight = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            BackColor = Color.White,
        };

        var pasteFake = new ActionButton("Paste & Fakeify", ActionButton.GlyphPaste, ActionButton.Look.Primary) { Margin = new Padding(0, 0, 10, 0) };
        pasteFake.Click += (_, _) => PasteAndFakeify();
        _tips.SetToolTip(pasteFake, "Paste from the clipboard, fakeify it and copy the result (Ctrl+Shift+V)");

        var fakeFile = new ActionButton("Fake a file…", ActionButton.GlyphDocument, ActionButton.Look.Secondary) { Margin = new Padding(0, 0, 18, 0) };
        fakeFile.Click += (_, _) => OpenDocumentWindow(null);
        _tips.SetToolTip(fakeFile, "Make a fake copy of a PDF, Word, Excel or PowerPoint file — names, numbers, IBANs and addresses replaced, layout kept (Ctrl+O)");

        var fake = new ActionButton("Fakeify again", ActionButton.GlyphRefresh, ActionButton.Look.Secondary);
        fake.Click += (_, _) => RunFakeify();
        _tips.SetToolTip(fake, "Fakeify the input again — new random values each time (Ctrl+Enter)");

        var copy = new ActionButton("Copy result", ActionButton.GlyphCopy, ActionButton.Look.Secondary);
        copy.Click += (_, _) => CopyOutput(showStatus: true);
        _tips.SetToolTip(copy, "Copy the fake data to the clipboard (Ctrl+Shift+C)");

        var clear = new ActionButton("Clear", ActionButton.GlyphClear, ActionButton.Look.Quiet) { Margin = new Padding(6, 0, 0, 0) };
        _tips.SetToolTip(clear, "Empty both sides");
        clear.Click += (_, _) =>
        {
            _input!.SetContent("", null);
            _output!.SetContent("", null);
            _detected!.Text = "";
            SetStatus("Cleared.");
        };

        _format = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 165, Margin = new Padding(0, 0, 0, 0) };
        foreach (var f in _formats) _format.Items.Add(FakeEngine.DisplayNames[f]);
        _format.SelectedIndex = 0;
        _format.SelectedIndexChanged += (_, _) => { if (_input!.TextLength > 0) RunFakeify(); };

        _view = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 120, Margin = new Padding(0, 0, 0, 0) };
        _view.Items.AddRange(ViewNames);
        _view.SelectedIndex = Math.Clamp(_settings.View, 0, ViewNames.Length - 1);
        _view.SelectedIndexChanged += (_, _) => ApplyView();
        _tips.SetToolTip(_view, "Show both sides, or just the real or just the fake data (Ctrl+1 / Ctrl+2 / Ctrl+3)");

        _highlight = MakeCheck("Highlight", _settings.Highlight);
        _highlight.CheckedChanged += (_, _) => ApplyHighlights(keepScroll: true, announce: true);
        _tips.SetToolTip(_highlight, "Colour every value that was replaced: red on the real side, green on the fake side. F8 / Shift+F8 jump between changes.");

        _fakeOptions = _settings.ToFakeOptions();
        _aggressiveness = new AggressivenessButton { Level = Aggressiveness.LevelOf(_fakeOptions), Font = Font, Margin = new Padding(0, 0, 0, 0) };
        _aggressiveness.Click += (_, _) => ShowAggressiveness();
        _tips.SetToolTip(_aggressiveness, "How aggressively to fake — from Light (only personal data) to Maximum (all text, including keys).");

        _live = MakeCheck("Live fakeify", _settings.Live);
        _tips.SetToolTip(_live, "Fakeify automatically when you paste into the real data side, and a moment after you stop typing.");
        _live.CheckedChanged += (_, _) => { if (_live!.Checked && _input!.TextLength > 0) RunFakeify(trigger: Trigger.Button); };


        _autoCopy = MakeCheck("Auto-copy", _settings.AutoCopy);
        _tips.SetToolTip(_autoCopy, "Put the fake data on the clipboard as soon as it is generated.");

        _serverToggle = new ActionButton("Agent server", ActionButton.GlyphServer, ActionButton.Look.Secondary) { Margin = new Padding(0, 0, 10, 0) };
        _serverToggle.Click += (_, _) => SetServerPanel(_main!.Panel2Collapsed);
        _tips.SetToolTip(_serverToggle, "Run a local web service that agents call instead of live sites — they get real responses with fake values.");

        actions.Controls.AddRange(new Control[] { pasteFake, fakeFile, fake, copy, clear });
        var manual = new ActionButton("Manual", ActionButton.GlyphHelp, ActionButton.Look.Quiet) { Margin = new Padding(0, 0, 2, 0) };
        manual.Click += (_, _) => AboutForm.OpenUrl(ManualUrl);
        _tips.SetToolTip(manual, "Open the user manual on GitHub (F1)");
        var about = new ActionButton("About", ActionButton.GlyphInfo, ActionButton.Look.Quiet) { Margin = new Padding(0) };
        about.Click += (_, _) =>
        {
            using var dlg = new AboutForm(() => CheckForUpdatesAsync(manual: true), _settings.AutoUpdateCheck, on => _settings.AutoUpdateCheck = on);
            dlg.ShowDialog(this);
        };
        actionsRight.Controls.AddRange(new Control[] { _serverToggle, manual, about });
        actionBar.Controls.Add(actions);
        actionBar.Controls.Add(actionsRight);

        // ── Options bar: settings that change how fakeify works / what you see ──
        var optionsBar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            BackColor = OptionsBack,
            Padding = new Padding(12, 6, 12, 6),
        };
        optionsBar.Controls.AddRange(new Control[]
        {
            MakeLabel("Format"), _format,
            MakeDivider(),
            MakeLabel("View"), _view,
            MakeDivider(),
            MakeLabel("Aggressiveness"), _aggressiveness,
            MakeDivider(),
            _live, _highlight, _autoCopy,
        });

        var actionLine = new Panel { Dock = DockStyle.Top, Height = 1, BackColor = Border };
        var optionsLine = new Panel { Dock = DockStyle.Top, Height = 1, BackColor = Border };

        // ── Editors ───────────────────────────────────────────────
        _input = MakeEditor(mono, readOnly: false, RealHighlight);
        _input.UserEdited += (_, _) => OnInputEdited();
        _input.Pasted += (_, _) =>
        {
            if (!_live!.Checked) return;
            _liveTimer.Stop();
            RunFakeify(trigger: Trigger.Paste);
        };
        _liveTimer.Tick += (_, _) =>
        {
            _liveTimer.Stop();
            if (_input!.TextLength > 0) RunFakeify(trigger: Trigger.Typing);
        };
        _output = MakeEditor(mono, readOnly: true, FakeHighlight);

        _editors = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Vertical,
            SplitterWidth = 8,
            BackColor = Surface,
            Padding = new Padding(10, 8, 10, 8),
        };
        _editors.Panel1.Controls.Add(WrapEditor(_input, "REAL DATA", "Paste JSON, CSV, XML, YAML, SQL, HTML, logs… or drop a file here", " replaced ", RealHighlight));
        _editors.Panel2.Controls.Add(WrapEditor(_output, "FAKE DATA", "Same structure and types — safe to share with AI agents", " fake value ", FakeHighlight));

        // ── Server panel (bottom, hidden until opened) ───────────
        _server = new ServerPanel(AccentDark, Border, Muted)
        {
            Dock = DockStyle.Fill,
            Port = _settings.ServerPort,
            ApiKey = _settings.ServerApiKey,
            AllowPrivate = _settings.ServerAllowPrivate,
            AllowRemote = _settings.ServerAllowRemote,
            Options = _settings.Server,
        };
        _server.OptionsProvider = () => CurrentOptions();
        _server.EntrySelected += ShowServerEntry;
        _server.StatusMessage += (msg, error) => SetStatus(msg, error);
        _server.RunningChanged += running =>
        {
            _serverToggle.Dot = running ? Color.FromArgb(22, 163, 74) : null;
            _tips.SetToolTip(_serverToggle, running ? "The agent server is running — click to show or hide its panel." : "Run a local web service that agents call instead of live sites — they get real responses with fake values.");
        };

        _main = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Horizontal,
            SplitterWidth = 6,
            BackColor = Border,
            Panel2Collapsed = true,
            FixedPanel = FixedPanel.Panel2,
        };
        _main.Panel1.BackColor = Surface;
        _main.Panel1.Controls.Add(_editors);
        _main.Panel2.Controls.Add(_server);

        // ── Status bar ───────────────────────────────────────────
        var statusStrip = new StatusStrip { BackColor = Color.White, SizingGrip = true };
        _status = new ToolStripStatusLabel("Paste or type data on the left — it's fakeified as you go. Or press Paste & Fakeify.") { Spring = true, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Muted };
        _detected = new ToolStripStatusLabel("") { ForeColor = AccentDark, Font = new Font(Font, FontStyle.Bold) };
        _updateLink = new ToolStripStatusLabel { IsLink = true, Visible = false, LinkColor = Color.FromArgb(22, 128, 61), ActiveLinkColor = Color.FromArgb(22, 101, 52), Font = new Font(Font, FontStyle.Bold), Margin = new Padding(12, 3, 4, 2) };
        _updateLink.Click += (_, _) => { if (_update != null) ShowUpdate(_update); };
        statusStrip.Items.AddRange(new ToolStripItem[] { _status, _detected, _updateLink });

        Controls.Add(_main);
        Controls.Add(optionsLine);
        Controls.Add(optionsBar);
        Controls.Add(actionLine);
        Controls.Add(actionBar);
        Controls.Add(statusStrip);

        // ── Behaviour ─────────────────────────────────────────────
        AllowDrop = true;
        _input.AllowDrop = true;
        DragEnter += OnDragEnter;
        DragDrop += OnDragDrop;
        _input.DragEnter += OnDragEnter;
        _input.DragDrop += OnDragDrop;
        KeyDown += OnKeyDown;

        _scrollSync.Tick += (_, _) => SyncScroll();
        _scrollSync.Start();

        Load += (_, _) =>
        {
            CenterSplitter();
            ApplyView();
            if (_settings.ServerPanelOpen) SetServerPanel(true);
        };
        Resize += (_, _) => CenterSplitter();
        Shown += async (_, _) =>
        {
            _input.Select(0, 0);
            _input.Focus();
            if (!_demo && _settings.AutoUpdateCheck && DateTime.UtcNow - _settings.LastUpdateCheck > TimeSpan.FromHours(20))
            {
                await Task.Delay(TimeSpan.FromSeconds(4));
                if (!IsDisposed) await CheckForUpdatesAsync(manual: false);
            }
        };
    }

    // ───────────────────────────── fakeify ─────────────────────────────

    private void PasteAndFakeify()
    {
        if (!Clipboard.ContainsText())
        {
            SetStatus("The clipboard doesn't contain any text.", error: true);
            return;
        }
        _input.SetContent(Clipboard.GetText(), null);
        RunFakeify();
    }

    private void OnInputEdited()
    {
        if (_live.Checked && _input.TextLength > 0 && _input.TextLength <= MaxLiveTypingChars)
        {
            // Wait until the user pauses typing.
            _liveTimer.Stop();
            _liveTimer.Start();
        }
        else if (_live.Checked && _input.TextLength == 0)
        {
            _output.SetContent("", null);
            _detected.Text = "";
        }
        UpdateCounts();
    }

    private void RunFakeify(int? seed = null, Trigger trigger = Trigger.Button)
    {
        if (_input.TextLength == 0)
        {
            if (trigger != Trigger.Typing) SetStatus("Nothing to fakeify — paste or type some data on the left.", error: true);
            return;
        }

        // Typing keeps the same seed so values don't all jump around on every keystroke;
        // a paste or a click on Fakeify rolls new values.
        if (trigger != Trigger.Typing && seed == null) _sessionSeed = Random.Shared.Next();
        seed ??= _sessionSeed;

        var format = _formats[Math.Max(0, _format.SelectedIndex)];
        var options = CurrentOptions(seed);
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

        _output.SetContent(result.Output, null);
        _detected.Text = FakeEngine.DisplayNames[result.Format] + (format == DataFormat.Auto ? " (detected)" : "");
        // While typing, only the fake side is re-coloured so the caret and undo history on the left are left alone.
        int changes = ApplyHighlights(keepScroll: true, announce: false, includeInput: trigger != Trigger.Typing);

        string msg = $"Replaced {result.ReplacedCount:N0} value{(result.ReplacedCount == 1 ? "" : "s")}.";
        if (changes > 0) msg += $" {changes:N0} change{(changes == 1 ? "" : "s")} highlighted — F8 jumps to the next.";
        // Live updates while typing never overwrite the clipboard.
        if (trigger != Trigger.Typing && _autoCopy.Checked && CopyOutput(showStatus: false)) msg += " Copied to clipboard.";
        if (result.Warning != null) msg += " " + result.Warning;
        SetStatus(msg, error: result.Warning != null);
    }

    /// <summary>Colour the changed values on both sides. Returns the number of highlighted changes.</summary>
    private int ApplyHighlights(bool keepScroll, bool announce, bool includeInput = true)
    {
        int line = _input.FirstVisibleLine;
        if (!_highlight.Checked || _input.TextLength == 0 || _output.TextLength == 0)
        {
            _input.SetContent(_input.Text, null, keepScroll);
            _output.SetContent(_output.Text, null, keepScroll);
            if (announce) SetStatus(_highlight.Checked ? "Nothing to compare yet." : "Highlighting off.");
            return 0;
        }
        if (_input.TextLength + _output.TextLength > MaxHighlightChars)
        {
            _input.SetContent(_input.Text, null, keepScroll);
            if (announce) SetStatus("That's too much text to highlight quickly — highlighting skipped.", error: true);
            return 0;
        }

        Cursor = Cursors.WaitCursor;
        try
        {
            string real = _input.Text, fake = _output.Text;
            var (realSpans, fakeSpans) = ChangeDiff.Compute(real, fake);
            if (includeInput) _input.SetContent(real, realSpans, keepScroll);
            _output.SetContent(fake, fakeSpans, keepScroll: false);
            _output.ScrollToLine(line);
            _lastInputLine = _input.FirstVisibleLine;
            _lastOutputLine = _output.FirstVisibleLine;
            if (announce) SetStatus($"{fakeSpans.Count:N0} changes highlighted — F8 / Shift+F8 jump between them.");
            return fakeSpans.Count;
        }
        finally { Cursor = Cursors.Default; }
    }

    private bool CopyOutput(bool showStatus)
    {
        if (_output.TextLength == 0)
        {
            if (showStatus) SetStatus("Nothing to copy yet.", error: true);
            return false;
        }
        string text = _output.Text.Replace("\n", "\r\n");
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                Clipboard.SetText(text);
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

    // ───────────────────────────── updates ─────────────────────────────

    private async Task CheckForUpdatesAsync(bool manual)
    {
        try
        {
            var update = await Updater.CheckAsync();
            _settings.LastUpdateCheck = DateTime.UtcNow;
            if (update == null)
            {
                if (manual) MessageBox.Show(this, $"You have the latest version ({Updater.CurrentVersion.ToString(3)}).", "Fakeify", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            _update = update;
            _updateLink.Text = $"⬆ Update to {update.Version.ToString(3)}";
            _updateLink.Visible = true;
            if (manual || update.Version.ToString(3) != _settings.SkippedVersion)
            {
                if (manual) ShowUpdate(update);
                else SetStatus($"Fakeify {update.Version.ToString(3)} is available — click \"Update\" on the right.");
            }
            else _updateLink.Visible = false; // skipped version: stay quiet
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or System.Text.Json.JsonException)
        {
            if (manual) MessageBox.Show(this, "Couldn't check for updates: " + ex.Message, "Fakeify", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private async void ShowUpdate(UpdateInfo update)
    {
        using var dlg = new UpdateForm(update);
        dlg.ShowDialog(this);
        if (dlg.Result == UpdateForm.Choice.Skip)
        {
            _settings.SkippedVersion = update.Version.ToString(3);
            _updateLink.Visible = false;
            return;
        }
        if (dlg.Result != UpdateForm.Choice.Install) return;

        _updateLink.Visible = false;
        try
        {
            var progress = new Progress<int>(p => SetStatus($"Downloading Fakeify {update.Version.ToString(3)}… {p}%"));
            if (await Updater.InstallAsync(update, progress))
            {
                SetStatus("Installing the update…");
                Close();
            }
        }
        catch (Exception ex)
        {
            _updateLink.Visible = true;
            SetStatus("Update failed: " + ex.Message, error: true);
            MessageBox.Show(this, ex.Message, "Fakeify update", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    // ───────────────────────────── aggressiveness ─────────────────────────────

    /// <summary>A fresh copy of the current switches (the engine gets its own instance each run).</summary>
    internal FakeOptions CurrentOptions(int? seed = null)
    {
        var o = new FakeOptions { Seed = seed };
        foreach (var sw in Aggressiveness.Switches) sw.Set(o, sw.Get(_fakeOptions));
        return o;
    }

    private ToolStripDropDown? _aggressivenessDropDown;

    private void ShowAggressiveness()
    {
        if (_aggressivenessDropDown == null)
        {
            var panel = new AggressivenessPanel(_fakeOptions);
            panel.OptionsChanged += (_, _) =>
            {
                _aggressiveness.Level = Aggressiveness.LevelOf(_fakeOptions);
                if (_input.TextLength > 0) RunFakeify(trigger: Trigger.Button);
            };
            var host = new ToolStripControlHost(panel) { Margin = Padding.Empty, Padding = Padding.Empty, AutoSize = false, Size = panel.Size };
            _aggressivenessDropDown = new ToolStripDropDown { Padding = Padding.Empty, AutoClose = true, DropShadowEnabled = true };
            _aggressivenessDropDown.Items.Add(host);
        }
        var p = (AggressivenessPanel)((ToolStripControlHost)_aggressivenessDropDown.Items[0]).Control;
        p.Sync();
        _aggressivenessDropDown.Show(_aggressiveness, new Point(0, _aggressiveness.Height + 2));
    }

    /// <summary>Set the level from code (README screenshots).</summary>
    internal void SetLevel(int level)
    {
        Aggressiveness.Apply(_fakeOptions, level);
        _aggressiveness.Level = level;
    }

    internal ToolStripDropDown? OpenAggressivenessForScreenshot()
    {
        ShowAggressiveness();
        return _aggressivenessDropDown;
    }

    // ───────────────────────────── server ─────────────────────────────

    private void SetServerPanel(bool open)
    {
        _main.Panel2Collapsed = !open;
        if (open)
        {
            int height = Math.Min(260, Math.Max(180, _main.Height / 3));
            _main.SplitterDistance = Math.Max(150, _main.Height - height - _main.SplitterWidth);
        }
    }

    private void ShowServerEntry(ProxyLogEntry entry)
    {
        _input.SetContent(entry.OriginalBody ?? "", null);
        _output.SetContent(entry.FakeBody ?? "", null);
        int changes = ApplyHighlights(keepScroll: false, announce: false);
        string host = Uri.TryCreate(entry.Url, UriKind.Absolute, out var u) ? u.Host : entry.Url;
        string format = Enum.TryParse<DataFormat>(entry.Format, out var f) ? FakeEngine.DisplayNames[f] : entry.Format ?? "";
        _detected.Text = format + " · " + host;
        SetStatus($"Showing {entry.Method} {entry.Url} — {entry.Replaced:N0} values faked" + (changes > 0 ? $", {changes:N0} highlighted." : "."));
    }

    // ───────────────────────────── view ─────────────────────────────

    private void ApplyView()
    {
        switch (_view.SelectedIndex)
        {
            case 1: _editors.Panel2Collapsed = true; _editors.Panel1Collapsed = false; break;
            case 2: _editors.Panel1Collapsed = true; _editors.Panel2Collapsed = false; break;
            default: _editors.Panel1Collapsed = false; _editors.Panel2Collapsed = false; CenterSplitter(); break;
        }
    }

    private void CenterSplitter()
    {
        if (_editors.Panel1Collapsed || _editors.Panel2Collapsed) return;
        if (_editors.Width > 200) _editors.SplitterDistance = Math.Max(100, _editors.Width / 2 - _editors.SplitterWidth / 2);
    }

    /// <summary>Keep both sides on the same line when viewing side by side.</summary>
    private void SyncScroll()
    {
        if (_editors.Panel1Collapsed || _editors.Panel2Collapsed || _input.TextLength == 0 || _output.TextLength == 0) return;
        int li = _input.FirstVisibleLine, lo = _output.FirstVisibleLine;
        if (li != _lastInputLine)
        {
            _output.ScrollToLine(li);
            _lastInputLine = li;
            _lastOutputLine = _output.FirstVisibleLine;
        }
        else if (lo != _lastOutputLine)
        {
            _input.ScrollToLine(lo);
            _lastOutputLine = lo;
            _lastInputLine = _input.FirstVisibleLine;
        }
    }

    // ───────────────────────────── input ─────────────────────────────

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Control && e.KeyCode == Keys.Enter) { RunFakeify(); e.SuppressKeyPress = true; }
        else if (e.Control && e.Shift && e.KeyCode == Keys.V) { PasteAndFakeify(); e.SuppressKeyPress = true; }
        else if (e.Control && e.Shift && e.KeyCode == Keys.C) { CopyOutput(showStatus: true); e.SuppressKeyPress = true; }
        else if (e.Control && e.KeyCode is Keys.D1 or Keys.D2 or Keys.D3) { _view.SelectedIndex = e.KeyCode - Keys.D1; e.SuppressKeyPress = true; }
        else if (e.KeyCode == Keys.F1) { AboutForm.OpenUrl(ManualUrl); e.SuppressKeyPress = true; }
        else if (e.Control && e.KeyCode == Keys.O) { OpenDocumentWindow(null); e.SuppressKeyPress = true; }
        else if (e.KeyCode == Keys.F8)
        {
            var box = ActiveControl as HighlightBox ?? (_editors.Panel2Collapsed ? _input : _output);
            if (!box.GoToChange(forward: !e.Shift)) SetStatus("No highlighted changes to jump to.");
            e.SuppressKeyPress = true;
        }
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
                if (IsDocument(files[0]))
                {
                    OpenDocumentWindow(files[0]);
                    return;
                }
                var info = new FileInfo(files[0]);
                if (info.Length > 20 * 1024 * 1024)
                {
                    SetStatus("That file is over 20 MB — Fakeify is meant for samples. Paste a smaller excerpt.", error: true);
                    return;
                }
                _input.SetContent(File.ReadAllText(files[0]), null);
                SetStatus($"Loaded {info.Name}.");
            }
            else if (e.Data?.GetData(DataFormats.UnicodeText) is string text)
            {
                _input.SetContent(text, null);
            }
            RunFakeify();
        }
        catch (Exception ex)
        {
            SetStatus("Couldn't read that file: " + ex.Message, error: true);
        }
    }

    /// <summary>PDF, Word, Excel and PowerPoint files go to the "Fake a file" window instead of the text editor.</summary>
    private static bool IsDocument(string path)
    {
        if (Fakeify.Documents.DocumentFakeifier.IsDocumentFileName(path)) return true;
        try
        {
            using var f = File.OpenRead(path);
            var head = new byte[8];
            int n = f.Read(head, 0, head.Length);
            return n >= 5 && head[0] == '%' && head[1] == 'P' && head[2] == 'D' && head[3] == 'F';
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private DocumentForm? _documents;

    internal void OpenDocumentWindow(string? path)
    {
        if (_documents == null || _documents.IsDisposed)
        {
            _documents = new DocumentForm(() => CurrentOptions(), _settings, Icon);
            _documents.FormClosed += (_, _) => { if (!_demo) _settings.Save(); };
            _documents.Show(this);
        }
        else _documents.Activate();
        if (path != null) _ = _documents.OpenAsync(path);
    }

    protected override async void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_demo && !_closing) SaveSettings();
        if (_server.IsRunning && !_closing)
        {
            e.Cancel = true;
            _closing = true;
            await _server.StopAsync();
            Close();
            return;
        }
        _scrollSync.Stop();
        _liveTimer.Stop();
        base.OnFormClosing(e);
    }

    private void SaveSettings()
    {
        _settings.View = _view.SelectedIndex;
        _settings.Highlight = _highlight.Checked;
        _settings.FromFakeOptions(_fakeOptions);
        _settings.AutoCopy = _autoCopy.Checked;
        _settings.Live = _live.Checked;

        _settings.ServerPanelOpen = !_main.Panel2Collapsed;
        _settings.ServerPort = _server.Port;
        _settings.ServerApiKey = _server.ApiKey;
        _settings.ServerAllowPrivate = _server.AllowPrivate;
        _settings.ServerAllowRemote = _server.AllowRemote;
        _settings.Server = _server.Options;
        _settings.Save();
    }

    // ───────────────────────────── demo (README screenshots) ─────────────────────────────

    internal void LoadDemo()
    {
        _liveTimer.Stop();
        _input.SetContent(DemoData, null);
        _autoCopy.Checked = false;   // don't touch the clipboard when rendering the README screenshot
        RunFakeify(seed: 7);
        _autoCopy.Checked = true;
    }

    internal ServerPanel Server => _server;

    internal void OpenServerPanel() => SetServerPanel(true);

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

    private static Label MakeLabel(string text) =>
        new() { Text = text, AutoSize = true, ForeColor = Muted, Margin = new Padding(0, 4, 6, 0) };

    private static CheckBox MakeCheck(string text, bool isChecked) =>
        new() { Text = text, Checked = isChecked, AutoSize = true, Margin = new Padding(0, 3, 12, 0), BackColor = Color.Transparent };

    private static Panel MakeDivider() =>
        new() { Width = 1, Height = 20, BackColor = Border, Margin = new Padding(10, 2, 10, 0) };

    private static HighlightBox MakeEditor(Font font, bool readOnly, Color highlight) => new()
    {
        Font = font,
        Dock = DockStyle.Fill,
        ReadOnly = readOnly,
        BackColor = Color.White,
        HighlightColor = highlight,
    };

    private Control WrapEditor(HighlightBox editor, string title, string subtitle, string legend, Color legendColor)
    {
        var card = new Panel { Dock = DockStyle.Fill, BackColor = Border, Padding = new Padding(1) };
        var inner = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Padding = new Padding(10, 4, 4, 4) };
        var header = new Panel { Dock = DockStyle.Top, Height = 44, BackColor = Color.White };
        var t = new Label { Text = title, AutoSize = true, Location = new Point(0, 6), Font = new Font(Font.FontFamily, 8.5F, FontStyle.Bold), ForeColor = AccentDark };
        var s = new Label { Text = subtitle, AutoSize = true, Location = new Point(0, 24), ForeColor = Muted, Font = new Font(Font.FontFamily, 8.5F) };
        var l = new Label
        {
            Text = legend,
            AutoSize = true,
            BackColor = legendColor,
            ForeColor = Color.FromArgb(30, 30, 40),
            Font = new Font(Font.FontFamily, 8F),
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
        };
        header.Controls.Add(t);
        header.Controls.Add(s);
        header.Controls.Add(l);
        header.Layout += (_, _) => l.Location = new Point(header.Width - l.Width - 8, 6);
        _highlight.CheckedChanged += (_, _) => l.Visible = _highlight.Checked;
        l.Visible = _highlight.Checked;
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
