# Real-time messaging: delivery guarantees

Members of an agreed exchange (accepted, scheduled or completed) share one
conversation. Messages travel over SignalR at `/hubs/conversations`, with the
REST API under `/api/v1/conversations` as the fallback and the catch-up path.
This page says what the system promises, what it does not, and what a client
has to do so that nothing is lost or shown twice.

## Promises

| # | Guarantee | How |
|---|---|---|
| G1 | **A message is stored before anyone is told about it.** A notice never announces a message that a rollback could undo. | `ConversationService.SendAsync` commits the message, then notifies. |
| G2 | **Sending is idempotent per delivery id.** Retrying with the same `clientMessageId` and the same text returns the stored message (`replayed: true`, REST 200) and stores nothing new. The same id with other text is refused (409 `message.delivery_id_reused`). | Unique index on (conversation, sender, client message id). |
| G3 | **Sequence numbers are gap-free and ordered per conversation** (1, 2, 3, …). | Senders of one conversation are serialized with `SELECT … FOR UPDATE` on the conversation row; unique (conversation, sequence). |
| G4 | **Stored messages are never changed or deleted.** | Append-only trigger on `messages`. |
| G5 | **Every stored message is announced at least once** while its outbox notice is pending, even if the API process stopped between commit and notice. | A `message_outbox` row is written in the same transaction; the sending request settles it, otherwise `MessageOutboxRelay` picks it up after `RelayAfterSeconds`. |
| G6 | **History is the source of truth.** A client that missed notices (offline, reconnect, lost or abandoned notice) gets every message back with `GET …/messages?after=<last sequence>`. | Cursor history by sequence number. |
| G7 | **Only seated members receive anything.** Joining, sending and history check the seat in the database on every call; blocked pairs can't send. | `ConversationHub` and REST call `ConversationService`, which loads the seat each time. |

## What is not promised

- **Exactly-once notices.** A notice can arrive twice: the sending request and
  the relay can both announce the same message (the relay's lease and the
  concurrency token keep this rare, not impossible), and a replayed send
  announces again on purpose. Clients dedupe by message `id`.
- **Notices to connections that are not joined.** `MessageCreated` goes to the
  conversation's SignalR group. After a reconnect the server has forgotten the
  connection's groups, so the client joins again.
- **Order across conversations,** or between `MessageCreated` and the
  `ConversationUpdated` inbox notice.
- **Delivery to a closed tab or an offline device.** There are no push
  notifications yet; history covers it on the next visit.
- **Notices forever.** After `OutboxMaxAttempts` failed relay attempts a notice
  is given up. The message itself stays stored and appears through history (G6).
- **Several API instances.** Groups live in the memory of one API process and
  there is no SignalR backplane yet, so staging runs exactly one API instance
  (see [staging](../operations/staging.md)).

## Hub contract

Client → server methods (each re-checks the seat; refusals are
`HubException`s whose message reads `<code>: <text>`):

<!-- hub-methods:start -->
| Method | Arguments | Returns | Notes |
|---|---|---|---|
| JoinConversation | conversationId | the conversation (incl. `lastSequence`) | Subscribes the connection to `MessageCreated`. Unknown or not yours → `conversation.not_found`. |
| LeaveConversation | conversationId | nothing | Stops `MessageCreated` for that conversation. |
| SendMessage | conversationId, clientMessageId, body | `{ message, replayed }` | Same rules as `POST …/messages` (G2). |
<!-- hub-methods:end -->

Server → client events:

<!-- hub-events:start -->
| Event | Sent to | Payload | Notes |
|---|---|---|---|
| MessageCreated | connections joined to the conversation | the stored message (`id`, `sequence`, `senderId`, `clientMessageId`, `body`, `createdAt`) | May repeat; dedupe by `id`. |
| ConversationUpdated | every member's own connections, joined or not | `conversationId`, `lastSequence`, `senderId`, `at` | No message text; for inbox badges. |
<!-- hub-events:end -->

## Client contract

The Angular thread (`features/messaging/conversation-thread.ts`) follows these
rules, and any other client must too:

