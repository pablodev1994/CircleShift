# CircleShift API

ASP.NET Core (.NET 9) modular monolith with EF Core on PostgreSQL (pgvector) and Redis.

| Project | Responsibility |
|---|---|
| `CircleShift.Domain` | Entities and business rules (members and profiles, role grants, accounts, canonical skills); no framework dependencies |
| `CircleShift.Application` | Use-case ports such as `IClock` |
| `CircleShift.Infrastructure` | EF Core `CircleShiftDbContext`, table mappings, migrations, account/role services, system clock, seed data |
| `CircleShift.Api` | HTTP host: controllers, cookie sessions, permission policies, error envelope, health checks, OpenAPI (Development only) |
| `CircleShift.Tests` | xUnit domain, seed-data and in-memory API tests |

## Run locally

From the repository root:

```bash
cp .env.example .env              # pick your own POSTGRES_PASSWORD
docker compose up -d --wait       # PostgreSQL 17 + pgvector, Redis 7.4

cd services/api
dotnet tool restore
set -a && . ../../.env && set +a  # exports ConnectionStrings__Postgres and CIRCLESHIFT_POSTGRES
dotnet ef database update --project src/CircleShift.Infrastructure --startup-project src/CircleShift.Api
dotnet run --project src/CircleShift.Api   # http://localhost:5080
```

## Seed data

```bash
dotnet run --project src/CircleShift.Api -- seed                  # canonical skill catalog
dotnet run --project src/CircleShift.Api -- seed --demo-members   # plus fictional demo members, persona roles and demo weekly availability (Development only)
dotnet run --project src/CircleShift.Api -- bootstrap-admin <email> # first admin; refused once one exists
dotnet run --project src/CircleShift.Api -- reembed               # queue posts missing a current vector, then embed them (exit 2 if the model failed)
```

Set `CIRCLESHIFT_DEMO_PASSWORD` (12+ characters) when seeding to also create
demo sign-in accounts.

`Seeding/DemoDataSeeder` is idempotent and uses stable version 5 ids derived
from each slug or handle. See [demo profiles](../../docs/product/demo-profiles.md).

## Accounts, sessions and permissions

| Route | Who | Notes |
|---|---|---|
| `GET /api/v1/auth/csrf` | anyone | Sets the `XSRF-TOKEN` cookie; send it back in `X-XSRF-TOKEN` on every POST/PUT/PATCH/DELETE |
| `POST /api/v1/auth/register` | anyone | Email, password (12–128), display name, IANA time zone, `confirmedAdult: true`; signs in |
| `POST /api/v1/auth/sign-in` / `sign-out` | anyone | One `auth.invalid_credentials` answer for every failure; 5 failures lock the account for 15 minutes |
| `GET /api/v1/auth/me` | member | Verified roles and the permissions they give |
| `GET`/`POST /api/v1/members/me/role-grants` | member | List or request a role; a request gives nothing until an admin verifies it |
| `GET`/`POST /api/v1/admin/members/{id}/role-grants` | `roles.manage` | List, or grant (verified at once) |
| `POST /api/v1/admin/role-grants/{id}/verify` / `revoke` | `roles.manage` | Nobody verifies their own role; the last admin cannot be revoked |

- Sessions are `httpOnly`, `SameSite=Lax` cookies. Outside Development they are
  also `Secure` with the `__Host-` prefix; `Auth:SecureCookies=false` in
  `appsettings.Development.json` lets them work over `http://localhost:5080`.
- Every endpoint requires a signed-in, adult-confirmed member unless it is
  marked `[AllowAnonymous]` (fallback policy). Permission policies are named
  after the permissions in `Authorization/Permissions.cs`, which mirrors the
  [permission summary](../../docs/product/personas.md#permission-summary).
- Roles are reloaded from `role_grants` on every request, so verifying or
  revoking a role applies to existing sessions immediately. Role claims never
  come from the client.
- Register and sign-in are rate limited per client IP
  (`RateLimits:AuthPermitPerMinute`, default 10).
- Errors use `{ code, message, requestId, details? }`.

## Profiles, directory and blocks

| Route | Who | Notes |
|---|---|---|
| `GET`/`PUT /api/v1/members/me/profile` | member (`profile.edit` to save) | Display name, IANA time zone, bio (≤500), up to 8 BCP 47 languages, coarse area, visibility `hidden`/`members`/`public` |
| `GET /api/v1/members?q=&language=&limit=&offset=` | anyone | Directory by display name; `limit` 1–50 (default 20); the caller is not listed |
| `GET /api/v1/members/{id}` | anyone | 404 `profile.not_found` when the profile is missing, hidden, members-only for a visitor, or blocked either way |
| `GET /api/v1/members/me/blocks` | member | Members you blocked, newest first |
| `PUT`/`DELETE /api/v1/members/me/blocks/{id}` | member | Block or unblock; both are idempotent (204). Blocking yourself is 422 `block.self` |

- New members are `hidden` until they choose otherwise. Visitors see `public`
  profiles; members also see `members` profiles.
- Visibility and blocks are applied inside the database query
  (`ProfileService.VisibleTo`), so hidden or blocked profiles never leave the
  database for that caller. A block hides both members from each other and
  only the blocker can lift it.
- Profiles are only edited through `members/me`; there is no route that takes
  another member's id for writing. Search text matches literally (`%` and `_`
  are not wildcards).

