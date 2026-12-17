using System;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using KoraIsland.Core;

namespace KoraIsland.App.Services;

internal static class DropCertificate
{
    private static readonly byte[] Entropy = "Kora Island Drop certificate"u8.ToArray();
    public static X509Certificate2 LoadOrCreate(string path)
    {
        if (File.Exists(path))
        {
            try
            {
                var pfx = ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy, DataProtectionScope.CurrentUser);
                var saved = X509CertificateLoader.LoadPkcs12(pfx, null);
                if (saved.HasPrivateKey && saved.NotAfter > DateTime.Now.AddDays(30)) return saved;
                saved.Dispose();
            }
            catch (Exception e) when (e is CryptographicException or IOException) { AppLog.Write("Drop.Certificate", e); }
        }
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=Kora Island", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
        var bytes = created.Export(X509ContentType.Pfx);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = path + ".tmp";
        try { File.WriteAllBytes(temp, ProtectedData.Protect(bytes, Entropy, DataProtectionScope.CurrentUser)); File.Move(temp, path, overwrite: true); }
        finally { try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } }
        return X509CertificateLoader.LoadPkcs12(bytes, null);
    }
    public static string Fingerprint(X509Certificate2 certificate) => LocalSendRules.Fingerprint(certificate.RawData);
}
