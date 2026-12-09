using Fakeify.Proxy;

namespace Fakeify.App;

/// <summary>Agent server settings: outgoing proxy and login, signing in to sites, saved logins and proxy mode.</summary>
internal sealed class ServerSettingsForm : Form
{
    private static readonly Color Muted = Color.FromArgb(100, 98, 115);
    private static readonly Color Accent = Color.FromArgb(124, 58, 237);

    private readonly ServerOptions _options;
    private readonly List<SiteCredential> _logins;

    // Connection
    private readonly RadioButton _upSystem, _upNone, _upCustom;
    private readonly TextBox _upUrl;
    private readonly RadioButton _loginWindows, _loginPassword, _loginNone;
    private readonly TextBox _upUser, _upPassword;

    // Sign-in
    private readonly CheckBox _windowsLogin;
    private readonly TextBox _windowsHosts;
    private readonly CheckBox _passCookies;
    private readonly ListView _loginList;

    // Proxy mode
    private readonly CheckBox _proxyMode;
    private readonly NumericUpDown _proxyPort;
    private readonly CheckBox _interceptHttps;
    private readonly Label _certStatus;

    public ServerOptions Result => _options;

    public ServerSettingsForm(ServerOptions options, bool running)
    {
        _options = options.Clone();
        _logins = _options.SavedLogins;

        Text = "Agent server settings";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96F, 96F);
        ClientSize = new Size(600, 560);
        Font = new Font("Segoe UI", 9.75F);
        BackColor = Color.White;

        var tabs = new TabControl { Location = new Point(12, 12), Size = new Size(576, 486) };
        var conn = new TabPage("Connection") { BackColor = Color.White, Padding = new Padding(12) };
        var signIn = new TabPage("Sign-in") { BackColor = Color.White, Padding = new Padding(12) };
        var proxy = new TabPage("Proxy mode") { BackColor = Color.White, Padding = new Padding(12) };
        tabs.TabPages.AddRange(new[] { conn, signIn, proxy });

        // ── Connection ─────────────────────────────────────────
        int y = 14;
        conn.Controls.Add(Heading("Outgoing connections go", 14, ref y));
        _upSystem = Radio(conn, "Through my system proxy (Windows proxy settings, auto-config scripts, HTTP(S)_PROXY)", 24, ref y);
        _upNone = Radio(conn, "Directly, without a proxy", 24, ref y);
        _upCustom = Radio(conn, "Through this proxy:", 24, ref y);
        _upUrl = new TextBox { Location = new Point(48, y), Width = 470, PlaceholderText = "http://proxy.company.com:8080" };
        conn.Controls.Add(_upUrl);
        y += 40;
        conn.Controls.Add(Heading("Log in to the proxy", 14, ref y));
        _loginWindows = Radio(conn, $"As me — current Windows login ({Environment.UserDomainName}\\{Environment.UserName})", 24, ref y);
        _loginPassword = Radio(conn, "With this user name and password:", 24, ref y);
        _upUser = new TextBox { Location = new Point(48, y), Width = 220, PlaceholderText = "DOMAIN\\user or user" };
        _upPassword = new TextBox { Location = new Point(280, y), Width = 238, UseSystemPasswordChar = true, PlaceholderText = "password" };
        conn.Controls.AddRange(new Control[] { _upUser, _upPassword });
        y += 34;
        _loginNone = Radio(conn, "No login", 24, ref y);
        y += 8;
        conn.Controls.Add(Note("The proxy password is stored encrypted with your Windows account. Requests to localhost and to " +
                               "sites the proxy settings exclude go direct.", 14, ref y));

        _upSystem.Checked = _options.UpstreamMode == "system";
        _upNone.Checked = _options.UpstreamMode == "none";
        _upCustom.Checked = _options.UpstreamMode == "custom";
        _upUrl.Text = _options.UpstreamProxyUrl;
        _loginWindows.Checked = _options.UpstreamLogin == "windows";
        _loginPassword.Checked = _options.UpstreamLogin == "password";
        _loginNone.Checked = _options.UpstreamLogin == "none";
        _upUser.Text = _options.UpstreamUser;
        _upPassword.Text = _options.UpstreamPassword;
        foreach (var r in new[] { _upSystem, _upNone, _upCustom, _loginWindows, _loginPassword, _loginNone }) r.CheckedChanged += (_, _) => UpdateEnabled();

