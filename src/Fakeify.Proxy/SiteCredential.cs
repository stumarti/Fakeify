using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fakeify.Proxy;

public enum SiteCredentialKind
{
    /// <summary>Authorization: Bearer &lt;secret&gt;</summary>
    Bearer,
    /// <summary>Authorization: Basic base64(name:secret)</summary>
    Basic,
    /// <summary>A custom header: &lt;name&gt;: &lt;secret&gt; (e.g. X-Api-Key)</summary>
    Header,
    /// <summary>Sign in as the current Windows user (Kerberos / NTLM) when the site asks.</summary>
    WindowsLogin,
}

/// <summary>A login Fakeify adds to requests for matching sites (only when the agent didn't send its own).</summary>
public sealed class SiteCredential
{
    /// <summary>"api.example.com", "*.example.com", or a URL prefix like "https://api.example.com/v2/".</summary>
    public string Site { get; set; } = "";

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public SiteCredentialKind Kind { get; set; } = SiteCredentialKind.Bearer;

    /// <summary>User name (Basic) or header name (Header).</summary>
    public string? Name { get; set; }

    /// <summary>Token, password or header value. "env:NAME" reads an environment variable instead.</summary>
    public string? Secret { get; set; }

    [JsonIgnore]
    public string ResolvedSecret =>
        Secret is { } s && s.StartsWith("env:", StringComparison.Ordinal) ? Environment.GetEnvironmentVariable(s[4..]) ?? "" : Secret ?? "";

    public bool Matches(Uri uri)
    {
        string site = Site.Trim();
        if (site.Length == 0) return false;
        if (site.Contains("://"))
        {
            // URL prefix: scheme, host, port and path must match.
            if (!Uri.TryCreate(site, UriKind.Absolute, out var prefix)) return false;
            return string.Equals(prefix.Scheme, uri.Scheme, StringComparison.OrdinalIgnoreCase)
                && string.Equals(prefix.Host, uri.Host, StringComparison.OrdinalIgnoreCase)
                && prefix.Port == uri.Port
                && uri.AbsolutePath.StartsWith(prefix.AbsolutePath, StringComparison.OrdinalIgnoreCase);
        }
        return HostMatches(site, uri.Host);
    }

    public static bool HostMatches(string pattern, string host)
    {
        pattern = pattern.Trim();
        int colon = pattern.LastIndexOf(':');
        if (colon > 0 && !pattern.Contains(']')) pattern = pattern[..colon]; // ignore a port in the pattern
        if (pattern.StartsWith("*."))
            return host.EndsWith(pattern[1..], StringComparison.OrdinalIgnoreCase) || host.Equals(pattern[2..], StringComparison.OrdinalIgnoreCase);
        return host.Equals(pattern, StringComparison.OrdinalIgnoreCase);
    }

    public override string ToString() => $"{Kind} for {Site}";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
    };

    /// <summary>
    /// Read a credentials file (for the standalone server):
    /// <c>[{"site": "api.example.com", "kind": "Bearer", "secret": "env:EXAMPLE_TOKEN"}]</c>
    /// </summary>
    public static List<SiteCredential> LoadFile(string path) =>
        JsonSerializer.Deserialize<List<SiteCredential>>(File.ReadAllText(path), JsonOptions) ?? new List<SiteCredential>();

    public static string Serialize(IEnumerable<SiteCredential> credentials) => JsonSerializer.Serialize(credentials, JsonOptions);

    public static List<SiteCredential> Deserialize(string json) =>
        JsonSerializer.Deserialize<List<SiteCredential>>(json, JsonOptions) ?? new List<SiteCredential>();
}
