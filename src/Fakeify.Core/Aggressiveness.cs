namespace Fakeify.Core;

/// <summary>One on/off switch that makes faking more aggressive when it's on.</summary>
public sealed record FakeSwitch(string Id, string Label, string Description, Func<FakeOptions, bool> Get, Action<FakeOptions, bool> Set);

/// <summary>A named preset of switches.</summary>
public sealed record AggressivenessLevel(int Level, string Name, string Description);

/// <summary>
/// Aggressiveness: five levels from Light to Maximum. Each level switches on more of the <see cref="Switches"/>;
/// any switch can still be flipped by hand (the level then shows as "Custom").
/// </summary>
public static class Aggressiveness
{
    public const int Min = 1;
    public const int Max = 5;
    public const int Default = 3;

    public static readonly IReadOnlyList<AggressivenessLevel> Levels = new[]
    {
        new AggressivenessLevel(1, "Light", "Only personal and identifying values change. Statuses, flags, small numbers, code prefixes and sentence wording stay as they are."),
        new AggressivenessLevel(2, "Gentle", "Like Light, but statuses and categories (active, high, shipped…) are swapped for others from the same set."),
        new AggressivenessLevel(3, "Balanced", "The default. Booleans and small numbers change too. Keys, code prefixes, URL shapes and sentence wording are kept, and repeated values stay consistent."),
        new AggressivenessLevel(4, "Aggressive", "Every occurrence gets its own fake value, all words in sentences are replaced, code prefixes and URL paths change, dates can move anywhere, and keys that are data are faked."),
        new AggressivenessLevel(5, "Maximum", "Replaces all text, including every key, property name and column header. The structure is kept; nothing readable from the original is."),
    };

    /// <summary>The switches, in the order they turn on as the level goes up.</summary>
    public static readonly IReadOnlyList<FakeSwitch> Switches = new[]
    {
        new FakeSwitch("replaceEnums", "Replace statuses and categories",
            "active → pending, high → low. Off: values like these are left as they are.",
            o => o.ReplaceEnums, (o, v) => o.ReplaceEnums = v),
        new FakeSwitch("replaceBooleans", "Replace true / false",
            "Booleans (true/false, yes/no, on/off) get random values.",
            o => o.ReplaceBooleans, (o, v) => o.ReplaceBooleans = v),
        new FakeSwitch("replaceSmallNumbers", "Replace small numbers and flags",
            "0/1 flags, counts and quantities up to 10 change too.",
            o => o.ReplaceSmallNumbers, (o, v) => o.ReplaceSmallNumbers = v),
        new FakeSwitch("differentEveryTime", "Different fake for every occurrence",
            "Off: the same real value always becomes the same fake value, so IDs and emails still match across rows.",
            o => !o.ConsistentValues, (o, v) => o.ConsistentValues = !v),
        new FakeSwitch("replaceAllWords", "Replace every word in sentences",
            "Off: sentences keep their wording and only names, numbers and identifiers change.",
            o => o.ReplaceAllWords, (o, v) => o.ReplaceAllWords = v),
        new FakeSwitch("replaceCodePrefixes", "Replace code prefixes",
            "ORD-2024-00017 → XKR-5127-51722, sk_test_… → ab_zqwp_…  Off: prefixes like ORD- and sk_test_ are kept.",
            o => o.ReplaceCodePrefixes, (o, v) => o.ReplaceCodePrefixes = v),
        new FakeSwitch("replaceUrlShape", "Replace URL paths and versions",
            "/api/v2/users/42 → /maple/q7/lunar/91. Off: path shape and API versions are kept.",
            o => o.ReplaceUrlShape, (o, v) => o.ReplaceUrlShape = v),
        new FakeSwitch("datesAnywhere", "Move dates anywhere",
            "Dates can become any date from 1970 to 2035. Off: they move by up to two years.",
            o => o.DatesAnywhere, (o, v) => o.DatesAnywhere = v),
        new FakeSwitch("fakeDataKeys", "Fake keys that are data",
            "Keys like an email, an ID or a date ({\"sarah@corp.com\": …}) are faked. Names like first_name are kept.",
            o => !o.PreserveKeys, (o, v) => o.PreserveKeys = !v),
        new FakeSwitch("renameAllKeys", "Rename every key and header",
            "first_name → maple_river, column headers, XML element names… The structure stays, the names don't.",
            o => o.RenameAllKeys, (o, v) => o.RenameAllKeys = v),
    };

    // Which switches are on at each level (index = level - 1).
    private static readonly HashSet<string>[] OnAtLevel =
    {
        new(),
        new() { "replaceEnums" },
        new() { "replaceEnums", "replaceBooleans", "replaceSmallNumbers" },
        new() { "replaceEnums", "replaceBooleans", "replaceSmallNumbers", "differentEveryTime", "replaceAllWords", "replaceCodePrefixes", "replaceUrlShape", "datesAnywhere", "fakeDataKeys" },
        new(Switches.Select(s => s.Id)),
    };

    public static FakeOptions ForLevel(int level, int? seed = null)
    {
        var o = new FakeOptions { Seed = seed };
        Apply(o, level);
        return o;
    }

    public static void Apply(FakeOptions options, int level)
    {
        level = Math.Clamp(level, Min, Max);
        foreach (var s in Switches) s.Set(options, OnAtLevel[level - 1].Contains(s.Id));
    }

    /// <summary>The level whose switches exactly match <paramref name="options"/>, or null for a custom mix.</summary>
    public static int? LevelOf(FakeOptions options)
    {
        for (int l = Min; l <= Max; l++)
            if (Switches.All(s => s.Get(options) == OnAtLevel[l - 1].Contains(s.Id))) return l;
        return null;
    }

    public static bool IsOnAt(string switchId, int level) => OnAtLevel[Math.Clamp(level, Min, Max) - 1].Contains(switchId);

    /// <summary>Set a switch by id ("replaceAllWords", "renameAllKeys"…). Returns false for an unknown id.</summary>
    public static bool TrySet(FakeOptions options, string id, bool on)
    {
        var s = Switches.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (s == null) return false;
        s.Set(options, on);
        return true;
    }
}
