using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Fakeify.Proxy;

/// <summary>
/// The local "Fakeify Local Proxy CA" used to fake HTTPS in proxy mode. It's created on first use, kept in the
/// current user's certificate store on Windows (or a file elsewhere), and issues a certificate per site on the fly.
/// Agents must trust it; trusting it on this PC is a separate, explicit step (<see cref="Trust"/>).
/// </summary>
public sealed class CertificateAuthority
{
    public const string SubjectName = "CN=Fakeify Local Proxy CA, O=Fakeify";

    private readonly ConcurrentDictionary<string, X509Certificate2> _leaves = new(StringComparer.OrdinalIgnoreCase);

    public X509Certificate2 Root { get; }

    /// <summary>Where the CA lives, for display ("Windows certificate store" or a file path).</summary>
    public string Location { get; }

    private CertificateAuthority(X509Certificate2 root, string location)
    {
        Root = root;
        Location = location;
    }

    public static CertificateAuthority LoadOrCreate(string? pfxPath = null)
    {
        if (pfxPath == null && OperatingSystem.IsWindows()) return FromWindowsStore();
        pfxPath ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".fakeify", "fakeify-ca.pfx");

        if (File.Exists(pfxPath))
        {
            var loaded = new X509Certificate2(pfxPath, (string?)null, X509KeyStorageFlags.Exportable);
            if (loaded.HasPrivateKey && loaded.NotAfter > DateTime.Now.AddDays(30)) return new CertificateAuthority(loaded, pfxPath);
        }

        var root = CreateRoot();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(pfxPath))!);
        File.WriteAllBytes(pfxPath, root.Export(X509ContentType.Pkcs12));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(pfxPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        return new CertificateAuthority(new X509Certificate2(pfxPath, (string?)null, X509KeyStorageFlags.Exportable), pfxPath);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static CertificateAuthority FromWindowsStore()
    {
        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadWrite);
        var existing = store.Certificates
            .Find(X509FindType.FindBySubjectDistinguishedName, SubjectName, validOnly: false)
            .OfType<X509Certificate2>()
            .Where(c => c.HasPrivateKey && c.NotAfter > DateTime.Now.AddDays(30))
            .OrderByDescending(c => c.NotAfter)
            .FirstOrDefault();
        if (existing != null) return new CertificateAuthority(existing, @"Windows certificate store (Current User\Personal)");

        var created = CreateRoot();
        // Re-import so the private key is persisted in the user's key store (protected by their Windows login).
        var persisted = new X509Certificate2(created.Export(X509ContentType.Pkcs12), (string?)null,
            X509KeyStorageFlags.PersistKeySet | X509KeyStorageFlags.UserKeySet);
        persisted.FriendlyName = "Fakeify Local Proxy CA";
        store.Add(persisted);
        return new CertificateAuthority(persisted, @"Windows certificate store (Current User\Personal)");
    }

    private static X509Certificate2 CreateRoot()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest($"{SubjectName}, OU={Environment.UserName}@{Environment.MachineName}", key, HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign | X509KeyUsageFlags.DigitalSignature, true));
        req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey, false));
        var now = DateTimeOffset.UtcNow;
        return req.CreateSelfSigned(now.AddDays(-1), now.AddYears(5));
    }

    /// <summary>A certificate for <paramref name="host"/>, signed by the root (cached).</summary>
    public X509Certificate2 IssueFor(string host) => _leaves.GetOrAdd(host, Issue);

    private X509Certificate2 Issue(string host)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest($"CN={host}, O=Fakeify (faked)", key, HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
        var san = new SubjectAlternativeNameBuilder();
        if (IPAddress.TryParse(host.Trim('[', ']'), out var ip)) san.AddIpAddress(ip); else san.AddDnsName(host);
        req.CertificateExtensions.Add(san.Build());
        req.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(Root, true, false));

        var now = DateTimeOffset.UtcNow;
        var notAfter = now.AddDays(397) < Root.NotAfter ? now.AddDays(397) : new DateTimeOffset(Root.NotAfter.ToUniversalTime());
        var serial = RandomNumberGenerator.GetBytes(16);
        serial[0] &= 0x7F;
        using var signed = req.Create(Root, now.AddDays(-1), notAfter, serial);
        using var withKey = signed.CopyWithPrivateKey(key);
        // Round-trip through PFX: Windows' TLS stack can't use an ephemeral key directly.
        return new X509Certificate2(withKey.Export(X509ContentType.Pkcs12), (string?)null, X509KeyStorageFlags.Exportable);
    }

    /// <summary>The public certificate as PEM (for NODE_EXTRA_CA_CERTS, REQUESTS_CA_BUNDLE, curl --cacert …).</summary>
    public string ExportPem()
    {
        var sb = new StringBuilder();
        sb.AppendLine("-----BEGIN CERTIFICATE-----");
        sb.AppendLine(Convert.ToBase64String(Root.RawData, Base64FormattingOptions.InsertLineBreaks));
        sb.AppendLine("-----END CERTIFICATE-----");
        return sb.ToString();
    }

    /// <summary>Write the public certificate (PEM, readable by most tools) and return its path.</summary>
    public string ExportPemFile(string? path = null)
    {
        path ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".fakeify", "fakeify-ca.pem");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, ExportPem());
        return path;
    }

    public bool IsTrusted()
    {
        if (!OperatingSystem.IsWindows()) return false;
        using var store = new X509Store(StoreName.Root, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadOnly);
        return store.Certificates.Find(X509FindType.FindByThumbprint, Root.Thumbprint, false).Count > 0;
    }

    /// <summary>Trust the CA for the current Windows user. Windows asks the user to confirm.</summary>
    public void Trust()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Trusting the certificate automatically is only supported on Windows. Use the exported PEM file.");
        using var store = new X509Store(StoreName.Root, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadWrite);
        using var publicOnly = new X509Certificate2(Root.RawData);
        store.Add(publicOnly);
    }

    /// <summary>Stop trusting the CA (removes it from the current user's trusted roots).</summary>
    public void Untrust()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var store = new X509Store(StoreName.Root, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadWrite);
        foreach (var c in store.Certificates.Find(X509FindType.FindByThumbprint, Root.Thumbprint, false)) store.Remove(c);
    }
}
