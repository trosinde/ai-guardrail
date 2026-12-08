using AiGuardrail.Core.Ingest;
using AiGuardrail.Core.Intake;
using AiGuardrail.Core.Storage;

namespace AiGuardrail.Service;

/// <summary>Stores mapped events and tells pipe subscribers about them.</summary>
public sealed class Ingestor(EventStore store, IntakeToken token, TimeProvider time, ILogger<Ingestor> logger)
{
    private long _rejected;
    private long _lastEventTicks;

    public IntakeToken Token { get; } = token;

    public ILogger Logger { get; } = logger;

    public EventStore Store { get; } = store;

    public DateTimeOffset Now => time.GetUtcNow();

    public long RejectedRequests => Interlocked.Read(ref _rejected);

    public DateTimeOffset? LastEventAt
    {
        get
        {
            var t = Interlocked.Read(ref _lastEventTicks);
            return t == 0 ? null : new DateTimeOffset(t, TimeSpan.Zero);
        }
    }

    /// <summary>Raised after new events were stored (count). Raised on the request thread.</summary>
    public event Action<int>? Stored;

    public void CountRejected() => Interlocked.Increment(ref _rejected);

    public int Accept(IReadOnlyList<IngestEvent> events)
    {
        if (events.Count == 0)
        {
            return 0;
        }

        var now = Now;
        var added = Store.Add(events, now);
        if (added > 0)
        {
            Interlocked.Exchange(ref _lastEventTicks, now.UtcTicks);
            Stored?.Invoke(added);
        }

        return added;
    }
}
