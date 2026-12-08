## ADDED Requirements

### Requirement: SQLite store in the user profile

The service SHALL store events in `%LOCALAPPDATA%\AiGuardrailData\ai-guardrail.db` (data root
overridable with `AIGUARDRAIL_DATA`) in the tables `session`, `prompt`, `event` and `token_usage`.
It SHALL refuse to open a database whose schema version is newer than it supports.

#### Scenario: Session from hooks and spans

- **WHEN** the hooks sessionStart, userPromptSubmitted and sessionEnd and two `chat` spans of the same
  session arrive
- **THEN** `sessions.list` returns one session with start and end time, start source, end reason,
  working directory, prompt count and the summed input and output tokens of the two spans

#### Scenario: Span delivered twice

- **WHEN** an exporter resends a batch with a span that is already stored
- **THEN** the span is stored once and its tokens count once

### Requirement: Prompt texts only in the database

Prompt texts SHALL be stored only in the table `prompt`. They SHALL NOT appear in other tables, in the
file log or in pipe responses other than those that explicitly list prompts. The intake token SHALL
never be logged.

#### Scenario: File log after a prompt

- **WHEN** a `userPromptSubmitted` event has been received
- **THEN** no file in the logs folder contains the prompt text or the intake token

### Requirement: Retention

The service SHALL delete prompts, events, token rows and sessions older than `retentionDays`
(default 30) at start and every 6 hours, and log files older than 30 days.

#### Scenario: Old prompt

- **WHEN** a prompt is older than 30 days and the retention runs
- **THEN** the prompt, its events and its session are deleted and newer data is kept
