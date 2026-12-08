# Proposal: setup-repository

## Why

The repository `trosinde/ai-guardrail` holds only the concept and the UI design. Before Change 1
(`add-core-and-ingest`) can start, the repository needs the same protection, CI gate, contribution
rules and signing secret as `trosinde/AzDO-mcp`, so that every later change lands through a reviewed,
green pull request. The setup must be repeatable and must prove its result, not rely on clicks in the
GitHub UI.

## What Changes

- New script `build/Setup-Repository.ps1` (PowerShell 7, uses `gh` with the owner's login): applies
  repository settings, security features, Actions settings and the ruleset `main protection` exactly
  as in `trosinde/AzDO-mcp`; creates the code signing certificate and the two signing secrets; reads
  every setting back with `gh api` and reports deviations. Idempotent and safe to run again.
- New script `build/Test-RepositorySetup.ps1` (called by the setup script, also runnable alone):
  read-only audit of the target repository against the desired state; exit code 1 on any deviation.
- Repository files taken over from AzDO-mcp and adapted to AI Guardrail (via `trosinde/polarion-mcp`, which already adapted them): `LICENSE` (MIT),
  `CLAUDE.md`, `CONTRIBUTING.md`, `SECURITY.md`, `.github/pull_request_template.md`,
  `.github/dependabot.yml`, `.gitignore`, `global.json`, `Directory.Build.props`,
  `Directory.Packages.props` (no packages yet), `dotnet-tools.json`.
- OpenSpec tooling: `openspec/config.yaml`, `.claude/skills/openspec-*`, `.claude/commands/opsx/*`.
- `.github/workflows/ci.yml` with the two required checks `Build and test (Windows)` and
  `OpenSpec validate`. Until Change 1 adds the solution, the build job reports "no solution yet" and
  succeeds, so the ruleset can require it from the start.
- Public part of the new certificate `build/signing/AiGuardrail.cer`; its thumbprint in `SECURITY.md`.
- Not in this change: `integration.yml`, `release.yml`, `signing-test.yml`, `screenshots.yml`,
  `build/Build-Release.ps1`, `build/Test-ReleaseSignatures.ps1`. They follow with the changes that
  give them something to build (4, 5, 6).

## Capabilities

### New Capabilities

- `repository-setup`: desired state of the GitHub repository (settings, security features, Actions
  settings, ruleset, signing secrets) and the repeatable script that applies and audits it.

### Modified Capabilities

None.

## Impact

- GitHub repository `trosinde/ai-guardrail`: settings and ruleset change; after the run, `main` only
  accepts squash-merged pull requests with green checks.
- Two new repository secrets `SIGNING_PFX_BASE64`, `SIGNING_PFX_PASSWORD`.
- A new certificate `CN=AI Guardrail Monitor`; its private key exists only in the repository secrets.
- No product code, no NuGet packages.
