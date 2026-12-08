using System.Security.Cryptography.X509Certificates;
using AiGuardrail.Core.Intake;

namespace AiGuardrail.Tests;

public class IntakeSecurityTests
{
    [Fact]
    public void Token_is_created_once_and_compared_exactly()
    {
        using var dir = new TempDir();
        var t1 = IntakeToken.LoadOrCreate(dir.File("intake-token"));
        var t2 = IntakeToken.LoadOrCreate(dir.File("intake-token"));
        Assert.Equal(t1.Value, t2.Value);
        Assert.True(t1.Value.Length >= 43);
        Assert.True(t1.Matches(t1.Value));
        Assert.False(t1.Matches(t1.Value[..^1]));
        Assert.False(t1.Matches(null));
        Assert.Equal("***", t1.ToString());
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(dir.File("intake-token")));
        }
    }

    [Fact]
    public void Loopback_certificate_covers_loopback_only_and_is_reused()
    {
        using var dir = new TempDir();
        using var cert = LoopbackCertificate.LoadOrCreate(dir.File("c.pfx"), dir.File("c.pem"));
        Assert.True(cert.HasPrivateKey);
        var san = cert.Extensions.OfType<X509SubjectAlternativeNameExtension>().Single();
        Assert.Equal(["localhost"], san.EnumerateDnsNames());
        Assert.Equal(["127.0.0.1", "::1"], san.EnumerateIPAddresses().Select(a => a.ToString()));
        Assert.Contains("BEGIN CERTIFICATE", File.ReadAllText(dir.File("c.pem")));
        Assert.DoesNotContain("PRIVATE KEY", File.ReadAllText(dir.File("c.pem")));

        using var again = LoopbackCertificate.LoadOrCreate(dir.File("c.pfx"), dir.File("c.pem"));
        Assert.Equal(cert.Thumbprint, again.Thumbprint);
    }

    [Fact]
    public void Loopback_certificate_is_renewed_before_it_expires()
    {
        using var dir = new TempDir();
        using var cert = LoopbackCertificate.LoadOrCreate(dir.File("c.pfx"), dir.File("c.pem"));
        var late = new FixedTime(cert.NotAfter.ToUniversalTime().AddDays(-10));
        using var renewed = LoopbackCertificate.LoadOrCreate(dir.File("c.pfx"), dir.File("c.pem"), late);
        Assert.NotEqual(cert.Thumbprint, renewed.Thumbprint);
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
