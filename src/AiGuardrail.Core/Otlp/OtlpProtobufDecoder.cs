namespace AiGuardrail.Core.Otlp;

/// <summary>
/// Decodes OTLP/HTTP protobuf export requests (opentelemetry-proto v1) into <see cref="OtlpBatch"/>.
/// Field numbers follow opentelemetry/proto/{trace,metrics,logs,common,resource}/v1.
/// </summary>
public static class OtlpProtobufDecoder
{
    public static OtlpBatch Decode(OtlpSignal signal, ReadOnlySpan<byte> body)
    {
        try
        {
            return signal switch
            {
                OtlpSignal.Traces => new OtlpBatch(DecodeTraces(body), [], []),
                OtlpSignal.Metrics => new OtlpBatch([], DecodeMetrics(body), []),
                OtlpSignal.Logs => new OtlpBatch([], [], DecodeLogs(body)),
                _ => OtlpBatch.Empty,
            };
        }
        catch (OtlpFormatException)
        {
            throw;
        }
        catch (Exception ex) when (ex is ArgumentException or OverflowException or IndexOutOfRangeException)
        {
            throw new OtlpFormatException("Invalid OTLP protobuf payload.", ex);
        }
    }

    // ---- traces ----

    private static List<OtlpSpan> DecodeTraces(ReadOnlySpan<byte> body)
    {
        var spans = new List<OtlpSpan>();
        var request = new ProtoReader(body);
        while (request.Next())
        {
            if (request.FieldNumber != 1)
            {
                request.Skip();
                continue;
            }

            // ResourceSpans: resource = 1, scope_spans = 2
            var rs = request.ReadMessage();
            var resource = new OtlpAttributes();
            var scopes = new List<byte[]>();
            while (rs.Next())
            {
                switch (rs.FieldNumber)
                {
                    case 1: ReadResource(rs.ReadMessage(), resource); break;
                    case 2: scopes.Add(rs.ReadBytes().ToArray()); break;
                    default: rs.Skip(); break;
                }
            }

            foreach (var scopeBytes in scopes)
            {
                // ScopeSpans: scope = 1, spans = 2
                var ss = new ProtoReader(scopeBytes, 2);
                string? scopeName = null;
                var spanBlobs = new List<byte[]>();
                while (ss.Next())
                {
                    switch (ss.FieldNumber)
                    {
                        case 1: scopeName = ReadScopeName(ss.ReadMessage()); break;
                        case 2: spanBlobs.Add(ss.ReadBytes().ToArray()); break;
                        default: ss.Skip(); break;
                    }
                }

                foreach (var blob in spanBlobs)
                {
                    spans.Add(ReadSpan(new ProtoReader(blob, 3), resource, scopeName));
                }
            }
        }

        return spans;
    }

    private static OtlpSpan ReadSpan(ProtoReader r, OtlpAttributes resource, string? scopeName)
    {
        string traceId = "", spanId = "", name = "";
        string? parent = null;
        ulong start = 0, end = 0;
        var attributes = new OtlpAttributes();
        while (r.Next())
        {
            switch (r.FieldNumber)
            {
                case 1: traceId = Convert.ToHexStringLower(r.ReadBytes()); break;
                case 2: spanId = Convert.ToHexStringLower(r.ReadBytes()); break;
                case 4:
                    var p = r.ReadBytes();
                    parent = p.Length == 0 ? null : Convert.ToHexStringLower(p);
                    break;
                case 5: name = r.ReadString(); break;
                case 7: start = r.ReadFixed64(); break;
                case 8: end = r.ReadFixed64(); break;
                case 9: ReadKeyValue(r.ReadMessage(), attributes); break;
                default: r.Skip(); break;
            }
        }

        return new OtlpSpan(resource, scopeName, traceId, spanId, parent, name,
            OtlpTime.FromUnixNanos(start), OtlpTime.FromUnixNanos(end), attributes);
    }

    // ---- metrics ----

