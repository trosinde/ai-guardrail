# Design: setup-repository

## Context

The concept (`docs/concept/ai-guardrail-concept.md`, section "Handover to Claude Code and repo
setup") asks for a repository equivalent to `trosinde/AzDO-mcp`. The desired values below were read
from `trosinde/AzDO-mcp` with the GitHub API on 2026-12-08 for `trosinde/polarion-mcp`, including the
Actions settings that the concept could not read; this change takes them over unchanged from there.

## Goals / Non-Goals

**Goals**
- One idempotent script that brings `trosinde/ai-guardrail` to the desired state and proves it.
- A read-only audit that can run at any time and detects drift.
- CI with the required checks before any product code exists, so the ruleset is active from day one.

**Non-Goals**
- No product code, no solution, no NuGet packages (Change 1).
- No release, integration, signing-test or screenshot workflows (Changes 4–6).
- No generic tool for other repositories; the target and the desired state are fixed for this repo.

## Decisions

### D1 – Desired state lives in the script, not read from the template at runtime

The script holds the desired values as one PowerShell hashtable (`$Desired`). It does not copy them
live from `trosinde/AzDO-mcp`.
*Why:* the state is reviewable in the pull request, the audit has a fixed reference, and a later change
in AzDO-mcp does not silently change this repository. *Alternative:* live copy – rejected, the result
would depend on the day of the run.

| Area | Endpoint | Desired values |
|---|---|---|
| Repo | `PATCH repos/{r}` | squash only, `PR_TITLE`/`PR_BODY`, delete branch on merge, issues on, wiki/projects/discussions off, no web sign-off, auto-merge off |
| Security | `PATCH repos/{r}` (`security_and_analysis`), `PUT …/private-vulnerability-reporting` | Dependabot security updates, secret scanning, push protection on; validity checks, non-provider patterns off; PVR on |
| Dependabot alerts | `PUT repos/{r}/vulnerability-alerts` | on (prerequisite for security updates) |
| Actions | `PUT …/actions/permissions`, `…/workflow`, `…/fork-pr-contributor-approval` | enabled, all actions, no SHA pinning; token `read`, no PR approval; `first_time_contributors` |
| Ruleset | `POST`/`PUT repos/{r}/rulesets[/{id}]` | as in the spec; found by name `main protection`, updated in place |

### D2 – Status checks are bound to the GitHub Actions app

Required checks carry `integration_id: 15368` (GitHub Actions), as in AzDO-mcp, so a check with the
same name from another app cannot satisfy the rule.

### D3 – CI placeholder until Change 1

`ci.yml` already has the final job names. The Windows job checks for `AiGuardrail.sln`; without it the
job prints `No solution yet – nothing to build` and ends successfully. Change 1 replaces the
placeholder with restore, build and test. *Alternative:* add the required checks only in Change 1 –
rejected, Change 1 would then be merged without the gate.

### D4 – Signing certificate in memory, on every system

The certificate is built with `System.Security.Cryptography.X509Certificates.CertificateRequest`
(RSA 3072, SHA-256, EKU code signing `1.3.6.1.5.5.7.3.3`, key usage digital signature, 3 years) and
exported with `X509Certificate2.Export(Pkcs12, password)` into a byte array. This works the same in
PowerShell 7 on Windows, Linux and macOS; no `New-SelfSignedCertificate`, no certificate store, no
temp file. The password comes from `RandomNumberGenerator` (32 bytes, Base64). PFX (Base64) and
password go to `gh secret set` via stdin; variables are cleared in a `finally` block. Only the public
part is written, as DER, to `build/signing/AiGuardrail.cer`.
*Deviation from the concept:* the concept names `New-SelfSignedCertificate` in `Cert:\CurrentUser\My`
and keeps the certificate in the owner's store for local signed builds. This change follows the owner's
later decision for `trosinde/polarion-mcp` (2026-12-08) instead: no local copy of the private key.
Releases are signed by CI from the secrets; a local signed build is not needed. A lost secret means
`-RenewCertificate`. *Why:* the script then runs on Linux, macOS and Windows alike, and no private key
stays on a workstation.

### D5 – Ordering and the first pull request

The ruleset requires an approval by someone other than the last pusher; the owner is the only
maintainer and uses the admin bypass in mode `pull_request` (merge via pull request, never a direct
push). Order:

1. This change is opened as pull request and merged while no ruleset exists yet.
2. `./build/Setup-Repository.ps1` runs on any system with PowerShell 7 and `gh` (all steps, or
   `-SkipSigning` first and `-SigningOnly` later).
3. `build/signing/AiGuardrail.cer` and its thumbprint in `SECURITY.md` go into a small follow-up pull
   request (they exist only after step 2).

### D6 – Script parameters

`-Repository` (default `trosinde/ai-guardrail`), `-WhatIf`, `-SkipSigning`, `-SigningOnly`,
`-RenewCertificate`. Requires PowerShell 7 and an authenticated `gh` with the `repo` scope; it checks
both at the start and stops with a clear message otherwise.

## Risks / Trade-offs

- **Required checks before they ever ran:** GitHub accepts the ruleset; the first pull request after
  setup shows the checks as expected until CI reports. → CI runs on every pull request, so this
  resolves itself.
- **Owner locks himself out:** a wrong ruleset could block merges. → Admin bypass in mode
  `pull_request` is part of the desired state, and the audit verifies it.
- **Fork PR approval endpoint is new and may change:** → the audit reports it as `DIFF` instead of
  failing the whole script, and the script prints the UI path to set it manually.

## Open Questions

None.
