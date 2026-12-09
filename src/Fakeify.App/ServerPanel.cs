using System.Net.Sockets;
using Fakeify.Proxy;

namespace Fakeify.App;

/// <summary>Start/stop the agent proxy from the app and watch requests go through it.</summary>
internal sealed class ServerPanel : UserControl
{
    private const int MaxLogEntries = 500;

    private readonly Button _startStop;
    private readonly Label _state;
    private readonly NumericUpDown _port;
    private readonly TextBox _apiKey;
    private readonly CheckBox _allowPrivate;
    private readonly CheckBox _allowRemote;
    private readonly ListView _log;
    private readonly List<Control> _settingsControls = new();
    private ProxyHost? _host;
    private string? _pemPath;
    private bool _busy;

    /// <summary>A request in the log was clicked.</summary>
    public event Action<ProxyLogEntry>? EntrySelected;

    /// <summary>Something worth showing in the status bar.</summary>
    public event Action<string, bool>? StatusMessage;

    /// <summary>The server started or stopped.</summary>
    public event Action<bool>? RunningChanged;

    public bool IsRunning => _host != null;

    /// <summary>Proxy, sign-in and proxy-mode settings (edited in the settings dialog).</summary>
    public ServerOptions Options { get; set; } = new();

    /// <summary>Gives the server the app's current aggressiveness switches.</summary>
    public Func<Fakeify.Core.FakeOptions>? OptionsProvider { get; set; }
    public string? BaseUrl => _host?.BaseUrl;

    public int Port { get => (int)_port.Value; set => _port.Value = Math.Clamp(value, (int)_port.Minimum, (int)_port.Maximum); }
    public string ApiKey { get => _apiKey.Text.Trim(); set => _apiKey.Text = value ?? ""; }
    public bool AllowPrivate { get => _allowPrivate.Checked; set => _allowPrivate.Checked = value; }
    public bool AllowRemote { get => _allowRemote.Checked; set => _allowRemote.Checked = value; }

    public ServerPanel(Color accent, Color border, Color muted)
    {
        BackColor = Color.White;
        Padding = new Padding(10, 6, 10, 8);

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Padding = new Padding(0, 0, 0, 4) };

        var title = new Label { Text = "AGENT SERVER", AutoSize = true, Font = new Font(Font.FontFamily, 8.5F, FontStyle.Bold), ForeColor = accent, Margin = new Padding(0, 8, 12, 0) };

        _startStop = new Button
        {
            Text = "Start server",
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(10, 2, 10, 2),
            FlatStyle = FlatStyle.Flat,
            BackColor = accent,
            ForeColor = Color.White,
            Font = new Font(Font, FontStyle.Bold),
            Cursor = Cursors.Hand,
            Margin = new Padding(0, 2, 10, 0),
        };
        _startStop.FlatAppearance.BorderColor = accent;
        _startStop.Click += async (_, _) => await ToggleAsync();

        _state = new Label { Text = "● Stopped", AutoSize = true, ForeColor = muted, Margin = new Padding(0, 8, 16, 0) };

        var portLabel = new Label { Text = "Port", AutoSize = true, ForeColor = muted, Margin = new Padding(0, 8, 4, 0) };
        _port = new NumericUpDown { Minimum = 1024, Maximum = 65535, Value = 5577, Width = 72, Margin = new Padding(0, 4, 12, 0) };

        var keyLabel = new Label { Text = "API key", AutoSize = true, ForeColor = muted, Margin = new Padding(0, 8, 4, 0) };
        _apiKey = new TextBox { Width = 140, PlaceholderText = "optional", Margin = new Padding(0, 4, 12, 0) };

        _allowPrivate = new CheckBox { Text = "Allow localhost / private sites", AutoSize = true, Margin = new Padding(0, 7, 12, 0) };
        _allowRemote = new CheckBox { Text = "Allow other computers", AutoSize = true, Margin = new Padding(0, 7, 12, 0) };

        var tips = new ToolTip();
        tips.SetToolTip(_apiKey, "If set, agents must send the header X-Fakeify-Key with this value.");
        tips.SetToolTip(_allowPrivate, "Off: the server refuses to fetch localhost, 10.x, 192.168.x and cloud metadata addresses.");
        tips.SetToolTip(_allowRemote, "Off: only programs on this PC can use the server. On: other machines on your network can too — set an API key.");

        var copyUrl = SmallButton("Copy proxy URL", border);
        copyUrl.Click += (_, _) => CopyText(CurrentBaseUrl() + "/proxy/", "Proxy URL copied.");
        tips.SetToolTip(copyUrl, "Put the address in front of any URL, e.g. …/proxy/https://api.example.com/users");

