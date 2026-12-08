# AI Guardrail

A local Windows service with a tray manager that shows which AI model your coding assistant uses, how many tokens each session and OpenSpec skill costs, and in which directories it works. Later it can block access to paths you mark as off-limits. First supported client: GitHub Copilot.

Status: in development – the service receives and stores Copilot hook and OpenTelemetry data; no installer yet. Developer guide: [docs/developer.md](docs/developer.md). Concept: [docs/concept/ai-guardrail-concept.md](docs/concept/ai-guardrail-concept.md) and the UI design in [docs/concept/ui-design/](docs/concept/ui-design/).
