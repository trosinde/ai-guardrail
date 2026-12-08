using System.Collections.Concurrent;
using System.IO.Pipes;

namespace AiGuardrail.Core.Ipc;

/// <summary>
/// Client of the service pipe (manager, tray, tests). Performs the hello handshake on connect, matches
/// responses to requests and raises <see cref="EventReceived"/> for live events.
/// </summary>
public sealed class PipeClient : IAsyncDisposable
{
    private readonly Stream _stream;
    private readonly PipeWriter _writer;
    private readonly ConcurrentDictionary<long, TaskCompletionSource<PipeMessage>> _pending = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _reader;
    private long _nextId;

    private PipeClient(Stream stream)
    {
        _stream = stream;
        _writer = new PipeWriter(stream);
        _reader = Task.Run(ReadLoopAsync);
    }

    public event Action<PipeMessage>? EventReceived;

    public HelloResult? Hello { get; private set; }

    /// <summary>Connects to the named pipe of the current user and performs the handshake.</summary>
    public static async Task<PipeClient> ConnectAsync(string pipeName, string clientName, TimeSpan timeout, CancellationToken ct = default)
    {
        var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await pipe.ConnectAsync(timeout, ct).ConfigureAwait(false);
        }
        catch
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        return await OverStreamAsync(pipe, clientName, ct).ConfigureAwait(false);
    }

    /// <summary>Uses an already connected stream (tests with in-memory transports).</summary>
    public static async Task<PipeClient> OverStreamAsync(Stream stream, string clientName, CancellationToken ct = default)
    {
        var client = new PipeClient(stream);
        try
        {
            client.Hello = await client.RequestAsync<HelloResult>(PipeMethods.Hello, new HelloParams(PipeApi.ApiVersion, clientName), ct).ConfigureAwait(false);
            return client;
        }
        catch
        {
            await client.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Sends a request and returns the raw response (error fields set on failure).</summary>
    public async Task<PipeMessage> SendAsync(string method, object? parameters = null, CancellationToken ct = default)
    {
        var id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<PipeMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        try
        {
            await _writer.SendAsync(PipeMessage.Request(id, method, parameters), ct).ConfigureAwait(false);
            using var reg = ct.Register(() => tcs.TrySetCanceled(ct));
            return await tcs.Task.ConfigureAwait(false);
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    /// <summary>Sends a request and deserialises the result; throws <see cref="PipeRequestException"/> on an error response.</summary>
    public async Task<T> RequestAsync<T>(string method, object? parameters = null, CancellationToken ct = default)
    {
        var response = await SendAsync(method, parameters, ct).ConfigureAwait(false);
        if (response.Error is not null)
        {
            throw new PipeRequestException(response.Error, response.ErrorMessage ?? response.Error);
        }

        return response.DataAs<T>() ?? throw new PipeRequestException(PipeErrors.Internal, "Empty response.");
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var message = await PipeFraming.ReadAsync(_stream, _stop.Token).ConfigureAwait(false);
                if (message is null)
                {
                    break;
                }

                if (message.Kind == PipeMessageKind.Event)
                {
                    EventReceived?.Invoke(message);
                }
                else if (message.Id is { } id && _pending.TryRemove(id, out var tcs))
                {
                    tcs.TrySetResult(message);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or EndOfStreamException or OperationCanceledException or ObjectDisposedException or System.Text.Json.JsonException)
        {
        }
        finally
        {
            foreach (var tcs in _pending.Values)
            {
                tcs.TrySetException(new IOException("Connection to the service closed."));
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        await _stream.DisposeAsync().ConfigureAwait(false);
        await _reader.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        _stop.Dispose();
    }
}
