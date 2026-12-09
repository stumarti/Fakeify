using System.Diagnostics;
using System.Reflection;

namespace Fakeify.App;

internal sealed class AboutForm : Form
{
    private static readonly Color Accent = Color.FromArgb(91, 33, 182);
    private static readonly Color Muted = Color.FromArgb(100, 98, 115);

    public AboutForm() : this(null, true, null) { }

    /// <param name="checkNow">Runs a manual update check (null hides the button).</param>
    /// <param name="autoCheck">Whether automatic checks are on.</param>
    /// <param name="setAutoCheck">Called when the checkbox changes.</param>
    public AboutForm(Func<Task>? checkNow, bool autoCheck, Action<bool>? setAutoCheck)
    {
        Text = "About Fakeify";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96F, 96F);
        ClientSize = new Size(480, 408);
        BackColor = Color.White;
        Font = new Font("Segoe UI", 9.75F);

        var icon = new PictureBox
        {
            Location = new Point(24, 24),
            Size = new Size(64, 64),
            SizeMode = PictureBoxSizeMode.Zoom,
        };
        using (var stream = typeof(AboutForm).Assembly.GetManifestResourceStream("Fakeify.App.fakeify.ico"))
        {
            if (stream != null)
            {
                using var ico = new Icon(stream, 64, 64);
                icon.Image = ico.ToBitmap();
            }
        }

        var name = new Label { Text = "Fakeify", AutoSize = true, Location = new Point(104, 26), Font = new Font("Segoe UI", 18F, FontStyle.Bold), ForeColor = Color.FromArgb(30, 27, 46) };
        var version = new Label { Text = "Version " + Version, AutoSize = true, Location = new Point(107, 64), ForeColor = Muted };

        var description = new Label
        {
            Text = "Paste real data, get realistic fake data back — same structure, same field names, same types, " +
                   "none of the real values. Made for safely giving AI agents, tickets, demos and tests a sample.\n\n" +
                   "Everything runs on this computer. Nothing you paste is sent anywhere; the agent server only " +
                   "fetches the URLs your agents ask for, and only while you have it running.",
            Location = new Point(24, 106),
            Size = new Size(432, 150),
            ForeColor = Color.FromArgb(40, 38, 52),
        };

        var links = new FlowLayoutPanel { Location = new Point(20, 262), Size = new Size(440, 28), WrapContents = false };
        links.Controls.Add(MakeLink("User manual", MainForm.ManualUrl));
        links.Controls.Add(MakeLink("GitHub", MainForm.RepoUrl));
        links.Controls.Add(MakeLink("Releases", MainForm.RepoUrl + "/releases"));
        links.Controls.Add(MakeLink("Report a problem", MainForm.RepoUrl + "/issues"));

        var license = new Label
        {
            Text = "MIT License · © 2026 stumarti · Fake emails use reserved example domains.",
            AutoSize = true,
            Location = new Point(24, 296),
            ForeColor = Muted,
            Font = new Font("Segoe UI", 8.5F),
        };

        var ok = new Button
        {
            Text = "OK",
            DialogResult = DialogResult.OK,
            Size = new Size(88, 30),
            Location = new Point(368, 362),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(124, 58, 237),
            ForeColor = Color.White,
        };
        ok.FlatAppearance.BorderColor = ok.BackColor;
        AcceptButton = ok;
        CancelButton = ok;

        var check = new Button { Text = "Check for updates", Size = new Size(150, 30), Location = new Point(24, 326), FlatStyle = FlatStyle.Flat, BackColor = Color.White, Visible = checkNow != null };
        check.Click += async (_, _) =>
        {
            check.Enabled = false;
            check.Text = "Checking…";
            try { await checkNow!(); }
            finally { if (!check.IsDisposed) { check.Enabled = true; check.Text = "Check for updates"; } }
        };
        var auto = new CheckBox { Text = "Check automatically once a day", AutoSize = true, Location = new Point(186, 332), Checked = autoCheck, Visible = setAutoCheck != null };
        auto.CheckedChanged += (_, _) => setAutoCheck?.Invoke(auto.Checked);
        Controls.AddRange(new Control[] { icon, name, version, description, links, license, check, auto, ok });
    }

    public static string Version
    {
        get
        {
            var info = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                       ?? Application.ProductVersion;
            int plus = info.IndexOf('+');   // drop the "+commit" suffix the SDK appends
            return plus > 0 ? info[..plus] : info;
        }
    }

    public static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show("Couldn't open your browser: " + ex.Message + "\n\n" + url, "Fakeify", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    private static LinkLabel MakeLink(string text, string url)
    {
        var link = new LinkLabel
        {
            Text = text,
            AutoSize = true,
            LinkColor = Accent,
            ActiveLinkColor = Color.FromArgb(219, 39, 119),
            Margin = new Padding(4, 4, 14, 0),
        };
        link.LinkClicked += (_, _) => OpenUrl(url);
        return link;
    }
}