    private static List<OtlpMetricPoint> DecodeMetrics(ReadOnlySpan<byte> body)
    {
        var points = new List<OtlpMetricPoint>();
        var request = new ProtoReader(body);
        while (request.Next())
        {
            if (request.FieldNumber != 1)
            {
                request.Skip();
                continue;
            }

            // ResourceMetrics: resource = 1, scope_metrics = 2
            var rm = request.ReadMessage();
            var resource = new OtlpAttributes();
            var scopes = new List<byte[]>();
            while (rm.Next())
            {
                switch (rm.FieldNumber)
                {
                    case 1: ReadResource(rm.ReadMessage(), resource); break;
                    case 2: scopes.Add(rm.ReadBytes().ToArray()); break;
                    default: rm.Skip(); break;
                }
            }

            foreach (var scopeBytes in scopes)
            {
                // ScopeMetrics: scope = 1, metrics = 2
                var sm = new ProtoReader(scopeBytes, 2);
                string? scopeName = null;
                var metricBlobs = new List<byte[]>();
                while (sm.Next())
                {
                    switch (sm.FieldNumber)
                    {
                        case 1: scopeName = ReadScopeName(sm.ReadMessage()); break;
                        case 2: metricBlobs.Add(sm.ReadBytes().ToArray()); break;
                        default: sm.Skip(); break;
                    }
                }

                foreach (var blob in metricBlobs)
                {
                    ReadMetric(new ProtoReader(blob, 3), resource, scopeName, points);
                }
            }
        }

        return points;
    }

    private static void ReadMetric(ProtoReader r, OtlpAttributes resource, string? scopeName, List<OtlpMetricPoint> points)
    {
        string name = "";
        string? unit = null;
        OtlpMetricKind? kind = null;
        byte[]? data = null;
        while (r.Next())
        {
            switch (r.FieldNumber)
            {
                case 1: name = r.ReadString(); break;
                case 3: unit = r.ReadString(); break;
                case 5: kind = OtlpMetricKind.Gauge; data = r.ReadBytes().ToArray(); break;
                case 7: kind = OtlpMetricKind.Sum; data = r.ReadBytes().ToArray(); break;
                case 9: kind = OtlpMetricKind.Histogram; data = r.ReadBytes().ToArray(); break;
                case 10: kind = OtlpMetricKind.ExponentialHistogram; data = r.ReadBytes().ToArray(); break;
                case 11: kind = OtlpMetricKind.Summary; data = r.ReadBytes().ToArray(); break;
                default: r.Skip(); break;
            }
        }

        if (kind is null || data is null)
        {
            return;
        }

        // Gauge/Sum/Histogram/ExponentialHistogram/Summary: data_points = 1, aggregation_temporality = 2
        var d = new ProtoReader(data, 4);
        var temporality = OtlpTemporality.Unspecified;
        var blobs = new List<byte[]>();
        while (d.Next())
        {
            switch (d.FieldNumber)
            {
                case 1: blobs.Add(d.ReadBytes().ToArray()); break;
                case 2 when kind is OtlpMetricKind.Sum or OtlpMetricKind.Histogram or OtlpMetricKind.ExponentialHistogram:
                    temporality = (OtlpTemporality)(int)d.ReadVarintField();
                    break;
                default: d.Skip(); break;
            }
        }

        foreach (var blob in blobs)
        {
            var p = new ProtoReader(blob, 5);
            points.Add(kind switch
            {
                OtlpMetricKind.Gauge or OtlpMetricKind.Sum => ReadNumberPoint(p, resource, scopeName, name, unit, kind.Value, temporality),
                OtlpMetricKind.Histogram => ReadHistogramPoint(p, resource, scopeName, name, unit, temporality, attributesField: 9),
                OtlpMetricKind.ExponentialHistogram => ReadHistogramPoint(p, resource, scopeName, name, unit, temporality, attributesField: 1, kind: OtlpMetricKind.ExponentialHistogram),
                _ => ReadHistogramPoint(p, resource, scopeName, name, unit, temporality, attributesField: 7, kind: OtlpMetricKind.Summary),
            });
        }
    }

