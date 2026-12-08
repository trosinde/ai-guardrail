using System.Globalization;
using System.Text.Json;

namespace AiGuardrail.Core.Ingest;

public sealed class HookFormatException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Maps GitHub Copilot hook payloads to <see cref="IngestEvent"/>. Copilot has two payload formats:
/// camelCase (events configured as <c>preToolUse</c>; <c>sessionId</c>, timestamp in Unix ms) and the
/// VS Code compatible snake_case format (events configured as <c>PreToolUse</c>; <c>hook_event_name</c>,
/// <c>session_id</c>, ISO 8601 timestamp). Both are accepted for every event.
/// </summary>
public static class CopilotHookAdapter
{
    private const int MaxPaths = 32;

    private static readonly Dictionary<string, EventKind> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["sessionStart"] = EventKind.SessionStart,
        ["sessionEnd"] = EventKind.SessionEnd,
        ["userPromptSubmitted"] = EventKind.PromptSubmitted,
        ["UserPromptSubmit"] = EventKind.PromptSubmitted,
        ["userPromptTransformed"] = EventKind.PromptTransformed,
        ["preToolUse"] = EventKind.PreToolUse,
        ["postToolUse"] = EventKind.PostToolUse,
        ["postToolUseFailure"] = EventKind.PostToolUseFailure,
        ["permissionRequest"] = EventKind.PermissionRequest,
        ["agentStop"] = EventKind.AgentStop,
        ["Stop"] = EventKind.AgentStop,
        ["subagentStart"] = EventKind.SubagentStart,
        ["subagentStop"] = EventKind.SubagentStop,
        ["preCompact"] = EventKind.PreCompact,
        ["notification"] = EventKind.Notification,
        ["errorOccurred"] = EventKind.ErrorOccurred,
    };

    /// <summary>Known event name or null.</summary>
    public static EventKind? KindOf(string? name) =>
        name is not null && Names.TryGetValue(name, out var k) ? k : null;

    /// <param name="client">Client id from the intake URL, e.g. <c>copilot-cli</c>.</param>
    /// <param name="eventName">Event name from the intake URL; falls back to <c>hook_event_name</c> in the body.</param>
    /// <param name="location"><c>windows</c> or <c>wsl:&lt;distribution&gt;</c>, from the intake URL.</param>
    /// <param name="receivedAt">Used when the payload carries no usable timestamp.</param>
    public static IngestEvent Map(string client, string? eventName, string? location, ReadOnlySpan<byte> body, DateTimeOffset receivedAt)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(body.ToArray(), new JsonDocumentOptions { MaxDepth = 64 });
        }
        catch (JsonException ex)
        {
            throw new HookFormatException("Hook payload is not valid JSON.", ex);
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new HookFormatException("Hook payload must be a JSON object.");
            }

            var name = !string.IsNullOrWhiteSpace(eventName) ? eventName : Str(root, "hook_event_name", "hookEventName");
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new HookFormatException("Hook event name missing: configure the event in the intake URL.");
            }

            var kind = KindOf(name) ?? EventKind.Other;
            var toolArgs = Prop(root, "toolArgs", "tool_input", "toolInput");

            return new IngestEvent
            {
                Client = client,
                Location = location,
                Source = EventSource.Hook,
                Kind = kind,
                RawName = name,
                SessionId = Str(root, "sessionId", "session_id"),
                Timestamp = Timestamp(root) ?? receivedAt,
                Cwd = Str(root, "cwd"),
                Prompt = kind switch
                {
                    EventKind.PromptSubmitted or EventKind.PromptTransformed => Str(root, "prompt"),
                    EventKind.SessionStart => Str(root, "initialPrompt", "initial_prompt"),
                    _ => null,
                },
                StartSource = kind == EventKind.SessionStart ? Str(root, "source") : null,
                Reason = kind switch
                {
                    EventKind.SessionEnd => Str(root, "reason"),
                    EventKind.AgentStop => Str(root, "stopReason", "stop_reason"),
                    EventKind.PreCompact => Str(root, "trigger"),
                    _ => null,
                },
                ToolName = Str(root, "toolName", "tool_name"),
                Paths = toolArgs is { } args ? ToolPaths.Extract(args, Str(root, "cwd"), MaxPaths) : [],
                Error = ErrorText(root),
                AgentId = Str(root, "agentId", "agent_id"),
            };
        }
    }

    private static DateTimeOffset? Timestamp(JsonElement root)
    {
        var t = Prop(root, "timestamp");
        if (t is not { } v)
        {
            return null;
        }

        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var ms))
        {
            return ms is > 0 and < 253402300800000 ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null;
        }

        if (v.ValueKind == JsonValueKind.String)
        {
            var s = v.GetString();
            if (DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
            {
                return parsed;
            }

            if (long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var msText) && msText > 0 && msText < 253402300800000)
            {
                return DateTimeOffset.FromUnixTimeMilliseconds(msText);
            }
        }

        return null;
    }

    private static string? ErrorText(JsonElement root)
    {
        if (Prop(root, "error") is not { } e)
        {
            return null;
        }

        return e.ValueKind switch
        {
            JsonValueKind.String => e.GetString(),
            JsonValueKind.Object => Str(e, "message") ?? Str(e, "name"),
            _ => null,
        };
    }

    internal static JsonElement? Prop(JsonElement e, params ReadOnlySpan<string> names)
    {
        foreach (var n in names)
        {
            if (e.TryGetProperty(n, out var v) && v.ValueKind != JsonValueKind.Null)
            {
                return v;
            }
        }

        return null;
    }

    internal static string? Str(JsonElement e, params ReadOnlySpan<string> names)
    {
        var v = Prop(e, names);
        return v is { ValueKind: JsonValueKind.String } s && s.GetString() is { Length: > 0 } text ? text : null;
    }
}