        // ── Sign-in ────────────────────────────────────────────
        y = 14;
        _windowsLogin = Check(signIn, $"Sign in to intranet sites as me ({Environment.UserDomainName}\\{Environment.UserName}) when they ask", 14, ref y);
        signIn.Controls.Add(new Label { Text = "Only for these sites:", AutoSize = true, Location = new Point(38, y + 3), ForeColor = Muted });
        _windowsHosts = new TextBox { Location = new Point(170, y), Width = 360, PlaceholderText = "empty = intranet names and private addresses only" };
        signIn.Controls.Add(_windowsHosts);
        y += 32;
        signIn.Controls.Add(Note("Uses Kerberos/NTLM (Windows integrated sign-in). Your login is never offered to other sites, so a page can't harvest it. " +
                                 "Example list: intranet, *.corp.example.com, sharepoint.example.com", 38, ref y));
        _passCookies = Check(signIn, "Pass the agent's cookies through, and send Set-Cookie back to it", 14, ref y);
        signIn.Controls.Add(Note("Off: cookies are dropped both ways. The agent's own Authorization header is always passed to the site it asked for.", 38, ref y));

        signIn.Controls.Add(Heading("Saved logins", 14, ref y));
        _loginList = new ListView
        {
            Location = new Point(14, y), Size = new Size(430, 148), View = View.Details, FullRowSelect = true, MultiSelect = false,
            HeaderStyle = ColumnHeaderStyle.Nonclickable, HideSelection = false,
        };
        _loginList.Columns.Add("Site", 190);
        _loginList.Columns.Add("Type", 120);
        _loginList.Columns.Add("Name", 110);
        _loginList.DoubleClick += (_, _) => EditLogin();
        var add = SmallButton("Add…", 454, y);
        add.Click += (_, _) => AddLogin();
        var edit = SmallButton("Edit…", 454, y + 34);
        edit.Click += (_, _) => EditLogin();
        var remove = SmallButton("Remove", 454, y + 68);
        remove.Click += (_, _) =>
        {
            if (_loginList.SelectedItems.Count == 1 && _loginList.SelectedItems[0].Tag is SiteCredential c) { _logins.Remove(c); RefreshLogins(); }
        };
        signIn.Controls.AddRange(new Control[] { _loginList, add, edit, remove });
        y += 156;
        signIn.Controls.Add(Note("Added to requests for matching sites only when the agent doesn't send its own login — never after a redirect to " +
                                 "another site. Stored encrypted with your Windows account.", 14, ref y));

        _windowsLogin.Checked = _options.WindowsLogin;
        _windowsHosts.Text = _options.WindowsLoginHosts;
        _passCookies.Checked = _options.PassCookies;
        _windowsLogin.CheckedChanged += (_, _) => UpdateEnabled();
        RefreshLogins();

        // ── Proxy mode ─────────────────────────────────────────
        y = 14;
        _proxyMode = Check(proxy, "Let agents use Fakeify as their proxy (HTTP_PROXY / HTTPS_PROXY)", 14, ref y);
        proxy.Controls.Add(new Label { Text = "Proxy port", AutoSize = true, Location = new Point(38, y + 3), ForeColor = Muted });
        _proxyPort = new NumericUpDown { Location = new Point(118, y), Width = 80, Minimum = 1024, Maximum = 65535, Value = Math.Clamp(_options.ProxyPort, 1024, 65535) };
        proxy.Controls.Add(_proxyPort);
        y += 34;
        proxy.Controls.Add(Note("Agents then call real URLs; every response comes back faked. The API key, if set, is the proxy password " +
                                "(http://fakeify:<key>@127.0.0.1:port).", 38, ref y));
        _interceptHttps = Check(proxy, "Fake HTTPS too (uses a local Fakeify certificate)", 14, ref y);
        proxy.Controls.Add(Note("Off: HTTPS requests through the proxy are refused — they are never passed through unfaked.", 38, ref y));

