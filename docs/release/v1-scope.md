# v1 release scope

**Version:** `1.0.0-rc.1` (release candidate)

This page freezes what the first release contains, how each product
acceptance criterion is met, and what moves to v1.1. `Docs/ReleaseScopeTests.cs`
keeps it equal to the code: the version in `VERSION`, the API project and both
`package.json` files, the HTTP routes, the newest migration, and the evidence
files cited below (each must exist).

## Acceptance matrix

Status: **met** (behaviour built and covered by the cited tests/docs),
**partial** (built, with the stated gap), **v1.1** (not in this release).

<!-- acceptance:start -->
| Id | Criterion | Gap | Status | Evidence |
|---|---|---|---|---|
| A1 | Join + profile: adult-only demo policy, private settings scoped to the owner | | met | `services/api/tests/CircleShift.Tests/Api/ProfileEndpointTests.cs`, `apps/web/e2e/hidden-profile.spec.ts`, `docs/security/privacy-controls.md` |
| A2 | Offer/request board: draft/published/archived, moderation status visible to the author | | met | `services/api/tests/CircleShift.Tests/Api/PostEndpointTests.cs`, `services/api/tests/CircleShift.Tests/Api/PostAbuseTests.cs`, `services/api/tests/CircleShift.Tests/Domain/PostTests.cs` |
| A3 | Skill graph: offered and requested skills are distinct in the data model | No "I can teach / I want to learn" explorer screen; the board filters by kind and skill instead | partial | `services/api/tests/CircleShift.Tests/Domain/PostTests.cs`, `services/api/tests/CircleShift.Tests/Domain/SkillTests.cs` |
| A4 | Matchmaker: hard filters (visibility, blocks, language, published, opposite kind) before ranking | Labelled evaluation set and Recall@5 not measured yet | partial | `services/api/tests/CircleShift.Tests/Api/MatchFilteringTests.cs`, `services/api/tests/CircleShift.Tests/Api/MatchEndpointTests.cs`, `docs/adr/0003-match-ranking.md` |
| A5 | Availability: DST/time-zone correct, no overlapping confirmed session per member | | met | `services/api/tests/CircleShift.Tests/Domain/AvailabilityCalendarTests.cs`, `services/api/tests/CircleShift.Tests/Api/SessionEndpointTests.cs`, `docs/exchanges/scheduling-walkthrough.md` |
| A6 | Exchange lifecycle: both-party confirmation credits the ledger exactly once | Disputes are not modelled; a participant who does not confirm leaves the session unsettled | partial | `services/api/tests/CircleShift.Tests/Api/WalletWalkthroughTests.cs`, `services/api/tests/CircleShift.Tests/Api/ExchangeEndpointTests.cs`, `scripts/restore_rehearsal.py` |
| A7 | Time-credit ledger: double entry, no spending past free credits | | met | `services/api/tests/CircleShift.Tests/Domain/CreditJournalTests.cs`, `services/api/tests/CircleShift.Tests/Api/WalletEndpointTests.cs`, `docs/wallet/credits-and-settlement.md` |
| A8 | Member messaging: SignalR membership checks, persist before notify | | met | `services/api/tests/CircleShift.Tests/Api/ConversationEndpointTests.cs`, `services/api/tests/CircleShift.Tests/Api/ConversationEndpointTests.History.cs`, `docs/realtime/delivery-guarantees.md` |
| A9 | Safety center: report, block, appeal; flags reviewed by people, no automatic bans | Muting and account suspension are not built (blocks only) | partial | `services/api/tests/CircleShift.Tests/Api/ModerationAbuseTests.cs`, `services/api/tests/CircleShift.Tests/Api/BlockAuditTests.cs` |
| A10 | Moderator cockpit: case, evidence, model hints, decision, restore, appeal with reasons | Moderation evaluation (80 labelled posts, 20 adversarial prompts) not run | partial | `services/api/tests/CircleShift.Tests/Api/ModerationEndpointTests.cs`, `services/api/tests/CircleShift.Tests/Domain/ModerationTests.cs`, `apps/web/src/app/features/moderation` |
| A11 | Community circles: member roles and scheduled event lifecycle | | met | `services/api/tests/CircleShift.Tests/Api/CircleEndpointTests.cs`, `services/api/tests/CircleShift.Tests/Domain/CircleTests.cs`, `docs/circles/events-and-metrics.md` |
| A12 | Analytics: aggregates only, small counts withheld | | met | `services/api/tests/CircleShift.Tests/Domain/CommunityMetricsTests.cs`, `docs/circles/events-and-metrics.md` |
| A13 | Blocked members never appear in suggestions or reach each other | | met | `services/api/tests/CircleShift.Tests/Api/BlockAuditTests.cs`, `services/api/tests/CircleShift.Tests/Api/MatchFilteringTests.cs` |
| A14 | Every route answers hostile input without 500s, echoes or internals | | met | `services/api/tests/CircleShift.Tests/Api/InputScanTests.cs`, `docs/security/input-and-dependency-checks.md` |
| A15 | Restore from backup without a second settlement | | met | `scripts/restore_rehearsal.py`, `docs/operations/backup-and-restore.md` |
| A16 | Deterministic demo scenario that can be reset | HTTPS demo setup, nightly reset and outside-in smoke check rehearsed locally; no hosted instance yet | partial | `services/api/src/CircleShift.Infrastructure/Seeding/DemoReset.cs`, `services/api/tests/CircleShift.Tests/Seeding/DemoResetTests.cs`, `services/api/tests/CircleShift.Tests/Deployment/PublicDemoChecksTests.cs`, `scripts/demo_smoke.py`, `docs/operations/public-demo.md` |
<!-- acceptance:end -->

