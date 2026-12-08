# Test payloads

Synthetic payloads built from the field lists in the GitHub Copilot hooks reference and OpenTelemetry
reference (read 2026-12-08). Paths, prompts and ids are placeholders. Task 7.1 of change
`add-core-and-ingest` replaces or extends them with anonymised recordings from Copilot CLI and
VS Code; keep the file names so the tests stay stable.

| Folder | Content |
|---|---|
| `hooks/cli-camel/` | camelCase format: events configured as `sessionStart`, … (`sessionId`, Unix ms timestamp) |
| `hooks/vscode-snake/` | snake_case format: events configured as `SessionStart`, … (`hook_event_name`, `session_id`, ISO timestamp) |
| `otel/` | OTLP/HTTP JSON export requests (Copilot CLI spans and metrics) |
