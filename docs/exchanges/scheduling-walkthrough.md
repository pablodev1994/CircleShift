# Scheduling walkthrough

How two members get from a post on the board to an agreed exchange, what each
of them sees on the way, and how times are converted between their zones. The
rules behind it (states, expiry, how weekly windows become real time) are in
[the exchange lifecycle](../domain/exchange-lifecycle.md).

## The steps

| Step | Who | Where | What happens |
|---|---|---|---|
| 1. Weekly availability | Both | `/availability` | Each member lists the times they can usually meet, on their own clock, plus their IANA zone. Nobody else ever sees this list. |
| 2. Invite | Requester | `/board`, "Ask for a session" (offers) or "Offer to help" (requests) | An optional message (≤ 500 characters). The invitation is open for 7 days. |
| 3. Look at times | Both | `/exchanges/:id` | Suggested slots where both weeks overlap in the next 14 days, at least 12 hours ahead, each shown in the viewer's own time first, then the other member's, then UTC. |
| 4. Answer | Recipient | `/exchanges/:id` | Accept, or decline with an optional reason. Without an answer the invitation expires. |
| 5. Change of plans | Requester before an answer, either member after acceptance | `/exchanges/:id` | Withdraw the invitation, or cancel the accepted exchange, with an optional reason. |
| 6. History | Both | `/exchanges/:id` | Every step with who took it, when, and the reason if one was given. |

`/exchanges` lists the invitations a member received or sent, filtered by status;
the filters live in the URL.

Nothing is booked yet: the suggestions only help the two members agree on a
time. Session confirmation and time credits come with the wallet.

## When something goes wrong

The page always tells the member what happened in words and, when the exchange
moved on, reloads it so the buttons match the new state.

| API answer | When | What the member sees |
|---|---|---|
| 409 `exchange.already_open` | A second invitation for the same post while one is open | "You already have an open invitation for this post", with a link to sent exchanges |
| 409 `exchange.stale_version` | The page was older than the exchange (another tab, or the other member answered) | "This exchange changed in another tab or by the other member"; the page reloads |
| 409 `exchange.invalid_transition` / `exchange.expired` | The step no longer applies | The API's reason; the page reloads |
| 409 `exchange.profile_hidden` | The requester's profile is hidden | The reason plus where to change visibility |
| 409 `exchange.limit_reached` | 20 open invitations already | The reason plus a hint to withdraw one |
| 409 `exchange.unavailable` | One member blocked the other after the invitation | "This exchange can no longer go ahead between the two of you" |
| 404 | Not a participant, or no such exchange | The same "Exchange not found" page either way |

The availability editor checks the week before saving (quarter hours, end after
start on the same day, no overlap on one day, at most 28 windows, a zone from
the list) and shows each problem next to its window; the API checks again.

## How times are shown

- The API returns every slot in UTC and, for each participant, as the same
  moment with that member's UTC offset (`2027-03-27T15:00:00+01:00`). The app
  reads the wall clock straight from those strings, so the times do not depend
  on the zone of the browser that shows them.
- Timestamps such as "answer by" are shown in the viewer's browser zone, with
  its abbreviation.
- A slot whose window was touched by a clock change (a gap, a repeated hour, or
  a window across the change) is marked "Clock change nearby: check this time".

## Conversion examples with the demo members

The seed (`dotnet run -- seed --demo-members`) gives four demo members a weekly
availability:

| Member | Zone | Windows (own clock) |
|---|---|---|
| Laura M. | America/Bogota (UTC−5 all year) | Mon, Wed, Fri 06:30–08:30; Sat 09:00–12:00 |
| Tomás R. | Europe/Madrid (UTC+1 in winter, UTC+2 in summer) | Mon, Wed, Fri 13:00–15:00; Sat 15:00–18:00 |
| Marisol V. | America/Mexico_City (UTC−6 all year since 2022) | Tue, Thu 18:00–20:00 |
| Jonas W. | Europe/Berlin (UTC+1 / UTC+2) | Sun 10:00–13:00 and 14:00–17:00 |

A member who already has a week keeps it; the seed only fills empty ones.

### Laura invites Tomás in winter (December 2026)

| | Laura (Bogotá) | UTC | Tomás (Madrid) |
|---|---|---|---|
| Laura's Monday window | 06:30–08:30 | 11:30–13:30 | 12:30–14:30 |
| Tomás's Monday window | 07:00–09:00 | 12:00–14:00 | 13:00–15:00 |
| **Shared** | **07:00–08:30** | **12:00–13:30** | **13:00–14:30** |
| Saturday, both windows | 09:00–12:00 | 14:00–17:00 | 15:00–18:00 |

For Tomás's one-hour offer the first suggestions are Monday 07:00 for Laura =
13:00 for Tomás, and Saturday 09:00, 10:00 and 11:00 for Laura = 15:00, 16:00
and 17:00 for Tomás (checked against the running API).

### The same weeks after Europe's clock change (Sunday 28 March 2027)

Madrid moves to UTC+2; Bogotá does not change. Tomás's windows stay at the same
local times, so they move one hour earlier in UTC and for Laura:

| | Laura (Bogotá) | UTC | Tomás (Madrid) |
|---|---|---|---|
| Laura's Monday window | 06:30–08:30 | 11:30–13:30 | 13:30–15:30 |
| Tomás's Monday window | 06:00–08:00 | 11:00–13:00 | 13:00–15:00 |
| **Shared** | **06:30–08:00** | **11:30–13:00** | **13:30–15:00** |
| Saturday 20 March (winter) | 09:00–12:00 | 14:00–17:00 | 15:00–18:00 |
| Saturday 3 April (summer) | 09:00–11:00 | 14:00–16:00 | 16:00–18:00 |

So a 10:00 Saturday slot for Laura is 16:00 for Tomás in March and 17:00 in
April. `DemoDataSeederTests` checks both Saturdays.

### No overlap: Marisol and Jonas

Marisol's Tuesday 18:00–20:00 in Mexico City is Wednesday 00:00–02:00 UTC, which
is 01:00–03:00 in Berlin in winter and 02:00–04:00 in summer. Jonas only has
Sunday daytime, so an exchange between them shows "No shared times in this
period" until one of them adds a window.

### Half-hour zones

Asia/Kolkata is UTC+5:30 all year. Slots start on UTC quarter hours, which are
quarter hours in every zone: 13:30 UTC is 19:00 in Kolkata and 14:30 in Madrid
in winter.

## Where this is tested

- `apps/web/src/app/core/exchanges/exchange-rules.spec.ts`: wall clock read from
  the offset on both sides of the change, week rules, who may do what.
- `apps/web/src/app/features/exchanges/*.spec.ts`: the slot table from each
  side (including a slot flagged on the day of the change), accept with the
  version, 409 stale version → reload, duplicate invitation, the week editor.
- `apps/web/e2e/exchanges.spec.ts`: two new members in Madrid and Bogotá, the
  invitation, the six-hour difference between the columns, a refused second
  invitation, acceptance, a stale tab, cancellation and the history.
- `services/api/tests/…/Seeding/DemoDataSeederTests.cs`: the demo weeks, kept
  when edited, and the shared Saturday before and after the change.