## Frozen API

Until 1.0.0 the routes below keep their method, path and meaning. Fields may
be added to responses; nothing is removed or renamed. The SignalR hub at
`/hubs/conversations` keeps its method and event names
(`docs/realtime/delivery-guarantees.md`). `/openapi/*` exists only in
Development and is not part of the contract.

<!-- api:start -->
| Method | Path |
|---|---|
| DELETE | `/api/v1/circle-events/{eventId:guid}/reservation` |
| DELETE | `/api/v1/circles/{circleId:guid}/membership` |
| DELETE | `/api/v1/matches/{postId:guid}/feedback/{candidatePostId:guid}` |
| DELETE | `/api/v1/members/me/blocks/{memberId:guid}` |
| GET | `/api/v1/admin/members/{memberId:guid}/role-grants` |
| GET | `/api/v1/auth/csrf` |
| GET | `/api/v1/auth/me` |
| GET | `/api/v1/circle-events/{eventId:guid}` |
| GET | `/api/v1/circles` |
| GET | `/api/v1/circles/{circleId:guid}` |
| GET | `/api/v1/circles/{circleId:guid}/events` |
| GET | `/api/v1/circles/{circleId:guid}/members` |
| GET | `/api/v1/conversations` |
| GET | `/api/v1/conversations/{conversationId:guid}` |
| GET | `/api/v1/conversations/{conversationId:guid}/messages` |
| GET | `/api/v1/exchanges` |
| GET | `/api/v1/exchanges/{exchangeId:guid}` |
| GET | `/api/v1/exchanges/{exchangeId:guid}/events` |
| GET | `/api/v1/exchanges/{exchangeId:guid}/slot-suggestions` |
| GET | `/api/v1/matches` |
| GET | `/api/v1/members` |
| GET | `/api/v1/members/me/availability` |
| GET | `/api/v1/members/me/blocks` |
| GET | `/api/v1/members/me/moderation-decisions` |
| GET | `/api/v1/members/me/profile` |
| GET | `/api/v1/members/me/role-grants` |
| GET | `/api/v1/members/{memberId:guid}` |
| GET | `/api/v1/metrics/community` |
| GET | `/api/v1/moderation/cases` |
| GET | `/api/v1/moderation/cases/{caseId:guid}` |
| GET | `/api/v1/moderation/policy` |
| GET | `/api/v1/posts` |
| GET | `/api/v1/posts/mine` |
| GET | `/api/v1/posts/{postId:guid}` |
| GET | `/api/v1/sessions` |
| GET | `/api/v1/sessions/{sessionId:guid}` |
| GET | `/api/v1/skills` |
| GET | `/api/v1/wallet` |
| GET | `/api/v1/wallet/entries` |
| GET | `/health/live` |
| GET | `/health/ready` |
| POST | `/api/v1/admin/members/{memberId:guid}/role-grants` |
| POST | `/api/v1/admin/role-grants/{grantId:guid}/revoke` |
| POST | `/api/v1/admin/role-grants/{grantId:guid}/verify` |
| POST | `/api/v1/auth/register` |
| POST | `/api/v1/auth/sign-in` |
| POST | `/api/v1/auth/sign-out` |
| POST | `/api/v1/circle-events/{eventId:guid}/cancel` |
| POST | `/api/v1/circles` |
| POST | `/api/v1/circles/{circleId:guid}/events` |
| POST | `/api/v1/conversations` |
| POST | `/api/v1/conversations/{conversationId:guid}/messages` |
| POST | `/api/v1/exchanges` |
| POST | `/api/v1/exchanges/{exchangeId:guid}/accept` |
| POST | `/api/v1/exchanges/{exchangeId:guid}/cancel` |
| POST | `/api/v1/exchanges/{exchangeId:guid}/decline` |
| POST | `/api/v1/members/me/moderation-decisions/{caseId:guid}/appeal` |
| POST | `/api/v1/members/me/role-grants` |
| POST | `/api/v1/moderation/cases/{caseId:guid}/appeal/decision` |
| POST | `/api/v1/moderation/cases/{caseId:guid}/decision` |
| POST | `/api/v1/posts` |
| POST | `/api/v1/posts/{postId:guid}/archive` |
| POST | `/api/v1/posts/{postId:guid}/publish` |
| POST | `/api/v1/reports` |
| POST | `/api/v1/sessions` |
| POST | `/api/v1/sessions/{sessionId:guid}/confirm-completion` |
| POST | `/api/v1/wallet/bootstrap` |
| PUT | `/api/v1/circle-events/{eventId:guid}/reservation` |
| PUT | `/api/v1/circles/{circleId:guid}/membership` |
| PUT | `/api/v1/conversations/{conversationId:guid}/read` |
| PUT | `/api/v1/matches/{postId:guid}/feedback/{candidatePostId:guid}` |
| PUT | `/api/v1/members/me/availability` |
| PUT | `/api/v1/members/me/blocks/{memberId:guid}` |
| PUT | `/api/v1/members/me/profile` |
| PUT | `/api/v1/posts/{postId:guid}` |
<!-- api:end -->

