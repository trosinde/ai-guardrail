namespace AiGuardrail.Core;

/// <summary>
/// Locations of the per-user data. Deliberately separate from the program folder
/// (%LOCALAPPDATA%\AiGuardrail\ is the installer root and is removed on uninstall).
/// </summary>
public sealed class AppPaths
{
    public const string DataFolderName = "AiGuardrailData";

    /// <summary>Environment variable that moves the data root (tests, side-by-side tries).</summary>
    public const string DataOverrideVariable = "AIGUARDRAIL_DATA";

    public AppPaths(string root)
    {
        Root = Path.GetFullPath(root);
    }

    /// <summary>%LOCALAPPDATA%\AiGuardrailData, overridable with AIGUARDRAIL_DATA.</summary>
    public static AppPaths Default()
    {
        var overridden = Environment.GetEnvironmentVariable(DataOverrideVariable);
        if (!string.IsNullOrWhiteSpace(overridden))
        {
            return new AppPaths(overridden);
        }

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new AppPaths(Path.Combine(local, DataFolderName));
    }

    public string Root { get; }

    public string DatabaseFile => Path.Combine(Root, "ai-guardrail.db");

    public string SettingsFile => Path.Combine(Root, "settings.json");

    /// <summary>Random token that hook and OTLP senders must present; readable by the user only.</summary>
    public string IntakeTokenFile => Path.Combine(Root, "intake-token");

    /// <summary>Loopback TLS certificate with private key (HTTPS intake).</summary>
    public string IntakeCertificateFile => Path.Combine(Root, "intake-cert.pfx");

    /// <summary>Public part of the loopback certificate; clients point OTEL_EXPORTER_OTLP_CERTIFICATE here.</summary>
    public string IntakeCertificatePemFile => Path.Combine(Root, "intake-cert.pem");

    public string LogsDirectory => Path.Combine(Root, "logs");

    public void EnsureCreated()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(LogsDirectory);
    }
}
