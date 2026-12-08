using AiGuardrail.Core.Ingest;
using AiGuardrail.Core.Otlp;
using AiGuardrail.Core.Storage;
using Microsoft.Data.Sqlite;

namespace AiGuardrail.Tests;

public class EventStoreTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 13, 0, 0, TimeSpan.Zero);

    private static IngestEvent Hook(string name, string folder = "cli-camel") =>
        CopilotHookAdapter.Map(folder == "cli-camel" ? "copilot-cli" : "vscode", folder == "cli-camel" ? name : null, "windows",
            TestData.Bytes($"hooks/{folder}/{name}.json"), Now);

    private static IReadOnlyList<IngestEvent> Spans() =>
        CopilotOtelAdapter.Map(OtlpJsonDecoder.Decode(OtlpSignal.Traces, TestData.Bytes("otel/cli-traces.json")), null, null, Now);

    [Fact]
    public void Session_is_built_from_hooks_and_tokens_from_chat_spans()
    {
        using var dir = new TempDir();
        using var store = new EventStore(dir.File("db"));
        store.Add([Hook("sessionStart"), Hook("userPromptSubmitted"), Hook("preToolUse"), Hook("sessionEnd")], Now);
        store.Add(Spans(), Now);

        var s = Assert.Single(store.ListSessions());
        Assert.Equal("copilot-cli", s.Client);
        Assert.Equal("cli-session-1", s.SessionId);
        Assert.Equal("new", s.StartSource);
        Assert.Equal("complete", s.EndReason);
        Assert.Equal(@"C:\Users\max.muster\src\proj-x", s.Cwd);
        Assert.Equal(2, s.PromptCount); // initial prompt + submitted prompt
        Assert.Equal(5000, s.InputTokens); // 3000 + 2000 from chat spans, not the invoke_agent totals
        Assert.Equal(900, s.OutputTokens);
        Assert.NotNull(s.StartedAt);
        Assert.NotNull(s.EndedAt);

        var counts = store.Counts();
        Assert.Equal(8, counts.Events);
        Assert.Equal(2, counts.ModelCalls);
    }

    [Fact]
    public void Same_span_twice_is_stored_once()
    {
        using var dir = new TempDir();
        using var store = new EventStore(dir.File("db"));
        Assert.Equal(4, store.Add(Spans(), Now));
        Assert.Equal(0, store.Add(Spans(), Now));
        Assert.Equal(2, store.Counts().ModelCalls);
    }

    [Fact]
    public void Prompt_text_lives_only_in_the_prompt_table()
    {
        using var dir = new TempDir();
        using (var store = new EventStore(dir.File("db")))
        {
            store.Add([Hook("userPromptSubmitted")], Now);
            Assert.Equal("/opsx:apply add-sample-change", Assert.Single(store.Prompts("copilot-cli", "cli-session-1")).Text);
        }

        using var c = new SqliteConnection($"Data Source={dir.File("db")}");
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM event WHERE COALESCE(raw_name,'')||COALESCE(error,'')||COALESCE(reason,'')||COALESCE(paths,'') LIKE '%add-sample-change%'";
        Assert.Equal(0L, (long)cmd.ExecuteScalar()!);
    }

    [Fact]
    public void Retention_removes_old_prompts_events_and_sessions()
    {
        using var dir = new TempDir();
        using var store = new EventStore(dir.File("db"));
        store.Add([Hook("sessionStart"), Hook("userPromptSubmitted")], Now);
        store.Add([Hook("SessionStart", "vscode-snake"), Hook("UserPromptSubmit", "vscode-snake")], Now);

        // cli events are 2025-12-08, vscode events 2026-12-08.
        store.PurgeOlderThan(new DateTimeOffset(2026, 11, 8, 0, 0, 0, TimeSpan.Zero));

        Assert.Empty(store.Prompts("copilot-cli", "cli-session-1"));
        Assert.Single(store.Prompts("vscode", "vsc-session-7"));
        Assert.Equal("vsc-session-7", Assert.Single(store.ListSessions()).SessionId);
    }

    [Fact]
    public void Recent_events_are_newest_first_and_page_by_id()
    {
        using var dir = new TempDir();
        using var store = new EventStore(dir.File("db"));
        store.Add([Hook("sessionStart"), Hook("preToolUse")], Now);
        var all = store.RecentEvents();
        Assert.Equal([EventKind.PreToolUse, EventKind.SessionStart], all.Select(e => e.Kind));
        Assert.Equal([@"C:\Users\max.muster\src\proj-x\src\Program.cs"], all[0].Paths);
        Assert.Empty(store.RecentEvents(afterId: all[0].Id));
    }

    [Fact]
    public void Newer_schema_is_refused()
    {
        using var dir = new TempDir();
        new EventStore(dir.File("db")).Dispose();
        using (var c = new SqliteConnection($"Data Source={dir.File("db")}"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "PRAGMA user_version = 99";
            cmd.ExecuteNonQuery();
        }

        Assert.Throws<InvalidOperationException>(() => new EventStore(dir.File("db")));
    }
}
