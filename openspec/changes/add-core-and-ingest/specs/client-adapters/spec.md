## ADDED Requirements

### Requirement: Common event format

Every client adapter SHALL map its payloads to one internal event with: client, location, source
(hook or OTel), kind, raw event name, session id, timestamp, working directory, prompt text, start
source, end reason, tool name, paths, model, input, output, cache-read and cache-write tokens, skill,
error, agent id, trace and span id. Fields a client does not supply SHALL stay empty.

#### Scenario: Field not supplied

- **WHEN** a hook payload has no `cwd`
- **THEN** the event is stored with an empty working directory and is not rejected

### Requirement: Copilot hook payloads in both formats

The Copilot adapter SHALL accept the camelCase format (`sessionId`, Unix timestamp in milliseconds) and
the snake_case format (`hook_event_name`, `session_id`, ISO 8601 timestamp) for every documented hook
event, including the PascalCase aliases `UserPromptSubmit` and `Stop`.

#### Scenario: Same event in both formats

- **WHEN** a `sessionStart` payload in camelCase and a `SessionStart` payload in snake_case arrive
- **THEN** both are stored with kind `SessionStart`, their session id and their start source

### Requirement: Unknown hook events and missing timestamps are tolerated

The Copilot adapter SHALL store an unknown event name as kind `Other` with its raw name, and SHALL use
the receive time when a payload has no readable timestamp.

#### Scenario: New event in a later Copilot version

- **WHEN** a payload arrives at `/hooks/copilot-cli/futureEvent`
- **THEN** it is stored with kind `Other` and raw name `futureEvent`

### Requirement: Only paths are kept from tool arguments

For tool events the adapter SHALL keep only file system paths found under path-like argument keys
(`path`, `paths`, `file_path`, `filePath`, `uri`, `directory`, keys ending in `path`, …), resolve
relative paths against the working directory and turn `file://` URIs into paths. It SHALL NOT keep
other argument values such as file contents, command lines or URLs. Arguments may be a JSON object or a
JSON string.

#### Scenario: Edit tool

- **WHEN** a `postToolUse` event for `edit` carries `path`, `old_str` and `new_str`
- **THEN** the stored event holds the absolute path and none of the text values

### Requirement: Model calls from Copilot chat spans

The Copilot adapter SHALL map each `chat` span to a model call with the model from
`gen_ai.response.model`, else `gen_ai.request.model`, else the span name, and the tokens from
`gen_ai.usage.input_tokens`, `output_tokens`, `cache_read.input_tokens` and `cache_write.input_tokens`.

#### Scenario: Tokens are counted once

- **WHEN** a trace holds an `invoke_agent` span with totals and two `chat` spans
- **THEN** only the two `chat` spans count as model calls with tokens

### Requirement: Agent, tool and skill spans

The Copilot adapter SHALL map `invoke_agent` spans to agent invocations and `execute_tool` spans to
tool executions with the skill from `gen_ai.skill.name` (fallback `github.copilot.skill.name`), and
SHALL ignore all other spans.

#### Scenario: OpenSpec skill

- **WHEN** a span `execute_tool skill openspec-apply-change` carries `gen_ai.skill.name`
- **THEN** a tool execution with skill `openspec-apply-change` is stored

### Requirement: Session and client of OTel spans

The session id of a span SHALL come from `gen_ai.conversation.id`, else `session.id` on the span or
the resource. The client SHALL come from the intake URL, else from `service.name`
(`github-copilot` → `copilot-cli`, `copilot-chat` → `vscode`).

#### Scenario: Client from service.name

- **WHEN** spans with `service.name` `copilot-chat` arrive at `/v1/traces`
- **THEN** they are stored with client `vscode`