        var copyInstr = SmallButton("Copy agent instructions", border);
        copyInstr.Click += (_, _) => CopyText(
            ProxyHost.AgentInstructions(CurrentBaseUrl(), ApiKey.Length > 0 ? ApiKey : null,
                Options.ProxyMode ? (_host?.ProxyUrl ?? $"http://127.0.0.1:{Options.ProxyPort}") : null,
                Options.ProxyMode && Options.InterceptHttps ? _pemPath : null),
            "Agent instructions copied — paste them into your agent's prompt.");

        var settingsButton = SmallButton("Settings…", border);
        settingsButton.Click += (_, _) =>
        {
            using var dlg = new ServerSettingsForm(Options, IsRunning);
            if (dlg.ShowDialog(FindForm()) == DialogResult.OK)
            {
                Options = dlg.Result;
                StatusMessage?.Invoke(IsRunning ? "Settings saved — they apply the next time you start the server." : "Server settings saved.", false);
            }
        };
        tips.SetToolTip(settingsButton, "Outgoing proxy and login, signing in to sites, saved logins, and proxy mode (HTTP_PROXY / HTTPS_PROXY).");

        var clear = SmallButton("Clear log", border);
        clear.Click += (_, _) => _log!.Items.Clear();

        bar.Controls.AddRange(new Control[] { title, _startStop, _state, portLabel, _port, keyLabel, _apiKey, _allowPrivate, _allowRemote, settingsButton, copyUrl, copyInstr, clear });
        _settingsControls.AddRange(new Control[] { _port, _apiKey, _allowPrivate, _allowRemote });

