# Observability and block enforcement

The API publishes its own meter and activity source, both named `CircleShift`
(`CircleShift.Infrastructure.Observability.CircleShiftTelemetry`). Nothing is
exported unless a listener subscribes, for example an OpenTelemetry collector or
`dotnet-counters monitor --counters CircleShift`.

Tags and log values carry ids, fixed codes and outcomes only. Message text,
display names and report notes never appear in logs, metrics or spans.

## Metrics

| Instrument | Unit | Tags | Meaning |
|---|---|---|---|
| `circleshift.block.refusals` | `{refusal}` | `surface` | An action between two members refused because one blocked the other |
| `circleshift.messages.stored` | `{message}` | none | Conversation messages stored for the first time (replays of a delivery id are not counted) |
| `circleshift.messages.refused` | `{message}` | `code` | Message sends refused, by error code (`conversation.unavailable`, `conversation.closed`, …) |

A rising `circleshift.block.refusals` rate on one surface usually means one member
keeps trying to reach someone who blocked them. It is worth a look by a moderator,
not an automatic action.

## Traces

`conversation.send` spans one message send (REST or hub). Tags:
`circleshift.conversation_id`, `circleshift.message.sequence`,
`circleshift.message.replayed`. A refused send ends with status `Error` and the
error code as its description.

## Where a block stops things

A block works both ways and never says who blocked whom: both members get the same
answer.

| Surface (`surface` tag) | Action | Answer |
|---|---|---|
| `exchange.accept` | Accepting a pending invitation | 409 `exchange.unavailable` |
| `exchange.slots` | Slot suggestions for an exchange (they come from both members' private weekly windows) | 409 `exchange.unavailable` |
| `session.book` | Booking a session | 409 `exchange.unavailable` |
| `conversation.open` | Opening the conversation of an agreed exchange | 409 `conversation.unavailable` |
| `conversation.send` | Sending a message | 409 `conversation.unavailable` |
| — | Board, matches, directory, profiles, new invitations, circles of a blocked organizer | Hidden (404 / not listed) |

Still allowed after a block: reading past messages and exchanges, cancelling or
declining, and confirming completion of a session that took place (so credits
settle). Lifting the block restores every action.
`Api/BlockAuditTests.cs` walks every row in both directions.

Each refusal also writes one information log line,
`Block refused <surface> on <exchange or conversation id>`.
