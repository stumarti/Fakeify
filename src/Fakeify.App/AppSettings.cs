using System.Text.Json;

namespace Fakeify.App;

/// <summary>Remembered choices, stored in %APPDATA%\Fakeify\settings.json.</summary>
internal sealed class AppSettings
{
    public int View { get; set; }
    public bool Highlight { get; set; } = true;
    public bool Consistent { get; set; } = true;
    public bool AutoCopy { get; set; } = true;
    public bool Live { get; set; } = true;
    public bool KeepKeys { get; set; } = true;

    /// <summary>Aggressiveness switch states by id (null = use Balanced, plus the older Consistent/KeepKeys settings).</summary>
    public Dictionary<string, bool>? Switches { get; set; }

    public Fakeify.Core.FakeOptions ToFakeOptions()
    {
        var o = new Fakeify.Core.FakeOptions { ConsistentValues = Consistent, PreserveKeys = KeepKeys };
        if (Switches != null)
            foreach (var (id, on) in Switches) Fakeify.Core.Aggressiveness.TrySet(o, id, on);
        return o;
    }

    public void FromFakeOptions(Fakeify.Core.FakeOptions o)
    {
        Switches = Fakeify.Core.Aggressiveness.Switches.ToDictionary(s => s.Id, s => s.Get(o));
        Consistent = o.ConsistentValues;
        KeepKeys = o.PreserveKeys;
    }
    public bool ServerPanelOpen { get; set; }
    public int ServerPort { get; set; } = 5577;
    public string ServerApiKey { get; set; } = "";
    public bool ServerAllowPrivate { get; set; }
    public bool ServerAllowRemote { get; set; }
    public ServerOptions Server { get; set; } = new();

    public bool DocumentWatermark { get; set; } = true;
    public bool DocumentKeepTotals { get; set; } = true;
    public bool DocumentRemoveImages { get; set; }
    public string LastDocumentFolder { get; set; } = "";

    public bool AutoUpdateCheck { get; set; } = true;
    public DateTime LastUpdateCheck { get; set; }
    public string SkippedVersion { get; set; } = "";

    private static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Fakeify", "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath)) return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch
        {
            // Corrupt or unreadable settings: start fresh.
        }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // Not being able to save preferences is not worth bothering the user about.
        }
    }
}
