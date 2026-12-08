using AiGuardrail.Core.Otlp;

namespace AiGuardrail.Core.Ingest;

/// <summary>
/// Maps Copilot OpenTelemetry spans (GenAI conventions plus Copilot's own attributes) to
/// <see cref="IngestEvent"/>. Tokens are taken from <c>chat</c> spans, one per model call; this avoids the
/// double counting of cumulative metrics and of the totals on <c>invoke_agent</c> spans (design D4).
/// </summary>
public static class CopilotOtelAdapter
{
    /// <summary>Known <c>service.name</c> values and the client id they stand for.</summary>
    private static readonly Dictionary<string, string> ServiceClients = new(StringComparer.OrdinalIgnoreCase)
    {
        ["github-copilot"] = "copilot-cli",
        ["copilot-chat"] = "vscode",
    };

    public static string ClientFromService(string? serviceName) =>
        serviceName is null ? "unknown"
        : ServiceClients.TryGetValue(serviceName, out var c) ? c
        : serviceName;

    /// <param name="client">Client id from the intake URL, or null to derive it from <c>service.name</c>.</param>
    public static IReadOnlyList<IngestEvent> Map(OtlpBatch batch, string? client, string? location, DateTimeOffset receivedAt)
    {
        var events = new List<IngestEvent>();
        foreach (var span in batch.Spans)
        {
            var kind = KindOf(span.Name);
            if (kind is null)
            {
                continue;
            }

            var a = span.Attributes;
            var skill = a.FirstString("gen_ai.skill.name", "github.copilot.skill.name");
            if (kind == EventKind.Other && skill is null)
            {
                continue;
            }

            events.Add(new IngestEvent
            {
                Client = client ?? ClientFromService(span.Resource.GetString("service.name")),
                Location = location,
                Source = EventSource.Otel,
                Kind = kind.Value,
                RawName = span.Name,
                SessionId = a.FirstString("gen_ai.conversation.id", "session.id")
                    ?? span.Resource.FirstString("gen_ai.conversation.id", "session.id"),
                Timestamp = span.End ?? span.Start ?? receivedAt,
                Model = a.FirstString("gen_ai.response.model", "gen_ai.request.model") ?? ModelFromSpanName(span.Name),
                InputTokens = a.FirstLong("gen_ai.usage.input_tokens", "gen_ai.usage.prompt_tokens"),
                OutputTokens = a.FirstLong("gen_ai.usage.output_tokens", "gen_ai.usage.completion_tokens"),
                CacheReadTokens = a.FirstLong("gen_ai.usage.cache_read.input_tokens", "gen_ai.usage.cache_read_input_tokens"),
                CacheWriteTokens = a.FirstLong("gen_ai.usage.cache_write.input_tokens", "gen_ai.usage.cache_creation.input_tokens", "gen_ai.usage.cache_creation_input_tokens"),
                Skill = skill,
                ToolName = a.FirstString("gen_ai.tool.name"),
                AgentId = a.FirstString("gen_ai.agent.id"),
                TraceId = span.TraceId,
                SpanId = span.SpanId,
            });
        }

        return events;
    }

    private static EventKind? KindOf(string spanName)
    {
        var op = spanName.Split(' ', 2)[0];
        return op switch
        {
            "chat" or "text_completion" or "generate_content" => EventKind.ModelCall,
            "invoke_agent" => EventKind.AgentInvocation,
            "execute_tool" => EventKind.ToolExecution,
            _ => EventKind.Other,
        };
    }

    /// <summary>"chat gpt-5" → "gpt-5"; "chat" alone means the model is unknown.</summary>
    private static string? ModelFromSpanName(string spanName)
    {
        var parts = spanName.Split(' ', 2, StringSplitOptions.TrimEntries);
        return parts is ["chat", { Length: > 0 } model] ? model : null;
    }
}
