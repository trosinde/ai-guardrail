# Tasks: add-core-and-ingest

## 1. Solution and CI

- [x] 1.1 Create `AiGuardrail.sln`, `src/AiGuardrail.Core`, `src/AiGuardrail.Service` (AssemblyName `ai-guardrail`), `tests/AiGuardrail.Tests` (xUnit v3); pin `Microsoft.Data.Sqlite` and `xunit.v3` in `Directory.Packages.props`. Verify: `dotnet build AiGuardrail.sln -c Release` without warnings.
- [x] 1.2 Replace the CI placeholder with restore, build, test, annotations and the "AiGuardrail.sln not found" check; add job `Core tests (Linux)`. Verify: checks green on this change's pull request.

## 2. OTLP decoding

- [x] 2.1 Protobuf wire reader and decoder for traces, metrics, logs (unknown fields skipped). Verify: `OtlpDecoderTests.Protobuf_*`, `Truncated_protobuf_is_rejected`.
- [x] 2.2 JSON decoder (camelCase and snake_case, integers as strings, temporality as number or name). Verify: `OtlpDecoderTests.Json_*`, `Logs_decode_in_both_formats`.

## 3. Copilot adapter

- [x] 3.1 Hook adapter for both formats, timestamps, unknown events. Verify: `HookAdapterTests`.
- [x] 3.2 Path extraction from tool arguments (string or object, relative, `file://`). Verify: `HookAdapterTests.Tool_args_*`, `Path_extraction_handles_uris_arrays_and_ignores_content`.
- [x] 3.3 OTel span mapping (chat, invoke_agent, execute_tool with skill, client from service.name). Verify: `OtelAdapterTests`.

## 4. Store

- [x] 4.1 SQLite schema v1, session upsert, span dedup, newer schema refused. Verify: `EventStoreTests`.
- [x] 4.2 Prompt texts only in `prompt`; retention. Verify: `EventStoreTests.Prompt_text_lives_only_in_the_prompt_table`, `Retention_removes_old_prompts_events_and_sessions`.

## 5. Intake

- [x] 5.1 Intake token and loopback certificate (reuse, renewal, SAN). Verify: `IntakeSecurityTests`.
- [x] 5.2 Kestrel on loopback HTTP and HTTPS, hook and OTLP endpoints, gzip, 401/400/404/413/415. Verify: `ServiceTests.Hooks_and_otlp_end_up_in_one_session`, `Otlp_protobuf_and_gzip_over_https_are_accepted`, `Requests_without_the_token_are_rejected_and_counted`, `Bad_payloads_get_client_errors_and_store_nothing`, `Intake_answers_commands_with_not_found`.
- [ ] 5.3 Port in use: start a second listener on 4318, then the service. Verify: exit code 1 and the stderr message (manual check on Windows).

## 6. Pipe API, logging, host

- [x] 6.1 Pipe protocol, server, client; hello/version; status, sessions.list, events.recent, subscribe, shutdown. Verify: `ServiceTests.Pipe_*`.
- [x] 6.4 `settings.get`, `settings.update`, `intake.test`, so the manager can show the hook and OTLP URLs, change ports and test the intake without editing files. Verify: `ServiceTests.Settings_show_urls_and_are_saved_over_the_pipe`, `Intake_test_checks_both_endpoints_and_stores_nothing`.
- [x] 6.2 Windows pipe ACL. Verify: `PipeAclTests` in the Windows CI job.
- [x] 6.3 File log with retention, no prompt texts or token; retention service; single instance. Verify: `ServiceTests.File_log_never_contains_prompt_text_or_token`.

## 7. Real payloads and documentation

- [ ] 7.1 Owner records real payloads: Copilot CLI on Windows (hooks for all events with a temporary hook config pointing at the service, OTel with `COPILOT_OTEL_ENABLED=true`, both `http://127.0.0.1:4318` and `https://127.0.0.1:4319`), VS Code (OTel; check whether hooks fire), Copilot CLI in WSL2. Anonymise and store them under `tests/AiGuardrail.Tests/Data/`. Answer the open questions of the design (session id shared between hooks and OTel, CLI and `http://`, VS Code hooks). Verify: recordings committed, tests green on them, findings noted in `design.md`.
- [x] 7.2 `docs/developer.md` (build, test, run, try it with curl) and `CLAUDE.md` commands. Verify: review in the pull request.
- [ ] 7.3 `openspec validate --all --strict`, pull request green, merge, archive. Verify: command output; change under `openspec/changes/archive/`.