## Skill catalog and posts

| Route | Who | Notes |
|---|---|---|
| `GET /api/v1/skills?category=` | anyone | The canonical catalog, grouped by category; unknown category is 422 `skills.category_invalid` |
| `GET /api/v1/posts?kind=&category=&skill=&q=&cursor=&limit=` | anyone | Published posts, newest first; `limit` 1–50 (default 20); pass `nextCursor` back as `cursor` |
| `GET /api/v1/posts/mine?status=&limit=&offset=` | member | Your posts in every status (or one), most recently changed first |
| `GET /api/v1/posts/{id}` | anyone | Your own post in any status, or a published one you may see; otherwise 404 `post.not_found` |
| `POST /api/v1/posts` | `posts.write` | `kind` `offer`/`request`, `skill` (catalog slug), `title` (5–100), `body` (≤2000), `sessionMinutes` (15–180, steps of 15), `publish` |
| `PUT /api/v1/posts/{id}` | `posts.write` | Same fields plus the `version` you read |
| `POST /api/v1/posts/{id}/publish` / `archive` | `posts.write` | Body `{ "version": n }` |

- Lifecycle: draft → published → archived; a draft can be archived directly;
  archived posts are final and cannot be edited. Wrong moves are 409
  `post.invalid_transition`, edits to archived posts 409 `post.not_editable`.
- Every change sends the version it was based on. A different version, or a
  parallel write that landed first (EF concurrency token on `posts.version`),
  is 409 `post.stale_version` and changes nothing.
- Publishing shows your display name, so it needs a profile that is not
  `hidden` (409 `post.profile_hidden`). The board follows the author's profile
  visibility and blocks the same way the directory does: visitors see posts by
  `public` authors, members also see `members` authors, and a block hides
  posts both ways. Hiding your profile later takes your posts off the board.
- Someone else's post answers 404 for reads you may not see and for every
  write, so drafts and ownership do not leak.
- At most 50 drafts and published posts per member (409 `post.limit_reached`).
- The feed is keyset-paged on `(published_at, id)` with the partial index
  `ix_posts_published_feed`, so new posts never shift later pages. Search text
  matches title and description literally (`%` and `_` are not wildcards).

## Availability and exchanges

| Route | Who | Notes |
|---|---|---|
| `GET /api/v1/members/me/availability` | member | Your weekly windows and their IANA zone (your profile zone until you save a week) |
| `PUT /api/v1/members/me/availability` | `exchanges.participate` | Replaces the whole week: `timeZoneId` + `windows[]` of `{ day, start, end }` (`monday`…`sunday`, `HH:mm` in 15-minute steps, `end` up to `24:00`, at most 28 windows, no overlaps on one day) |
| `POST /api/v1/exchanges` | `exchanges.participate` | `{ postId, message? }` (message ≤500) — invites the author of a published post |
| `GET /api/v1/exchanges?role=sent\|received&status=&limit=&offset=` | member | Your exchanges, most recently changed first |
| `GET /api/v1/exchanges/{id}` / `…/events` | participants | The exchange, and its audit trail oldest first |
| `POST /api/v1/exchanges/{id}/accept` | the invited member | `{ version }` |
| `POST /api/v1/exchanges/{id}/decline` | the invited member | `{ version, reason? }` (reason ≤300, one line) |
| `POST /api/v1/exchanges/{id}/cancel` | requester while proposed, either side once accepted | `{ version, reason? }` |
| `GET /api/v1/exchanges/{id}/slot-suggestions?days=&limit=` | participants | Tentative slots in the overlap of both weeks; `days` 1–28 (default 14), `limit` 1–20 (default 10) |
| `POST /api/v1/sessions` | `exchanges.participate`, participants | `{ exchangeId, exchangeVersion, start }` — books the session of an accepted exchange; the exchange moves to `scheduled` |
| `GET /api/v1/sessions?exchangeId=&status=&limit=&offset=` | member | Your sessions, soonest first |
| `GET /api/v1/sessions/{id}` | participants | The session with both members' local times, completion confirmations and `settlement` (`awaiting_confirmations` / `settled` / `not_settled`) with its journal |
| `POST /api/v1/sessions/{id}/confirm-completion` | `exchanges.participate`, participants | `{ revision }` — after the end; the second confirmation completes the session and the exchange and settles the credits |
| `GET /api/v1/wallet` | member | Your balance, minutes held by booked sessions, free minutes, totals, bootstrap grant and ended sessions waiting for confirmations |
| `GET /api/v1/wallet/entries?limit=&offset=` | member | Your ledger entries, newest first, each with its journal and the balance after it |
| `POST /api/v1/wallet/bootstrap` | `exchanges.participate` | Claims the labelled 120 starting minutes once (201; 200 when already claimed) |

