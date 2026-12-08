using System.Net;
using System.Net.Sockets;
using AiGuardrail.Core;
using AiGuardrail.Core.Intake;
using AiGuardrail.Core.Ipc;
using AiGuardrail.Core.Storage;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace AiGuardrail.Service;

public sealed record ServiceHostOptions
{
    public required AppPaths Paths { get; init; }

    public ServiceSettings Settings { get; init; } = new();

    /// <summary>Null: the named pipe of the current user.</summary>
    public IPipeServerTransport? PipeTransport { get; init; }

    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>Write the daily file log (off in tests).</summary>
    public bool FileLog { get; init; } = true;
}

/// <summary>Builds ai-guardrail.exe: loopback intake (Kestrel), store, pipe server and retention.</summary>
public static class ServiceHost
{
    public static WebApplication Build(ServiceHostOptions options, string[]? args = null)
    {
        options.Paths.EnsureCreated();
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = args ?? [],
            ContentRootPath = AppContext.BaseDirectory,
        });

        builder.Logging.ClearProviders();
        if (options.FileLog)
        {
            builder.Logging.AddProvider(new FileLoggerProvider(options.Paths.LogsDirectory, 30, options.Time));
        }

        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);

        var token = IntakeToken.LoadOrCreate(options.Paths.IntakeTokenFile);
        var cert = LoopbackCertificate.LoadOrCreate(options.Paths.IntakeCertificateFile, options.Paths.IntakeCertificatePemFile, options.Time);
        var settings = options.Settings;

        builder.WebHost.ConfigureKestrel(k =>
        {
            k.Limits.MaxRequestBodySize = IntakeEndpoints.MaxBodyBytes;
            k.AddServerHeader = false;
            Listen(k, settings.HttpPort, null);
            Listen(k, settings.HttpsPort, cert);
        });

        builder.Services.AddSingleton(options.Time);
        builder.Services.AddSingleton(options.Settings);
        builder.Services.AddSingleton(options.Paths);
        builder.Services.AddSingleton(token);
        builder.Services.AddSingleton(_ => new EventStore(options.Paths.DatabaseFile));
        builder.Services.AddSingleton<Ingestor>();
        builder.Services.AddSingleton(new IntakeState { CertificateFile = options.Paths.IntakeCertificatePemFile });
        builder.Services.AddSingleton<ServiceApi>();
        builder.Services.AddSingleton(options.PipeTransport ?? new NamedPipeServerTransport(PipeNames.ForCurrentUser()));
        builder.Services.AddHostedService<PipeHostedService>();
        builder.Services.AddHostedService<RetentionService>();

        var app = builder.Build();
        IntakeEndpoints.Map(app);
        app.Lifetime.ApplicationStarted.Register(() => RecordAddresses(app));
        return app;
    }

    /// <summary>127.0.0.1 and, for fixed ports, ::1 too ("localhost" may resolve to either).</summary>
    private static void Listen(Microsoft.AspNetCore.Server.Kestrel.Core.KestrelServerOptions k, int port, System.Security.Cryptography.X509Certificates.X509Certificate2? cert)
    {
        k.Listen(IPAddress.Loopback, port, o =>
        {
            if (cert is not null)
            {
                o.UseHttps(cert);
            }
        });
        if (port != 0 && Socket.OSSupportsIPv6)
        {
            k.Listen(IPAddress.IPv6Loopback, port, o =>
            {
                if (cert is not null)
                {
                    o.UseHttps(cert);
                }
            });
        }
    }

    private static void RecordAddresses(WebApplication app)
    {
        var state = app.Services.GetRequiredService<IntakeState>();
        var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses ?? [];
        state.HttpUrl = addresses.FirstOrDefault(a => a.StartsWith("http://127.0.0.1", StringComparison.Ordinal));
        state.HttpsUrl = addresses.FirstOrDefault(a => a.StartsWith("https://127.0.0.1", StringComparison.Ordinal));
        state.Listening = state.HttpUrl is not null && state.HttpsUrl is not null;
        app.Logger.LogInformation("Intake listening on {Http} and {Https}.", state.HttpUrl, state.HttpsUrl);
    }
}

/// <summary>Runs the pipe server and pushes "events.stored" to subscribers.</summary>
public sealed class PipeHostedService(IPipeServerTransport transport, ServiceApi api, Ingestor ingestor) : IHostedService, IAsyncDisposable
{
    private PipeServer? _server;

    public PipeServer? Server => _server;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _server = new PipeServer(transport, api);
        ingestor.Stored += OnStored;
        _server.Start();
        return Task.CompletedTask;
    }

    private void OnStored(int count)
    {
        var server = _server;
        if (server is not null)
        {
            _ = server.BroadcastAsync(PipeEvents.EventsStored, new EventsStoredData(count, ingestor.Now));
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        ingestor.Stored -= OnStored;
        if (_server is not null)
        {
            await _server.DisposeAsync();
            _server = null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_server is not null)
        {
            await _server.DisposeAsync();
        }
    }
}

/// <summary>Deletes prompts, events and token rows older than the retention period, at start and every 6 hours.</summary>
public sealed class RetentionService(EventStore store, ServiceSettings settings, TimeProvider time, ILogger<RetentionService> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(6);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var removed = store.PurgeOlderThan(time.GetUtcNow().AddDays(-settings.RetentionDays));
                if (removed > 0)
                {
                    logger.LogInformation("Retention: removed {Count} rows older than {Days} days.", removed, settings.RetentionDays);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Retention run failed.");
            }

            try
            {
                await Task.Delay(Interval, time, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
