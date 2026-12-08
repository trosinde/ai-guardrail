namespace AiGuardrail.Core.Ingest;

public enum EventSource
{
    Hook,
    Otel,
}

/// <summary>Common event kinds across clients. Client adapters map their own names onto these.</summary>
public enum EventKind
{
    Other,
    SessionStart,
    SessionEnd,
    PromptSubmitted,
    PromptTransformed,
    PreToolUse,
    PostToolUse,
    PostToolUseFailure,
    PermissionRequest,
    AgentStop,
    SubagentStart,
    SubagentStop,
    PreCompact,
    Notification,
    ErrorOccurred,

    /// <summary>OTel <c>invoke_agent</c> span (one agent turn).</summary>
    AgentInvocation,

    /// <summary>OTel <c>chat</c> span (one model call with its tokens).</summary>
    ModelCall,

    /// <summary>OTel <c>execute_tool</c> span (tool or skill).</summary>
    ToolExecution,
}

/// <summary>
/// The common internal format every client adapter produces (concept: "Client adapters").
/// Fields a client does not supply stay null and show as "not available" in the UI.
/// </summary>
public sealed record IngestEvent
{
    /// <summary>Client id, e.g. <c>copilot-cli</c> or <c>vscode</c>.</summary>
    public required string Client { get; init; }

    /// <summary><c>windows</c> or <c>wsl:&lt;distribution&gt;</c>; null when unknown.</summary>
    public string? Location { get; init; }

    public required EventSource Source { get; init; }

    public required EventKind Kind { get; init; }

    /// <summary>The client's own event or span name, unchanged (e.g. <c>preToolUse</c>, <c>chat gpt-5</c>).</summary>
    public required string RawName { get; init; }

    public string? SessionId { get; init; }

    public required DateTimeOffset Timestamp { get; init; }

    public string? Cwd { get; init; }

    /// <summary>Prompt text (userPromptSubmitted, initial prompt). Stored only in the database.</summary>
    public string? Prompt { get; init; }

    /// <summary>sessionStart: startup, new or resume.</summary>
    public string? StartSource { get; init; }

    /// <summary>sessionEnd reason or agent stop reason.</summary>
    public string? Reason { get; init; }

    public string? ToolName { get; init; }

    /// <summary>File system paths taken from the tool arguments; the arguments themselves are not kept.</summary>
    public IReadOnlyList<string> Paths { get; init; } = [];

    public string? Model { get; init; }

    public long? InputTokens { get; init; }

    public long? OutputTokens { get; init; }

    public long? CacheReadTokens { get; init; }

    public long? CacheWriteTokens { get; init; }

    public string? Skill { get; init; }

    /// <summary>Error message (errorOccurred, postToolUseFailure).</summary>
    public string? Error { get; init; }

    public string? AgentId { get; init; }

    public string? TraceId { get; init; }

    public string? SpanId { get; init; }
}
