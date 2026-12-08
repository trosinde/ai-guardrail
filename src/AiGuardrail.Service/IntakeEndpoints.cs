using System.IO.Compression;
using System.Net;
using AiGuardrail.Core.Ingest;
using AiGuardrail.Core.Intake;
using AiGuardrail.Core.Otlp;

namespace AiGuardrail.Service;

/// <summary>
/// Loopback intake for hook events and OTLP/HTTP. Accepts events only, never commands (concept:
/// "Securing the intake"). Every request needs the intake token.
/// </summary>
public static class IntakeEndpoints
{
    public const long MaxBodyBytes = 8 * 1024 * 1024;

    public static void Map(WebApplication app)
    {
        // Hooks: one URL per configured event, because the camelCase payload carries no event name.
        app.MapPost("/hooks/{client}/{eventName}", (HttpContext ctx, string client, string eventName, Ingestor ingestor) =>
            HandleHookAsync(ctx, client, eventName, ingestor));
        app.MapPost("/hooks/{client}", (HttpContext ctx, string client, Ingestor ingestor) =>
            HandleHookAsync(ctx, client, null, ingestor));

        // OTLP/HTTP: OTEL_EXPORTER_OTLP_ENDPOINT may carry a client (and location) prefix.
        app.MapPost("/v1/{signal}", (HttpContext ctx, string signal, Ingestor ingestor) =>
            HandleOtlpAsync(ctx, signal, null, ingestor));
        app.MapPost("/otlp/{client}/v1/{signal}", (HttpContext ctx, string client, string signal, Ingestor ingestor) =>
            HandleOtlpAsync(ctx, signal, client, ingestor));
    }

    /// <summary>Rejects non-loopback peers and requests without the intake token.</summary>
    public static IResult? Guard(HttpContext ctx, IntakeToken token, Ingestor ingestor)
    {
        var remote = ctx.Connection.RemoteIpAddress;
        if (remote is null || !IPAddress.IsLoopback(remote))
        {
            ingestor.CountRejected();
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        string? presented = ctx.Request.Headers[IntakeToken.HeaderName];
        if (string.IsNullOrEmpty(presented))
        {
            var auth = ctx.Request.Headers.Authorization.ToString();
            if (auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            {
                presented = auth["Bearer ".Length..];
            }
        }

        if (!token.Matches(presented))
        {
            ingestor.CountRejected();
            return Results.Text("Missing or wrong intake token.", statusCode: StatusCodes.Status401Unauthorized);
        }

        return null;
    }

    private static async Task<IResult> HandleHookAsync(HttpContext ctx, string client, string? eventName, Ingestor ingestor)
    {
        if (Guard(ctx, ingestor.Token, ingestor) is { } denied)
        {
            return denied;
        }

        if (!IsValidId(client))
        {
            return Results.BadRequest("Invalid client id.");
        }

        var body = await ReadBodyAsync(ctx);
        if (body is null)
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        try
        {
            var location = Location(ctx);
            var e = CopilotHookAdapter.Map(client.ToLowerInvariant(), eventName, location, body, ingestor.Now);
            ingestor.Accept([e]);
        }
        catch (HookFormatException ex)
        {
            ingestor.Logger.LogWarning("Rejected hook payload from {Client}: {Reason}", client, ex.Message);
            return Results.BadRequest(ex.Message);
        }

        // Empty hook output: no decision, Copilot continues as usual.
        return Results.Json(new { });
    }

    private static async Task<IResult> HandleOtlpAsync(HttpContext ctx, string signalName, string? client, Ingestor ingestor)
    {
        if (Guard(ctx, ingestor.Token, ingestor) is { } denied)
        {
            return denied;
        }

        OtlpSignal? signal = signalName switch
        {
            "traces" => OtlpSignal.Traces,
            "metrics" => OtlpSignal.Metrics,
            "logs" => OtlpSignal.Logs,
            _ => null,
        };
        if (signal is null)
        {
            return Results.NotFound();
        }

        if (client is not null && !IsValidId(client))
        {
            return Results.BadRequest("Invalid client id.");
        }

        var body = await ReadBodyAsync(ctx);
        if (body is null)
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        var contentType = ctx.Request.ContentType ?? "";
        var isJson = contentType.StartsWith("application/json", StringComparison.OrdinalIgnoreCase);
        var isProto = contentType.StartsWith("application/x-protobuf", StringComparison.OrdinalIgnoreCase)
            || contentType.StartsWith("application/protobuf", StringComparison.OrdinalIgnoreCase);
        if (!isJson && !isProto)
        {
            return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        }

        try
        {
            var batch = isJson ? OtlpJsonDecoder.Decode(signal.Value, body) : OtlpProtobufDecoder.Decode(signal.Value, body);
            var events = CopilotOtelAdapter.Map(batch, client?.ToLowerInvariant(), Location(ctx), ingestor.Now);
            ingestor.Accept(events);
        }
        catch (OtlpFormatException ex)
        {
            ingestor.Logger.LogWarning("Rejected OTLP {Signal} payload: {Reason}", signalName, ex.Message);
            return Results.BadRequest(ex.Message);
        }

        // ExportXxxServiceResponse without partial_success: empty message.
        return isJson ? Results.Json(new { }) : Results.Bytes([], "application/x-protobuf");
    }

    /// <summary><c>?location=windows</c> or <c>?location=wsl:Ubuntu</c>, set by the client setup.</summary>
    private static string? Location(HttpContext ctx)
    {
        var l = ctx.Request.Query["location"].ToString();
        return l.Length is > 0 and <= 100 && l.All(c => char.IsLetterOrDigit(c) || c is ':' or '-' or '_' or '.') ? l.ToLowerInvariant() : null;
    }

    private static bool IsValidId(string id) =>
        id.Length is > 0 and <= 40 && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    /// <summary>Reads the body (gzip-decoded if needed); null when it exceeds <see cref="MaxBodyBytes"/>.</summary>
    private static async Task<byte[]?> ReadBodyAsync(HttpContext ctx)
    {
        Stream source = ctx.Request.Body;
        var encoding = ctx.Request.Headers.ContentEncoding.ToString();
        if (encoding.Equals("gzip", StringComparison.OrdinalIgnoreCase))
        {
            source = new GZipStream(source, CompressionMode.Decompress, leaveOpen: true);
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        try
        {
            int n;
            while ((n = await source.ReadAsync(chunk, ctx.RequestAborted)) > 0)
            {
                if (buffer.Length + n > MaxBodyBytes)
                {
                    return null;
                }

                buffer.Write(chunk, 0, n);
            }
        }
        catch (InvalidDataException)
        {
            return [];
        }
        finally
        {
            if (!ReferenceEquals(source, ctx.Request.Body))
            {
                await source.DisposeAsync();
            }
        }

        return buffer.ToArray();
    }
}
