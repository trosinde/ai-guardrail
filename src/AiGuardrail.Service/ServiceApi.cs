using AiGuardrail.Core.Ipc;

namespace AiGuardrail.Service;

/// <summary>Answers the pipe API (version 1) from the store and the intake state.</summary>
public sealed class ServiceApi(Ingestor ingestor, IntakeState intake, IHostApplicationLifetime lifetime, ILogger<ServiceApi> logger) : IPipeApi
{
    public string ServiceVersion { get; } = typeof(ServiceApi).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    public DateTimeOffset StartedAt { get; } = ingestor.Now;

    public Task<object?> HandleAsync(string method, PipeMessage request, CancellationToken ct)
    {
        object? result = method switch
        {
            PipeMethods.Status => Status(),
            PipeMethods.SessionsList => ingestor.Store.ListSessions(Params(request).Limit),
            PipeMethods.EventsRecent => ingestor.Store.RecentEvents(Params(request).Limit, Params(request).AfterId),
            PipeMethods.Shutdown => Shutdown(),
            _ => throw new PipeRequestException(PipeErrors.UnknownMethod, $"Unknown method '{method}'."),
        };
        return Task.FromResult<object?>(result);
    }

    private static ListParams Params(PipeMessage request) => request.DataAs<ListParams>() ?? new ListParams();

    private StatusResult Status()
    {
        var counts = ingestor.Store.Counts();
        return new StatusResult(ServiceVersion, StartedAt,
            new IntakeStatus(intake.HttpUrl, intake.HttpsUrl, intake.CertificateFile, intake.Listening, intake.Error),
            counts.Sessions, counts.Prompts, counts.Events, counts.ModelCalls, ingestor.LastEventAt, ingestor.RejectedRequests);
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
