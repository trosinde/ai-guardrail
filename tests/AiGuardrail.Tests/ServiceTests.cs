using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography.X509Certificates;
using AiGuardrail.Core;
using AiGuardrail.Core.Intake;
using AiGuardrail.Core.Ipc;
using AiGuardrail.Core.Storage;
using AiGuardrail.Service;

namespace AiGuardrail.Tests;

/// <summary>Runs the real service (Kestrel on ephemeral loopback ports, named pipe) against recorded payloads.</summary>
internal sealed class ServiceFixture : IAsyncDisposable
{
    private ServiceFixture(TempDir dir, WebApplication app, string pipe)
    {
        Dir = dir;
        App = app;
        PipeName = pipe;
        Paths = app.Services.GetRequiredService<AppPaths>();
        Token = app.Services.GetRequiredService<IntakeToken>().Value;
        var state = app.Services.GetRequiredService<IntakeState>();
        HttpUrl = state.HttpUrl!;
        HttpsUrl = state.HttpsUrl!;
        Http = new HttpClient { BaseAddress = new Uri(HttpUrl) };

        // Trust exactly the service's loopback certificate, as Copilot CLI does via OTEL_EXPORTER_OTLP_CERTIFICATE.
        var pem = X509Certificate2.CreateFromPem(File.ReadAllText(Paths.IntakeCertificatePemFile));
        var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, cert, _, _) => cert is not null && cert.Thumbprint == pem.Thumbprint,
        };
        Https = new HttpClient(handler) { BaseAddress = new Uri(HttpsUrl) };
    }

    public TempDir Dir { get; }

    public WebApplication App { get; }

    public string PipeName { get; }

    public AppPaths Paths { get; }

    public string Token { get; }

    public string HttpUrl { get; }

    public string HttpsUrl { get; }

    public HttpClient Http { get; }

    public HttpClient Https { get; }

    public EventStore Store => App.Services.GetRequiredService<EventStore>();

    public static async Task<ServiceFixture> StartAsync(bool fileLog = false)
    {
        var dir = new TempDir();
        var pipe = "aig-test-" + Guid.NewGuid().ToString("N")[..12];
        var app = ServiceHost.Build(new ServiceHostOptions
        {
            Paths = new AppPaths(dir.Path),
            Settings = new ServiceSettings { HttpPort = 0, HttpsPort = 0 },
            PipeTransport = new NamedPipeServerTransport(pipe),
            FileLog = fileLog,
        });
        await app.StartAsync();
        return new ServiceFixture(dir, app, pipe);
    }

    public HttpRequestMessage Post(string path, byte[] body, string contentType = "application/json", bool token = true)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, path) { Content = new ByteArrayContent(body) };
        req.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        if (token)
        {
            req.Headers.Add(IntakeToken.HeaderName, Token);
        }

        return req;
    }

    public Task<PipeClient> PipeAsync() => PipeClient.ConnectAsync(PipeName, "tests", TimeSpan.FromSeconds(5));

    public async ValueTask DisposeAsync()
    {
        Http.Dispose();
        Https.Dispose();
        await App.StopAsync();
        await App.DisposeAsync();
        Dir.Dispose();
    }
}