        proxy.Controls.Add(Heading("Fakeify certificate", 14, ref y));
        _certStatus = new Label { AutoSize = false, Size = new Size(520, 40), Location = new Point(14, y), ForeColor = Color.FromArgb(40, 38, 52) };
        proxy.Controls.Add(_certStatus);
        y += 44;
        var trust = SmallButton("Trust on this PC", 14, y, 140);
        trust.Click += (_, _) => WithCa(ca => { ca.Trust(); UpdateCertStatus(); });
        var untrust = SmallButton("Stop trusting", 162, y, 120);
        untrust.Click += (_, _) => WithCa(ca => { ca.Untrust(); UpdateCertStatus(); });
        var export = SmallButton("Export certificate…", 290, y, 150);
        export.Click += (_, _) => WithCa(ExportCertificate);
        proxy.Controls.AddRange(new Control[] { trust, untrust, export });
        y += 40;
        proxy.Controls.Add(Note("Trusting it lets Windows programs (and agents using the Windows store) accept Fakeify's faked HTTPS. " +
                                "For Node, Python, curl and others, export it and point them at the file (NODE_EXTRA_CA_CERTS, REQUESTS_CA_BUNDLE, " +
                                "SSL_CERT_FILE, curl --cacert). The private key stays in your Windows certificate store and never leaves this PC.", 14, ref y));

        _proxyMode.Checked = _options.ProxyMode;
        _interceptHttps.Checked = _options.InterceptHttps;
        _proxyMode.CheckedChanged += (_, _) => UpdateEnabled();
        UpdateCertStatus();

