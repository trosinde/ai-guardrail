using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text.Json;
using AiGuardrail.Core.Infrastructure;

namespace AiGuardrail.Core.Ipc;

/// <summary>
/// Local API of the service over a named pipe (concept: "Separation of UI and service"). Versioned: the client
/// sends <see cref="PipeMethods.Hello"/> first; the major <see cref="ApiVersion"/> must match.
/// </summary>
public static class PipeApi
{
    public const int ApiVersion = 1;
}

public static class PipeMethods
{
    public const string Hello = "hello";
    public const string Status = "status";
    public const string SessionsList = "sessions.list";
    public const string EventsRecent = "events.recent";

    /// <summary>Saved settings plus the URLs the intake listens on (for display and copying in the UI).</summary>
    public const string SettingsGet = "settings.get";

    /// <summary>Validates and saves settings.json; port changes take effect after a restart.</summary>
    public const string SettingsUpdate = "settings.update";

    /// <summary>The service sends an empty, authenticated OTLP request to its own HTTP and HTTPS endpoint.</summary>
    public const string IntakeTest = "intake.test";

    /// <summary>Starts live events on this connection (<see cref="PipeEvents.EventsStored"/>).</summary>
    public const string Subscribe = "subscribe";

    /// <summary>Stops the service gracefully, e.g. before an update replaces ai-guardrail.exe.</summary>
    public const string Shutdown = "shutdown";
}

public static class PipeEvents
{
    /// <summary>New events were stored; data: <see cref="EventsStoredData"/>.</summary>
    public const string EventsStored = "events.stored";
}

public static class PipeErrors
{
    public const string UnknownMethod = "unknown_method";
    public const string BadRequest = "bad_request";
    public const string VersionMismatch = "version_mismatch";
    public const string HelloRequired = "hello_required";
    public const string Internal = "internal";
}

public enum PipeMessageKind
{
    Request,
    Response,
    Event,
}

/// <summary>Envelope for all pipe messages; only the fields of the given kind are set.</summary>
public sealed record PipeMessage
{
    public PipeMessageKind Kind { get; init; }

    /// <summary>Request id, echoed in the response.</summary>
    public long? Id { get; init; }

    /// <summary>Request method or event name.</summary>
    public string? Name { get; init; }

    /// <summary>Request parameters, response result or event data.</summary>
    public JsonElement? Data { get; init; }

    /// <summary>Error code of a failed request (see <see cref="PipeErrors"/>).</summary>
    public string? Error { get; init; }

    public string? ErrorMessage { get; init; }

    public static PipeMessage Request(long id, string method, object? parameters = null) =>
        new() { Kind = PipeMessageKind.Request, Id = id, Name = method, Data = ToElement(parameters) };

    public static PipeMessage Result(long? id, object? result) =>
        new() { Kind = PipeMessageKind.Response, Id = id, Data = ToElement(result) };

    public static PipeMessage Failure(long? id, string error, string message) =>
        new() { Kind = PipeMessageKind.Response, Id = id, Error = error, ErrorMessage = message };

    public static PipeMessage Event(string name, object? data) =>
        new() { Kind = PipeMessageKind.Event, Name = name, Data = ToElement(data) };

    public T? DataAs<T>() => Data is { } d ? d.Deserialize<T>(Json.Compact) : default;

    private static JsonElement? ToElement(object? value) =>
        value is null ? null : JsonSerializer.SerializeToElement(value, value.GetType(), Json.Compact);
}

// ---- payloads ----

public sealed record HelloParams(int ApiVersion, string? ClientName);

public sealed record HelloResult(int ApiVersion, string ServiceVersion, DateTimeOffset StartedAt);

public sealed record IntakeStatus(string? HttpUrl, string? HttpsUrl, string? CertificateFile, bool Listening, string? Error);

public sealed record StatusResult(
    string ServiceVersion,
    DateTimeOffset StartedAt,
    IntakeStatus Intake,
    long Sessions,
    long Prompts,
    long Events,
    long ModelCalls,
    DateTimeOffset? LastEventAt,
    long RejectedRequests);

public sealed record ListParams(int Limit = 100, long AfterId = 0);

/// <summary>
/// <see cref="Saved"/> is settings.json; the URLs are those the running intake actually listens on.
/// <see cref="RestartRequired"/>: saved ports differ from the active ones.
/// </summary>
public sealed record SettingsResult(
    ServiceSettings Saved,
    string? HookUrlTemplate,
    string? OtlpHttpUrl,
    string? OtlpHttpsUrl,
    string CertificateFile,
    bool RestartRequired);

