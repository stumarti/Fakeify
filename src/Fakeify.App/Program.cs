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

        Application.Run(new MainForm());
        return 0;
    }
}
