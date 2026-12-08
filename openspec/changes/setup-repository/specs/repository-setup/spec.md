## ADDED Requirements

### Requirement: Repository settings match the template

The setup script SHALL set the repository `trosinde/ai-guardrail` to the same settings as
`trosinde/AzDO-mcp`: visibility public; squash merge only (merge commit, rebase merge and auto-merge
off) with the pull request title and body as commit message; delete branch after merge on; issues on;
wiki, projects and discussions off; sign-off for web commits off.

#### Scenario: Fresh repository is configured

- **WHEN** the owner runs `./build/Setup-Repository.ps1` against a repository with GitHub defaults
- **THEN** `gh api repos/trosinde/ai-guardrail` returns `allow_squash_merge: true`,
  `allow_merge_commit: false`, `allow_rebase_merge: false`, `allow_auto_merge: false`,
  `delete_branch_on_merge: true`, `has_issues: true`, `has_wiki: false`, `has_projects: false`,
  `has_discussions: false`, `web_commit_signoff_required: false`,
  `squash_merge_commit_title: PR_TITLE` and `squash_merge_commit_message: PR_BODY`

### Requirement: Security features are enabled

The setup script SHALL enable Dependabot security updates, secret scanning with push protection and
private vulnerability reporting, and SHALL leave secret scanning validity checks and non-provider
patterns disabled.

#### Scenario: Security features after setup

- **WHEN** the setup script has run
- **THEN** `security_and_analysis` reports `dependabot_security_updates`, `secret_scanning` and
  `secret_scanning_push_protection` as `enabled`, `secret_scanning_validity_checks` and
  `secret_scanning_non_provider_patterns` as `disabled`
- **AND** `GET repos/trosinde/ai-guardrail/private-vulnerability-reporting` returns `enabled: true`

### Requirement: Actions settings match the template

The setup script SHALL set GitHub Actions to: enabled, all actions allowed, SHA pinning not required,
default workflow token permission `read`, workflows not allowed to approve pull requests, and approval
required for fork pull request runs of first-time contributors.

#### Scenario: Actions settings after setup

- **WHEN** the setup script has run
- **THEN** `actions/permissions` returns `enabled: true`, `allowed_actions: all`,
  `sha_pinning_required: false`
- **AND** `actions/permissions/workflow` returns `default_workflow_permissions: read` and
  `can_approve_pull_request_reviews: false`
- **AND** `actions/permissions/fork-pr-contributor-approval` returns
  `approval_policy: first_time_contributors`

### Requirement: Default branch is protected by the ruleset "main protection"

The setup script SHALL create or update exactly one active ruleset named `main protection` that
targets the default branch, forbids deletion and force pushes, and allows only the repository admin
role to bypass it, in bypass mode `pull_request`.

#### Scenario: Ruleset is created once

- **WHEN** the setup script runs twice against the same repository
- **THEN** `GET repos/trosinde/ai-guardrail/rulesets` lists exactly one ruleset named `main protection`
- **AND** its rules and bypass actors equal the desired state

#### Scenario: Direct push to main is rejected

- **WHEN** someone pushes a commit directly to `main` after the setup
- **THEN** GitHub rejects the push because a pull request is required

### Requirement: Ruleset requires reviewed pull requests

The ruleset `main protection` SHALL require a pull request with 1 approval, dismiss stale approvals on
push, require approval of the last push by someone else and extra approval for unattributed changes,
require all review threads to be resolved, and allow squash as the only merge method.

#### Scenario: Pull request rules after setup

- **WHEN** the setup script has run
- **THEN** the `pull_request` rule of `main protection` has `required_approving_review_count: 1`,
  `dismiss_stale_reviews_on_push: true`, `require_last_push_approval: true`,
  `require_extra_approval_for_unattributed_changes: true`, `required_review_thread_resolution: true`
  and `allowed_merge_methods: [squash]`

### Requirement: Ruleset requires green checks

The ruleset `main protection` SHALL require the status checks `Build and test (Windows)` and
`OpenSpec validate` from the GitHub Actions app, with the branch up to date before merging.

#### Scenario: Pull request with a failed check

- **WHEN** a pull request has a failed or missing `Build and test (Windows)` check
- **THEN** GitHub blocks the merge, also for the owner using the bypass via pull request

### Requirement: CI provides the required checks from the start