/// <summary>Fields left null keep their saved value.</summary>
public sealed record SettingsUpdate(int? HttpPort = null, int? HttpsPort = null, int? RetentionDays = null);

public sealed record EndpointCheck(string Name, string? Url, bool Ok, int? StatusCode, string? Error, long DurationMs);

public sealed record IntakeTestResult(bool AllOk, IReadOnlyList<EndpointCheck> Endpoints);

public sealed record EventsStoredData(int Count, DateTimeOffset At);

/// <summary>4-byte little-endian length prefix + UTF-8 JSON.</summary>
public static class PipeFraming
{
    public const int MaxMessageBytes = 4 * 1024 * 1024;

    public static byte[] Encode(PipeMessage message)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(message, Json.Compact);
        if (json.Length > MaxMessageBytes)
        {
            throw new InvalidDataException("Message too large.");
        }

        var frame = new byte[4 + json.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, json.Length);
        json.CopyTo(frame, 4);
        return frame;
    }

    /// <summary>Reads one message; null at end of stream.</summary>
    public static async Task<PipeMessage?> ReadAsync(Stream stream, CancellationToken ct)
    {
        var header = new byte[4];
        if (!await ReadExactlyOrEof(stream, header, ct).ConfigureAwait(false))
        {
            return null;
        }

        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is <= 0 or > MaxMessageBytes)
        {
            throw new InvalidDataException($"Invalid message length {length}.");
        }

        var body = new byte[length];
        if (!await ReadExactlyOrEof(stream, body, ct).ConfigureAwait(false))
        {
            throw new EndOfStreamException("Message incomplete.");
        }

        return JsonSerializer.Deserialize<PipeMessage>(body, Json.Compact);
    }

    private static async Task<bool> ReadExactlyOrEof(Stream stream, byte[] buffer, CancellationToken ct)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(read), ct).ConfigureAwait(false);
            if (n == 0)
            {
                if (read == 0)
                {
                    return false;
                }

                throw new EndOfStreamException("Message incomplete.");
            }

            read += n;
        }

        return true;
    }
}

/// <summary>Serialises writes from several tasks onto one stream.</summary>
public sealed class PipeWriter(Stream stream)
{
    private readonly SemaphoreSlim _lock = new(1, 1);

    public async Task SendAsync(PipeMessage message, CancellationToken ct = default)
    {
        var frame = PipeFraming.Encode(message);
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await stream.WriteAsync(frame, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }
}

public static class PipeNames
{
    public const string OverrideVariable = "AIGUARDRAIL_PIPE";

    /// <summary>"AiGuardrail-&lt;SID&gt;"; AIGUARDRAIL_PIPE overrides (tests, side-by-side installs).</summary>
    public static string ForCurrentUser()
    {
        var overridden = Environment.GetEnvironmentVariable(OverrideVariable);
        if (!string.IsNullOrWhiteSpace(overridden))
        {
            return overridden;
        }

        if (OperatingSystem.IsWindows())
        {
            var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value;
            if (sid is not null)
            {
                return "AiGuardrail-" + sid;
            }
        }

        return "AiGuardrail-" + Environment.UserName;
    }
}

public interface IPipeServerTransport
{
    /// <summary>Waits for the next client connection.</summary>
    Task<Stream> AcceptAsync(CancellationToken ct);
}

/// <summary>
/// Named pipe server. On Windows the pipe ACL grants access to the current user's SID only (no inherited
/// entries); elsewhere <see cref="PipeOptions.CurrentUserOnly"/> restricts it to the current user.
/// </summary>
public sealed class NamedPipeServerTransport(string pipeName) : IPipeServerTransport
{
    private const int BufferSize = 64 * 1024;

    public string PipeName { get; } = pipeName;

    public async Task<Stream> AcceptAsync(CancellationToken ct)
    {
        var server = OperatingSystem.IsWindows()
            ? CreateWindows()
            : new NamedPipeServerStream(PipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, BufferSize, BufferSize);
        try
        {
            await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
            return server;
        }
        catch
        {
            await server.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal NamedPipeServerStream CreateWindows()
    {
        var user = System.Security.Principal.WindowsIdentity.GetCurrent().User
            ?? throw new InvalidOperationException("Current Windows user has no SID.");
        var security = new PipeSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(PipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous, BufferSize, BufferSize, security);
    }
}
