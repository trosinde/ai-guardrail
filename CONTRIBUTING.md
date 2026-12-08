# Contributing

Thanks for your interest! This project has a single maintainer (@trosinde).
Contributions are welcome as pull requests. Only the maintainer can push to `main` and merge.

By contributing you agree that your contribution is licensed under the project's [MIT license](LICENSE).

## How to

1. Fork the repository and create a branch from `main`.
2. Make your change and add or adjust tests for it. If behaviour changes, read and update the spec under
   `openspec/` first.
3. Run the tests locally (.NET SDK as in `global.json`; the core tests also run on Linux):
   `dotnet run --project tests/AiGuardrail.Tests -c Release`
   No real Copilot is needed: tests replay recorded hook and OpenTelemetry events.
4. Check the specs: `openspec validate --all --strict`
5. Open a pull request against `main`.

No real tokens, prompt texts, user names, paths or customer data in code, tests, docs or commits. Use
placeholders such as `C:\Users\max.muster\src\proj-x` and "Max Muster".

## What happens next

- CI runs automatically for your pull request. For brand-new GitHub accounts the maintainer has to
  approve the first run.
- The pull request is **reviewed only once all required checks are green**
  (`Build and test (Windows)` and `OpenSpec validate`). If a check fails, fix it with another push to
  the same branch.
- If `main` has moved on, your branch must be updated before merging ("Update branch" or rebase).
  Keep "Allow edits by maintainers" enabled so the maintainer can do this.
- The maintainer decides whether and when to merge. Pull requests are squash-merged.

## Reporting vulnerabilities

Please do not open public issues for vulnerabilities. See [SECURITY.md](SECURITY.md).
