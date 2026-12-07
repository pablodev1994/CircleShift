# Skill exchange lifecycle

This document describes how an exchange moves from an invitation to settled time credits. The API owns every transition; the Angular app and SignalR only display the state stored in PostgreSQL.

## Happy path

1. Laura publishes an **offer** ("React mentoring, 45 min") and a **request** ("portrait photography").
2. Tomás finds Laura through search or a match suggestion and sends an **invitation** linked to her post.
3. Laura **accepts**. Both propose time slots inside their weekly availability.
4. One proposed slot is **confirmed** as a session. A member can never hold two confirmed sessions that overlap.
5. After the session, **both** participants confirm completion.
6. The ledger **settles** the session once: the provider earns the minutes, the recipient spends them.

## Exchange states

```mermaid
stateDiagram-v2
  [*] --> proposed: invite
  proposed --> accepted: recipient accepts
  proposed --> declined: recipient declines
  proposed --> expired: no answer in 7 days
  proposed --> cancelled: requester cancels
  accepted --> scheduled: slot confirmed
  accepted --> cancelled: either cancels
  scheduled --> completed_pending_verification: first completion confirmation
  scheduled --> cancelled: either cancels before start
  completed_pending_verification --> settled: second confirmation
  completed_pending_verification --> disputed: participant disputes
  disputed --> settled: moderator resolves (credit)
  disputed --> cancelled: moderator resolves (no credit)
  declined --> [*]
  expired --> [*]
  cancelled --> [*]
  settled --> [*]
```

- `declined`, `expired`, `cancelled` and `settled` are terminal.
- `disputed` keeps credits **unsettled** until a human moderator resolves it.
- Every transition carries the exchange's `revision`; a stale revision returns `409 Conflict`.
- An invitation is rejected if either member has blocked the other.

## Time-credit settlement

For a session of `d` minutes between provider `P` and recipient `R`, settlement posts one balanced journal:

| Account | Delta |
|---|---|
| `P` | `+d` |
| `R` | `−d` |

- The sum of deltas in every journal is `0`.
- A session can be settled only once: `credit_journals` has a unique `session_id`, and each journal has each posting type (`spend`, `earn`) once. Settlement happens inside the confirming transaction (both members and the session row locked); a repeated confirmation or a rerun of the `settle-sessions` recovery job finds the journal and posts nothing.
- The database checks every journal when the transaction commits (a deferred constraint trigger): at least two entries adding up to zero, a settlement moving exactly the completed session's minutes from the learner (`spend`) to the provider (`earn`), and a bootstrap grant crediting its grantee from the community pool (`issue`, the only entry without a member). Journals and entries are never updated or deleted.
- A recipient's balance cannot go below zero. New members get an explicit `bootstrap_grant` journal (labelled in the wallet history), never a hidden starting balance.
- Worked example, wallet fields and audit queries: [time credits](../wallet/credits-and-settlement.md).

## What the API implements so far

`proposed`, `accepted`, `scheduled`, `completed`, `declined`, `expired` and
`cancelled` exist today (`/api/v1/exchanges`, `/api/v1/sessions` and
`/api/v1/wallet`, see the [API README](../../services/api/README.md)). The
first completion confirmation leaves the exchange `scheduled` (the session
shows who has confirmed); the second completes it and settles the credits in
the same transaction, so `completed` already means settled. Disputes follow in
a later step.

| Step | Who | From | To |
|---|---|---|---|
| Invite | any member with a visible profile, on someone else's published post | — | `proposed` |
| Accept | the post author (recipient) | `proposed` | `accepted` |
| Decline (optional reason) | the recipient | `proposed` | `declined` |
| Withdraw (optional reason) | the requester | `proposed` | `cancelled` |
| Schedule (a slot inside both weeks, nobody double-booked) | either participant | `accepted` | `scheduled` |
| Cancel (optional reason) | either participant | `accepted` | `cancelled` |
| Cancel before the session starts (releases both bookings) | either participant | `scheduled` | `cancelled` |
| Confirm completion after the end (the second one settles the credits) | each participant once | `scheduled` | `completed` |
| Expire | nobody — 7 days after the invitation | `proposed` | `expired` |

Every step writes one row to `exchange_events` with the actor (none for
expiry), the from/to status, the reason and the exchange version it produced.
The provider (who teaches) is fixed at invitation time: the author of an offer,
or the requester answering a request. The session length is copied from the
post, so later post edits do not change an exchange.

## Times and time zones

- Weekly availability is stored as local times plus an IANA zone (for example `America/Bogota`, `Europe/Madrid`): a weekday and start/end minutes after local midnight, in 15-minute steps, inside one day (`24:00` ends at midnight).
- Confirmed sessions are stored in UTC and shown in each participant's own zone.
- Slots that do not exist or are ambiguous because of a daylight-saving change are rejected or flagged; the system never guesses.

### Turning weekly windows into real time

For each date in the requested range, each window's local start and end are
converted with the zone's own rules (never a fixed offset):

| Case | Example (Europe/Madrid) | Rule |
|---|---|---|
| Ordinary day | Mon 18:00–20:00 in December = 17:00–19:00 UTC | Offset of that date |
| Edge inside a spring-forward gap | Sun 29 Mar 2026, window 02:30–04:30 | The start moves to the jump (03:00 CEST = 01:00 UTC); only 90 real minutes remain |
| Edge inside a fall-back repeat | Sun 25 Oct 2026, window 02:00–03:00 | Start = first 02:00 (00:00 UTC), end = 03:00 CET (02:00 UTC): every moment whose wall clock is inside the window |
| Window across a change | Sun 29 Mar 2026, 00:00–06:00 | Wall-clock times kept; five real hours |

Every interval touched by one of the last three cases carries
`clockChange: true`, and so does every slot suggested inside it, so the app can
warn both members.

### Slot suggestions

Both members' windows are expanded over the next `days` (from 12 hours from
now), intersected, and cut into slots of the exchange's session length starting
on UTC quarter hours (which are quarter hours in every IANA zone, including
half-hour zones such as `Asia/Kolkata`). At most three slots are taken from each
shared stretch so the suggestions spread over several days. Suggestions are
tentative: nothing is booked, and the other member's windows are never shown.
