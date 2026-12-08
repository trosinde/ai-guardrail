# Developer guide

## Prerequisites

- .NET SDK 10 (see `global.json`). Core and service tests also run on Linux; the WPF manager
  (from Change 5) needs Windows.
- Node.js 22 for `openspec` (`npx @fission-ai/openspec@1.17.0`).
- PowerShell 7 and `gh` only for `build/Setup-Repository.ps1`.

## Build and test

```powershell
dotnet build AiGuardrail.sln -c Release           # warnings are errors
dotnet run --project tests/AiGuardrail.Tests -c Release
npx --yes @fission-ai/openspec@1.17.0 validate --all --strict
```

Tests start the real service on ephemeral loopback ports with a temporary data root and their own pipe
name; they replay the payloads in `tests/AiGuardrail.Tests/Data/` (see the README there).

## Run the service

```powershell
$env:AIGUARDRAIL_DATA = "$env:TEMP\ai-guardrail-try"   # keep a test setup apart from real data
dotnet run --project src/AiGuardrail.Service -c Release
```

| Item | Where |
|---|---|
| Data root | `%LOCALAPPDATA%\AiGuardrailData` (override `AIGUARDRAIL_DATA`) |
| Database | `ai-guardrail.db` (SQLite: `session`, `prompt`, `event`, `token_usage`) |
| Intake token | `intake-token` – header `X-AiGuardrail-Token` or `Authorization: Bearer` |
| Loopback TLS | `intake-cert.pfx` (with key), `intake-cert.pem` (public, for `OTEL_EXPORTER_OTLP_CERTIFICATE`) |
| Settings | `settings.json`: `httpPort` (4318), `httpsPort` (4319), `retentionDays` (30) |
| Log | `logs\ai-guardrail-yyyyMMdd.log`, 30 days |
| Pipe | `AiGuardrail-<SID>` (override `AIGUARDRAIL_PIPE`) |

## Intake endpoints

| Endpoint | Use |
|---|---|
| `POST http://127.0.0.1:4318/hooks/<client>/<event>?location=windows` | Copilot hook (HTTP hook), one URL per event |
| `POST http://127.0.0.1:4318/hooks/<client>` | hook payloads with `hook_event_name` (snake_case format) |
| `POST http://127.0.0.1:4318/v1/{traces,metrics,logs}` | OTLP/HTTP, e.g. VS Code (protobuf or JSON) |
| `POST https://127.0.0.1:4319/otlp/<client>/v1/{traces,metrics,logs}` | OTLP/HTTPS, e.g. Copilot CLI, which refuses `http://` |

### Try it by hand

```powershell
$t = Get-Content "$env:AIGUARDRAIL_DATA\intake-token"
curl.exe -X POST "http://127.0.0.1:4318/hooks/copilot-cli/userPromptSubmitted?location=windows" `
  -H "X-AiGuardrail-Token: $t" -H "Content-Type: application/json" `
  -d '{\"sessionId\":\"s1\",\"timestamp\":1765195200000,\"cwd\":\"C:\\\\work\",\"prompt\":\"hello\"}'
```

Copilot CLI with OpenTelemetry against the HTTPS intake (until Change 3 writes this configuration):

```powershell
$env:COPILOT_OTEL_ENABLED = "true"
$env:OTEL_EXPORTER_OTLP_ENDPOINT = "https://127.0.0.1:4319/otlp/copilot-cli"
$env:OTEL_EXPORTER_OTLP_CERTIFICATE = "$env:AIGUARDRAIL_DATA\intake-cert.pem"
$env:OTEL_EXPORTER_OTLP_HEADERS = "x-aiguardrail-token=$t"
copilot
```

## Pipe API (version 1)

Frames: 4-byte little-endian length + UTF-8 JSON `{kind, id, name, data, error, errorMessage}`.
Send `hello` (`{apiVersion: 1, clientName}`) first. Methods: `status`, `sessions.list`
(`{limit}`), `events.recent` (`{limit, afterId}`), `settings.get`, `settings.update`
(`{httpPort, httpsPort, retentionDays}`, each optional), `intake.test` (checks both intake
endpoints), `subscribe` (then events `events.stored`), `shutdown`. The manager changes settings only
through `settings.update`, never by editing `settings.json`. Use `AiGuardrail.Core.Ipc.PipeClient` from .NET.

## Repository setup

```powershell
pwsh ./build/Test-RepositorySetup.ps1             # audit GitHub settings (read-only)
pwsh ./build/Setup-Repository.ps1 -WhatIf         # show what the setup would change
```
