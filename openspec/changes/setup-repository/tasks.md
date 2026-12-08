# Tasks: setup-repository

## 1. Repository files

- [x] 1.1 Add `LICENSE` (MIT, copyright Thorsten Rosin 2026). Verify: file present, GitHub shows "MIT license".
- [x] 1.2 Add `CLAUDE.md` adapted from polarion-mcp (product names, `%LOCALAPPDATA%\AiGuardrailData\`, placeholder paths, layout as planned in the concept, Copilot simulator). Verify: review in the pull request; `grep -ri polarion CLAUDE.md` finds only references to the template.
- [x] 1.3 Add `CONTRIBUTING.md`, `SECURITY.md` (advisory link to `trosinde/ai-guardrail`), `.github/pull_request_template.md`, `.github/dependabot.yml` (GitHub Actions, weekly, grouped, prefix `CI`). Verify: `grep -ril polarion CONTRIBUTING.md SECURITY.md .github` finds nothing.
- [x] 1.4 Add `.gitignore`, `global.json` (SDK 10.0.100, `latestFeature`), `Directory.Build.props` (product "AI Guardrail Monitor", version 0.1.0), `Directory.Packages.props` (central package management, no packages), `dotnet-tools.json` (vpk 1.2.161). Verify: files present; `dotnet --version` resolves via `global.json` on a machine with SDK 10.

## 2. CI

- [x] 2.1 Add `.github/workflows/ci.yml` with jobs `Build and test (Windows)` and `OpenSpec validate`, `permissions: contents: read`, triggers push to `main`, pull request, manual; build job with the "No solution yet" placeholder (design D3). Verify: both checks green on the pull request of this change.
- [ ] 2.2 Verify the negative case: temporarily break a spec on a throwaway branch, `OpenSpec validate` fails; delete the branch. Verify: failed run linked in the pull request.

## 3. Setup and audit scripts

- [x] 3.1 `build/Test-RepositorySetup.ps1`: desired state hashtable (design D1), reads all endpoints, prints `OK`/`DIFF expected=… actual=…`, summary, exit 0/1. Taken over from polarion-mcp, where it was verified against `trosinde/AzDO-mcp`. Verify: `pwsh ./build/Test-RepositorySetup.ps1 -Repository trosinde/AzDO-mcp` → all `OK`, exit 0.
- [x] 3.2 `build/Setup-Repository.ps1`: prerequisite checks (pwsh 7, `gh auth status`, `repo` scope), apply repo settings, security features, Actions settings, ruleset (create or update by name), then call the audit. Supports `-WhatIf`. Verify: `-WhatIf` against `trosinde/ai-guardrail` lists changes and the audit afterwards still shows the old state.
- [x] 3.3 Signing step (design D4) with subject `CN=AI Guardrail Monitor` and `build/signing/AiGuardrail.cer`; `-SkipSigning`, `-SigningOnly`, `-RenewCertificate`. Verify: spec scenarios "First run", "Same result on Linux and Windows", "Secrets never appear in output", "Second run", "Secrets set but public certificate missing".
- [ ] 3.4 Ruleset idempotence: run setup twice. Verify: `gh api repos/trosinde/ai-guardrail/rulesets --jq 'map(select(.name=="main protection"))|length'` returns 1.

## 4. Run and document (owner, with admin rights on the repository)

- [ ] 4.1 Merge this change's pull request (before the ruleset exists, design D5). Verify: `main` contains the files.
- [ ] 4.2 Run `./build/Setup-Repository.ps1 -SkipSigning` against `trosinde/ai-guardrail`. Verify: audit all `OK`, exit 0.
- [ ] 4.3 Run `./build/Setup-Repository.ps1 -SigningOnly`. Verify: `gh secret list -R trosinde/ai-guardrail` shows both secrets; `build/signing/AiGuardrail.cer` created; audit all `OK`.
- [ ] 4.4 Follow-up pull request: commit `build/signing/AiGuardrail.cer`, thumbprint in `SECURITY.md`. Verify: pull request passes both required checks and is merged via admin bypass.
- [ ] 4.5 Direct push to `main` is rejected. Verify: `git push origin HEAD:main` with a test commit fails with "Changes must be made through a pull request".
- [ ] 4.6 `openspec validate --all --strict` passes; archive the change. Verify: command output, change under `openspec/changes/archive/`.
