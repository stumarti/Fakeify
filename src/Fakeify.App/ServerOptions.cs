using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Fakeify.Proxy;

namespace Fakeify.App;

/// <summary>Agent-server settings kept between sessions. Secrets are encrypted with the current Windows account (DPAPI).</summary>
internal sealed class ServerOptions
{
    // Outgoing connections
    public string UpstreamMode { get; set; } = "system";          // system | none | custom
    public string UpstreamProxyUrl { get; set; } = "";
    public string UpstreamLogin { get; set; } = "windows";        // windows | password | none
    public string UpstreamUser { get; set; } = "";
    public string UpstreamPasswordProtected { get; set; } = "";

    // Signing in to sites
    public bool WindowsLogin { get; set; }
    public string WindowsLoginHosts { get; set; } = "";
    public bool PassCookies { get; set; }
    public string SavedLoginsProtected { get; set; } = "";

    // Proxy mode
    public bool ProxyMode { get; set; }
    public int ProxyPort { get; set; } = 5578;
    public bool InterceptHttps { get; set; } = true;

    [JsonIgnore]
    public string UpstreamPassword
    {
        get => Secret.Unprotect(UpstreamPasswordProtected);
        set => UpstreamPasswordProtected = Secret.Protect(value);
    }

    [JsonIgnore]
    public List<SiteCredential> SavedLogins
    {
        get
        {
            string json = Secret.Unprotect(SavedLoginsProtected);
            try { return json.Length == 0 ? new List<SiteCredential>() : SiteCredential.Deserialize(json); }
            catch { return new List<SiteCredential>(); }
        }
        set => SavedLoginsProtected = Secret.Protect(SiteCredential.Serialize(value));
    }

    public ServerOptions Clone() => (ServerOptions)MemberwiseClone();

    /// <summary>Copy these choices into the server settings.</summary>
    public ProxySettings ToProxySettings(string urls, string? apiKey, bool allowPrivate, Func<Fakeify.Core.FakeOptions>? options) => new()
    {
        Urls = urls,
        ApiKey = apiKey,
        AllowPrivate = allowPrivate,
        OptionsProvider = options,
        UpstreamProxy = UpstreamMode switch { "none" => "none", "custom" when UpstreamProxyUrl.Trim().Length > 0 => UpstreamProxyUrl.Trim(), _ => "system" },
        UpstreamProxyUser = UpstreamLogin == "password" && UpstreamUser.Trim().Length > 0 ? UpstreamUser.Trim() : null,
        UpstreamProxyPassword = UpstreamLogin == "password" ? UpstreamPassword : null,
        UpstreamProxyWindowsLogin = UpstreamLogin == "windows",
        WindowsLogin = WindowsLogin,
        WindowsLoginHosts = WindowsLoginHosts.Split(new[] { ',', ';', ' ', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
        PassCookies = PassCookies,
        Credentials = SavedLogins,
        ProxyPort = ProxyMode ? ProxyPort : null,
        InterceptHttps = InterceptHttps,
    };
}

/// <summary>Encrypts small secrets so only the current Windows user on this PC can read them.</summary>
internal static class Secret
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Fakeify secret v1");

    public static string Protect(string? plain)
    {
        if (string.IsNullOrEmpty(plain)) return "";
        var data = ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), Entropy, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(data);
    }

    public static string Unprotect(string? protectedText)
    {
        if (string.IsNullOrEmpty(protectedText)) return "";
        try
        {
            var data = ProtectedData.Unprotect(Convert.FromBase64String(protectedText), Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(data);
        }
        catch
        {
            return ""; // copied from another user or PC: can't be read here
        }
    }
}
