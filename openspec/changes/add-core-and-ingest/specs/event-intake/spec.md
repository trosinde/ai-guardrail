## ADDED Requirements

### Requirement: Intake listens on loopback only

The service SHALL listen for hook events and OTLP/HTTP only on `127.0.0.1` and `::1`: plain HTTP on
`httpPort` (default 4318) and HTTPS on `httpsPort` (default 4319). It SHALL refuse requests from
non-loopback peers with HTTP 403 and SHALL offer no endpoint that reads data or changes settings.

#### Scenario: Default ports

- **WHEN** the service starts without `settings.json`
- **THEN** it accepts hook and OTLP requests on `http://127.0.0.1:4318` and `https://127.0.0.1:4319`
- **AND** a `GET /status` on either port returns 404

#### Scenario: Port in use

- **WHEN** another process already listens on port 4318
- **THEN** the service exits with code 1 and writes `ai-guardrail: cannot start the intake: …` to stderr

### Requirement: Every intake request carries the intake token

The service SHALL create a random 256-bit token once per data root in `intake-token` and SHALL accept
an intake request only if it presents this token in the header `X-AiGuardrail-Token` or as
`Authorization: Bearer <token>`. Other requests SHALL get HTTP 401 with
`Missing or wrong intake token.` and SHALL be counted as rejected.

#### Scenario: Missing token

- **WHEN** a hook event is posted without the token
- **THEN** the response is 401 and nothing is stored
- **AND** `status` over the pipe reports one more rejected request

#### Scenario: Token as Bearer header

- **WHEN** an OTLP exporter sends `Authorization: Bearer <token>`
- **THEN** the request is accepted

### Requirement: HTTPS with a per-user loopback certificate

The service SHALL create a self-signed certificate `CN=AI Guardrail loopback intake` valid for
`localhost`, `127.0.0.1` and `::1`, store it with its private key in `intake-cert.pfx` and its public
part in `intake-cert.pem` in the data root, reuse it across restarts, and replace it when less than
30 days of validity are left. It SHALL NOT add the certificate to any certificate store.

#### Scenario: Copilot CLI trusts the PEM

- **WHEN** an HTTPS client trusts only `intake-cert.pem` and posts OTLP to `https://127.0.0.1:4319/v1/traces`
- **THEN** the TLS handshake succeeds and the request is accepted

#### Scenario: Renewal

- **WHEN** the service starts and the certificate expires in 10 days
- **THEN** it creates a new certificate and rewrites `intake-cert.pem`

### Requirement: Hook endpoint

The service SHALL accept hook payloads as JSON at `POST /hooks/<client>/<event>` and, for payloads
with `hook_event_name`, at `POST /hooks/<client>`, with an optional query `location` (`windows` or
`wsl:<distribution>`). It SHALL answer accepted events with HTTP 200 and the body `{}`, a payload that
is not a JSON object or has no event name with 400, and a body over 8 MiB with 413.

#### Scenario: Event name from the URL

- **WHEN** Copilot CLI posts a camelCase `preToolUse` payload to `/hooks/copilot-cli/preToolUse?location=windows`
- **THEN** the event is stored with client `copilot-cli`, kind `PreToolUse` and location `windows`

### Requirement: OTLP endpoint

The service SHALL accept OTLP/HTTP export requests at `POST /v1/traces`, `/v1/metrics`, `/v1/logs`
and the same paths below `/otlp/<client>`, encoded as `application/x-protobuf` or `application/json`,
optionally gzip-compressed. It SHALL answer with an empty export response in the request's encoding,
other content types with 415, unknown signals with 404 and undecodable payloads with 400.

#### Scenario: Protobuf over HTTPS with gzip

- **WHEN** an exporter posts a gzip-compressed protobuf trace export to `https://127.0.0.1:4319/otlp/copilot-cli/v1/traces`
- **THEN** the response is 200 with content type `application/x-protobuf` and the spans are stored