1. **One delivery id per message, created before the first attempt** and reused
   for every retry (Retry button, reconnect, HTTP fallback). Never reuse it for
   other text.
2. **Show a message once per `id`.** Replace the pending entry whose
   `clientMessageId` matches; drop repeated notices.
3. **Catch up from the last hole-free sequence.** On join, on every reconnect,
   and whenever a notice skips a sequence number, load
   `GET …/messages?after=<n>` until `hasMore` is false.
4. **Join again after a reconnect** (groups are per connection).
5. **Fall back to HTTP** when the hub is down: `POST …/messages` with the same
   delivery id has the same guarantees.
6. **Refusals with a code are final** (`message.body_invalid`,
   `conversation.closed`, `conversation.unavailable`,
   `message.delivery_id_reused`, `conversation.not_found`); network failures
   and `message.busy` can be retried with the same id.

## Sequences

Normal send — the request delivers its own notice and settles the outbox row:

```mermaid
sequenceDiagram
  participant A as Ana (browser)
  participant H as API (hub)
  participant DB as PostgreSQL
  participant B as Ben (browser)
  A->>H: SendMessage(conv, d1, "Hi")
  H->>DB: BEGIN; lock conversation; insert message #7 + outbox row; COMMIT
  H-->>B: MessageCreated #7
  H->>DB: outbox row → delivered
  H-->>A: { message #7, replayed: false }
```

Lost acknowledgement and a process crash — the retry replays and the relay
covers the notice:

```mermaid
sequenceDiagram
  participant A as Ana (browser)
  participant H as API
  participant DB as PostgreSQL
  participant R as Outbox relay
  A->>H: SendMessage(conv, d2, "Thursday?")
  H->>DB: commit message #8 + outbox row
  Note over H: process stops before the notice
  A->>H: (reconnected) SendMessage(conv, d2, "Thursday?")
  H->>DB: (conversation, Ana, d2) exists → stored #8
  H-->>A: { message #8, replayed: true } (and announced again)
  R->>DB: claim due pending rows (FOR UPDATE SKIP LOCKED, lease)
  R-->>A: MessageCreated #8 (repeat, deduped by id)
  R->>DB: outbox row → delivered
```

## Settings

`Messaging` configuration section (environment variables `Messaging__<Name>`):

<!-- messaging-settings:start -->
| Setting | Default | Meaning |
|---|---|---|
| OutboxIntervalSeconds | 2 | Seconds between background relay rounds; 0 turns the relay off (tests, CLI runs). |
| RelayAfterSeconds | 5 | Head start for the sending request's own notice before the relay may announce a message. |
| OutboxBatchSize | 50 | Notices claimed per relay round. |
| OutboxLeaseSeconds | 30 | How long a claimed notice is hidden from other relays. |
| OutboxMaxAttempts | 8 | Relay attempts before a notice is given up (the message stays in history). |
<!-- messaging-settings:end -->

Failed relay attempts back off 2 s, 4 s, 8 s, … up to 5 minutes. The
`relay-messages` command (`dotnet CircleShift.Api.dll relay-messages`) runs the
relay once by hand and exits 2 while notices remain to retry or were given up.

## Limits

- Message body: 1–2,000 characters, no control characters.
- History page: up to 100 messages (`limit`), oldest first.
- Hub messages from clients: 16 KiB (`MaximumReceiveMessageSize`).

## How this is tested

- `Api/ConversationEndpointTests.cs`: REST and hub (SignalR client over long
  polling through `MessagingApiFactory`) — outsiders and unauthorized joins,
  replayed and reused delivery ids, closed exchanges, blocked pairs, notices
  only after commit.
- `Api/ConversationEndpointTests.History.cs`: cursor history, read positions,
  the outbox relay (settled notices, failed ones relayed later, backoff and
  giving up), concurrent hub retries with one delivery id, and
  catch-up after a reconnect.
- `Docs/RealtimeDocTests.cs`: the tables on this page match the hub, the
  client interface and `MessagingOptions`.