        // ── Buttons ────────────────────────────────────────────
        var note = new Label
        {
            Text = running ? "Changes apply the next time you start the server." : "",
            AutoSize = true, Location = new Point(14, 516), ForeColor = Muted,
        };
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Size = new Size(90, 30), Location = new Point(400, 512), FlatStyle = FlatStyle.Flat, BackColor = Accent, ForeColor = Color.White };
        ok.FlatAppearance.BorderColor = Accent;
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Size = new Size(90, 30), Location = new Point(498, 512), FlatStyle = FlatStyle.Flat, BackColor = Color.White };
        ok.Click += (_, _) => Save();
        AcceptButton = ok;
        CancelButton = cancel;
        Controls.AddRange(new Control[] { tabs, note, ok, cancel });
        UpdateEnabled();
    }

    private void Save()
    {
        _options.UpstreamMode = _upNone.Checked ? "none" : _upCustom.Checked ? "custom" : "system";
        _options.UpstreamProxyUrl = _upUrl.Text.Trim();
        _options.UpstreamLogin = _loginPassword.Checked ? "password" : _loginNone.Checked ? "none" : "windows";
        _options.UpstreamUser = _upUser.Text.Trim();
        _options.UpstreamPassword = _upPassword.Text;
        _options.WindowsLogin = _windowsLogin.Checked;
        _options.WindowsLoginHosts = _windowsHosts.Text.Trim();
        _options.PassCookies = _passCookies.Checked;
        _options.SavedLogins = _logins;
        _options.ProxyMode = _proxyMode.Checked;
        _options.ProxyPort = (int)_proxyPort.Value;
        _options.InterceptHttps = _interceptHttps.Checked;
    }

    private void UpdateEnabled()
    {
        _upUrl.Enabled = _upCustom.Checked;
        bool usesProxy = !_upNone.Checked;
        _loginWindows.Enabled = _loginPassword.Enabled = _loginNone.Enabled = usesProxy;
        _upUser.Enabled = _upPassword.Enabled = usesProxy && _loginPassword.Checked;
        _windowsHosts.Enabled = _windowsLogin.Checked;
        _proxyPort.Enabled = _interceptHttps.Enabled = _proxyMode.Checked;
    }

    // ── saved logins ───────────────────────────────────────────

    private void RefreshLogins()
    {
        _loginList.Items.Clear();
        foreach (var c in _logins)
            _loginList.Items.Add(new ListViewItem(new[] { c.Site, SavedLoginForm.KindName(c.Kind), c.Name ?? "" }) { Tag = c });
    }

    private void AddLogin()
    {
        using var dlg = new SavedLoginForm(new SiteCredential());
        if (dlg.ShowDialog(this) == DialogResult.OK) { _logins.Add(dlg.Result); RefreshLogins(); }
    }

    private void EditLogin()
    {
        if (_loginList.SelectedItems.Count != 1 || _loginList.SelectedItems[0].Tag is not SiteCredential c) return;
        using var dlg = new SavedLoginForm(c);
        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            _logins[_logins.IndexOf(c)] = dlg.Result;
            RefreshLogins();
        }
    }

    // ── certificate ────────────────────────────────────────────

    private static CertificateAuthority? _ca;

    private void WithCa(Action<CertificateAuthority> action)
    {
        try
        {
            _ca ??= CertificateAuthority.LoadOrCreate();
            action(_ca);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Fakeify certificate", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        UpdateCertStatus();
    }

    private void UpdateCertStatus()
    {
        try
        {
            _ca ??= CertificateAuthority.LoadOrCreate();
            bool trusted = _ca.IsTrusted();
            _certStatus.Text = (trusted ? "✔ Trusted on this PC" : "Not trusted on this PC") +
                               $" — {_ca.Root.Subject.Split(',')[0][3..]}, valid until {_ca.Root.NotAfter:d}.";
            _certStatus.ForeColor = trusted ? Color.FromArgb(22, 128, 61) : Color.FromArgb(40, 38, 52);
        }
        catch (Exception ex)
        {
            _certStatus.Text = "Couldn't open the Fakeify certificate: " + ex.Message;
        }
    }

    private void ExportCertificate(CertificateAuthority ca)
    {
        using var dlg = new SaveFileDialog
        {
            Title = "Export the Fakeify certificate",
            FileName = "fakeify-ca.pem",
            Filter = "PEM certificate (*.pem)|*.pem|DER certificate (*.cer)|*.cer",
            OverwritePrompt = true,
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        if (dlg.FilterIndex == 2) File.WriteAllBytes(dlg.FileName, ca.Root.Export(System.Security.Cryptography.X509Certificates.X509ContentType.Cert));
        else ca.ExportPemFile(dlg.FileName);
        MessageBox.Show(this, "Saved. Point your agent at this file, e.g.\n\nNODE_EXTRA_CA_CERTS=" + dlg.FileName +
                              "\nREQUESTS_CA_BUNDLE=" + dlg.FileName + "\ncurl --cacert \"" + dlg.FileName + "\"",
            "Fakeify certificate", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    // ── layout helpers ─────────────────────────────────────────

    private Label Heading(string text, int x, ref int y)
    {
        var l = new Label { Text = text, AutoSize = true, Location = new Point(x, y), Font = new Font(Font, FontStyle.Bold), ForeColor = Color.FromArgb(30, 27, 46) };
        y += 26;
        return l;
    }

    private Label Note(string text, int x, ref int y)
    {
        var font = new Font(Font.FontFamily, 8.5F);
        int width = 540 - x;
        // Grow to fit the text so long notes are never cut off.
        int height = TextRenderer.MeasureText(text, font, new Size(width, 0), TextFormatFlags.WordBreak).Height + 4;
        var l = new Label { Text = text, AutoSize = false, Location = new Point(x, y), Size = new Size(width, height), ForeColor = Muted, Font = font };
        y += height + 8;
        return l;
    }

    private static RadioButton Radio(Control parent, string text, int x, ref int y)
    {
        var r = new RadioButton { Text = text, AutoSize = true, Location = new Point(x, y) };
        parent.Controls.Add(r);
        y += 26;
        return r;
    }

    private static CheckBox Check(Control parent, string text, int x, ref int y)
    {
        var c = new CheckBox { Text = text, AutoSize = true, Location = new Point(x, y) };
        parent.Controls.Add(c);
        y += 28;
        return c;
    }

    private static Button SmallButton(string text, int x, int y, int width = 90) =>
        new() { Text = text, Location = new Point(x, y), Size = new Size(width, 28), FlatStyle = FlatStyle.Flat, BackColor = Color.White };
}

/// <summary>Add or edit one saved login.</summary>
internal sealed class SavedLoginForm : Form
{
    private readonly TextBox _site, _name, _secret;
    private readonly ComboBox _kind;
    private readonly Label _nameLabel, _secretLabel, _hint;

    public SiteCredential Result { get; private set; }

    public static string KindName(SiteCredentialKind k) => k switch
    {
        SiteCredentialKind.Bearer => "Bearer token",
        SiteCredentialKind.Basic => "User name + password",
        SiteCredentialKind.Header => "Custom header",
        _ => "Windows login",
    };

    public SavedLoginForm(SiteCredential existing)
    {
        Result = existing;
        Text = "Saved login";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96F, 96F);
        ClientSize = new Size(460, 268);
        Font = new Font("Segoe UI", 9.75F);
        BackColor = Color.White;

        Controls.Add(new Label { Text = "Site", AutoSize = true, Location = new Point(16, 20) });
        _site = new TextBox { Location = new Point(130, 16), Width = 310, Text = existing.Site, PlaceholderText = "api.example.com, *.example.com or https://host/path/" };
        Controls.Add(new Label { Text = "Type", AutoSize = true, Location = new Point(16, 56) });
        _kind = new ComboBox { Location = new Point(130, 52), Width = 200, DropDownStyle = ComboBoxStyle.DropDownList };
        foreach (SiteCredentialKind k in Enum.GetValues<SiteCredentialKind>()) _kind.Items.Add(KindName(k));
        _kind.SelectedIndex = (int)existing.Kind;
        _nameLabel = new Label { AutoSize = true, Location = new Point(16, 92) };
        _name = new TextBox { Location = new Point(130, 88), Width = 310, Text = existing.Name ?? "" };
        _secretLabel = new Label { AutoSize = true, Location = new Point(16, 128) };
        _secret = new TextBox { Location = new Point(130, 124), Width = 250, Text = existing.Secret ?? "", UseSystemPasswordChar = true };
        var show = new CheckBox { Text = "Show", AutoSize = true, Location = new Point(388, 126) };
        show.CheckedChanged += (_, _) => _secret.UseSystemPasswordChar = !show.Checked;
        _hint = new Label { AutoSize = false, Location = new Point(16, 160), Size = new Size(426, 56), ForeColor = Color.FromArgb(100, 98, 115), Font = new Font(Font.FontFamily, 8.5F) };

        var ok = new Button { Text = "OK", Size = new Size(90, 30), Location = new Point(254, 224), FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(124, 58, 237), ForeColor = Color.White };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Size = new Size(90, 30), Location = new Point(352, 224), FlatStyle = FlatStyle.Flat };
        ok.Click += (_, _) =>
        {
            var kind = (SiteCredentialKind)_kind.SelectedIndex;
            if (_site.Text.Trim().Length == 0) { MessageBox.Show(this, "Enter the site this login is for.", Text); return; }
            if (kind is SiteCredentialKind.Basic or SiteCredentialKind.Header && _name.Text.Trim().Length == 0) { MessageBox.Show(this, kind == SiteCredentialKind.Basic ? "Enter the user name." : "Enter the header name.", Text); return; }
            Result = new SiteCredential
            {
                Site = _site.Text.Trim(),
                Kind = kind,
                Name = kind is SiteCredentialKind.Basic or SiteCredentialKind.Header ? _name.Text.Trim() : null,
                Secret = kind == SiteCredentialKind.WindowsLogin ? null : _secret.Text,
            };
            DialogResult = DialogResult.OK;
        };
        _kind.SelectedIndexChanged += (_, _) => UpdateLabels();
        AcceptButton = ok;
        CancelButton = cancel;
        Controls.AddRange(new Control[] { _site, _kind, _nameLabel, _name, _secretLabel, _secret, show, _hint, ok, cancel });
        UpdateLabels();
    }

    private void UpdateLabels()
    {
        var kind = (SiteCredentialKind)_kind.SelectedIndex;
        _nameLabel.Text = kind == SiteCredentialKind.Header ? "Header name" : "User name";
        _secretLabel.Text = kind switch { SiteCredentialKind.Bearer => "Token", SiteCredentialKind.Header => "Header value", _ => "Password" };
        _name.Visible = _nameLabel.Visible = kind is SiteCredentialKind.Basic or SiteCredentialKind.Header;
        _secret.Visible = _secretLabel.Visible = kind != SiteCredentialKind.WindowsLogin;
        _hint.Text = kind switch
        {
            SiteCredentialKind.Bearer => "Sends \"Authorization: Bearer <token>\" to this site when the agent doesn't send its own.",
            SiteCredentialKind.Basic => "Sends HTTP Basic sign-in to this site when the agent doesn't send its own.",
            SiteCredentialKind.Header => "Adds the header (for example X-Api-Key) to requests for this site.",
            _ => $"Signs in as {Environment.UserDomainName}\\{Environment.UserName} (Kerberos/NTLM) when this site asks.",
        };
    }
}
