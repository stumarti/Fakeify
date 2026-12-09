using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace Fakeify.App;

/// <summary>A newer published release on GitHub.</summary>
internal sealed record UpdateInfo(Version Version, string Tag, string Name, string Notes, string PageUrl, UpdateAsset? Installer, UpdateAsset? Exe, UpdateAsset? SmallExe);

internal sealed record UpdateAsset(string Name, string Url, long Size, string? Sha256);

/// <summary>
/// Checks GitHub for a newer published release and installs it: with the installer when Fakeify was installed,
/// or by swapping the exe when it runs standalone. Downloads only from this repository's GitHub release assets
/// and checks them against the SHA-256 GitHub publishes.
/// </summary>
internal static class Updater
{
    private const string LatestReleaseApi = "https://api.github.com/repos/stumarti/Fakeify/releases/latest";

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = System.Net.DecompressionMethods.All, DefaultProxyCredentials = System.Net.CredentialCache.DefaultCredentials })
        {
            Timeout = TimeSpan.FromMinutes(5),
        };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Fakeify", AboutForm.Version));
        c.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return c;
    }

    public static Version CurrentVersion => System.Version.TryParse(AboutForm.Version, out var v) ? v : new Version(0, 0, 0);

    /// <summary>True when this copy was installed with Fakeify-Setup (the uninstaller sits next to it).</summary>
    public static bool IsInstalled =>
        File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe")) ||
        File.Exists(Path.Combine(Path.GetDirectoryName(Environment.ProcessPath ?? "") ?? "", "unins000.exe"));

    /// <summary>The latest published release if it's newer than this one, otherwise null.</summary>
    public static async Task<UpdateInfo?> CheckAsync(CancellationToken ct = default)
    {
        using var resp = await Http.GetAsync(LatestReleaseApi, ct);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
            throw new InvalidOperationException("No published release found (drafts don't count, and a private repository can't be checked without signing in).");
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var root = doc.RootElement;
        if (root.TryGetProperty("draft", out var d) && d.GetBoolean()) return null;
        if (root.TryGetProperty("prerelease", out var p) && p.GetBoolean()) return null;

        string tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!System.Version.TryParse(tag.TrimStart('v', 'V'), out var version) || version <= CurrentVersion) return null;

        UpdateAsset? Find(Func<string, bool> match)
        {
            foreach (var a in root.GetProperty("assets").EnumerateArray())
            {
                string name = a.GetProperty("name").GetString() ?? "";
                if (!match(name)) continue;
                string? digest = a.TryGetProperty("digest", out var dg) && dg.ValueKind == JsonValueKind.String ? dg.GetString() : null;
                return new UpdateAsset(name, a.GetProperty("browser_download_url").GetString() ?? "", a.GetProperty("size").GetInt64(),
                    digest != null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? digest[7..].ToLowerInvariant() : null);
            }
            return null;
        }

        return new UpdateInfo(
            version,
            tag,
            root.TryGetProperty("name", out var n) ? n.GetString() ?? tag : tag,
            root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "",
            root.TryGetProperty("html_url", out var h) ? h.GetString() ?? MainForm.RepoUrl + "/releases" : MainForm.RepoUrl + "/releases",
            Find(name => name.StartsWith("Fakeify-Setup-", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)),
            Find(name => name.Equals("Fakeify.exe", StringComparison.OrdinalIgnoreCase)),
            Find(name => name.Equals("Fakeify-small.exe", StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>Download and start installing. Returns true when the app should now exit.</summary>
    public static async Task<bool> InstallAsync(UpdateInfo update, IProgress<int> progress, CancellationToken ct = default)
    {
        string dir = Path.Combine(Path.GetTempPath(), "Fakeify-update-" + update.Version);
        Directory.CreateDirectory(dir);

        if (IsInstalled)
        {
            var asset = update.Installer ?? throw new InvalidOperationException("This release has no installer to update with. Download it from the releases page.");
            string setup = await DownloadAsync(asset, dir, progress, ct);
            // The installer remembers where and for whom Fakeify was installed, closes this app and reopens it afterwards.
            Process.Start(new ProcessStartInfo(setup, "/SILENT /SP- /NOCANCEL /SUPPRESSMSGBOXES /CLOSEAPPLICATIONS /RESTARTAPP=1") { UseShellExecute = true });
            return true;
        }

        // Standalone exe: download the same flavour, swap it in, restart.
        string current = Environment.ProcessPath ?? throw new InvalidOperationException("Can't tell where Fakeify is running from.");
        bool small = Path.GetFileName(current).Contains("small", StringComparison.OrdinalIgnoreCase);
        var exeAsset = (small ? update.SmallExe : update.Exe) ?? update.Exe ?? throw new InvalidOperationException("This release has no Fakeify.exe. Download it from the releases page.");
        string downloaded = await DownloadAsync(exeAsset, dir, progress, ct);

        // A running exe can be renamed (not overwritten) on Windows: move it aside, put the new one in its place.
        string old = current + ".old";
        try
        {
            if (File.Exists(old)) File.Delete(old);
            File.Move(current, old);
            File.Copy(downloaded, current);
        }
        catch (UnauthorizedAccessException)
        {
            if (!File.Exists(current) && File.Exists(old)) File.Move(old, current);
            throw new InvalidOperationException($"Fakeify can't replace itself in {Path.GetDirectoryName(current)} (no permission). Move Fakeify.exe to a folder you own, or use the installer.");
        }
        Process.Start(new ProcessStartInfo(current) { UseShellExecute = true });
        return true;
    }

    /// <summary>Remove the previous exe left behind by a standalone update.</summary>
    public static void CleanUpAfterUpdate()
    {
        try
        {
            string? current = Environment.ProcessPath;
            if (current != null && File.Exists(current + ".old"))
            {
                // The old process may take a moment to exit.
                for (int i = 0; i < 20; i++)
                {
                    try { File.Delete(current + ".old"); break; }
                    catch (IOException) { Thread.Sleep(250); }
                    catch (UnauthorizedAccessException) { Thread.Sleep(250); }
                }
            }
        }
        catch { /* not worth bothering the user about */ }
    }

    private static async Task<string> DownloadAsync(UpdateAsset asset, string dir, IProgress<int> progress, CancellationToken ct)
    {
        // Only this repository's release assets on GitHub.
        if (!Uri.TryCreate(asset.Url, UriKind.Absolute, out var uri) || uri.Scheme != "https" || !uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
            || !uri.AbsolutePath.StartsWith("/stumarti/Fakeify/releases/download/", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The update doesn't come from Fakeify's GitHub releases; not downloading it.");

        string path = Path.Combine(dir, asset.Name);
        using (var resp = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            long total = resp.Content.Headers.ContentLength ?? asset.Size;
            await using var input = await resp.Content.ReadAsStreamAsync(ct);
            await using var output = File.Create(path);
            var buffer = new byte[81920];
            long done = 0;
            int read, lastPercent = -1;
            while ((read = await input.ReadAsync(buffer, ct)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), ct);
                done += read;
                int percent = total > 0 ? (int)(done * 100 / total) : 0;
                if (percent != lastPercent) { progress.Report(percent); lastPercent = percent; }
            }
        }

        if (asset.Size > 0 && new FileInfo(path).Length != asset.Size)
            throw new InvalidOperationException("The download is incomplete. Try again.");
        if (asset.Sha256 != null)
        {
            await using var f = File.OpenRead(path);
            string actual = Convert.ToHexString(await SHA256.HashDataAsync(f, ct)).ToLowerInvariant();
            if (actual != asset.Sha256)
            {
                File.Delete(path);
                throw new InvalidOperationException("The download doesn't match the checksum GitHub published for it; it was deleted.");
            }
        }
        return path;
    }
}

/// <summary>"A new version is available" with the release notes.</summary>
internal sealed class UpdateForm : Form
{
    public enum Choice { Later, Install, Skip }

    public Choice Result { get; private set; } = Choice.Later;

    public UpdateForm(UpdateInfo update)
    {
        Text = "Fakeify update";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96F, 96F);
        ClientSize = new Size(520, 400);
        Font = new Font("Segoe UI", 9.75F);
        BackColor = Color.White;

        var title = new Label { Text = $"Fakeify {update.Version.ToString(3)} is available", AutoSize = true, Location = new Point(18, 16), Font = new Font("Segoe UI", 13F, FontStyle.Bold) };
        var current = new Label
        {
            Text = $"You have {Updater.CurrentVersion.ToString(3)}. " + (Updater.IsInstalled
                ? "The installer will update Fakeify and reopen it."
                : "Fakeify will download the new version, replace this exe and restart."),
            AutoSize = false, Size = new Size(484, 40), Location = new Point(18, 48), ForeColor = Color.FromArgb(100, 98, 115),
        };
        var notes = new TextBox
        {
            Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.FixedSingle, BackColor = Color.FromArgb(248, 247, 252),
            Location = new Point(18, 90), Size = new Size(484, 246),
            Text = (update.Notes.Length > 0 ? update.Notes : "No release notes.").Replace("\r\n", "\n").Replace("\n", "\r\n"),
        };
        var page = new LinkLabel { Text = "Open the release page", AutoSize = true, Location = new Point(18, 356), LinkColor = Color.FromArgb(124, 58, 237) };
        page.LinkClicked += (_, _) => AboutForm.OpenUrl(update.PageUrl);

        var install = new Button { Text = "Install now", Size = new Size(110, 32), Location = new Point(392, 350), FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(124, 58, 237), ForeColor = Color.White };
        install.FlatAppearance.BorderColor = install.BackColor;
        install.Click += (_, _) => { Result = Choice.Install; DialogResult = DialogResult.OK; };
        var later = new Button { Text = "Later", Size = new Size(90, 32), Location = new Point(294, 350), FlatStyle = FlatStyle.Flat };
        later.Click += (_, _) => { Result = Choice.Later; DialogResult = DialogResult.Cancel; };
        var skip = new Button { Text = "Skip this version", Size = new Size(124, 32), Location = new Point(166, 350), FlatStyle = FlatStyle.Flat };
        skip.Click += (_, _) => { Result = Choice.Skip; DialogResult = DialogResult.Cancel; };
        AcceptButton = install;
        CancelButton = later;
        Controls.AddRange(new Control[] { title, current, notes, page, skip, later, install });
    }
}