<!-- migration:start -->
Newest migration: `20261215225044_CirclesAndEventReservations`
<!-- migration:end -->

The database only moves forward from this migration; v1.1 migrations add
columns and tables without dropping data.

## Demo scenario

`dotnet run -- seed --demo-members` (Development) adds the skill catalog, the
eight fictional adult demo members (`docs/product/demo-profiles.md`), their
persona roles and weekly availabilities, and sign-in accounts when
`CIRCLESHIFT_DEMO_PASSWORD` is set. It is idempotent.

`dotnet run -- reset-demo --yes` empties every table and seeds the same
scenario again. It refuses — before deleting anything — outside Development
(unless `CIRCLESHIFT_PUBLIC_DEMO=true`), without `--yes`, without a demo
password of 12–128 characters, and on any database holding a member who is not
one of the fixed demo members. The migration history is kept. Exit 0 done,
1 refused.

## Known limits

- One API instance only: SignalR has no backplane yet.
- No hosted staging or public demo has been applied (no cloud account); the
  Compose `staging` profile, `compose.demo.yaml`, `docs/operations/staging.md`
  and `docs/operations/public-demo.md` describe them, and the HTTPS chain
  (TLS edge → web → API, SignalR over WebSockets and long polling) was
  rehearsed locally with `scripts/demo_smoke.py`.
- Embeddings default to the deterministic mock model; a hosted model needs
  `Embeddings:*` settings and has a per-day quota.
- Account suspension, muting and disputes are not built.

## v1.1 backlog

- Matching evaluation: labelled pairs, Recall@5 against the keyword baseline, latency.
- Moderation evaluation: labelled posts and adversarial prompts, precision/recall.
- Skill graph explorer screen; three-way exchange chains.
- Disputes for sessions one participant will not confirm.
- Muting, account suspension with appeal, data deletion runbook.
- Cache and index profiling under load; SignalR Redis backplane.

## Changelog

`python3 -B scripts/changelog.py` writes `CHANGELOG.md` from the `--no-ff`
merges on `main`, grouped by `v*` tags (`--check` exits 1 when the file is out
of date).
