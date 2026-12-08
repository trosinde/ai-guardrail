using System.Collections.Concurrent;
using System.Text.Json;

namespace AiGuardrail.Core.Ipc;

/// <summary>What the service answers on the pipe. Implemented by the service, faked in tests.</summary>
public interface IPipeApi
{
    string ServiceVersion { get; }

    DateTimeOffset StartedAt { get; }

    /// <summary>Answers one request after the handshake; throws <see cref="PipeRequestException"/> for bad input.</summary>
    Task<object?> HandleAsync(string method, PipeMessage request, CancellationToken ct);
}

public sealed class PipeRequestException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// Service side of the pipe: accepts any number of clients (manager, tray, tests), enforces the version
/// handshake, dispatches requests to <see cref="IPipeApi"/> and pushes live events to subscribers.
/// </summary>
public sealed class PipeServer : IAsyncDisposable
{
    private readonly IPipeServerTransport _transport;
    private readonly IPipeApi _api;
    private readonly ConcurrentDictionary<Guid, Connection> _connections = new();
    private readonly CancellationTokenSource _stop = new();
    private Task? _accept;

    public PipeServer(IPipeServerTransport transport, IPipeApi api)
    {
        _transport = transport;
        _api = api;
    }

    public int ConnectionCount => _connections.Count;

    public void Start()
    {
        _accept ??= Task.Run(AcceptLoopAsync);
    }

    /// <summary>Sends an event to every connection that called <see cref="PipeMethods.Subscribe"/>.</summary>
    public async Task BroadcastAsync(string name, object? data)
    {
        var message = PipeMessage.Event(name, data);
        foreach (var c in _connections.Values.Where(c => c.Subscribed))
        {
            try
            {
                await c.Writer.SendAsync(message, _stop.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
            {
                // The connection loop notices the broken pipe and removes it.
            }
        }
    }

    private async Task AcceptLoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            Stream stream;
            try
            {
                stream = await _transport.AcceptAsync(_stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (IOException)
            {
                await Task.Delay(200, _stop.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                continue;
            }

            var connection = new Connection(stream);
            _connections[connection.Id] = connection;
            _ = Task.Run(() => ServeAsync(connection));
        }
    }

    private async Task ServeAsync(Connection c)
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var message = await PipeFraming.ReadAsync(c.Stream, _stop.Token).ConfigureAwait(false);
                if (message is null)
                {
                    return;
                }

                if (message.Kind != PipeMessageKind.Request || string.IsNullOrEmpty(message.Name))
                {
                    await c.Writer.SendAsync(PipeMessage.Failure(message.Id, PipeErrors.BadRequest, "Expected a request."), _stop.Token).ConfigureAwait(false);
                    continue;
                }

                await c.Writer.SendAsync(await DispatchAsync(c, message).ConfigureAwait(false), _stop.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or EndOfStreamException or JsonException or OperationCanceledException or ObjectDisposedException)
        {
            // Client went away or sent garbage: drop the connection.
        }
        finally
        {
            _connections.TryRemove(c.Id, out _);
            await c.Stream.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task<PipeMessage> DispatchAsync(Connection c, PipeMessage request)
    {
        var method = request.Name!;
        if (method == PipeMethods.Hello)
        {
            HelloParams? hello;
            try
            {
                hello = request.DataAs<HelloParams>();
            }
            catch (JsonException)
            {
                hello = null;
            }

            if (hello is null)
            {
                return PipeMessage.Failure(request.Id, PipeErrors.BadRequest, "hello needs apiVersion.");
            }

            if (hello.ApiVersion != PipeApi.ApiVersion)
            {
                return PipeMessage.Failure(request.Id, PipeErrors.VersionMismatch,
                    $"Service speaks API version {PipeApi.ApiVersion}, client sent {hello.ApiVersion}.");
            }

            c.Greeted = true;
            return PipeMessage.Result(request.Id, new HelloResult(PipeApi.ApiVersion, _api.ServiceVersion, _api.StartedAt));
        }

        if (!c.Greeted)
        {
            return PipeMessage.Failure(request.Id, PipeErrors.HelloRequired, "Send hello first.");
        }

        if (method == PipeMethods.Subscribe)
        {
            c.Subscribed = true;
            return PipeMessage.Result(request.Id, new { subscribed = true });
        }

        try
        {
            var result = await _api.HandleAsync(method, request, _stop.Token).ConfigureAwait(false);
            return PipeMessage.Result(request.Id, result);
        }
        catch (PipeRequestException ex)
        {
            return PipeMessage.Failure(request.Id, ex.Code, ex.Message);
        }
        catch (JsonException)
        {
            return PipeMessage.Failure(request.Id, PipeErrors.BadRequest, "Invalid parameters.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return PipeMessage.Failure(request.Id, PipeErrors.Internal, "Internal error; see the service log.");
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        if (_accept is not null)
        {
            await _accept.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        foreach (var c in _connections.Values)
        {
            await c.Stream.DisposeAsync().ConfigureAwait(false);
        }

        _stop.Dispose();
    }

    private sealed class Connection(Stream stream)
    {
        public Guid Id { get; } = Guid.NewGuid();

        public Stream Stream { get; } = stream;

        public PipeWriter Writer { get; } = new(stream);

        public volatile bool Greeted;

        public volatile bool Subscribed;
    }
}
