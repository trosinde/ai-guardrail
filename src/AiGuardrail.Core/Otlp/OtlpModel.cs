namespace AiGuardrail.Core.Otlp;

/// <summary>
/// Attribute values as OTLP delivers them: string, bool, long, double, byte[],
/// IReadOnlyList&lt;object?&gt; (array) or IReadOnlyDictionary&lt;string, object?&gt; (kvlist).
/// </summary>
public sealed class OtlpAttributes : Dictionary<string, object?>
{
    public OtlpAttributes()
        : base(StringComparer.Ordinal)
    {
    }

    public string? GetString(string key) => TryGetValue(key, out var v) ? v switch
    {
        null => null,
        string s => s,
        bool b => b ? "true" : "false",
        long l => l.ToString(System.Globalization.CultureInfo.InvariantCulture),
        double d => d.ToString(System.Globalization.CultureInfo.InvariantCulture),
        _ => null,
    } : null;

    public long? GetLong(string key) => TryGetValue(key, out var v) ? v switch
    {
        long l => l,
        double d when !double.IsNaN(d) && !double.IsInfinity(d) => (long)Math.Round(d),
        string s when long.TryParse(s, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var p) => p,
        _ => null,
    } : null;

    /// <summary>First non-empty string among <paramref name="keys"/>.</summary>
    public string? FirstString(params ReadOnlySpan<string> keys)
    {
        foreach (var key in keys)
        {
            var s = GetString(key);
            if (!string.IsNullOrEmpty(s))
            {
                return s;
            }
        }

        return null;
    }

    /// <summary>First integer among <paramref name="keys"/>.</summary>
    public long? FirstLong(params ReadOnlySpan<string> keys)
    {
        foreach (var key in keys)
        {
            var l = GetLong(key);
            if (l is not null)
            {
                return l;
            }
        }

        return null;
    }
}

public sealed record OtlpSpan(
    OtlpAttributes Resource,
    string? ScopeName,
    string TraceId,
    string SpanId,
    string? ParentSpanId,
    string Name,
    DateTimeOffset? Start,
    DateTimeOffset? End,
    OtlpAttributes Attributes);

public enum OtlpMetricKind
{
    Gauge,
    Sum,
    Histogram,
    ExponentialHistogram,
    Summary,
}

public enum OtlpTemporality
{
    Unspecified = 0,
    Delta = 1,
    Cumulative = 2,
}

/// <summary>One data point. For histograms <see cref="Value"/> is the sum, <see cref="Count"/> the count.</summary>
public sealed record OtlpMetricPoint(
    OtlpAttributes Resource,
    string? ScopeName,
    string MetricName,
    string? Unit,
    OtlpMetricKind Kind,
    OtlpTemporality Temporality,
    DateTimeOffset? Start,
    DateTimeOffset? Time,
    double? Value,
    ulong? Count,
    OtlpAttributes Attributes);

public sealed record OtlpLogRecord(
    OtlpAttributes Resource,
    string? ScopeName,
    DateTimeOffset? Time,
    string? EventName,
    string? Body,
    string? TraceId,
    string? SpanId,
    OtlpAttributes Attributes);

public enum OtlpSignal
{
    Traces,
    Metrics,
    Logs,
}

/// <summary>Result of decoding one OTLP export request.</summary>
public sealed record OtlpBatch(
    IReadOnlyList<OtlpSpan> Spans,
    IReadOnlyList<OtlpMetricPoint> Metrics,
    IReadOnlyList<OtlpLogRecord> Logs)
{
    public static readonly OtlpBatch Empty = new([], [], []);
}

public sealed class OtlpFormatException(string message, Exception? inner = null) : Exception(message, inner);

internal static class OtlpTime
{
    public static DateTimeOffset? FromUnixNanos(ulong nanos)
    {
        if (nanos == 0)
        {
            return null;
        }

        // DateTimeOffset ticks are 100 ns.
        var ticks = (long)(nanos / 100);
        if (ticks > DateTimeOffset.MaxValue.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks)
        {
            return null;
        }

        return DateTimeOffset.UnixEpoch.AddTicks(ticks);
    }
}
