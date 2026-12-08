# Design: add-core-and-ingest

## Context

Concept sections "Architecture", "Technology stack", "Findings from the hooks reference" and
"Model and tokens: OpenTelemetry". The GitHub hooks reference, the Copilot OpenTelemetry reference,
the Copilot SDK observability page and the VS Code agent monitoring page were read on 2026-12-08
(from the `github/docs` and `microsoft/vscode-copilot-chat` sources).

## Goals / Non-Goals

**Goals**
- Receive every hook event and the OTel spans of Copilot CLI and VS Code, store them, offer them over
  the pipe.
- Testable without Copilot: the core and the service run on Linux in tests (ephemeral ports, Unix
  socket pipe).

**Non-Goals**
- No correlation of tokens to prompts or skills, no aggregates beyond the session list (Change 2).
- No writing of client configuration (Change 3), no UI (Change 5), no blocking (phase 2).

## Decisions

### D1 – Projects

`AiGuardrail.Core` (net10.0): event model, adapters, OTLP decoding, store, pipe protocol, intake
token and certificate. `AiGuardrail.Service` (net10.0, `Microsoft.NET.Sdk.Web`, AssemblyName
`ai-guardrail`): Kestrel intake, pipe host, retention, file log. Core stays free of ASP.NET so the
manager can reference it for the pipe client.

### D2 – One URL per hook event

camelCase hook payloads carry no event name. The client setup (Change 3) therefore configures one URL
per event: `http://127.0.0.1:4318/hooks/<client>/<event>?location=<windows|wsl:distro>`. The
snake_case format (`hook_event_name`) also works on `/hooks/<client>`. The response is `{}` (no
decision). Unknown event names are stored as kind `Other` with their raw name.

### D3 – HTTPS intake for Copilot CLI (deviation from the concept)

The Copilot OpenTelemetry reference states: "If the `otlp-http` exporter resolves to an `http://`
endpoint, including the default `http://localhost:4318`, export is disabled rather than sent in
cleartext." The concept assumed plain HTTP on 4318. The service therefore listens on two loopback
ports: 4318 plain HTTP (hooks; VS Code OTel, whose default endpoint is `http://localhost:4318`) and
4319 HTTPS with a self-signed certificate `CN=AI Guardrail loopback intake` (ECDSA P-256, SAN
`localhost`, `127.0.0.1`, `::1`, 2 years, renewed 30 days before expiry). Copilot CLI gets
`OTEL_EXPORTER_OTLP_ENDPOINT=https://127.0.0.1:4319/otlp/copilot-cli` and
`OTEL_EXPORTER_OTLP_CERTIFICATE=%LOCALAPPDATA%\AiGuardrailData\intake-cert.pem` (Change 3).
The certificate is never put into a certificate store; its private key lies in `intake-cert.pfx` in
the user profile (mode 600 outside Windows). *Why not a file exporter:* the HTTPS endpoint keeps one
code path for all clients and needs no file tailing. *Open:* the SDK documentation still shows
`http://localhost:4318`; task 7.1 checks the CLI behaviour with a real recording.

### D4 – Tokens from `chat` spans

Each `chat` span is one model call with `gen_ai.usage.*` tokens; spans are unique by trace and span
id, so a resent batch does not count twice. Metrics are decoded but not stored yet: CLI counters may
be cumulative (temporality not documented) and `invoke_agent` spans repeat the totals of their
`chat` children. Change 2 decides whether metrics are needed for clients without spans.

### D5 – Intake token

A random 256-bit token (`intake-token`, Base64url) is required on every intake request, in
`X-AiGuardrail-Token` or as `Authorization: Bearer`. Hook configurations carry it as a literal header
(Copilot expands environment variables in headers only for `https://` URLs); OTel exporters use
`OTEL_EXPORTER_OTLP_HEADERS`. Non-loopback peers are refused with 403 in addition to the loopback
binding. Rejected requests are counted and shown in `status`.

### D6 – Store

SQLite with WAL, schema version in `PRAGMA user_version` (1). A newer schema is refused instead of
being overwritten. Sessions are keyed by client and session id. Prompt texts only in `prompt`; for
tool calls only the paths of path-like argument keys are kept (`path`, `file_path`, `paths`, `uri`,
…), resolved against `cwd`; command lines and file contents are dropped. Retention deletes rows older
than `retentionDays` (default 30) at start and every 6 hours.

### D7 – Pipe API

Name `AiGuardrail-<SID>` (override `AIGUARDRAIL_PIPE`), 4-byte length prefix plus JSON, as in the MCP
servers. Messages are `request` (id, name, data), `response` (id, data or error) and `event` (name,
data). The client must send `hello` with `apiVersion: 1` first; other versions get
`version_mismatch`. On Windows the pipe ACL holds only the current user's SID; elsewhere
`PipeOptions.CurrentUserOnly`. The tray manager (Change 5) is just another client.

### D8 – Ports and settings

`settings.json` (optional): `httpPort` (4318), `httpsPort` (4319), `retentionDays` (30). A port in use
stops the service with exit code 1 and a message on stderr; one service per user and data root
(named mutex).

### D9 – URLs, settings and self-test through the pipe (owner request, 2026-12-08)

Users should see and check the hook and OTLP URLs in the manager instead of reading files. The pipe
therefore offers `settings.get` (saved settings plus the URLs the intake really listens on, ready to
copy), `settings.update` (validated, written by the service; port changes need a restart) and
`intake.test` (the service posts an empty, authenticated OTLP request to its own endpoints, HTTPS with
the PEM only, as Copilot CLI would). Change 5 shows this in the manager (settings and installations
views with "Test" and "Copy" actions); Change 3 reuses `intake.test` after setting up a client.

## Risks / Trade-offs

- **Port 4318 taken by another collector** → the service does not start; the manager (Change 5)
  shows it. Ports are configurable.
- **Synthetic payloads may differ from reality** → task 7.1 records real payloads before Change 2.
- **Self-signed loopback certificate** → only trusted by clients that are pointed at its PEM; no
  machine-wide trust is changed.

## Open Questions

- Whether CLI hooks and CLI OTel share the session id (`sessionId` vs `gen_ai.conversation.id`):
  task 7.1.
- Whether VS Code evaluates Copilot hooks at all: task 7.1.