        _log = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            MultiSelect = false,
            HideSelection = false,
            BorderStyle = BorderStyle.FixedSingle,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            ShowItemToolTips = true,
        };
        _log.Columns.Add("Time", 72);
        _log.Columns.Add("Status", 56);
        _log.Columns.Add("Method", 64);
        _log.Columns.Add("URL", 430);
        _log.Columns.Add("Format", 90);
        _log.Columns.Add("Faked", 56, HorizontalAlignment.Right);
        _log.Columns.Add("ms", 56, HorizontalAlignment.Right);
        _log.SelectedIndexChanged += (_, _) =>
        {
            if (_log.SelectedItems.Count == 1 && _log.SelectedItems[0].Tag is ProxyLogEntry entry)
            {
                if (entry.OriginalBody != null || entry.FakeBody != null) EntrySelected?.Invoke(entry);
                else StatusMessage?.Invoke($"{entry.Status} {entry.Url}: {entry.Error ?? "no body"}", entry.Status >= 400);
            }
        };
        _log.Resize += (_, _) => FitUrlColumn();

        var hint = new Label
        {
            Dock = DockStyle.Bottom,
            Height = 20,
            ForeColor = muted,
            Text = "Agents call  http://127.0.0.1:<port>/proxy/<any URL>  and get the response with fake values. Click a request to compare real and fake above.",
            TextAlign = ContentAlignment.BottomLeft,
        };

        Controls.Add(_log);
        Controls.Add(hint);
        Controls.Add(bar);
    }

    public async Task StartAsync()
    {
        if (_host != null || _busy) return;
        if (AllowRemote && ApiKey.Length == 0)
        {
            var answer = MessageBox.Show(FindForm(),
                "\"Allow other computers\" is on but there is no API key, so anyone on your network could use this server to fetch websites.\n\nStart anyway?",
                "Fakeify", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) return;
        }

        _busy = true;
        _startStop.Enabled = false;
        if (Options.ProxyMode && Options.ProxyPort == Port)
        {
            StatusMessage?.Invoke("The proxy port must be different from the API port — change one in Settings.", true);
            _busy = false;
            _startStop.Enabled = true;
            return;
        }
        var settings = Options.ToProxySettings(
            $"http://{(AllowRemote ? "0.0.0.0" : "127.0.0.1")}:{Port}",
            ApiKey.Length > 0 ? ApiKey : null,
            AllowPrivate,
            OptionsProvider == null ? null : () => (FakeOptionsFromUi() ?? new Fakeify.Core.FakeOptions()));
        ProxyHost? host = null;
        try
        {
            host = ProxyHost.Create(settings);
            host.RequestCompleted += OnRequest;
            await host.StartAsync();
            _host = host;
            if (host.CertificateAuthority is { } ca)
            {
                try { _pemPath = ca.ExportPemFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Fakeify", "fakeify-ca.pem")); }
                catch { _pemPath = null; }
            }
            StatusMessage?.Invoke($"Server running — agents can use {host.BaseUrl}/proxy/<any URL>" +
                (host.ProxyUrl != null ? $" or set HTTP(S)_PROXY to {host.ProxyUrl}" : ""), false);
        }
        catch (Exception ex)
        {
            if (host != null) await host.DisposeAsync();
            bool inUse = ex is IOException || ex.InnerException is SocketException || ex.Message.Contains("address already in use", StringComparison.OrdinalIgnoreCase);
            string why = ex is IOException io && io.Message.StartsWith("Proxy port") ? io.Message + " Pick another proxy port in Settings."
                : inUse ? $"Port {Port} is already in use — pick another port." : "Couldn't start the server: " + ex.Message;
            StatusMessage?.Invoke(why, true);
        }
        finally
        {
            _busy = false;
            _startStop.Enabled = true;
            UpdateState();
        }
    }

    public async Task StopAsync()
    {
        if (_host == null || _busy) return;
        _busy = true;
        _startStop.Enabled = false;
        var host = _host;
        _host = null;
        try
        {
            host.RequestCompleted -= OnRequest;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await host.StopAsync(cts.Token);
            await host.DisposeAsync();
            StatusMessage?.Invoke("Server stopped.", false);
        }
        catch (Exception ex)
        {
            StatusMessage?.Invoke("Server stopped with an error: " + ex.Message, true);
        }
        finally
        {
            _busy = false;
            _startStop.Enabled = true;
            UpdateState();
        }
    }

    /// <summary>Select the newest log entry (used for the README screenshot).</summary>
    internal void SelectNewest()
    {
        if (_log.Items.Count == 0) return;
        _log.Items[0].Selected = true;
        _log.Items[0].Focused = true;
    }

    // Called from server threads: read the switches on the UI thread.
    private Fakeify.Core.FakeOptions? FakeOptionsFromUi()
    {
        var provider = OptionsProvider;
        if (provider == null) return null;
        if (!InvokeRequired) return provider();
        try { return (Fakeify.Core.FakeOptions)Invoke(provider); } catch { return null; }
    }

    private Task ToggleAsync() => _host == null ? StartAsync() : StopAsync();

    private void OnRequest(ProxyLogEntry e)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(() => AddEntry(e)); } catch (InvalidOperationException) { /* closing */ }
    }

    private void AddEntry(ProxyLogEntry e)
    {
        var item = new ListViewItem(new[]
        {
            e.Time.ToString("HH:mm:ss"),
            e.Status.ToString(),
            e.Method,
            e.Url,
            e.Format ?? "",
            e.Error != null && e.Format == null ? "" : e.Replaced.ToString("N0"),
            e.Milliseconds.ToString("N0"),
        })
        {
            Tag = e,
            ToolTipText = e.Error ?? e.Url,
        };
        if (e.Status >= 400) item.ForeColor = Color.FromArgb(185, 28, 28);
        _log.Items.Insert(0, item);
        while (_log.Items.Count > MaxLogEntries) _log.Items.RemoveAt(_log.Items.Count - 1);
    }

    private void UpdateState()
    {
        bool running = _host != null;
        _startStop.Text = running ? "Stop server" : "Start server";
        _startStop.BackColor = running ? Color.FromArgb(220, 38, 38) : Color.FromArgb(124, 58, 237);
        _startStop.FlatAppearance.BorderColor = _startStop.BackColor;
        _state.Text = running ? $"● Running at {_host!.BaseUrl}" + (_host.ProxyUrl != null ? $" · proxy {_host.ProxyUrl}" : "") : "● Stopped";
        _state.ForeColor = running ? Color.FromArgb(22, 163, 74) : Color.FromArgb(100, 98, 115);
        foreach (var c in _settingsControls) c.Enabled = !running;
        RunningChanged?.Invoke(running);
    }

    private string CurrentBaseUrl() => _host?.BaseUrl ?? $"http://127.0.0.1:{Port}";

    private void CopyText(string text, string message)
    {
        try
        {
            Clipboard.SetText(text);
            StatusMessage?.Invoke(message, false);
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            StatusMessage?.Invoke("Couldn't open the clipboard — try again.", true);
        }
    }

    private void FitUrlColumn()
    {
        if (_log.Columns.Count < 7) return;
        int others = 0;
        for (int i = 0; i < _log.Columns.Count; i++) if (i != 3) others += _log.Columns[i].Width;
        _log.Columns[3].Width = Math.Max(200, _log.ClientSize.Width - others - 4);
    }

    private static Button SmallButton(string text, Color border)
    {
        var b = new Button
        {
            Text = text,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.White,
            Cursor = Cursors.Hand,
            Margin = new Padding(0, 2, 6, 0),
            Padding = new Padding(6, 0, 6, 0),
        };
        b.FlatAppearance.BorderColor = border;
        b.FlatAppearance.MouseOverBackColor = Color.FromArgb(243, 240, 255);
        return b;
    }
}
