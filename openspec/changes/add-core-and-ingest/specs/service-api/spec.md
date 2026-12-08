## ADDED Requirements

### Requirement: Named pipe restricted to the current user

The service SHALL offer its API on the named pipe `AiGuardrail-<SID of the signed-in user>` and SHALL
open no network port for it. On Windows the pipe ACL SHALL contain exactly one entry: full control for
the current user's SID, without inherited entries.

#### Scenario: ACL on Windows

- **WHEN** the service creates the pipe on Windows
- **THEN** its access rules list only the current user's SID with allow

### Requirement: Versioned handshake

A client SHALL send `hello` with `apiVersion` first. The service SHALL answer with its API version,
service version and start time, SHALL answer any other request before `hello` with error
`hello_required`, and SHALL answer a different `apiVersion` with `version_mismatch`.

#### Scenario: Old manager

- **WHEN** a client sends `hello` with `apiVersion: 99`
- **THEN** the response carries error `version_mismatch`

### Requirement: Queries and commands of API version 1

The service SHALL answer `status` (versions, start time, intake URLs and listening state, path of the
certificate PEM, counts of sessions, prompts, events and model calls, time of the last event, number
of rejected intake requests), `sessions.list` (`limit`), `events.recent` (`limit`, `afterId`) and
`shutdown` (stops the service gracefully). Unknown methods SHALL get error `unknown_method`.

#### Scenario: Status after start

- **WHEN** the manager asks for `status` after the service started
- **THEN** the intake is reported as listening with its HTTP and HTTPS URLs

### Requirement: Live events

After `subscribe`, the service SHALL send the event `events.stored` with the number of new events each
time events were stored.

#### Scenario: Prompt arrives while the manager is open

- **WHEN** a subscribed client is connected and a hook event is stored
- **THEN** the client receives `events.stored` with count 1
