#pragma warning disable CS8620 // nullable value type in the source-generated JSON dictionary
using System.Text;
using Fakeify.Cli;
using System.Text.Json;
using Fakeify.Core;

// fakeify — command-line version of Fakeify (also used by the VS Code extension).
//
//   fakeify < real.json > fake.json
//   fakeify data.csv -o fake.csv
//   cat dump.sql | fakeify --format sql --seed 42
//   fakeify --json < input      (machine-readable result: output, format, replaced, warning)

Console.InputEncoding = Encoding.UTF8;
Console.OutputEncoding = new UTF8Encoding(false);

string? file = null, outFile = null, formatName = null;
int? seed = null;
bool consistent = true, json = false, preserveKeys = true;

for (int i = 0; i < args.Length; i++)
{
    string a = args[i];
    string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{a} needs a value");
    try
    {
        switch (a)
        {
            case "-h" or "--help" or "/?": PrintHelp(); return 0;
            case "-v" or "--version": Console.WriteLine(typeof(FakeEngine).Assembly.GetName().Version?.ToString(3) ?? "1.0.0"); return 0;
            case "-f" or "--format": formatName = Next(); break;
            case "-s" or "--seed": seed = int.Parse(Next()); break;
            case "-o" or "--out": outFile = Next(); break;
            case "--no-consistent": consistent = false; break;
            case "--fake-keys": preserveKeys = false; break;
            case "--json": json = true; break;
            case "--list-formats":
                foreach (var kv in FakeEngine.DisplayNames) Console.WriteLine($"{kv.Key,-14} {kv.Value}");
                return 0;
            default:
                if (a.StartsWith('-') && a != "-") throw new ArgumentException($"Unknown option {a}");
                file = a == "-" ? null : a;
                break;
        }
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine("fakeify: " + ex.Message);
        return 2;
    }
}

string input;
try
{
    input = file != null ? File.ReadAllText(file) : Console.In.ReadToEnd();
}
catch (Exception ex)
{
    Console.Error.WriteLine("fakeify: " + ex.Message);
    return 1;
}

DataFormat format;
try
{
    format = formatName != null ? FakeEngine.ParseFormat(formatName)
        : file != null ? GuessFromExtension(file) : DataFormat.Auto;
}
catch (Exception ex)
{
    Console.Error.WriteLine("fakeify: " + ex.Message + " Run 'fakeify --list-formats'.");
    return 2;
}

FakeResult result;
try
{
    result = FakeEngine.Fakeify(input, format, new FakeOptions { Seed = seed, ConsistentValues = consistent, PreserveKeys = preserveKeys });
}
catch (Exception ex)
{
    if (json) Console.WriteLine(JsonSerializer.Serialize(new Dictionary<string, object?> { ["error"] = ex.Message }, CliJson.Default.DictionaryStringObject));
    else Console.Error.WriteLine($"fakeify: could not read the input as {FakeEngine.DisplayNames[format]}: {ex.Message}");
    return 1;
}

if (json)
{
    var payload = new Dictionary<string, object?>
    {
        ["output"] = result.Output,
        ["format"] = result.Format.ToString(),
        ["formatName"] = FakeEngine.DisplayNames[result.Format],
        ["replaced"] = result.ReplacedCount,
        ["warning"] = result.Warning,
    };
    Console.Write(JsonSerializer.Serialize(payload, CliJson.Default.DictionaryStringObject));
    return 0;
}

if (outFile != null) File.WriteAllText(outFile, result.Output);
else Console.Write(result.Output);
Console.Error.WriteLine($"fakeify: {FakeEngine.DisplayNames[result.Format]}, replaced {result.ReplacedCount} value(s).{(result.Warning is null ? "" : " " + result.Warning)}");
return 0;

static DataFormat GuessFromExtension(string path)
{
    string ext = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
    if (Path.GetFileName(path).StartsWith(".env")) return DataFormat.KeyValue;
    try { return ext is "txt" or "" ? DataFormat.Auto : FakeEngine.ParseFormat(ext); }
    catch { return DataFormat.Auto; }
}

static void PrintHelp() => Console.WriteLine("""
    fakeify — replace real values with realistic fake ones, keeping structure and types.

    Usage:
      fakeify [file] [options]        reads stdin when no file is given, writes stdout

    Options:
      -f, --format <name>   auto (default), json, jsonl, xml, html, csv, tsv, yaml,
                            ini/toml/env/properties, sql, md, query, http, js/python, text
      -s, --seed <n>        reproducible output
      -o, --out <file>      write to a file instead of stdout
          --no-consistent   don't map repeated values to the same fake value
          --fake-keys       also fake keys that are data (emails, IDs, UUIDs…); names are kept
          --json            print a JSON object {output, format, replaced, warning}
          --list-formats    show all formats
      -v, --version
    """);
