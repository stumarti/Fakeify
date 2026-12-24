namespace Fakeify.App;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        Updater.CleanUpAfterUpdate();

        // Used by the GitHub Actions build to capture the README screenshot:  Fakeify.exe --screenshot docs\screenshot.png
        int i = Array.IndexOf(args, "--screenshot");
        if (i >= 0 && i + 1 < args.Length)
            return Screenshot.Capture(args[i + 1]);

        // "Fakeify.exe statement.pdf" (Explorer's "Make a fake copy with Fakeify" menu) opens the file window straight away.
        string? document = args.FirstOrDefault(a => !a.StartsWith("--") && File.Exists(a));
        var main = new MainForm();
        if (document != null) main.Shown += (_, _) => main.OpenDocumentWindow(Path.GetFullPath(document));
        Application.Run(main);
        return 0;
    }
}
