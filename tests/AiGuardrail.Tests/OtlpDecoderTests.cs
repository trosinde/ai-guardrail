using AiGuardrail.Core.Otlp;

namespace AiGuardrail.Tests;

public class OtlpDecoderTests
{
    [Fact]
    public void Json_traces_decode_spans_with_attributes()
    {
        var batch = OtlpJsonDecoder.Decode(OtlpSignal.Traces, TestData.Bytes("otel/cli-traces.json"));

        Assert.Equal(5, batch.Spans.Count);
        var chat = batch.Spans[1];
        Assert.Equal("chat claude-sonnet-4.5", chat.Name);
        Assert.Equal("5b8efff798038103d269b633813fc60c", chat.TraceId);
        Assert.Equal("eee19b7ec3c1b175", chat.SpanId);
        Assert.Equal("eee19b7ec3c1b174", chat.ParentSpanId);
        Assert.Equal(3000, chat.Attributes.GetLong("gen_ai.usage.input_tokens"));
        Assert.Equal(500, chat.Attributes.GetLong("gen_ai.usage.output_tokens"));
        Assert.Equal(1.0, chat.Attributes["github.copilot.cost"]);
        Assert.Equal("github-copilot", chat.Resource.GetString("service.name"));
        Assert.Equal("github.copilot", chat.ScopeName);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1765195215), chat.End);
    }

    [Fact]
    public void Protobuf_traces_decode_like_json()
    {
        var body = new ProtoWriter().Message(1, rs => rs
            .Message(1, r => r.Attr(1, "service.name", "github-copilot"))
            .Message(2, ss => ss
                .Message(1, scope => scope.String(1, "github.copilot"))
                .Message(2, span => span
                    .Bytes(1, Convert.FromHexString("5B8EFFF798038103D269B633813FC60C"))
                    .Bytes(2, Convert.FromHexString("EEE19B7EC3C1B175"))
                    .Bytes(4, Convert.FromHexString("EEE19B7EC3C1B174"))
                    .String(5, "chat claude-sonnet-4.5")
                    .Varint(6, 3)
                    .Fixed64(7, 1765195211000000000)
                    .Fixed64(8, 1765195215000000000)
                    .Attr(9, "gen_ai.usage.input_tokens", 3000)
                    .Attr(9, "gen_ai.conversation.id", "cli-session-1")
                    .Varint(99, 7)))) // unknown field: skipped
            .ToArray();

        var proto = Assert.Single(OtlpProtobufDecoder.Decode(OtlpSignal.Traces, body).Spans);
        var json = OtlpJsonDecoder.Decode(OtlpSignal.Traces, TestData.Bytes("otel/cli-traces.json")).Spans[1];

        Assert.Equal(json.Name, proto.Name);
        Assert.Equal(json.TraceId, proto.TraceId);
        Assert.Equal(json.SpanId, proto.SpanId);
        Assert.Equal(json.ParentSpanId, proto.ParentSpanId);
        Assert.Equal(json.Start, proto.Start);
        Assert.Equal(json.End, proto.End);
        Assert.Equal(3000L, proto.Attributes["gen_ai.usage.input_tokens"]);
        Assert.Equal("cli-session-1", proto.Attributes.GetString("gen_ai.conversation.id"));
        Assert.Equal("github-copilot", proto.Resource.GetString("service.name"));
        Assert.Equal("github.copilot", proto.ScopeName);
    }

    [Fact]
    public void Json_metrics_decode_sum_and_histogram_with_temporality()
    {
        var points = OtlpJsonDecoder.Decode(OtlpSignal.Metrics, TestData.Bytes("otel/cli-metrics.json")).Metrics;

        Assert.Equal(2, points.Count);
        Assert.Equal(OtlpMetricKind.Sum, points[0].Kind);
        Assert.Equal(OtlpTemporality.Cumulative, points[0].Temporality);
        Assert.Equal(5000, points[0].Value);
        Assert.Equal(OtlpMetricKind.Histogram, points[1].Kind);
        Assert.Equal(OtlpTemporality.Delta, points[1].Temporality);
        Assert.Equal(900, points[1].Value);
        Assert.Equal(2UL, points[1].Count);
    }

    [Fact]
    public void Protobuf_metrics_decode_sum_points()
    {
        var body = new ProtoWriter().Message(1, rm => rm
            .Message(2, sm => sm.Message(2, m => m
                .String(1, "gen_ai.client.inference.usage.input_tokens")
                .Message(7, sum => sum
                    .Message(1, p => p.Attr(7, "gen_ai.request.model", "gpt-5").Fixed64(3, 1765195260000000000).Fixed64(6, 42))
                    .Varint(2, 1)))))
            .ToArray();

        var p = Assert.Single(OtlpProtobufDecoder.Decode(OtlpSignal.Metrics, body).Metrics);
        Assert.Equal(OtlpMetricKind.Sum, p.Kind);
        Assert.Equal(OtlpTemporality.Delta, p.Temporality);
        Assert.Equal(42, p.Value);
        Assert.Equal("gpt-5", p.Attributes.GetString("gen_ai.request.model"));
    }

    [Fact]
    public void Logs_decode_in_both_formats()
    {
        var json = """{"resourceLogs":[{"scopeLogs":[{"logRecords":[{"timeUnixNano":"1765195200000000000","eventName":"copilot_chat.session.start","body":{"stringValue":"hi"},"attributes":[{"key":"session.id","value":{"stringValue":"w1"}}]}]}]}]}"""u8;
        var fromJson = Assert.Single(OtlpJsonDecoder.Decode(OtlpSignal.Logs, json).Logs);
        Assert.Equal("copilot_chat.session.start", fromJson.EventName);
        Assert.Equal("w1", fromJson.Attributes.GetString("session.id"));

        var proto = new ProtoWriter().Message(1, rl => rl.Message(2, sl => sl.Message(2, l => l
            .Fixed64(1, 1765195200000000000).Message(5, b => b.String(1, "hi")).Attr(6, "session.id", "w1").String(12, "copilot_chat.session.start"))))
            .ToArray();
        var fromProto = Assert.Single(OtlpProtobufDecoder.Decode(OtlpSignal.Logs, proto).Logs);
        Assert.Equal(fromJson with { Resource = fromProto.Resource, Attributes = fromProto.Attributes }, fromProto);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    public void Invalid_json_is_rejected(string body)
    {
        Assert.Throws<OtlpFormatException>(() => OtlpJsonDecoder.Decode(OtlpSignal.Traces, System.Text.Encoding.UTF8.GetBytes(body)));
    }

    [Fact]
    public void Truncated_protobuf_is_rejected()
    {
        var body = new ProtoWriter().Message(1, rs => rs.Message(2, ss => ss.Message(2, s => s.String(5, "chat")))).ToArray();
        Assert.Throws<OtlpFormatException>(() => OtlpProtobufDecoder.Decode(OtlpSignal.Traces, body.AsSpan(0, body.Length - 2)));
    }

    [Fact]
    public void Empty_protobuf_is_an_empty_batch()
    {
        Assert.Empty(OtlpProtobufDecoder.Decode(OtlpSignal.Traces, []).Spans);
    }
}
