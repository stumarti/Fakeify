using System.Drawing.Imaging;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;

namespace Fakeify.App;

/// <summary>
/// Renders the main window with demo data to PNGs for the README (run by the GitHub Actions build):
///   screenshot.png         — side by side with the changes highlighted
///   screenshot-server.png  — the agent server running, with a real request through it selected
/// </summary>
internal static class Screenshot
{
    [DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

    private const uint PW_RENDERFULLCONTENT = 2;

    private const string DemoApiResponse = """
        {
          "order": {
            "id": "ORD-2024-88123",
            "placed_at": "2024-11-02T14:22:05Z",
            "customer": { "name": "Jonathan Harker", "email": "jharker@exeter-law.co.uk", "phone": "+44 20 7946 0321" },
            "shipping": { "street": "14 Carfax Lane", "city": "Exeter", "postcode": "EX1 1AA", "country": "GB" },
            "items": [
              { "sku": "BK-1897", "name": "Leather-bound journal", "qty": 2, "price": 19.99 },
              { "sku": "PN-0042", "name": "Fountain pen", "qty": 1, "price": 64.50 }
            ],
            "total": 104.48,
            "paid": true,
            "status": "shipped"
          }
        }
        """;

    public static int Capture(string path)
    {
        try
        {
            using var form = new MainForm(demo: true)
            {
                StartPosition = FormStartPosition.Manual,
                Location = new Point(0, 0),
                Size = new Size(1180, 700),
                ShowInTaskbar = false,
            };
            form.LoadDemo();
            form.Show();
            Pump(800);
            Save(form, path);

            string Sibling(string suffix) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, Path.GetFileNameWithoutExtension(path) + suffix + ".png");
            try
            {
                var dropDown = form.OpenAggressivenessForScreenshot();
                Pump(600);
                if (dropDown != null)
                {
                    Save(dropDown, Sibling("-aggressiveness"));
                    dropDown.Close();
                }
                Pump(200);
            }
            catch (Exception ex)
            {
                File.AppendAllText(path + ".error.txt", "Aggressiveness screenshot: " + ex);
            }

            try
            {
                var demo = new ServerOptions { ProxyMode = true, WindowsLogin = true, WindowsLoginHosts = "intranet, *.corp.example.com" };
                demo.SavedLogins = new List<Fakeify.Proxy.SiteCredential>
                {
                    new() { Site = "api.example.com", Kind = Fakeify.Proxy.SiteCredentialKind.Bearer, Secret = "demo" },
                    new() { Site = "*.corp.example.com", Kind = Fakeify.Proxy.SiteCredentialKind.WindowsLogin },
                };
                using var settings = new ServerSettingsForm(demo, running: false) { StartPosition = FormStartPosition.Manual, Location = new Point(40, 40) };
                settings.Show(form);
                var tabs = settings.Controls.OfType<TabControl>().First();
                foreach (var (index, suffix) in new[] { (0, "-settings-connection"), (1, "-settings-signin"), (2, "-settings-proxy") })
                {
                    tabs.SelectedIndex = index;
                    Pump(400);
                    Save(settings, Sibling(suffix));
                }
                settings.Close();
            }
            catch (Exception ex)
            {
                File.AppendAllText(path + ".error.txt", "Settings screenshot: " + ex);
            }

            try
            {
                using var about = new AboutForm(() => Task.CompletedTask, true, _ => { }) { StartPosition = FormStartPosition.Manual, Location = new Point(60, 60) };
                about.Show(form);
                Pump(500);
                Save(about, Sibling("-about"));
                about.Close();
            }
            catch (Exception ex)
            {
                File.AppendAllText(path + ".error.txt", "About screenshot: " + ex);
            }

            try
            {
                // The "Fake a file" window with the sample bank statement.
                var sample = FindSample(Path.Combine("samples", "documents", "bank-statement.pdf"));
                if (sample != null)
                {
                    using var docs = new DocumentForm(() => form.CurrentOptions(1234), new AppSettings(), form.Icon)
                    {
                        StartPosition = FormStartPosition.Manual, Location = new Point(30, 30), Size = new Size(1180, 760), ShowInTaskbar = false,
                    };
                    docs.Show(form);
                    RunOnUi(docs.LoadForScreenshotAsync(sample));
                    Pump(800);
                    Save(docs, Sibling("-documents"));
                    docs.Close();
                }
            }
            catch (Exception ex)
            {
                File.AppendAllText(path + ".error.txt", "Documents screenshot: " + ex);
            }

            try
            {
                CaptureServer(form);
                Save(form, Sibling("-server"));
            }
            catch (Exception ex)
            {
                File.AppendAllText(path + ".error.txt", "Server screenshot: " + ex);
            }
            finally
            {
                RunOnUi(form.Server.StopAsync());
            }

            form.Close();
            return 0;
        }
        catch (Exception ex)
        {
            File.WriteAllText(path + ".error.txt", ex.ToString());
            return 1;
        }
    }

    private static string? FindSample(string relative)
    {
        for (var dir = new DirectoryInfo(Environment.CurrentDirectory); dir != null; dir = dir.Parent)
        {
            var p = Path.Combine(dir.FullName, relative);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    private static void CaptureServer(MainForm form)
    {
        // A tiny local "live API" to call through the proxy.
        using var upstream = new HttpListener();
        upstream.Prefixes.Add("http://127.0.0.1:5598/");
        upstream.Start();
        _ = Task.Run(async () =>
        {
            while (upstream.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = await upstream.GetContextAsync(); } catch { return; }
                var bytes = Encoding.UTF8.GetBytes(DemoApiResponse);
                ctx.Response.ContentType = "application/json; charset=utf-8";
                ctx.Response.ContentLength64 = bytes.Length;
                await ctx.Response.OutputStream.WriteAsync(bytes);
                ctx.Response.Close();
            }
        });

        form.Size = new Size(1180, 860);
        form.OpenServerPanel();
        form.Server.Port = 5599;
        form.Server.AllowPrivate = true;
        RunOnUi(form.Server.StartAsync());

        using var http = new HttpClient();
        foreach (var url in new[] { "https://api.example.com/v1/accounts", "http://127.0.0.1:5598/api/orders/88123" })
        {
            // Run the request off the UI thread and keep pumping messages: the server reads the app's settings on the UI thread.
            try { RunOnUi(Task.Run(async () => (await http.GetAsync("http://127.0.0.1:5599/proxy/" + url)).Dispose())); }
            catch { /* the first one may fail without internet; it still shows in the log */ }
            Pump(200);
        }
        Pump(500);
        form.Server.SelectNewest();
        Pump(800);
        upstream.Stop();
    }

    private static void RunOnUi(Task task)
    {
        while (!task.IsCompleted) Pump(20);
        task.GetAwaiter().GetResult();
    }

    private static void Pump(int ms)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < until)
        {
            Application.DoEvents();
            Thread.Sleep(15);
        }
    }

    private static void Save(Control form, string path)
    {
        using var bmp = new Bitmap(form.Width, form.Height);
        using (var g = Graphics.FromImage(bmp))
        {
            // PrintWindow renders rich-text boxes correctly (DrawToBitmap leaves them blank).
            IntPtr hdc = g.GetHdc();
            bool ok;
            try { ok = PrintWindow(form.Handle, hdc, PW_RENDERFULLCONTENT); }
            finally { g.ReleaseHdc(hdc); }
            if (!ok) g.CopyFromScreen(form.Location, Point.Empty, form.Size);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        bmp.Save(path, ImageFormat.Png);
    }
}
