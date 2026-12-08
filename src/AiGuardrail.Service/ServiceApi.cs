using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography.X509Certificates;
using AiGuardrail.Core;
using AiGuardrail.Core.Intake;
using AiGuardrail.Core.Ipc;

namespace AiGuardrail.Service;

/// <summary>Answers the pipe API (version 1) from the store, the settings and the intake state.</summary>
public sealed class ServiceApi(
    Ingestor ingestor,
    IntakeState intake,
    AppPaths paths,
    ServiceSettings activeSettings,
    IHostApplicationLifetime lifetime,
    ILogger<ServiceApi> logger) : IPipeApi
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(5);
    private readonly Lock _settingsLock = new();

    public string ServiceVersion { get; } = typeof(ServiceApi).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    public DateTimeOffset StartedAt { get; } = ingestor.Now;

    public async Task<object?> HandleAsync(string method, PipeMessage request, CancellationToken ct)
    {
        return method switch
        {
            PipeMethods.Status => Status(),
            PipeMethods.SessionsList => ingestor.Store.ListSessions(Params(request).Limit),
            PipeMethods.EventsRecent => ingestor.Store.RecentEvents(Params(request).Limit, Params(request).AfterId),
            PipeMethods.SettingsGet => Settings(),
            PipeMethods.SettingsUpdate => UpdateSettings(request.DataAs<SettingsUpdate>() ?? new SettingsUpdate()),
            PipeMethods.IntakeTest => await TestIntakeAsync(ct),
            PipeMethods.Shutdown => Shutdown(),
            _ => throw new PipeRequestException(PipeErrors.UnknownMethod, $"Unknown method '{method}'."),
        };
    }

    private static ListParams Params(PipeMessage request) => request.DataAs<ListParams>() ?? new ListParams();

    private StatusResult Status()
    {
        var counts = ingestor.Store.Counts();
        return new StatusResult(ServiceVersion, StartedAt,
            new IntakeStatus(intake.HttpUrl, intake.HttpsUrl, intake.CertificateFile, intake.Listening, intake.Error),
            counts.Sessions, counts.Prompts, counts.Events, counts.ModelCalls, ingestor.LastEventAt, ingestor.RejectedRequests);
    }

    private SettingsResult Settings()
    {
        ServiceSettings saved;
        try
        {
            saved = ServiceSettings.Load(paths.SettingsFile);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException)
        {
            throw new PipeRequestException(PipeErrors.BadRequest, ex.Message);
        }

        return new SettingsResult(saved,
            intake.HttpUrl is null ? null : intake.HttpUrl + "/hooks/{client}/{event}?location={location}",
            intake.HttpUrl,
            intake.HttpsUrl is null ? null : intake.HttpsUrl + "/otlp/{client}",
            paths.IntakeCertificatePemFile,
            RestartRequired: saved.HttpPort != activeSettings.HttpPort || saved.HttpsPort != activeSettings.HttpsPort
                || saved.RetentionDays != activeSettings.RetentionDays);
    }

    private SettingsResult UpdateSettings(SettingsUpdate update)
    {
        lock (_settingsLock)
        {
            var current = ServiceSettings.Load(paths.SettingsFile);
            var next = current with
            {
                HttpPort = update.HttpPort ?? current.HttpPort,
                HttpsPort = update.HttpsPort ?? current.HttpsPort,
                RetentionDays = update.RetentionDays ?? current.RetentionDays,
            };
            try
            {
                next.Validate();
            }
            catch (InvalidDataException ex)
            {
                throw new PipeRequestException(PipeErrors.BadRequest, ex.Message);
            }

            next.Save(paths.SettingsFile);
            logger.LogInformation("Settings saved: httpPort {Http}, httpsPort {Https}, retentionDays {Days}.", next.HttpPort, next.HttpsPort, next.RetentionDays);
        }

        return Settings();
    }

    /// <summary>
    /// Sends an empty, authenticated OTLP trace export to the service's own endpoints, the HTTPS one trusting
    /// only the loopback certificate's PEM, as Copilot CLI does. Stores nothing.
    /// </summary>
    private async Task<IntakeTestResult> TestIntakeAsync(CancellationToken ct)
    {
        var pem = X509Certificate2.CreateFromPem(await File.ReadAllTextAsync(paths.IntakeCertificatePemFile, ct));
        using var handler = new HttpClientHandler
        {
            UseProxy = false,
            ServerCertificateCustomValidationCallback = (_, cert, _, _) => cert is not null && cert.Thumbprint == pem.Thumbprint,
        };
        using var http = new HttpClient(handler) { Timeout = TestTimeout };
        var checks = new List<EndpointCheck>
        {
            await CheckAsync(http, "HTTP (hooks, VS Code)", intake.HttpUrl, ct),
            await CheckAsync(http, "HTTPS (Copilot CLI)", intake.HttpsUrl, ct),
        };
        return new IntakeTestResult(checks.All(c => c.Ok), checks);
    }

    private async Task<EndpointCheck> CheckAsync(HttpClient http, string name, string? baseUrl, CancellationToken ct)
    {
        if (baseUrl is null)
        {
            return new EndpointCheck(name, null, false, null, "Not listening.", 0);
        }

        var url = baseUrl + "/v1/traces";
        var sw = Stopwatch.StartNew();
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new ByteArrayContent([]) };
            req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/x-protobuf");
            req.Headers.Add(IntakeToken.HeaderName, ingestor.Token.Value);
            using var res = await http.SendAsync(req, ct);
            var ok = res.IsSuccessStatusCode;
            return new EndpointCheck(name, url, ok, (int)res.StatusCode, ok ? null : $"HTTP {(int)res.StatusCode}", sw.ElapsedMilliseconds);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return new EndpointCheck(name, url, false, null, ex.Message, sw.ElapsedMilliseconds);
        }
    }

    private object Shutdown()
    {
        logger.LogInformation("Shutdown requested over the pipe.");
        _ = Task.Run(async () =>
        {
            await Task.Delay(200).ConfigureAwait(false);
            lifetime.StopApplication();
        });
        return new { stopping = true };
    }
}

/// <summary>Addresses the intake listens on, filled in once Kestrel has started.</summary>
public sealed class IntakeState
{
    public string? HttpUrl { get; set; }

    public string? HttpsUrl { get; set; }

    public string? CertificateFile { get; set; }

    public bool Listening { get; set; }

    public string? Error { get; set; }
}
