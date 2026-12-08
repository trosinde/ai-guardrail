using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using AiGuardrail.Core.Infrastructure;

namespace AiGuardrail.Core.Intake;

/// <summary>
/// Self-signed TLS certificate for the HTTPS intake on loopback (design D3). Copilot CLI refuses to export
/// OpenTelemetry to an <c>http://</c> endpoint, also on localhost, so it gets an <c>https://127.0.0.1</c>
/// endpoint and trusts this certificate through <c>OTEL_EXPORTER_OTLP_CERTIFICATE</c> (the public PEM).
/// Valid for localhost, 127.0.0.1 and ::1 only; never added to a certificate store.
/// </summary>
public static class LoopbackCertificate
{
    public const string Subject = "CN=AI Guardrail loopback intake";

    /// <summary>Renew when less than this is left, so clients have time to pick up the new PEM.</summary>
    public static readonly TimeSpan RenewBefore = TimeSpan.FromDays(30);

    public static X509Certificate2 LoadOrCreate(string pfxFile, string pemFile, TimeProvider? time = null)
    {
        var now = (time ?? TimeProvider.System).GetUtcNow();
        if (File.Exists(pfxFile))
        {
            try
            {
                var existing = X509CertificateLoader.LoadPkcs12FromFile(pfxFile, password: null,
                    X509KeyStorageFlags.Exportable | X509KeyStorageFlags.EphemeralKeySet);
                if (existing.HasPrivateKey && existing.NotAfter.ToUniversalTime() - now.UtcDateTime > RenewBefore)
                {
                    WritePem(existing, pemFile);
                    return existing;
                }

                existing.Dispose();
            }
            catch (CryptographicException)
            {
                // Damaged file: create a new certificate below.
            }
        }

        var cert = Create(now);
        FileUtil.WriteAllBytesAtomic(pfxFile, cert.Export(X509ContentType.Pkcs12));
        FilePermissions.RestrictToOwner(pfxFile);
        WritePem(cert, pemFile);
        return cert;
    }

    internal static X509Certificate2 Create(DateTimeOffset now)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest(Subject, key, HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1", "Server Authentication")], false));
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        san.AddIpAddress(System.Net.IPAddress.Loopback);
        san.AddIpAddress(System.Net.IPAddress.IPv6Loopback);
        req.CertificateExtensions.Add(san.Build(critical: false));
        using var created = req.CreateSelfSigned(now.AddMinutes(-5), now.AddYears(2));

        // Round-trip through PKCS#12 so the key is usable by SslStream on Windows.
        return X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pkcs12), password: null,
            X509KeyStorageFlags.Exportable | X509KeyStorageFlags.EphemeralKeySet);
    }

    private static void WritePem(X509Certificate2 cert, string pemFile)
    {
        var pem = cert.ExportCertificatePem() + "\n";
        if (!File.Exists(pemFile) || File.ReadAllText(pemFile) != pem)
        {
            FileUtil.WriteAllTextAtomic(pemFile, pem);
        }
    }
}
