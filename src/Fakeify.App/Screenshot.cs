using System.Drawing.Imaging;

namespace Fakeify.App;

/// <summary>Renders the main window with demo data to a PNG (used for the README).</summary>
internal static class Screenshot
{
    public static int Capture(string path)
    {
        try
        {
            using var form = new MainForm
            {
                StartPosition = FormStartPosition.Manual,
                Location = new Point(0, 0),
                Size = new Size(1100, 640),
                ShowInTaskbar = false,
            };
            form.LoadDemo();
            form.Show();
            for (int n = 0; n < 30; n++)
            {
                Application.DoEvents();
                Thread.Sleep(40);
            }

            using var bmp = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(bmp, new Rectangle(0, 0, form.Width, form.Height));
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            bmp.Save(path, ImageFormat.Png);
            form.Close();
            return 0;
        }
        catch (Exception ex)
        {
            File.WriteAllText(path + ".error.txt", ex.ToString());
            return 1;
        }
    }
}
