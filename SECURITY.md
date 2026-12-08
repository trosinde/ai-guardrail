# Security policy

Please report vulnerabilities confidentially through
[GitHub Security Advisories](https://github.com/trosinde/ai-guardrail/security/advisories/new)
("Report a vulnerability"). Please do not open a public issue.

Do not copy real tokens, prompt texts, paths or customer data into the report; placeholders are enough.

You will get an answer as soon as the maintainer has reviewed the report.

## Code signing certificate

Releases are signed with a self-signed certificate `CN=AI Guardrail Monitor`. Its public part will be
in [`build/signing/AiGuardrail.cer`](build/signing/AiGuardrail.cer), so IT can allow the application
by certificate instead of by path. Thumbprint and validity are added here once
`build/Setup-Repository.ps1` has created the certificate.