- States so far: `proposed` → `accepted` / `declined` / `expired` /
  `cancelled`, `accepted` → `scheduled` / `cancelled`, `scheduled` →
  `cancelled` before the session starts, and `scheduled` → `completed` when
  both members confirmed the session and its credits were settled. Unanswered invitations expire 7
  days after they were sent; the expiry is written (with no actor) the next
  time either participant reads or acts on them, and a late answer gets 409
  `exchange.expired`.
- Every step checks `version` (EF concurrency token plus a unique
  `(exchange_id, version)` on `exchange_events`): a stale or losing parallel
  step is 409 `exchange.stale_version`; a wrong move is 409
  `exchange.invalid_transition`. `exchange_events` rows cannot be updated (a
  trigger rejects it).
- Non-participants get 404 `exchange.not_found` on every route. Inviting needs
  a visible profile (409 `exchange.profile_hidden`), a published post by
  someone else that you may see with no block either way (404
  `exchange.post_not_found`, 422 `exchange.own_post`), and at most one open
  invitation per post (409 `exchange.already_open`, also a partial unique
  index) and 20 unanswered ones in total (409 `exchange.limit_reached`). A
  block placed later stops acceptance (409 `exchange.unavailable`).
- Slot suggestions start at least 12 hours ahead on UTC quarter hours, fill at
  most three slots per shared stretch so they spread over several days, and
  give each slot in UTC and in both participants' zones. `clockChange` marks
  slots touched by a daylight-saving change. Weekly windows stay private; only
  the suggested slots are shared. See
  [exchange lifecycle](../../docs/domain/exchange-lifecycle.md) for the DST rules.
- Booking a session (`POST /api/v1/sessions`) takes the exchange `version`
  like every other step. `start` is a UTC quarter hour (422
  `session.start_invalid`) 12 hours to 28 days ahead (422 `session.too_soon` /
  `session.too_far`); the session lasts the exchange's minutes. In one
  transaction that locks both members' rows, the API re-checks that the whole
  session sits inside both weekly availabilities (409
  `session.outside_availability`) and that neither member has another session
  then (409 `session.conflict`), then saves the session, one booking per
  member and the `scheduled` event. Bookings are half-open, so back-to-back
  sessions are fine. PostgreSQL's exclusion constraint
  `ex_session_bookings_no_overlap` (btree_gist) refuses overlapping unreleased
  bookings of one member even if two requests race past the check.
- Cancelling a scheduled exchange cancels its session in the same save and
  releases both bookings; once the session has started it is 409
  `session.already_started`.
- Booking also needs the learner's free credits (balance minus the minutes
  held by their other booked sessions) to cover the session, else 409
  `credits.insufficient` (the message never shows the learner's balance to the
  provider). Booking locks both members, so racing bookings cannot overspend.
- Once a session has ended, each participant confirms it took place
  (`POST /api/v1/sessions/{id}/confirm-completion` with the session
  `revision`; earlier is 409 `session.not_finished`, a stale revision 409
  `session.stale_revision`). One transaction locks both members and the
  session row, records the confirmation and, on the second one, completes the
  session, moves the exchange to `completed` and posts the settlement journal:
  the learner `spend`s the session's minutes and the provider `earn`s them.
  Confirming again is a no-op (200, header `CircleShift-Completion: replayed`;
  otherwise `confirmed` or `settled`).
- Ledger: `completion_confirmations` (one per participant and session),
  `credit_journals` and `credit_entries` (minutes; append-only; a deferred
  trigger refuses to commit a journal whose entries do not add up to zero; one
  settlement journal per session (unique `session_id`), moving exactly its
  minutes from the learner to the provider; one labelled `bootstrap_grant` per
  member). `dotnet run -- settle-sessions` settles any completed session that
  is missing its journal; it is safe to run repeatedly or in parallel. See
  [exchange lifecycle](../../docs/domain/exchange-lifecycle.md) and
  [time credits](../../docs/wallet/credits-and-settlement.md) (settlement
  math, worked example, ledger audit queries).

