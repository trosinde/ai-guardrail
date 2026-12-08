# Concept – AI Guardrail: hooks with a local service and tray manager (first client: GitHub Copilot)

As of 8 Dec 2026 · Thorsten Rosin · Source: Claude Docs document "Concept – AI Guardrail with service and tray manager" (https://claude.ai/artifact/GgaC84xQjeyKnppJGY61tb). UI design: [`ui-design/`](ui-design/) (interactive original: https://claude.ai/artifact/71NWXwRfhR8KTsBByPnZwA).

## Goal

A local service in C#/.NET receives hook events and OpenTelemetry data from AI clients, starting with GitHub Copilot. It shows which model is used in which session and prompt, and how many tokens that costs. Later it will also enforce limits.

**Basis:** Stack, process split, security, pipelines, installation, documentation, OpenSpec approach and repo setup come from the MCP servers (AzDO MCP v2, SonarQube MCP, Polarion MCP; template: trosinde/polarion-mcp, `docs/konzept/polarion-mcp-konzept.md`). Each deviation is listed with its reason. The name is deliberately neutral: Copilot is the first client; others such as Claude Code are added through their own client adapters. Product name in code and paths: `AiGuardrail`, service `ai-guardrail.exe`, manager `AiGuardrail.Manager.exe`.

## Requirements

1. **Active model per session and prompt** – visible which model is working right now.
2. **Tokens per model in the session** – input and output tokens, summed continuously.
3. **Overall view** – tokens across all sessions, to see where most is spent.
4. **OpenSpec analysis** – tokens per skill and per model.
5. **Limits (later)** – optional feature that can be switched off: thresholds on usage per model, session or skill; warn or block.

## Use case: directories and blocked paths

- **Visibility** – which directories prompts and sessions run in, with an overview per directory.
- **Guardrail** – a list of blocked paths; access is blocked before execution and logged.
- **Resolved** – every event carries the working directory; `preToolUse` carries the paths of tool calls and may deny them (see "Findings from the hooks reference").

## Architecture

**Client adapters:** Hooks differ per client (Copilot CLI, VS Code, SDK): other events, other field names, two payload formats (camelCase and snake_case). The service therefore has one adapter per client that maps events to a common internal format (session, prompt, model, tokens, directory, skill, tool call). Missing fields stay empty and show as "not available" in the UI.

**Visual Studio:** According to an open feature request (Developer Community), Visual Studio 2026 (Insiders 18.12) does not yet honour Copilot hooks, although the new Copilot Chat runs on the same SDK as the CLI. Visual Studio users would not be covered for now. To check: current status, otherwise alternatives (logs, usage data, proxy).

**Separation of UI and service (requirement):** The service is a pure backend without UI logic. It exposes all data and actions through a local API over a named pipe, like the MCP servers: queries and commands (sessions, tokens, blocked paths, thresholds, scan, setup), plus live events over the same pipe. The UI is a pure client of this API: no direct access to the database, hooks or file system. Like the MCP servers, there is no web UI; the separation still keeps the service independent of the UI. The tray icon is also just a client. The pipe is restricted to the SID of the signed-in user, no network port; the API is versioned and documented. HTTP on localhost exists only to receive hooks and OpenTelemetry.

- **Copilot hooks** send events as JSON via HTTP POST to the local service (localhost is allowed when `COPILOT_HOOK_ALLOW_LOCALHOST=1` is set). Alternatively a command hook receives JSON on stdin and forwards it.
- **Service (.NET)** – `ai-guardrail.exe` with a local HTTP intake (Kestrel Minimal API). The tray icon with current model and session tokens, and the WPF window, come from the manager `AiGuardrail.Manager.exe` as a client of the service.
- **Storage** – SQLite: tables session, prompt, event, token usage (model, input, output, cached, skill).
- **Rule engine (phase 2)** – checks limits on pre-hooks and returns allow or deny to Copilot.

## Technology stack (as MCP servers)

Stack and tools are those of the MCP servers. Only what Copilot dictates differs: hooks and OpenTelemetry go to a fixed receiver, so one service runs for all sessions instead of one instance per AI session.

| Topic | Choice | Compared with MCP servers |
| --- | --- | --- |
| Runtime | .NET 10 LTS, self-contained, win-x64 | same |
| Platform | Windows only; WSL only as a source of hook and OTel data | same |
| UI | WPF, MVVM with CommunityToolkit.Mvvm, tray with H.NotifyIcon.Wpf | same |
| Processes | `ai-guardrail.exe`: service in the user context, receives hooks and OTel, holds the data. `AiGuardrail.Manager.exe`: tray and window, pure client of the service | different: one long-running service instead of a server per AI session |
| Manager to service | Named pipe, access only for the SID of the signed-in user, no network port | same |
| Intake from Copilot | Kestrel Minimal API on loopback only: hook events via HTTP, OTLP/HTTP on port 4318; blocking `preToolUse` as a command hook | addition, dictated by Copilot |
| Storage | SQLite in `%LOCALAPPDATA%\AiGuardrailData` | addition (MCP servers store nothing) |
| Logging | Microsoft.Extensions.Logging, file log with rotation in `%LOCALAPPDATA%\AiGuardrailData\logs` | same |
| Language | Everything in English: UI, messages, README, manual, developer docs, OpenSpec requirements and specs, code, commits, pull requests, and this concept | same |
| Tests | xUnit; core tests on Linux against recorded hook and OTel events; integration test against a Copilot simulator that replays these events (like the Polarion simulator) | same |
| Licences | No dependency under GPL or AGPL | same |

**Management UI:** Look and page layout of the AzDO MCP Manager, light and dark mode, status colours true red, yellow, green. Content follows the UI design in [`ui-design/`](ui-design/). Screenshots in the manual come from the real app.

## Operation and installation

- **WPF UI via the tray icon** – overviews, directories, blocked paths and thresholds are shown and maintained there.
- **Installation via Velopack** – as for the Azure DevOps MCP server, including updates.

The tray icon (violet AI spark inside a rounded frame) shows the status as a coloured dot; a click opens the WPF window with session, skills, directories, blocked paths and the optional thresholds.

## UI design

Binding template for implementation: [`ui-design/`](ui-design/) (original: https://claude.ai/artifact/71NWXwRfhR8KTsBByPnZwA). Five artboards: tray icon with states, tooltip and menu; main window overview; directories, blocked paths and thresholds; sessions with prompts per session; installations with scan, set up, repair and remove. All numbers there are sample data.

**Sessions view** – list of all sessions (start, end, client, directory, new or resumed, number of prompts, tokens per model); clicking a session shows its prompts with model, skill and tokens. Data: hooks for session start, session end and submitted prompts. Open: whether every client supplies a session ID (VS Code yes, CLI to be checked); otherwise match by start event and working directory.

Prompt used for the designer:

> Design a Windows desktop app (WPF) "AI Guardrail Monitor" with a tray icon. Tray icon: violet AI spark inside a rounded frame (no shield, so it is not mistaken for a VPN client) with a status dot (green ok, yellow threshold near, red blocked), tooltip with active model and session tokens. Main window with navigation: Overview, Sessions, OpenSpec skills, Directories, Blocked paths, Thresholds (optional). The overview shows the active session (model, directory, skill, input/output tokens) and recent events. Clean, calm, light and dark.

## GitHub usage data

Usage data gives reliable totals per day and user, but no sessions, prompts, directories or skills. Principle: the service relies only on hooks and OpenTelemetry. The organisation's usage data is an optional add-on, enabled only when access exists.

| Source | Contents | Limits |
| --- | --- | --- |
| [AI usage report](https://github.blog/changelog/2026-08-11-per-model-token-breakdown-in-the-usage-report/) (optional, manual download from billing settings) | Per model input, output, cache-read and cache-write tokens plus AI credits used | Download, not live; no session or prompt view |
| [Copilot Usage Metrics API](https://github.blog/changelog/2026-06-19-ai-credits-consumed-per-user-now-in-the-copilot-usage-metrics-api/) | AI credits per user and day; [tokens and requests per client](https://github.blog/changelog/2026-10-23-usage-metrics-api-adds-usage-from-tools-like-opencode/) (1- and 28-day reports) | Only for org or enterprise owners or the role "View Copilot Metrics"; credits per person not split by model; [telemetry values are lower bounds](https://docs.github.com/en/copilot/reference/copilot-usage-metrics/copilot-usage-metrics) |
| [Billing Usage REST API](https://docs.github.com/en/rest/billing/usage) | Total usage per user for a period | Billing view, coarse |

Background: since 1 June 2026 Copilot bills tokens as AI credits, so these figures are the official reference.

**Optional integration into the service**

- **Reconciliation:** When enabled, the service fetches usage data once a day through the Usage Metrics API and the Billing Usage API; the report import is optional. It compares them with its own OpenTelemetry token counts. The difference shows what hooks and OpenTelemetry do not see, for example Visual Studio.
- **Visual Studio gap:** As long as VS does not support hooks, its usage appears only here, as a daily total without session details.
- **Thresholds:** Live limits use the service's own OpenTelemetry counts; usage data serves as a check and for monthly budgets.
- **UI:** a "Reconciliation" view with own total, official total and difference per day and model.
- **Access:** The Metrics API needs organisation rights; without them only the optional manual report import remains. Open: who in the team gets access.

## Data flow

Copilot event → hook (session, prompt, paths) and OpenTelemetry (model, tokens, skill) → service → matching via session ID → storage → display in the manager → (phase 2) blocked-path and limit check with a reply to Copilot.

## Findings from the hooks reference (CLI and cloud agent)

According to the [GitHub Copilot hooks reference](https://docs.github.com/en/copilot/reference/hooks-reference), hooks supply session, directory, prompt and tool calls, but **no model and no token counts**.

| Topic | Finding | Consequence for the concept |
| --- | --- | --- |
| Session | Every event has `sessionId` (or `session_id`), `cwd` and a timestamp; `sessionStart` reports new or resumed, `sessionEnd` the reason | Sessions and directory views are feasible |
| Prompt | `userPromptSubmitted` supplies the prompt text | Skill detection via the prompt (e.g. slash command) is possible |
| Model, tokens | Not in any payload | Not via hooks; via OpenTelemetry instead (next section) |
| Blocking | `preToolUse` can decide with `permissionDecision` allow / deny / ask; arguments contain paths | Blocked paths can be enforced |
| HTTP hook | For `preToolUse` only `https://` is allowed; localhost `http` does not count there | Blocking hook as a command hook (fail-closed on error, but fail-open on timeout); other events via HTTP to localhost |
| Distribution | Policy hooks machine-wide under `C:\ProgramData\GitHub\Copilot\policy.d\` (admin, cannot be switched off); user hooks under `%USERPROFILE%\.copilot\hooks\` | The scan creates user hooks; the policy variant is optional for central enforcement |

## Model and tokens: OpenTelemetry

Model and tokens do not come through hooks but through Copilot's OpenTelemetry output. The service therefore takes two data streams: hooks for control and guardrails, OpenTelemetry for model and tokens.

- **What is delivered:** [traces with model calls and tool use, metrics with input and output tokens](https://docs.github.com/en/copilot/concepts/enterprise/opentelemetry); signals following the OTel GenAI conventions plus [Copilot's own signals (github.copilot.*)](https://docs.github.com/ru/copilot/reference/enterprise-administrators/opentelemetry-reference). In VS Code every metric carries the [session.id](https://github.com/microsoft/vscode-copilot-chat/blob/main/docs/monitoring/agent_monitoring.md); token usage per model and provider can be evaluated.
- **OpenSpec skills:** The SDK reports the skill name as [gen_ai.skill.name](https://docs.github.com/en/copilot/how-tos/copilot-sdk/observability/opentelemetry) (stability: development), so tokens can be assigned per skill.
- **Clients:** OTel is supplied today by [VS Code Copilot Chat and Copilot CLI, since July 2026 also JetBrains](https://github.com/webmaxru/copilot-opentelemetry) (community source). Visual Studio is not listed there; open.
- **Architecture:** The service provides a local OTLP receiver (OTLP/HTTP, e.g. localhost:4318) and links the data to the hook events via the session ID.
- **Distribution:** enable OTel export per client; for a company rollout possible via Enterprise Managed Settings.
- **Open:** exact configuration per client, whether the session ID is identical in CLI telemetry and hooks, and whether prompt contents are off by default in the OTel export.

## WSL

If the AI client runs in WSL, the scan detects it at first start and sets up WSL after asking.

- **Detection:** The scan lists the WSL distributions (`wsl --list`) and checks each for Copilot CLI.
- **Network:** WSL reaches Windows localhost only in mirrored networking mode (`networkingMode=mirrored` in `.wslconfig`). The scan checks this and proposes the change; without mirrored networking a firewall rule with admin rights would be needed (see "Decisions and items still to decide").
- **Hooks in WSL:** The scan creates the hook configuration in the distribution's Linux home (`~/.copilot/hooks/`) and sets `COPILOT_HOOK_ALLOW_LOCALHOST=1` there. Windows settings do not apply inside WSL.
- **OpenTelemetry in WSL:** point the CLI's OTel export in WSL at the service's OTLP receiver.
- **Blocking:** a small Linux script as command hook for `preToolUse` that asks the service and returns its decision.
- **Blocked paths:** the list knows both notations; Windows paths are converted automatically (`C:\secrets` ↔ `/mnt/c/secrets`), pure Linux paths can be maintained separately.
- **UI:** sessions show whether they run on Windows or in which WSL distribution.
- **Updates:** after an update the scan checks the WSL configuration and repairs outdated ones; new distributions are detected at every start (decided).

## Scan: find and set up installations

The service can search for AI clients at any time, on Windows and in all WSL distributions, and asks before it sets up hooks and OpenTelemetry.

- **Triggers:** automatically at every start, manually via "Scan now" in the tray menu and the UI.
- **What is searched:** Copilot CLI, VS Code with Copilot, JetBrains, Visual Studio; per location: Windows or WSL distribution, version, status.
- **Status per location:** set up · not set up · outdated (configuration does not match the service version) · not supported (e.g. Visual Studio without hooks).
- **Flow:** new find → tray notification "New installation found – set it up?" → click opens the view with a preview of what changes (hook files, environment variable, OTel target, WSL network) → "Set up", "Later" or "Ignore".
- **Setting:** set up new finds automatically (off = always ask; default: ask).
- **Repair and remove:** update outdated configurations; remove set-up hooks per location.
- **Design:** the "Installations" view (list of locations with status and actions) plus tray notification, in the UI design.

## Security and audit log (as MCP servers)

Approvals, audit log and token handling follow the MCP servers. Blocked-path rules use the same three modes as the tools there.

| Mode | Effect on `preToolUse` |
| --- | --- |
| Allowed | Call runs and is logged |
| Ask | Copilot asks in the client itself (`permissionDecision: ask`) |
| Blocked | Call denied (`deny`) with reason "Path is on the blocked list" |

- **Ask via Copilot instead of an approval window in the manager:** a command hook that waits too long lets the call through (fail-open on timeout). A 2-minute window as in the MCP servers would therefore undermine the block.
- **Service unreachable:** the command hook checks against a local copy of the blocked list, which the service writes next to the hook configuration on every change, and denies calls into blocked paths (fail-closed); everything else continues.
- **Levels:** global and per directory; the most restrictive value wins (Blocked > Ask > Allowed).
- **Audit log:** every event and decision with time, client, session, directory, tool, model, tokens and result (allowed, asked, denied); one file per day under `%LOCALAPPDATA%\AiGuardrailData\logs`; 30 days retention; CSV export.
- **Privacy (decided 8 Dec 2026):** prompt texts are stored, from the `userPromptSubmitted` hook, in the local database for the sessions view; plus metadata and affected paths, no tool arguments. The file log contains no prompt texts. Prompt contents stay off in the OTel export because the hooks already supply them. 30 days retention, then deleted.
- **Securing the intake:** hook and OTLP endpoints on loopback only; they accept events only, no commands. A random token in the hook configuration keeps out processes of other Windows users.
- **Secrets:** the GitHub token for the optional usage module is encrypted with DPAPI (CurrentUser), cannot be displayed again, only replaced, with its expiry shown as a status colour.
- **Outbound:** HTTPS only, company certificates from the Windows certificate store.

## Build, release and installation (as MCP servers)

Pipelines, release flow and repo protection match AzDO MCP v2 and Polarion MCP. The repo is set up with the "dotnet deployment" skill.

| Workflow | Trigger | Content |
| --- | --- | --- |
| `ci.yml` | Push and pull request | Build, core tests on Linux, Windows tests, `openspec validate --all`, licence check |
| `integration.yml` | Nightly and manual | All flows against the Copilot simulator: hook events in both formats, OTel data, blocked-path decisions, error cases |
| `release.yml` | Tag `v*.*.*` | Self-contained build win-x64, signing, Velopack package, portable ZIP, manual as PDF, GitHub release |
| `signing-test.yml`, `screenshots.yml` | as AzDO-mcp | Signature check, manual screenshots from the real app |

- **Release output:** Velopack setup, update feed, portable ZIP, manual (PDF), checksums.
- **Signing:** a new self-signed code-signing certificate "CN=AI Guardrail Monitor", created by the setup script as for Polarion MCP; regular releases without a certificate fail, pre-releases (`-rc`) may be unsigned. No approval environment and no README version check for now.
- **Installation:** per user to `%LOCALAPPDATA%\AiGuardrail`, without admin rights; updates via Velopack from GitHub releases; autostart of service and manager via HKCU Run, switchable in the manager.
- **First run:** at first start the scan runs and sets up hooks and OTel for the clients found, on Windows and in WSL, each after asking. Updates check the configuration and repair outdated ones.
- **Without admin means:** the installer does not set policy hooks under `C:\ProgramData\GitHub\Copilot\policy.d\`; they remain an option for IT. The same applies to the firewall rule for WSL without mirrored networking.

## Documentation and OpenSpec (as MCP servers)

Three documents in English, kept in the repo and updated with every release: `README.md` from the user's view following the Annota pattern, the manual in `docs/manual/` as PDF in the release, `docs/developer.md` plus `openspec/` for development.

Implementation is spec-driven with OpenSpec and Claude Code, in changes following the MCP servers:

0. **setup-repository:** repo settings, ruleset, secrets, certificate (see handover).
1. **add-core-and-ingest:** solution, service, hook and OTLP intake, SQLite, pipe API. Record real payloads from CLI and VS Code and store them as test data (replaces the feasibility phase).
2. **add-correlation:** matching to session, prompt, skill and directory; tokens per model.
3. **add-client-setup:** scan, set up, repair and remove clients, including WSL.
4. **add-docs-and-integration-tests:** README, manual skeleton, Copilot simulator, integration test.
5. **add-tray-manager:** tray and WPF window following the UI design.
6. **add-windows-packaging:** Velopack, ZIP, signing, release workflow, first release.

Changes 1 to 6 form phase 1: see what is happening (model, tokens, sessions, skills, directories), block nothing yet. Phase 2 comes in separate changes: **add-guardrails** (blocked paths via `preToolUse`), **add-limits** (optional thresholds), **add-usage-import** (optional usage module).

**Acceptance on a standard account without admin rights:**

- [ ] Install, update and uninstall without a UAC prompt
- [ ] Copilot CLI on Windows, VS Code and Copilot CLI in WSL2 deliver sessions with model and tokens
- [ ] No token in log, database or configuration; prompt texts only in the database, deleted after 30 days
- [ ] A process of another Windows user can neither open the pipe nor submit events
- [ ] Hook and OTLP endpoints cannot be reached from outside the machine
- [ ] `openspec validate --all` without errors, all changes archived

## Handover to Claude Code and repo setup (as AzDO-mcp)

The empty public repo `trosinde/ai-guardrail` exists. This concept is in `docs/concept/ai-guardrail-concept.md`, the UI design artboards in `docs/concept/ui-design/`. Claude Code starts on Windows in this repo, with trosinde/AzDO-mcp as the template, and sets up everything else automatically, as for Polarion MCP.

**Change 0 `setup-repository`:** script `build/Setup-Repository.ps1` (PowerShell 7, `gh` with the owner's login), runs once and can be repeated; at the end it reads every setting back via `gh api` and reports deviations.

| Area | Value (read from trosinde/AzDO-mcp via GitHub API and repo files, as in the Polarion concept, 8 Dec 2026) |
| --- | --- |
| Visibility | public |
| Merge types | Squash only; merge commit and rebase off; auto-merge off |
| Delete branch after merge | on |
| Issues / wiki / projects / discussions | on / off / off / off |
| Dependabot security updates | on |
| Secret scanning | on, with push protection; validity checks and non-provider patterns off |
| Private vulnerability reporting | on |
| Sign-off for web commits | off |
| Ruleset "main protection": target | Default branch (`main`), enforcement active |
| Ruleset: deletion / force push | both forbidden |
| Ruleset: pull request | Required; 1 approval; stale approvals dismissed on new push; last push must be approved by someone else; all review threads resolved; squash only |
| Ruleset: status checks | Required and branch must be up to date: "Build and test (Windows)" and "OpenSpec validate" |
| Ruleset: bypass | Admin role may bypass only via pull request (bypass mode pull_request) |
| Workflows | `ci.yml` (job names exactly as the status checks), `integration.yml` (Copilot simulator), `release.yml`, `signing-test.yml`, `screenshots.yml` |
| Workflow token permissions | `permissions: contents: read` in every workflow; only the release job `contents: write` |
| Actions | `actions/checkout@v7`, `setup-dotnet@v6`, `setup-node@v7`, `cache@v6`, `upload-artifact@v7` (major tags as AzDO); Dependabot updates them weekly, grouped, prefix "CI" |
| Actions settings (e.g. workflows from forks) | Could not be read via API; the script copies them directly from AzDO-mcp and lists them in its report |
| Releases | Tag `v*.*.*` or manual with an existing tag; regular releases without certificate fail, pre-releases (`-rc`) may be unsigned |
| Files | `global.json`, `Directory.Build.props`, `Directory.Packages.props`, `dotnet-tools.json`, `CLAUDE.md` and `CONTRIBUTING.md` (adapted), `SECURITY.md` (reporting via GitHub Security Advisories), PR template, `.github/dependabot.yml`, `.claude/skills` and `.claude/commands/opsx` for OpenSpec, `build/Build-Release.ps1`, `build/Test-ReleaseSignatures.ps1` |
| Signing certificate | New, own certificate (not the AzDO one): `New-SelfSignedCertificate -Type CodeSigningCert -Subject "CN=AI Guardrail Monitor"` in `Cert:\CurrentUser\My`, RSA 3072, valid 3 years (proposal); exported as PFX with a random password in memory only; set via `gh secret set SIGNING_PFX_BASE64` and `SIGNING_PFX_PASSWORD`, never on the command line, in logs or in the repo; public part as `build/signing/AiGuardrail.cer` in the repo, fingerprint in `SECURITY.md` and the manual so IT can allow it by certificate instead of path; temporary PFX deleted, certificate stays in the owner's store for local signed builds |

Note: with "last push must be approved by someone else", a single maintainer merges only via the admin bypass (pull request mode), as in AzDO-mcp.

**Decisions and items still to decide:**

| Item | Consequence | Status |
| --- | --- | --- |
| Repo name and visibility | Determines paths, update feed and whether secret scanning runs without an extra licence | `trosinde/ai-guardrail`, public – decided 8 Dec 2026 |
| UI to service architecture | Named pipe as in the MCP servers instead of REST and WebSocket; no web UI | Decided 8 Dec 2026, built into the architecture section |
| Language | Everything in English, including this concept | Decided 8 Dec 2026; UI design switched to English and "AI Guardrail Monitor" |
| WSL without mirrored networking | Firewall rule needs admin rights | Proposal: require mirrored networking, otherwise a notice in the manager |
| AppLocker/WDAC blocks `%LOCALAPPDATA%` | Service does not start | Clarify with IT early, as for the MCP servers |
| Product boundary | Fifth tray icon next to the MCP managers | Keep separate, or a shared manager later |

## Open points to check

- **Session ID** – whether the CLI supplies the same session ID in hooks and OpenTelemetry; otherwise match by start time and working directory. Change 1 clarifies this with real recordings.
- **OTel per client** – exact configuration for CLI, VS Code and JetBrains, and whether prompt contents are off by default in the export.
- **Skill detection** – `gen_ai.skill.name` has stability "development" and may change; fallback is the slash command in the prompt.
- **Visual Studio** – supplies neither hooks nor OTel so far; check again before change 3, otherwise visible only via the optional usage module.
- **Access to usage data** – who in the team gets organisation rights for the Metrics API (only for the optional module).
- **VS Code and hooks** – whether VS Code evaluates the Copilot hooks. The UI design assumes VS Code only via OpenTelemetry, so without directory and without blocked-path check. Change 1 clarifies this.

## Phases

Phase 1 (see) and phase 2 (block, limits, usage module) are defined as OpenSpec changes in "Documentation and OpenSpec". The former feasibility phase is part of change 1: record real payloads and store them as test data.
