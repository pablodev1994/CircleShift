# Circle events and community metrics

How circle events hand out seats, what the web pages show, and what each
figure on the community activity dashboard means. The tables between
`<!-- …:start -->` / `<!-- …:end -->` markers are checked by
`services/api/tests/CircleShift.Tests/Docs/CircleEventsDocTests.cs` against
the domain constants, the metrics report and the dashboard's definitions in
`apps/web/src/app/core/metrics/metric-rules.ts`.

## Pages

| Page | Who | What it does |
|---|---|---|
| `/circles` | signed-in members | Circles by name, filtered by topic and "only mine" (`?topic=&mine=1`). Members with `circles.manage` (coordinators, admins) start a circle here. |
| `/circles/:id` | signed-in members | About the circle, join / leave (leaving asks first and says seats are given back), upcoming or past events with seat counts, the member list for members only, and for the organizer a form to schedule an event. |
| `/circles/events/:id` | signed-in members | Start time in the reader's zone and in UTC, a seat meter, take / give back a seat, and for the organizer cancel (asks first). |
| `/activity` | coordinators, admins (`metrics.view`) | Weekly figures, retention cohorts and the definitions below; `?weeks=` picks 4, 8, 12 or 26 weeks. |

The menu entries and route guards only hide links; the API checks every
request (see `docs/security/role-matrix.md`).

## Event capacity assumptions

<!-- event-limits:start -->
| Rule | Value | Where it is enforced |
|---|---|---|
| Seats per event (`CapacityMin`) | 2 | domain + CHECK `ck_circle_events_capacity` |
| Seats per event (`CapacityMax`) | 50 | domain + CHECK `ck_circle_events_capacity` |
| Length in minutes (`MinutesMin`) | 30 | domain |
| Length in minutes (`MinutesMax`) | 240 | domain |
| Length step in minutes (`MinuteStep`) | 15 | domain (start and length) |
| Earliest start (`MinimumNotice`, hours) | 1 | domain |
| Latest start (`MaximumLead`, days) | 90 | domain |
| Circles one organizer hosts (`MaxCirclesPerOrganizer`) | 10 | service |
<!-- event-limits:end -->

- **One seat per member and event.** Taking a seat twice answers 200 with the
  same event; the database keeps one reservation row per event and member.
- **The last seat goes to one member.** A seat change locks the member's
  circle membership row (shared) and then the event row, so concurrent
  requests for the last seat are serialized: one gets 201, the others get
  409 `event.full`. `reserved_count` can never exceed `capacity` (CHECK) and a
  deferred constraint trigger keeps it equal to the active reservations.
- **Only members hold seats.** A trigger refuses a seat for someone who is not
  an active member; leaving the circle gives back every seat at events that
  have not started, in the same transaction.
- **Seats are final once the event starts.** Taking or giving back a seat after
  the start answers 409 `event.already_started`.
- **The organizer is a member** and may take a seat like anyone else; the
  capacity counts every seat, the organizer's included.
- **Cancelling** needs the event's current `version` (it goes up with every
  seat change); a stale version answers 409 `event.stale_version`, so an
  organizer never cancels an event whose seats they have not seen.
- **Nobody sees who holds the seats.** Event responses carry counts and
  whether the caller holds one; the member list is for members and leaves out
  hidden profiles and people either side blocked (counted, not named).
- **Times** are stored and sent in UTC on a quarter hour. The organizer picks a
  local time; the browser converts it, and a local time skipped by a clock
  change becomes the next valid instant (then checked for the quarter hour).

On the event page, a refusal is never left next to old numbers: after any 409
the page reloads the event before showing the message (for example "The last
seat was just taken. The seat counts are up to date now.").

## Community metrics (`community-metrics.v1`)

Figures are counted per UTC week, Monday 00:00 to Sunday 24:00, and only up
to the moment the report is made (the running week is marked "so far").
Counts from 1 to 4 people are **withheld** (`null` in the API, "Withheld" on
the dashboard), and so is every figure worked out from them, because a small
group can point at a person. Zero stays zero. The report carries no member
ids, names or content.

A member is **active** in a week when they did one of: sent an exchange
invitation, answered one, completed a session, or took an event seat that
they still hold.

<!-- week-metrics:start -->
| Field | Label | Definition |
|---|---|---|
| `activeMembers` | Active members | Distinct members who invited, answered an invitation, completed a session or reserved a seat in the week. |
| `newMembers` | New members | Active members whose first activity ever falls in the week. |
| `invitationsSent` | Invitations | Exchange invitations sent in the week. |
| `sessionsCompleted` | Sessions completed | Sessions both members confirmed, counted in the week of completion. |
| `minutesExchanged` | Minutes exchanged | Minutes of those completed sessions; withheld with the session count. |
| `eventReservations` | Seat reservations | Event seats taken in the week and still held; seats given back are left out. |
| `eventsHeld` | Events held | Circle events that started in the week, cancelled events left out. Never withheld: it counts events, not people. |
| `seatsOffered` | Seats offered | Capacity of those events. |
| `seatsFilled` | Seats filled | Seats still reserved at those events. |
| `fillRate` | Seat fill | Seats filled ÷ seats offered. |
<!-- week-metrics:end -->

`seatsOffered` is never withheld either (it is a sum of capacities). `fillRate`
is rounded to three decimals and shown as a whole percent; it is "—" when no
event was held and "Withheld" when `seatsFilled` was withheld.

**Retention.** A cohort is every member whose first activity ever falls in a
week. A cohort member *came back* when they were active again in any of the
4 weeks after their first week. A cohort is *settled* once those 4 weeks are
over; before that nothing is reported as returned. The cohort size and the
number who came back are withheld below 5 like every other count.

## Not covered yet

- Waiting lists: a full event refuses new seats; nobody is offered a seat that
  is given back.
- Reminders before an event and calendar invitations.
- A measured load baseline for circle pages and hub connections at local scale.
