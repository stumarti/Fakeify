using System.Text.Json.Serialization;

namespace Fakeify.Cli;

// Source-generated JSON so the trimmed binaries work without reflection.
[JsonSourceGenerationOptions(WriteIndented = false)]
[JsonSerializable(typeof(Dictionary<string, object?>))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(int))]
internal partial class CliJson : JsonSerializerContext;