## Matches

- `GET /api/v1/matches?postId=&limit=` (signed-in adult) ranks other members'
  published posts that complement one of the caller's own published posts:
  offers for a request, requests for an offer, in the same skill category.
  Someone else's post is 404 `matches.post_not_found`, a draft or archived
  post 409 `matches.post_not_published`, a missing `postId` 422
  `matches.post_required`, `limit` outside 1–20 422 `matches.limit_invalid`.
- Hard filters run before scoring: hidden authors and blocks in either
  direction are excluded in the query; when both members list languages they
  must share one. At most 200 candidates are scored.
- `score = 0.55 × compatibility + 0.25 × reciprocal + 0.20 × availability`
  (keyword baseline `keyword-v1`; see
  [ADR 0003](../../docs/adr/0003-match-ranking.md)). Each item has the
  candidate `post`, `score`, `components` and `reasons` (`code` plus
  `skills`/`keywords`/`languages`) and `similaritySource`; the response adds
  `weights`, `modelVersion`, `embeddingModel`, `eligible` and a `disclaimer`.
  Each item also carries the caller's own `feedback` (`verdict`, `reason`)
  or `null`.
- `PUT /api/v1/matches/{postId}/feedback/{candidatePostId}`
  `{ "verdict": "helpful" | "not_relevant", "reason": null | "wrong_skill" | "wrong_level" | "times_dont_fit" | "already_in_touch" | "other" }`
  records whether a suggestion was useful (reasons only with `not_relevant`,
  else 422 `matches.feedback_reason_invalid`; unknown verdict 422
  `matches.feedback_verdict_invalid`). The suggested post must pass every hard
  filter now, else 404 `matches.candidate_not_found`. The answer includes the
  stored `modelVersion`, `score`, `rank` and `changed` (false when the same
  verdict was repeated). `DELETE` on the same path withdraws it (204, also when
  there was none). Feedback never changes the ranking (ADR 0003, section 7).

### Embeddings

Post text is embedded asynchronously: post changes write an `embedding_jobs`
outbox row, and a worker inside the API stores vectors in `post_embeddings`.
Matches use a stored vector only while it was made from the post's current
text under the configured model, and fall back to keywords per pair otherwise
(ADR 0003, section 6). Settings (`Embeddings__*` environment variables):

| Setting | Default | Meaning |
|---|---|---|
| `Provider` | `mock` | `mock` (deterministic, offline) or `http` (OpenAI-compatible `/embeddings`) |
| `BaseUrl`, `Model`, `ApiKey` | — | `http` only; e.g. `http://127.0.0.1:11434/v1/` for a local Ollama. Keep the key out of the repo |
| `Dimensions` | 256 | Vector length; must match the model |
| `RequestDimensions` | false | Also send `dimensions` (models that can shorten vectors) |
| `TimeoutSeconds` | 10 | Per model request |
| `DailyTextLimit` | 2000 | `http` only: texts per UTC day per process; 0 = no limit |
| `BatchSize` | 16 | Jobs per worker round and texts per request |
| `WorkerIntervalSeconds` | 10 | 0 turns the background worker off |
| `LeaseSeconds` / `MaxAttempts` | 300 / 5 | Claim lease; attempts before a job is marked failed |

Bad settings stop the API at startup. Switching `Model` or `Dimensions`
starts a new vector space: run `reembed` to fill it; old vectors are ignored.

## Health routes

| Route | Checks | Status codes |
|---|---|---|
| `GET /health/live` | none — the process is serving requests | 200 |
| `GET /health/ready` | `database` (PostgreSQL) and `redis` | 200, or 503 when a dependency is down |

Responses list each check's status only; connection details and exception messages stay in the logs.

## Tests and checks

```bash
dotnet test CircleShift.sln
dotnet format CircleShift.sln --verify-no-changes
dotnet ef migrations has-pending-model-changes --project src/CircleShift.Infrastructure --startup-project src/CircleShift.Api
```

The health tests point PostgreSQL and Redis at a closed port, so they run without Docker and confirm that readiness fails closed. Account and permission tests use the EF Core in-memory provider.

## Adding a migration

```bash
dotnet ef migrations add <Name> --project src/CircleShift.Infrastructure --startup-project src/CircleShift.Api --output-dir Persistence/Migrations
```

Tables and columns use snake_case names set explicitly in `Persistence/Configurations`.
