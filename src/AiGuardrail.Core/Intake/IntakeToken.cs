using System.Security.Cryptography;
using System.Text;
using AiGuardrail.Core.Infrastructure;

namespace AiGuardrail.Core.Intake;

/// <summary>
/// Random token that hook and OTLP senders present in <see cref="HeaderName"/> (or as Bearer token).
/// It keeps processes of other Windows users out of the loopback intake (concept: "Securing the intake").
/// Created once per data root; the file lies in the user profile and is never logged.
/// </summary>
public sealed class IntakeToken
{
    public const string HeaderName = "X-AiGuardrail-Token";

    private readonly byte[] _bytes;

    private IntakeToken(string value)
    {
        Value = value;
        _bytes = Encoding.ASCII.GetBytes(value);
    }

    public string Value { get; }

    public static IntakeToken LoadOrCreate(string file)
    {
        if (File.Exists(file))
        {
            var existing = File.ReadAllText(file).Trim();
            if (existing.Length >= 32)
            {
                return new IntakeToken(existing);
            }
        }

        var value = Base64Url(RandomNumberGenerator.GetBytes(32));
        FileUtil.WriteAllTextAtomic(file, value);
        FilePermissions.RestrictToOwner(file);
        return new IntakeToken(value);
    }

    /// <summary>Constant-time comparison.</summary>
    public bool Matches(string? presented)
    {
        if (string.IsNullOrEmpty(presented))
        {
            return false;
        }

        var p = Encoding.ASCII.GetBytes(presented.Trim());
        return CryptographicOperations.FixedTimeEquals(p, _bytes);
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public override string ToString() => "***";
}
