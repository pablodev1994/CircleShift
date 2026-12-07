# Time credits: bootstrap credits and settlement math

CircleShift pays for sessions in **time credits**. One credit is one minute of
a session: an hour of teaching earns 60 credits, an hour of learning costs 60.
Nobody can buy credits and they have no money value. This page explains where
credits come from, how a session moves them, what a wallet shows and how to
check the ledger by hand.

The rules are enforced by the API (`Domain/Credits`, `Infrastructure/Credits`)
and again by PostgreSQL when a transaction commits. The worked example below is
replayed through the API by `Api/WalletWalkthroughTests.cs`, which fails if the
table and the code disagree.

## The ledger

Credits are never stored as a number on the member. A wallet balance is the sum
of the member's ledger entries; every change is a **journal** of at least two
**entries** that add up to zero.

```mermaid
erDiagram
  members ||--o{ credit_entries : "member_id (null = community pool)"
  credit_journals ||--|{ credit_entries : "journal_id"
  exchange_sessions |o--o| credit_journals : "session_id (settlement)"
  members |o--o| credit_journals : "grantee_id (bootstrap grant)"
  credit_journals {
    uuid id
    text kind "bootstrap_grant | session_settlement"
    uuid session_id "unique"
    uuid grantee_id "unique"
    text memo
    timestamptz posted_at
  }
  credit_entries {
    uuid id
    uuid journal_id
    uuid member_id "null only for issue"
    text posting_type "issue | grant | spend | earn"
    int delta_minutes "never zero"
  }
```

| Journal | Entries | Sum |
|---|---|---|
| `bootstrap_grant` for member `M`, `g` minutes | `M` `grant` `+g`, pool `issue` `−g` | 0 |
| `session_settlement` for a session of `d` minutes | learner `spend` `−d`, provider `earn` `+d` | 0 |

- **Journals are append-only.** Updates and deletes are refused by triggers
  on both tables; a mistake would be corrected by a new journal, never by
  editing an old one.
- **Signs follow the posting type** (`ck_credit_entries_sign`): `issue` and
  `spend` are negative, `grant` and `earn` positive. Only `issue` has no member
  (`ck_credit_entries_member`).
- **Balanced at commit.** A deferred constraint trigger checks every journal
  touched by a transaction when it commits: two or more entries summing to
  zero; a settlement moves exactly its session's minutes from that session's
  learner to its provider, and only for a completed session; a bootstrap grant
  credits its own grantee.
- **Once per subject.** One settlement per session (`ux_credit_journals_session`),
  one bootstrap grant per member (`ux_credit_journals_grantee`), each posting
  type once per journal (`ux_credit_entries_journal_posting_type`).

Because every journal sums to zero, the members' balances plus the community
pool always add up to zero. The pool is the only place credits enter from, and
it only gives out labelled starting credits.

## Bootstrap credits

A new member has nothing to spend, so they can claim **120 minutes** of
starting credits once (`POST /api/v1/wallet/bootstrap`, or *Claim starting
credits* on `/wallet`). That covers two hour-long sessions as a learner before
they have taught anything.

- The grant is a visible journal labelled "Bootstrap credits for a new
  member", the first line of the wallet history — never a hidden opening
  balance.
- Claiming takes a lock on the member's row; a second claim, or two claims at
  once, return the same wallet (`201` the first time, `200` after) and post
  nothing new.
- The domain refuses grants outside 1–180 minutes, so a configuration change
  can never hand out more than three hour-long sessions.
- Members who teach first don't need the grant; claiming is optional.

## What a session costs and when it moves

For a session of `d` minutes (copied from the post, 15–180 in steps of 15),
the **provider** is the author of an offer or the member answering a request;
the other participant is the **learner**.

```mermaid
sequenceDiagram
  participant L as Learner
  participant API
  participant P as Provider
  L->>API: book a slot (POST /api/v1/sessions)
  Note over API: lock both members, free = balance − held ≥ d?<br/>else 409 credits.insufficient
  API-->>L: scheduled — learner's d minutes are held
  Note over L,P: the session takes place
  L->>API: confirm completion (revision r)
  API-->>L: confirmed, nothing moves yet
  P->>API: confirm completion (revision r+1)
  Note over API: same transaction: session completed,<br/>exchange completed, journal L −d / P +d
  API-->>P: settled
```

The wallet (`GET /api/v1/wallet`) shows four numbers:

| Field | Meaning |
|---|---|
| `balance` | Sum of the member's entries |
| `held` | Minutes of sessions where the member is the learner that are booked (or completed but not settled yet) |
| `available` | `balance − held`: what new bookings as a learner can use |
| `spent` / `earned` | Totals of `spend` and `earn` entries (shown as positive minutes) |