public class ServiceTests
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Hooks_and_otlp_end_up_in_one_session()
    {
        await using var svc = await ServiceFixture.StartAsync();
        foreach (var name in new[] { "sessionStart", "userPromptSubmitted", "preToolUse", "sessionEnd" })
        {
            var r = await svc.Http.SendAsync(svc.Post($"/hooks/copilot-cli/{name}?location=windows", TestData.Bytes($"hooks/cli-camel/{name}.json")), Ct);
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            Assert.Equal("{}", await r.Content.ReadAsStringAsync(Ct));
        }

        var otlp = await svc.Https.SendAsync(svc.Post("/v1/traces", TestData.Bytes("otel/cli-traces.json")), Ct);
        Assert.Equal(HttpStatusCode.OK, otlp.StatusCode);

        var s = Assert.Single(svc.Store.ListSessions());
        Assert.Equal("windows", s.Location);
        Assert.Equal(5000, s.InputTokens);
        Assert.Equal(2, s.PromptCount);
    }

    [Fact]
    public async Task Otlp_protobuf_and_gzip_over_https_are_accepted()
    {
        await using var svc = await ServiceFixture.StartAsync();
        var body = new ProtoWriter().Message(1, rs => rs.Message(2, ss => ss.Message(2, span => span
            .Bytes(1, new byte[16]).Bytes(2, [1, 2, 3, 4, 5, 6, 7, 8]).String(5, "chat gpt-5")
            .Attr(9, "gen_ai.conversation.id", "p1").Attr(9, "gen_ai.usage.input_tokens", 10).Attr(9, "gen_ai.usage.output_tokens", 2))))
            .ToArray();
        using var gz = new MemoryStream();
        using (var z = new GZipStream(gz, CompressionLevel.Fastest, leaveOpen: true))
        {
            z.Write(body);
        }

        var req = svc.Post("/otlp/copilot-cli/v1/traces?location=wsl:ubuntu", gz.ToArray(), "application/x-protobuf");
        req.Content!.Headers.ContentEncoding.Add("gzip");
        var r = await svc.Https.SendAsync(req, Ct);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("application/x-protobuf", r.Content.Headers.ContentType?.MediaType);

        var e = Assert.Single(svc.Store.RecentEvents());
        Assert.Equal("gpt-5", e.Model);
        Assert.Equal("copilot-cli", e.Client);
        Assert.Equal("wsl:ubuntu", e.Location);
        Assert.Equal(10, e.InputTokens);
    }

    [Fact]
    public async Task Requests_without_the_token_are_rejected_and_counted()
    {
        await using var svc = await ServiceFixture.StartAsync();
        var noToken = await svc.Http.SendAsync(svc.Post("/hooks/copilot-cli/sessionStart", TestData.Bytes("hooks/cli-camel/sessionStart.json"), token: false), Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, noToken.StatusCode);

        var wrong = svc.Post("/v1/traces", TestData.Bytes("otel/cli-traces.json"), token: false);
        wrong.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "not-the-token");
        Assert.Equal(HttpStatusCode.Unauthorized, (await svc.Https.SendAsync(wrong, Ct)).StatusCode);

        var bearer = svc.Post("/v1/traces", TestData.Bytes("otel/cli-traces.json"), token: false);
        bearer.Headers.Authorization = new AuthenticationHeaderValue("Bearer", svc.Token);
        Assert.Equal(HttpStatusCode.OK, (await svc.Https.SendAsync(bearer, Ct)).StatusCode);

        Assert.Equal(0, svc.Store.Counts().Sessions - 1); // only the bearer request stored a session
        await using var pipe = await svc.PipeAsync();
        var status = await pipe.RequestAsync<StatusResult>(PipeMethods.Status, ct: Ct);
        Assert.Equal(2, status.RejectedRequests);
    }

    [Fact]
    public async Task Bad_payloads_get_client_errors_and_store_nothing()
    {
        await using var svc = await ServiceFixture.StartAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await svc.Http.SendAsync(svc.Post("/hooks/copilot-cli", """{"sessionId":"x"}"""u8.ToArray()), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await svc.Http.SendAsync(svc.Post("/v1/traces", "garbage"u8.ToArray()), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await svc.Http.SendAsync(svc.Post("/v1/traces", [], "text/plain"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await svc.Http.SendAsync(svc.Post("/v1/profiles", []), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await svc.Http.SendAsync(svc.Post("/hooks/bad%20client/sessionStart", "{}"u8.ToArray()), Ct)).StatusCode);
        Assert.Equal(0, svc.Store.Counts().Events);
    }

    [Fact]
    public async Task Intake_answers_commands_with_not_found()
    {
        await using var svc = await ServiceFixture.StartAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await svc.Http.GetAsync("/status", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await svc.Http.GetAsync("/v1/traces", Ct)).StatusCode);
        Assert.StartsWith("http://127.0.0.1:", svc.HttpUrl);
        Assert.StartsWith("https://127.0.0.1:", svc.HttpsUrl);
    }

    [Fact]
    public async Task Pipe_api_requires_hello_and_reports_status_sessions_and_events()
    {
        await using var svc = await ServiceFixture.StartAsync();
        await using var pipe = await svc.PipeAsync();
        Assert.Equal(PipeApi.ApiVersion, pipe.Hello!.ApiVersion);

        var stored = new TaskCompletionSource<EventsStoredData>(TaskCreationOptions.RunContinuationsAsynchronously);
        pipe.EventReceived += m =>
        {
            if (m.Name == PipeEvents.EventsStored)
            {
                stored.TrySetResult(m.DataAs<EventsStoredData>()!);
            }
        };
        await pipe.RequestAsync<System.Text.Json.JsonElement>(PipeMethods.Subscribe, ct: Ct);

        await svc.Http.SendAsync(svc.Post("/hooks/copilot-cli/userPromptSubmitted", TestData.Bytes("hooks/cli-camel/userPromptSubmitted.json")), Ct);
        Assert.Equal(1, (await stored.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct)).Count);

        var status = await pipe.RequestAsync<StatusResult>(PipeMethods.Status, ct: Ct);
        Assert.True(status.Intake.Listening);
        Assert.Equal(1, status.Sessions);
        Assert.Equal(svc.Paths.IntakeCertificatePemFile, status.Intake.CertificateFile);

        var sessions = await pipe.RequestAsync<List<SessionRow>>(PipeMethods.SessionsList, new ListParams(10), Ct);
        Assert.Equal("cli-session-1", Assert.Single(sessions).SessionId);
        var events = await pipe.RequestAsync<List<EventRow>>(PipeMethods.EventsRecent, new ListParams(10), Ct);
        Assert.Single(events);

        var unknown = await pipe.SendAsync("drop.database", ct: Ct);
        Assert.Equal(PipeErrors.UnknownMethod, unknown.Error);
    }

    [Fact]
    public async Task Pipe_rejects_wrong_version_and_requests_before_hello()
    {
        await using var svc = await ServiceFixture.StartAsync();
        using var raw = new System.IO.Pipes.NamedPipeClientStream(".", svc.PipeName, System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous);
        await raw.ConnectAsync(5000, Ct);
        var writer = new AiGuardrail.Core.Ipc.PipeWriter(raw);

        await writer.SendAsync(PipeMessage.Request(1, PipeMethods.Status), Ct);
        Assert.Equal(PipeErrors.HelloRequired, (await PipeFraming.ReadAsync(raw, Ct))!.Error);

        await writer.SendAsync(PipeMessage.Request(2, PipeMethods.Hello, new HelloParams(99, "old manager")), Ct);
        Assert.Equal(PipeErrors.VersionMismatch, (await PipeFraming.ReadAsync(raw, Ct))!.Error);
    }

    [Fact]
    public async Task Intake_test_checks_both_endpoints_and_stores_nothing()
    {
        await using var svc = await ServiceFixture.StartAsync();
        await using var pipe = await svc.PipeAsync();
        var result = await pipe.RequestAsync<IntakeTestResult>(PipeMethods.IntakeTest, ct: Ct);

        Assert.True(result.AllOk, string.Join("; ", result.Endpoints.Select(e => $"{e.Name}: {e.Error}")));
        Assert.Equal(2, result.Endpoints.Count);
        Assert.StartsWith(svc.HttpUrl, result.Endpoints[0].Url);
        Assert.StartsWith(svc.HttpsUrl, result.Endpoints[1].Url);
        Assert.All(result.Endpoints, e => Assert.Equal(200, e.StatusCode));
        Assert.Equal(0, svc.Store.Counts().Events);
        Assert.Equal(0, (await pipe.RequestAsync<StatusResult>(PipeMethods.Status, ct: Ct)).RejectedRequests);
    }

    [Fact]
    public async Task Settings_show_urls_and_are_saved_over_the_pipe()
    {
        await using var svc = await ServiceFixture.StartAsync();
        await using var pipe = await svc.PipeAsync();

        var s = await pipe.RequestAsync<SettingsResult>(PipeMethods.SettingsGet, ct: Ct);
        Assert.Equal(4318, s.Saved.HttpPort);
        Assert.Equal(svc.HttpUrl + "/hooks/{client}/{event}?location={location}", s.HookUrlTemplate);
        Assert.Equal(svc.HttpsUrl + "/otlp/{client}", s.OtlpHttpsUrl);
        Assert.Equal(svc.Paths.IntakeCertificatePemFile, s.CertificateFile);

        var updated = await pipe.RequestAsync<SettingsResult>(PipeMethods.SettingsUpdate, new SettingsUpdate(HttpPort: 5318, RetentionDays: 14), Ct);
        Assert.Equal(5318, updated.Saved.HttpPort);
        Assert.Equal(4319, updated.Saved.HttpsPort);
        Assert.Equal(14, updated.Saved.RetentionDays);
        Assert.True(updated.RestartRequired);
        Assert.Equal(5318, ServiceSettings.Load(svc.Paths.SettingsFile).HttpPort);

        var clash = await pipe.SendAsync(PipeMethods.SettingsUpdate, new SettingsUpdate(HttpsPort: 5318), Ct);
        Assert.Equal(PipeErrors.BadRequest, clash.Error);
        Assert.Equal("httpPort and httpsPort must be different ports between 1 and 65535.", clash.ErrorMessage);
        Assert.Equal(4319, ServiceSettings.Load(svc.Paths.SettingsFile).HttpsPort);
    }

    [Fact]
    public async Task File_log_never_contains_prompt_text_or_token()
    {
        await using var svc = await ServiceFixture.StartAsync(fileLog: true);
        await svc.Http.SendAsync(svc.Post("/hooks/copilot-cli/userPromptSubmitted", TestData.Bytes("hooks/cli-camel/userPromptSubmitted.json")), Ct);
        await svc.Http.SendAsync(svc.Post("/hooks/copilot-cli", """{"prompt":"secret prompt without event"}"""u8.ToArray()), Ct);
        await svc.App.StopAsync(Ct);

        var log = string.Concat(Directory.GetFiles(svc.Paths.LogsDirectory).Select(File.ReadAllText));
        Assert.Contains("Intake listening", log);
        Assert.DoesNotContain("add-sample-change", log);
        Assert.DoesNotContain("secret prompt", log);
        Assert.DoesNotContain(svc.Token, log);
    }
}