    private static OtlpMetricPoint ReadNumberPoint(ProtoReader r, OtlpAttributes resource, string? scope, string name, string? unit, OtlpMetricKind kind, OtlpTemporality temporality)
    {
        // NumberDataPoint: attributes = 7, start = 2, time = 3, as_double = 4, as_int = 6
        ulong start = 0, time = 0;
        double? value = null;
        var attributes = new OtlpAttributes();
        while (r.Next())
        {
            switch (r.FieldNumber)
            {
                case 2: start = r.ReadFixed64(); break;
                case 3: time = r.ReadFixed64(); break;
                case 4: value = r.ReadDouble(); break;
                case 6: value = (long)r.ReadFixed64(); break;
                case 7: ReadKeyValue(r.ReadMessage(), attributes); break;
                default: r.Skip(); break;
            }
        }

        return new OtlpMetricPoint(resource, scope, name, unit, kind, temporality,
            OtlpTime.FromUnixNanos(start), OtlpTime.FromUnixNanos(time), value, null, attributes);
    }

    private static OtlpMetricPoint ReadHistogramPoint(ProtoReader r, OtlpAttributes resource, string? scope, string name, string? unit,
        OtlpTemporality temporality, int attributesField, OtlpMetricKind kind = OtlpMetricKind.Histogram)
    {
        // Histogram/ExponentialHistogram/Summary data points share: start = 2, time = 3, count = 4, sum = 5.
        ulong start = 0, time = 0;
        ulong? count = null;
        double? sum = null;
        var attributes = new OtlpAttributes();
        while (r.Next())
        {
            if (r.FieldNumber == attributesField && r.WireType == 2)
            {
                ReadKeyValue(r.ReadMessage(), attributes);
                continue;
            }

            switch (r.FieldNumber)
            {
                case 2 when r.WireType == 1: start = r.ReadFixed64(); break;
                case 3 when r.WireType == 1: time = r.ReadFixed64(); break;
                case 4 when r.WireType == 1: count = r.ReadFixed64(); break;
                case 5 when r.WireType == 1: sum = r.ReadDouble(); break;
                default: r.Skip(); break;
            }
        }

        return new OtlpMetricPoint(resource, scope, name, unit, kind, temporality,
            OtlpTime.FromUnixNanos(start), OtlpTime.FromUnixNanos(time), sum, count, attributes);
    }

    // ---- logs ----

    private static List<OtlpLogRecord> DecodeLogs(ReadOnlySpan<byte> body)
    {
        var records = new List<OtlpLogRecord>();
        var request = new ProtoReader(body);
        while (request.Next())
        {
            if (request.FieldNumber != 1)
            {
                request.Skip();
                continue;
            }

            // ResourceLogs: resource = 1, scope_logs = 2
            var rl = request.ReadMessage();
            var resource = new OtlpAttributes();
            var scopes = new List<byte[]>();
            while (rl.Next())
            {
                switch (rl.FieldNumber)
                {
                    case 1: ReadResource(rl.ReadMessage(), resource); break;
                    case 2: scopes.Add(rl.ReadBytes().ToArray()); break;
                    default: rl.Skip(); break;
                }
            }

            foreach (var scopeBytes in scopes)
            {
                // ScopeLogs: scope = 1, log_records = 2
                var sl = new ProtoReader(scopeBytes, 2);
                string? scopeName = null;
                var blobs = new List<byte[]>();
                while (sl.Next())
                {
                    switch (sl.FieldNumber)
                    {
                        case 1: scopeName = ReadScopeName(sl.ReadMessage()); break;
                        case 2: blobs.Add(sl.ReadBytes().ToArray()); break;
                        default: sl.Skip(); break;
                    }
                }

                foreach (var blob in blobs)
                {
                    records.Add(ReadLogRecord(new ProtoReader(blob, 3), resource, scopeName));
                }
            }
        }

        return records;
    }