Rules that follow from it:

- **Booking checks free credits.** Either participant can book, but the
  learner's `available` must cover `d`; otherwise `409 credits.insufficient`,
  with a message that never shows the learner's numbers to the provider.
  Booking locks both members' rows in a fixed order, so two bookings racing
  for the same minutes run one after the other.
- **Held minutes are not spent.** Cancelling a booked session before it starts
  releases them; a cancelled session is never settled.
- **Settlement can't overdraw.** The minutes were already reserved when the
  session was booked, so the `spend` entry never takes a balance below zero.
- **One settlement per session.** The second confirmation settles inside its
  own transaction (both members and the session row locked). Repeated
  confirmations answer `CircleShift-Completion: replayed` and post nothing.
  If a settlement was ever missed, `dotnet run -- settle-sessions` posts the
  journal of every completed session that has none; reruns and parallel runs
  hit the unique session index and stop.

## Worked example: Ana and Ben

Ana lives in Madrid and teaches sourdough baking (an offer of 60 minutes); Ben
lives in Bogotá and teaches beginner guitar (an offer of 90 minutes). Each
learns from the other. Balances are in minutes; "held" is what is booked but
not settled; the pool column is the community pool's total for their grants.

<!-- walkthrough:start -->
| Step | What happens | Ana balance | Ana held | Ben balance | Ben held | Pool |
|---|---|---|---|---|---|---|
| 1 | Ana and Ben join | 0 | 0 | 0 | 0 | 0 |
| 2 | Both claim starting credits | 120 | 0 | 120 | 0 | -240 |
| 3 | Ben books Ana's 60-minute sourdough session | 120 | 0 | 120 | 60 | -240 |
| 4 | Both confirm the sourdough session | 180 | 0 | 60 | 0 | -240 |
| 5 | Ana books Ben's 90-minute guitar session | 180 | 90 | 60 | 0 | -240 |
| 6 | Both confirm the guitar session | 90 | 0 | 150 | 0 | -240 |
<!-- walkthrough:end -->

Checks on the final state:

- Ana: `+120` (grant) `+60` (earned) `−90` (spent) = **90**.
  Ben: `+120` `−60` `+90` = **150**.
- `90 + 150 + (−240) = 0`: the two wallets and the pool still add up to zero.
- After step 4 Ben has 60 free minutes, so he could not have booked a second
  90-minute session yet: `60 < 90` → `409 credits.insufficient`.
- Each wallet history lists, newest first, the entry and the balance after it.
  Ben's reads: guitar `earn +90` → 150, sourdough `spend −60` → 60, starting
  credits `grant +120` → 120.

## Checking the ledger by hand

These read-only queries should return no rows on a healthy database (for
example after a support ticket about a balance):

```sql
-- Journals whose entries do not add up to zero.
SELECT journal_id, sum(delta_minutes) AS total
FROM credit_entries
GROUP BY journal_id
HAVING sum(delta_minutes) <> 0;

-- Settlements that do not move exactly the session's minutes learner → provider.
SELECT j.id
FROM credit_journals j
JOIN exchange_sessions s ON s.id = j.session_id
WHERE j.kind = 'session_settlement'
  AND NOT EXISTS (SELECT 1 FROM credit_entries e
                  WHERE e.journal_id = j.id AND e.posting_type = 'spend'
                    AND e.member_id = s.learner_id AND e.delta_minutes = -s.minutes)
   OR j.kind = 'session_settlement'
  AND NOT EXISTS (SELECT 1 FROM credit_entries e
                  WHERE e.journal_id = j.id AND e.posting_type = 'earn'
                    AND e.member_id = s.provider_id AND e.delta_minutes = s.minutes);

-- Completed sessions still waiting for their journal (fix: dotnet run -- settle-sessions).
SELECT s.id
FROM exchange_sessions s
WHERE s.status = 'completed'
  AND NOT EXISTS (SELECT 1 FROM credit_journals j WHERE j.session_id = s.id);

-- Members below zero.
SELECT member_id, sum(delta_minutes) AS balance
FROM credit_entries
WHERE member_id IS NOT NULL
GROUP BY member_id
HAVING sum(delta_minutes) < 0;
```

And this one always returns `0` — wallets plus the pool:

```sql
SELECT coalesce(sum(delta_minutes), 0) FROM credit_entries;
```

## Not covered yet

- Disputes: a participant can't yet contest a session; until moderation
  exists, an unconfirmed session simply stays unsettled and its minutes stay
  held.
- Sessions that one side never confirms keep the learner's minutes held. A
  timeout rule is left for the moderation work, where a human can decide.
