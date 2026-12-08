using System.Text.Json;
using AiGuardrail.Core.Infrastructure;

namespace AiGuardrail.Core;

/// <summary>settings.json under the data root. Missing file or fields mean the defaults.</summary>
public sealed record ServiceSettings
{
    /// <summary>Plain HTTP on loopback: hooks and OTLP of clients that accept http://localhost (VS Code).</summary>
    public int HttpPort { get; init; } = 4318;

    /// <summary>HTTPS on loopback: OTLP of Copilot CLI, which refuses http:// endpoints.</summary>
    public int HttpsPort { get; init; } = 4319;

    /// <summary>Prompts, events and token rows older than this are deleted.</summary>
    public int RetentionDays { get; init; } = 30;

    public static ServiceSettings Load(string file)
    {
        if (!File.Exists(file))
        {
            return new ServiceSettings();
        }

        var s = JsonSerializer.Deserialize<ServiceSettings>(File.ReadAllText(file), Json.File) ?? new ServiceSettings();
        try
        {
            s.Validate();
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidDataException("settings.json: " + ex.Message, ex);
        }

        return s;
    }

    /// <summary>Throws <see cref="InvalidDataException"/> with a message for the user.</summary>
    public void Validate()
    {
        var s = this;
        if (s.HttpPort is < 1 or > 65535 || s.HttpsPort is < 1 or > 65535 || s.HttpPort == s.HttpsPort)
        {
            throw new InvalidDataException("httpPort and httpsPort must be different ports between 1 and 65535.");
        }

        if (s.RetentionDays is < 1 or > 365)
        {
            throw new InvalidDataException("retentionDays must be between 1 and 365.");
        }
    }

    public void Save(string file) => FileUtil.WriteAllTextAtomic(file, JsonSerializer.Serialize(this, Json.File));
}