The workflow `.github/workflows/ci.yml` SHALL contain the jobs `Build and test (Windows)` (on
`windows-latest`) and `OpenSpec validate` (on `ubuntu-latest`), run on push to `main`, on every pull
request and manually, and grant the token only `contents: read`. While the repository contains no
solution file, the build job SHALL log `No solution yet – nothing to build` and succeed.

#### Scenario: Pull request without solution

- **WHEN** a pull request is opened before Change 1 adds `AiGuardrail.sln`
- **THEN** both checks run and report success, and `OpenSpec validate` runs
  `openspec validate --all --strict`

#### Scenario: Pull request with an invalid spec

- **WHEN** a pull request contains a change whose spec fails `openspec validate --all --strict`
- **THEN** the check `OpenSpec validate` fails and the pull request cannot be merged

### Requirement: Own code signing certificate and secrets

The setup script SHALL create a new self-signed code signing certificate `CN=AI Guardrail Monitor`
(RSA 3072, SHA-256, valid 3 years), independent of the AzDO MCP certificate, on any system with
PowerShell 7. It SHALL store its PFX (Base64) and a random
PFX password as repository secrets `SIGNING_PFX_BASE64` and `SIGNING_PFX_PASSWORD` and write the public
part to `build/signing/AiGuardrail.cer`.

#### Scenario: First run creates certificate and secrets

- **WHEN** the owner runs the setup script and the signing secrets are not set
- **THEN** `gh secret list -R trosinde/ai-guardrail` lists `SIGNING_PFX_BASE64` and
  `SIGNING_PFX_PASSWORD`
- **AND** `build/signing/AiGuardrail.cer` contains a certificate with subject
  `CN=AI Guardrail Monitor`, the code signing EKU and a validity of 3 years
- **AND** the PFX from the secret, opened with the password from the secret, holds the private key
  that belongs to `build/signing/AiGuardrail.cer`

#### Scenario: Same result on Linux and Windows

- **WHEN** the setup script runs on Linux
- **THEN** it creates certificate and secrets exactly as on Windows and writes nothing to a
  certificate store

### Requirement: Signing secrets stay secret

The PFX and its password SHALL exist only in memory and reach `gh secret set` via stdin only. The
script SHALL leave no private key on the machine: no certificate store entry, no PFX file and no
password on disk, also when a step fails.

#### Scenario: Secrets never appear in output

- **WHEN** the setup script runs with `-Verbose`
- **THEN** neither the console output, the transcript nor the command lines of child processes
  contain the PFX password or the PFX content
- **AND** no `.pfx` file exists in the repository or the temp folder afterwards

### Requirement: Existing certificate is reused

If both signing secrets are set and `build/signing/AiGuardrail.cer` exists and is still valid, the
setup script SHALL change nothing, unless the owner passes `-RenewCertificate`.

#### Scenario: Second run keeps the certificate

- **WHEN** the setup script runs again without `-RenewCertificate`
- **THEN** no new certificate is created, the secrets and `build/signing/AiGuardrail.cer` are
  unchanged, and the script prints `Signing certificate: reused <thumbprint>`

#### Scenario: Secrets set but public certificate missing

- **WHEN** both secrets are set but `build/signing/AiGuardrail.cer` is missing
- **THEN** the script stops the signing step with
  `Signing secrets exist but build/signing/AiGuardrail.cer is missing – pass -RenewCertificate`
  and exits with code 1, because the public part cannot be derived without the private key

### Requirement: Setup reports deviations

After applying the desired state, the setup script SHALL read every setting back with `gh api` and
print one line per checked setting with `OK` or `DIFF expected=<value> actual=<value>`, followed by a
summary. The exit code SHALL be 0 when everything matches and 1 when any setting deviates.
`./build/Test-RepositorySetup.ps1` SHALL perform the same check read-only.

#### Scenario: Audit of a configured repository

- **WHEN** the owner runs `./build/Test-RepositorySetup.ps1` after a successful setup
- **THEN** every line reads `OK` and the exit code is 0

#### Scenario: Audit detects a manual change

- **WHEN** someone enables merge commits in the GitHub UI and the audit runs
- **THEN** the line for `allow_merge_commit` reads `DIFF expected=false actual=true` and the exit
  code is 1

#### Scenario: Dry run changes nothing

- **WHEN** the owner runs `./build/Setup-Repository.ps1 -WhatIf`
- **THEN** the script prints what it would change and sends no write request to GitHub