    private static OtlpLogRecord ReadLogRecord(ProtoReader r, OtlpAttributes resource, string? scopeName)
    {
        // LogRecord: time = 1, body = 5, attributes = 6, trace_id = 9, span_id = 10, observed = 11, event_name = 12
        ulong time = 0, observed = 0;
        string? body = null, eventName = null, traceId = null, spanId = null;
        var attributes = new OtlpAttributes();
        while (r.Next())
        {
            switch (r.FieldNumber)
            {
                case 1: time = r.ReadFixed64(); break;
                case 5: body = ReadAnyValue(r.ReadMessage()) switch { null => null, string s => s, var o => Convert.ToString(o, System.Globalization.CultureInfo.InvariantCulture) }; break;
                case 6: ReadKeyValue(r.ReadMessage(), attributes); break;
                case 9: traceId = HexOrNull(r.ReadBytes()); break;
                case 10: spanId = HexOrNull(r.ReadBytes()); break;
                case 11: observed = r.ReadFixed64(); break;
                case 12: eventName = r.ReadString(); break;
                default: r.Skip(); break;
            }
        }

        return new OtlpLogRecord(resource, scopeName, OtlpTime.FromUnixNanos(time != 0 ? time : observed),
            string.IsNullOrEmpty(eventName) ? null : eventName, body, traceId, spanId, attributes);
    }

    // ---- common ----

    private static string? HexOrNull(ReadOnlySpan<byte> bytes) => bytes.Length == 0 ? null : Convert.ToHexStringLower(bytes);

    private static void ReadResource(ProtoReader r, OtlpAttributes into)
    {
        // Resource: attributes = 1
        while (r.Next())
        {
            if (r.FieldNumber == 1 && r.WireType == 2)
            {
                ReadKeyValue(r.ReadMessage(), into);
            }
            else
            {
                r.Skip();
            }
        }
    }

    private static string? ReadScopeName(ProtoReader r)
    {
        // InstrumentationScope: name = 1
        string? name = null;
        while (r.Next())
        {
            if (r.FieldNumber == 1 && r.WireType == 2)
            {
                name = r.ReadString();
            }
            else
            {
                r.Skip();
            }
        }

        return name;
    }

    private static void ReadKeyValue(ProtoReader r, IDictionary<string, object?> into)
    {
        // KeyValue: key = 1, value = 2
        string? key = null;
        object? value = null;
        while (r.Next())
        {
            switch (r.FieldNumber)
            {
                case 1: key = r.ReadString(); break;
                case 2: value = ReadAnyValue(r.ReadMessage()); break;
                default: r.Skip(); break;
            }
        }

        if (key is not null)
        {
            into[key] = value;
        }
    }

    private static object? ReadAnyValue(ProtoReader r)
    {
        // AnyValue: string = 1, bool = 2, int = 3, double = 4, array = 5, kvlist = 6, bytes = 7
        object? value = null;
        while (r.Next())
        {
            switch (r.FieldNumber)
            {
                case 1: value = r.ReadString(); break;
                case 2: value = r.ReadVarintField() != 0; break;
                case 3: value = (long)r.ReadVarintField(); break;
                case 4: value = r.ReadDouble(); break;
                case 5:
                    var list = new List<object?>();
                    var arr = r.ReadMessage();
                    while (arr.Next())
                    {
                        if (arr.FieldNumber == 1 && arr.WireType == 2)
                        {
                            list.Add(ReadAnyValue(arr.ReadMessage()));
                        }
                        else
                        {
                            arr.Skip();
                        }
                    }

                    value = list;
                    break;
                case 6:
                    var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
                    var kv = r.ReadMessage();
                    while (kv.Next())
                    {
                        if (kv.FieldNumber == 1 && kv.WireType == 2)
                        {
                            ReadKeyValue(kv.ReadMessage(), dict);
                        }
                        else
                        {
                            kv.Skip();
                        }
                    }

                    value = dict;
                    break;
                case 7: value = r.ReadBytes().ToArray(); break;
                default: r.Skip(); break;
            }
        }

        return value;
    }
}
