# Proposal: add-core-and-ingest

## Why

Phase 1 of the concept ("see what is happening") needs a running service that receives Copilot hook
events and OpenTelemetry data, stores them and offers them to the manager. Everything later
(correlation, client setup, tray manager, guardrails) builds on this intake, store and API.

## What Changes

- Solution `AiGuardrail.sln` with `src/AiGuardrail.Core`, `src/AiGuardrail.Service`
  (`ai-guardrail.exe`) and `tests/AiGuardrail.Tests` (xUnit v3, runs on Linux and Windows).
- Loopback intake (Kestrel): hook events via HTTP POST `/hooks/<client>/<event>`, OTLP/HTTP
  (`/v1/traces|metrics|logs`, optionally prefixed `/otlp/<client>`), protobuf and JSON, gzip.
  Plain HTTP on port 4318 and **HTTPS on port 4319** with a per-user loopback certificate, because
  Copilot CLI refuses to export OpenTelemetry to `http://` endpoints (design D3, deviation from the
  concept). Every request needs a random intake token.
- Copilot client adapter: maps both hook payload formats (camelCase and snake_case) and the
  Copilot OTel spans (`chat`, `invoke_agent`, `execute_tool`) to one internal event format.
- SQLite store `%LOCALAPPDATA%\AiGuardrailData\ai-guardrail.db` with the tables `session`, `prompt`,
  `event`, `token_usage`; 30-day retention.
- Named pipe API version 1 (`hello`, `status`, `sessions.list`, `events.recent`, `subscribe`,
  `shutdown`, plus `settings.get`, `settings.update` and `intake.test` so the manager can show the
  intake URLs, change ports and test the intake without editing files) with live event
  `events.stored`; pipe restricted to the current user's SID.
- Daily file log with 30-day retention, without prompt texts or tokens.
- CI: the placeholder becomes restore, build and test; additional job `Core tests (Linux)`.
- Synthetic test payloads built from the documented fields; real recordings follow (task 7.1).

Not in this change: matching of tokens to prompts and skills, aggregates per model, skill and
directory (Change 2 `add-correlation`); writing hook and OTel configuration into clients (Change 3);
audit log of decisions and the blocking `preToolUse` command hook (phase 2 `add-guardrails`).

## Capabilities

### New Capabilities

- `event-intake`: loopback HTTP/HTTPS intake for hooks and OTLP, intake token, certificate.
- `client-adapters`: mapping of client payloads to the common event format (first: GitHub Copilot).
- `event-store`: SQLite storage, privacy rules and retention.
- `service-api`: versioned named pipe API between service and manager.

### Modified Capabilities

None.

## Impact

- New NuGet packages: `Microsoft.Data.Sqlite` (MIT; decided by the concept: SQLite storage) in Core,
  `xunit.v3` in tests. ASP.NET Core comes with the shared framework (no package).
- New files under `%LOCALAPPDATA%\AiGuardrailData\`: `ai-guardrail.db`, `intake-token`,
  `intake-cert.pfx`, `intake-cert.pem`, `settings.json` (optional), `logs\`.
- Ports 4318 (HTTP) and 4319 (HTTPS) on 127.0.0.1 and ::1.
