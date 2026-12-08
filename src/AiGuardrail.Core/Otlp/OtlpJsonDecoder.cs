using System.Globalization;
using System.Text.Json;

namespace AiGuardrail.Core.Otlp;

/// <summary>
/// Decodes OTLP/HTTP JSON export requests (protobuf JSON mapping: lowerCamelCase fields, 64-bit integers
/// as strings or numbers, trace and span ids as hex). snake_case field names are accepted as well.
/// </summary>
public static class OtlpJsonDecoder
{
    public static OtlpBatch Decode(OtlpSignal signal, ReadOnlySpan<byte> body)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(body.ToArray(), new JsonDocumentOptions { MaxDepth = 64 });
        }
        catch (JsonException ex)
        {
            throw new OtlpFormatException("Invalid OTLP JSON payload.", ex);
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new OtlpFormatException("OTLP JSON payload must be an object.");
            }

            try
            {
                return signal switch
                {
                    OtlpSignal.Traces => new OtlpBatch(DecodeTraces(doc.RootElement), [], []),
                    OtlpSignal.Metrics => new OtlpBatch([], DecodeMetrics(doc.RootElement), []),
                    OtlpSignal.Logs => new OtlpBatch([], [], DecodeLogs(doc.RootElement)),
                    _ => OtlpBatch.Empty,
                };
            }
            catch (Exception ex) when (ex is InvalidOperationException or FormatException or OverflowException)
            {
                throw new OtlpFormatException("Invalid OTLP JSON payload.", ex);
            }
        }
    }

    private static List<OtlpSpan> DecodeTraces(JsonElement root)
    {
        var spans = new List<OtlpSpan>();
        foreach (var rs in Array(root, "resourceSpans", "resource_spans"))
        {
            var resource = Resource(rs);
            foreach (var ss in Array(rs, "scopeSpans", "scope_spans"))
            {
                var scope = ScopeName(ss);
                foreach (var s in Array(ss, "spans"))
                {
                    spans.Add(new OtlpSpan(resource, scope,
                        Id(s, "traceId", "trace_id") ?? "",
                        Id(s, "spanId", "span_id") ?? "",
                        Id(s, "parentSpanId", "parent_span_id"),
                        Str(s, "name") ?? "",
                        OtlpTime.FromUnixNanos(U64(s, "startTimeUnixNano", "start_time_unix_nano") ?? 0),
                        OtlpTime.FromUnixNanos(U64(s, "endTimeUnixNano", "end_time_unix_nano") ?? 0),
                        Attributes(s)));
                }
            }
        }

        return spans;
    }

    private static List<OtlpMetricPoint> DecodeMetrics(JsonElement root)
    {
        var points = new List<OtlpMetricPoint>();
        foreach (var rm in Array(root, "resourceMetrics", "resource_metrics"))
        {
            var resource = Resource(rm);
            foreach (var sm in Array(rm, "scopeMetrics", "scope_metrics"))
            {
                var scope = ScopeName(sm);
                foreach (var m in Array(sm, "metrics"))
                {
                    var name = Str(m, "name") ?? "";
                    var unit = Str(m, "unit");
                    foreach (var (kind, prop) in new[]
                             {
                                 (OtlpMetricKind.Gauge, "gauge"), (OtlpMetricKind.Sum, "sum"),
                                 (OtlpMetricKind.Histogram, "histogram"),
                                 (OtlpMetricKind.ExponentialHistogram, "exponentialHistogram"),
                                 (OtlpMetricKind.Summary, "summary"),
                             })
                    {
                        if (!TryProp(m, out var data, prop, ToSnake(prop)) || data.ValueKind != JsonValueKind.Object)
                        {
                            continue;
                        }

                        var temporality = Temporality(data);
                        foreach (var p in Array(data, "dataPoints", "data_points"))
                        {
                            var start = OtlpTime.FromUnixNanos(U64(p, "startTimeUnixNano", "start_time_unix_nano") ?? 0);
                            var time = OtlpTime.FromUnixNanos(U64(p, "timeUnixNano", "time_unix_nano") ?? 0);
                            double? value;
                            ulong? count = null;
                            if (kind is OtlpMetricKind.Gauge or OtlpMetricKind.Sum)
                            {
                                value = Dbl(p, "asDouble", "as_double") ?? (double?)I64(p, "asInt", "as_int");
                            }
                            else
                            {
                                value = Dbl(p, "sum");
                                count = U64(p, "count");
                            }

                            points.Add(new OtlpMetricPoint(resource, scope, name, unit, kind, temporality, start, time, value, count, Attributes(p)));
                        }
                    }
                }
            }
        }

        return points;
    }

    private static List<OtlpLogRecord> DecodeLogs(JsonElement root)
    {
        var records = new List<OtlpLogRecord>();
        foreach (var rl in Array(root, "resourceLogs", "resource_logs"))
        {
            var resource = Resource(rl);
            foreach (var sl in Array(rl, "scopeLogs", "scope_logs"))
            {
                var scope = ScopeName(sl);
                foreach (var l in Array(sl, "logRecords", "log_records"))
                {
                    var time = U64(l, "timeUnixNano", "time_unix_nano") ?? 0;
                    if (time == 0)
                    {
                        time = U64(l, "observedTimeUnixNano", "observed_time_unix_nano") ?? 0;
                    }

                    string? body = null;
                    if (TryProp(l, out var b, "body"))
                    {
                        body = AnyValue(b) switch
                        {
                            null => null,
                            string s => s,
                            var o => Convert.ToString(o, CultureInfo.InvariantCulture),
                        };
                    }

                    records.Add(new OtlpLogRecord(resource, scope, OtlpTime.FromUnixNanos(time),
                        Str(l, "eventName", "event_name") is { Length: > 0 } e ? e : null, body,
                        Id(l, "traceId", "trace_id"), Id(l, "spanId", "span_id"), Attributes(l)));
                }
            }
        }

        return records;
    }

    // ---- helpers ----

    private static string ToSnake(string camel) =>
        string.Concat(camel.Select(c => char.IsUpper(c) ? "_" + char.ToLowerInvariant(c) : c.ToString()));

    private static bool TryProp(JsonElement e, out JsonElement value, params ReadOnlySpan<string> names)
    {
        foreach (var n in names)
        {
            if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out value) && value.ValueKind != JsonValueKind.Null)
            {
                return true;
            }
        }

        value = default;
        return false;
    }

    private static IEnumerable<JsonElement> Array(JsonElement e, params string[] names)
    {
        return TryProp(e, out var a, names) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().ToList() : [];
    }

    private static string? Str(JsonElement e, params ReadOnlySpan<string> names) =>
        TryProp(e, out var v, names) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string? Id(JsonElement e, params ReadOnlySpan<string> names)
    {
        var s = Str(e, names);
        return string.IsNullOrEmpty(s) ? null : s.ToLowerInvariant();
    }

    private static ulong? U64(JsonElement e, params ReadOnlySpan<string> names)
    {
        if (!TryProp(e, out var v, names))
        {
            return null;
        }

        return v.ValueKind switch
        {
            JsonValueKind.Number when v.TryGetUInt64(out var n) => n,
            JsonValueKind.Number when v.TryGetDouble(out var d) && d >= 0 => (ulong)d,
            JsonValueKind.String when ulong.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) => n,
            _ => null,
        };
    }

    private static long? I64(JsonElement e, params ReadOnlySpan<string> names)
    {
        if (!TryProp(e, out var v, names))
        {
            return null;
        }

        return v.ValueKind switch
        {
            JsonValueKind.Number when v.TryGetInt64(out var n) => n,
            JsonValueKind.String when long.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) => n,
            _ => null,
        };
    }

    private static double? Dbl(JsonElement e, params ReadOnlySpan<string> names)
    {
        if (!TryProp(e, out var v, names))
        {
            return null;
        }

        return v.ValueKind switch
        {
            JsonValueKind.Number => v.GetDouble(),
            JsonValueKind.String when double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) => d,
            _ => null,
        };
    }

    private static OtlpTemporality Temporality(JsonElement data)
    {
        if (!TryProp(data, out var t, "aggregationTemporality", "aggregation_temporality"))
        {
            return OtlpTemporality.Unspecified;
        }

        if (t.ValueKind == JsonValueKind.Number && t.TryGetInt32(out var i) && i is >= 0 and <= 2)
        {
            return (OtlpTemporality)i;
        }

        return t.ValueKind == JsonValueKind.String ? t.GetString() switch
        {
            "AGGREGATION_TEMPORALITY_DELTA" => OtlpTemporality.Delta,
            "AGGREGATION_TEMPORALITY_CUMULATIVE" => OtlpTemporality.Cumulative,
            _ => OtlpTemporality.Unspecified,
        } : OtlpTemporality.Unspecified;
    }

    private static OtlpAttributes Resource(JsonElement e)
    {
        return TryProp(e, out var r, "resource") ? Attributes(r) : new OtlpAttributes();
    }

    private static string? ScopeName(JsonElement e) =>
        TryProp(e, out var s, "scope", "instrumentationLibrary") ? Str(s, "name") : null;

    private static OtlpAttributes Attributes(JsonElement e)
    {
        var result = new OtlpAttributes();
        foreach (var kv in Array(e, "attributes"))
        {
            var key = Str(kv, "key");
            if (key is not null)
            {
                result[key] = TryProp(kv, out var v, "value") ? AnyValue(v) : null;
            }
        }

        return result;
    }

    private static object? AnyValue(JsonElement v)
    {
        if (v.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (TryProp(v, out var s, "stringValue", "string_value"))
        {
            return s.ValueKind == JsonValueKind.String ? s.GetString() : s.ToString();
        }

        if (TryProp(v, out var b, "boolValue", "bool_value"))
        {
            return b.ValueKind == JsonValueKind.True;
        }

        if (TryProp(v, out _, "intValue", "int_value"))
        {
            return I64(v, "intValue", "int_value");
        }

        if (TryProp(v, out _, "doubleValue", "double_value"))
        {
            return Dbl(v, "doubleValue", "double_value");
        }

        if (TryProp(v, out var a, "arrayValue", "array_value"))
        {
            return Array(a, "values").Select(AnyValue).ToList();
        }

        if (TryProp(v, out var kv, "kvlistValue", "kvlist_value"))
        {
            var d = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var item in Array(kv, "values"))
            {
                var key = Str(item, "key");
                if (key is not null)
                {
                    d[key] = TryProp(item, out var iv, "value") ? AnyValue(iv) : null;
                }
            }

            return d;
        }

        if (TryProp(v, out var by, "bytesValue", "bytes_value") && by.ValueKind == JsonValueKind.String)
        {
            try
            {
                return Convert.FromBase64String(by.GetString()!);
            }
            catch (FormatException)
            {
                return null;
            }
        }

        return null;
    }
}
