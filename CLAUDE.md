# AI Guardrail

Local .NET 10 service (`ai-guardrail.exe`) that receives hook events and OpenTelemetry data from AI
coding clients (first client: GitHub Copilot), plus a WPF tray app (`AiGuardrail.Manager.exe`) as a
pure client of the service. Phase 1 shows model, tokens, sessions, skills and directories; phase 2
blocks paths and enforces limits. Windows only. Same foundation as AzDO MCP v2 (`trosinde/AzDO-mcp`)
and Polarion MCP (`trosinde/polarion-mcp`): when in doubt, look there first.

Concept: `docs/concept/ai-guardrail-concept.md`. UI design: `docs/concept/ui-design/`.

## Hard rules

- No admin rights, no UAC. Never write outside the user profile
  (`%LOCALAPPDATA%`, `%APPDATA%`, `%USERPROFILE%`, `HKCU`).
- User data lives in `%LOCALAPPDATA%\AiGuardrailData\` – never in the program folder
  (`%LOCALAPPDATA%\AiGuardrail\` is the installer root and is deleted on uninstall).
- The service has no UI logic. Everything the manager shows or changes goes through the named pipe
  API; the manager never touches the database, hook files or the file system of the service.
- Hook and OTLP intake listen on loopback only and accept events only, never commands.
- The pipe is restricted to the SID of the signed-in user; no network port for the manager.
- Prompt texts only in the SQLite database (30 days), never in the file log or audit log.
  Tool arguments are not stored; only the paths they touch.
- Secrets (hook token, GitHub token of the optional usage module) never in plain text in logs,
  in the database, in tests or in commits; the GitHub token only DPAPI-encrypted (CurrentUser).
- No real tokens, prompt texts, user names, paths or customer data in code, tests, docs or commits.
  Use placeholders: `C:\Users\max.muster\src\proj-x`, "Max Muster", project `PROJ-X`.
- Development and tests need no real Copilot: tests replay recorded hook and OTel payloads from
  `tests/AiGuardrail.Tests/Data/`; end-to-end tests use the Copilot simulator (from Change 4).
- No new NuGet packages in `AiGuardrail.Core`, `AiGuardrail.Service`, `AiGuardrail.Manager.Core`
  without asking the owner. Versions are pinned centrally in `Directory.Packages.props`.
  No dependency under GPL or AGPL.
- If a rule here conflicts with a spec under `openspec/`: stop and ask.

## Workflow

Spec-driven with OpenSpec: every change starts with `/opsx:propose`, implementation only after the
owner approved the proposal (`/opsx:apply`), then pull request, then `/opsx:archive`.
`main` accepts only squash-merged pull requests with green checks.

## Layout

| Path | What |
|---|---|
| `src/AiGuardrail.Core` | event model, client adapters, OTLP decoding, SQLite store, pipe protocol, intake token and loopback certificate (net10.0) |
| `src/AiGuardrail.Service` | `ai-guardrail.exe`: Kestrel intake on loopback (HTTP 4318, HTTPS 4319), pipe server, retention, file log (net10.0) |
| `src/AiGuardrail.Manager.Core` | view models, pipe client (net10.0, testable), from Change 5 |
| `src/AiGuardrail.Manager` | WPF tray app (net10.0-windows), from Change 5 |
| `tests/AiGuardrail.Tests` | xUnit v3; runs on Linux and Windows |
| `openspec/` | specs and changes; read before changing behaviour |
| `build/` | `Setup-Repository.ps1` / `Test-RepositorySetup.ps1` (GitHub settings), later release scripts |
| `docs/concept/` | concept and UI design (historical once implemented) |

## Commands

Details in `docs/developer.md`.

```powershell
dotnet build AiGuardrail.sln -c Release           # warnings are errors
dotnet run --project tests/AiGuardrail.Tests -c Release
openspec validate --all --strict
$env:AIGUARDRAIL_DATA = "$env:TEMP\ai-guardrail-try"   # keep a test setup apart from real data
dotnet run --project src/AiGuardrail.Service
pwsh ./build/Test-RepositorySetup.ps1             # audit GitHub settings (read-only)
pwsh ./build/Setup-Repository.ps1 -WhatIf         # show what the setup would change
```

## Conventions

- C# latest, nullable on, warnings are errors.
- Everything in English: user-facing strings, messages, docs, code and commits.
- Small thematic commits, English messages.