/// <summary>
/// Extracts file system paths from tool arguments without keeping the arguments. Arguments may be an object
/// or a JSON string (Copilot documents them as "unknown"). Only values of path-like keys are taken.
/// </summary>
public static class ToolPaths
{
    private static readonly string[] PathKeys =
    [
        "path", "paths", "file", "files", "filepath", "file_path", "filename", "filenames",
        "dir", "directory", "dirpath", "dir_path", "folder", "cwd", "target", "source", "destination",
        "notebook_path", "old_path", "new_path", "uri",
    ];

    public static IReadOnlyList<string> Extract(JsonElement args, string? cwd, int max = 32)
    {
        var result = new List<string>();
        if (args.ValueKind == JsonValueKind.String)
        {
            var text = args.GetString();
            if (string.IsNullOrWhiteSpace(text) || text.TrimStart() is not ['{' or '[', ..])
            {
                return result;
            }

            try
            {
                using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 32 });
                Walk(doc.RootElement, null, result, max, 0);
            }
            catch (JsonException)
            {
                return result;
            }
        }
        else
        {
            Walk(args, null, result, max, 0);
        }

        return result
            .Select(p => Normalize(p, cwd))
            .Where(p => p.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .Take(max)
            .ToList();
    }

    private static void Walk(JsonElement e, string? key, List<string> into, int max, int depth)
    {
        if (into.Count >= max || depth > 16)
        {
            return;
        }

        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var p in e.EnumerateObject())
                {
                    Walk(p.Value, p.Name, into, max, depth + 1);
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in e.EnumerateArray())
                {
                    Walk(item, key, into, max, depth + 1);
                }

                break;
            case JsonValueKind.String when key is not null && IsPathKey(key):
                var s = e.GetString();
                if (!string.IsNullOrWhiteSpace(s) && s.Length <= 1024 && !s.Contains('\n'))
                {
                    into.Add(s);
                }

                break;
        }
    }

    private static bool IsPathKey(string key)
    {
        var k = key.Replace("-", "_", StringComparison.Ordinal);
        return PathKeys.Contains(k, StringComparer.OrdinalIgnoreCase)
            || k.EndsWith("path", StringComparison.OrdinalIgnoreCase)
            || k.EndsWith("_file", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>file:// URIs to paths; relative paths resolved against the working directory.</summary>
    private static string Normalize(string path, string? cwd)
    {
        var p = path.Trim();
        if (p.StartsWith("file://", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(p, UriKind.Absolute, out var uri))
        {
            p = Uri.UnescapeDataString(uri.AbsolutePath);
            if (p.Length >= 3 && p[0] == '/' && char.IsLetter(p[1]) && p[2] == ':')
            {
                p = p[1..];
            }

            // Windows drive path (Uri drops the leading slash on some platforms): back to backslashes.
            if (p.Length >= 2 && char.IsLetter(p[0]) && p[1] == ':')
            {
                p = p.Replace('/', '\\');
            }
        }
        else if (p.Contains("://", StringComparison.Ordinal))
        {
            return "";
        }

        if (!string.IsNullOrEmpty(cwd) && !IsRooted(p))
        {
            var sep = cwd.Contains('\\') ? '\\' : '/';
            p = cwd.TrimEnd('\\', '/') + sep + p.Replace(sep == '\\' ? '/' : '\\', sep);
        }

        return p;
    }

    /// <summary>Rooted on Windows (C:\, \\server) or Linux (/), independent of the OS the service runs on.</summary>
    internal static bool IsRooted(string p) =>
        p.StartsWith('/') || p.StartsWith(@"\\", StringComparison.Ordinal) || p.StartsWith('~')
        || (p.Length >= 3 && char.IsLetter(p[0]) && p[1] == ':' && (p[2] == '\\' || p[2] == '/'));
}
