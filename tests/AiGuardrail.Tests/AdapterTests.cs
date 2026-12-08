using System.Text;
using AiGuardrail.Core.Ingest;
using AiGuardrail.Core.Otlp;

namespace AiGuardrail.Tests;

public class HookAdapterTests
{
    private static readonly DateTimeOffset Received = new(2026, 12, 8, 13, 0, 0, TimeSpan.Zero);

    private static IngestEvent Cli(string name) =>
        CopilotHookAdapter.Map("copilot-cli", name, "windows", TestData.Bytes($"hooks/cli-camel/{name}.json"), Received);

    [Fact]
    public void CamelCase_session_start()
    {
        var e = Cli("sessionStart");
        Assert.Equal(EventKind.SessionStart, e.Kind);
        Assert.Equal(EventSource.Hook, e.Source);
        Assert.Equal("cli-session-1", e.SessionId);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1765195200000), e.Timestamp);
        Assert.Equal(@"C:\Users\max.muster\src\proj-x", e.Cwd);
        Assert.Equal("new", e.StartSource);
        Assert.Equal("Explain the build", e.Prompt);
        Assert.Equal("windows", e.Location);
    }

    [Fact]
    public void CamelCase_prompt_end_and_error()
    {
        Assert.Equal("/opsx:apply add-sample-change", Cli("userPromptSubmitted").Prompt);
        Assert.Equal(EventKind.PromptSubmitted, Cli("userPromptSubmitted").Kind);
        Assert.Equal("complete", Cli("sessionEnd").Reason);
        Assert.Equal("Model call failed", Cli("errorOccurred").Error);
    }

    [Fact]
    public void Tool_args_as_json_string_yield_resolved_paths()
    {
        var e = Cli("preToolUse");
        Assert.Equal(EventKind.PreToolUse, e.Kind);
        Assert.Equal("view", e.ToolName);
        Assert.Equal([@"C:\Users\max.muster\src\proj-x\src\Program.cs"], e.Paths);
    }

    [Fact]
    public void Tool_args_as_object_keep_paths_only()
    {
        var e = Cli("postToolUse");
        Assert.Equal([@"C:\Users\max.muster\src\proj-x\README.md"], e.Paths);
        var all = string.Join("|", e.GetType().GetProperties().Select(p => p.GetValue(e)?.ToString()));
        Assert.DoesNotContain("secret", all);
    }

    [Fact]
    public void SnakeCase_format_uses_hook_event_name_and_iso_timestamp()
    {
        var start = CopilotHookAdapter.Map("vscode", null, null, TestData.Bytes("hooks/vscode-snake/SessionStart.json"), Received);
        Assert.Equal(EventKind.SessionStart, start.Kind);
        Assert.Equal("vsc-session-7", start.SessionId);
        Assert.Equal("resume", start.StartSource);
        Assert.Equal(new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero), start.Timestamp);

        var prompt = CopilotHookAdapter.Map("vscode", null, null, TestData.Bytes("hooks/vscode-snake/UserPromptSubmit.json"), Received);
        Assert.Equal(EventKind.PromptSubmitted, prompt.Kind);
        Assert.Equal("Refactor the parser", prompt.Prompt);

        var tool = CopilotHookAdapter.Map("vscode", null, null, TestData.Bytes("hooks/vscode-snake/PreToolUse.json"), Received);
        Assert.Equal("Read", tool.ToolName);
        Assert.Equal(["/home/max/src/proj-x/src/parser.ts"], tool.Paths);
    }

    [Fact]
    public void Missing_timestamp_uses_receive_time()
    {
        var e = CopilotHookAdapter.Map("copilot-cli", "agentStop", null, """{"sessionId":"s","stopReason":"end_turn"}"""u8, Received);
        Assert.Equal(Received, e.Timestamp);
        Assert.Equal(EventKind.AgentStop, e.Kind);
        Assert.Equal("end_turn", e.Reason);
    }

    [Fact]
    public void Unknown_event_name_is_kept_as_other()
    {
        var e = CopilotHookAdapter.Map("copilot-cli", "futureEvent", null, """{"sessionId":"s"}"""u8, Received);
        Assert.Equal(EventKind.Other, e.Kind);
        Assert.Equal("futureEvent", e.RawName);
    }

    [Theory]
    [InlineData("""{"sessionId":"s"}""")]
    [InlineData("not json")]
    [InlineData("[]")]
    public void Payload_without_event_name_or_object_is_rejected(string body)
    {
        Assert.Throws<HookFormatException>(() => CopilotHookAdapter.Map("copilot-cli", null, null, Encoding.UTF8.GetBytes(body), Received));
    }

    [Fact]
    public void Path_extraction_handles_uris_arrays_and_ignores_content()
    {
        var args = System.Text.Json.JsonDocument.Parse("""
            {"paths":["a.txt","/abs/b.txt"],"uri":"file:///C:/work/c.txt","url":"https://example.com/x","content":"/etc/passwd","command":"cat /etc/shadow"}
            """).RootElement;
        var paths = ToolPaths.Extract(args, "/home/max/proj");
        Assert.Equal(["/home/max/proj/a.txt", "/abs/b.txt", @"C:\work\c.txt"], paths);
    }
}

public class OtelAdapterTests
{
    private static IReadOnlyList<IngestEvent> Map(string? client = null) =>
        CopilotOtelAdapter.Map(OtlpJsonDecoder.Decode(OtlpSignal.Traces, TestData.Bytes("otel/cli-traces.json")), client, null, DateTimeOffset.UnixEpoch);

    [Fact]
    public void Chat_spans_become_model_calls_with_tokens()
    {
        var calls = Map().Where(e => e.Kind == EventKind.ModelCall).ToList();
        Assert.Equal(2, calls.Count);
        var first = calls[0];
        Assert.Equal("claude-sonnet-4.5-20260901", first.Model);
        Assert.Equal(3000, first.InputTokens);
        Assert.Equal(500, first.OutputTokens);
        Assert.Equal(2000, first.CacheReadTokens);
        Assert.Equal(100, first.CacheWriteTokens);
        Assert.Equal("cli-session-1", first.SessionId);
        Assert.Equal("copilot-cli", first.Client);
        Assert.Equal(EventSource.Otel, first.Source);
        Assert.Null(calls[1].Model); // "chat" alone: model unknown
    }

    [Fact]
    public void Skill_and_agent_spans_are_mapped_and_other_spans_dropped()
    {
        var events = Map();
        Assert.Equal(4, events.Count);
        var skill = Assert.Single(events, e => e.Kind == EventKind.ToolExecution);
        Assert.Equal("openspec-apply-change", skill.Skill);
        Assert.Single(events, e => e.Kind == EventKind.AgentInvocation);
        Assert.DoesNotContain(events, e => e.RawName == "HTTP GET");
    }

    [Fact]
    public void Client_from_url_wins_over_service_name()
    {
        Assert.All(Map("jetbrains"), e => Assert.Equal("jetbrains", e.Client));
        Assert.Equal("vscode", CopilotOtelAdapter.ClientFromService("copilot-chat"));
        Assert.Equal("unknown", CopilotOtelAdapter.ClientFromService(null));
    }
}
