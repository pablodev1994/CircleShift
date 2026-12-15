# Role matrix

Who may do what, as enforced by the API. The product view of the same
permissions is the [permission summary](../product/personas.md#permission-summary).

Two tables below are checked against the code by
`services/api/tests/CircleShift.Tests/Docs/RoleMatrixDocTests.cs`: change
`Authorization/Permissions.cs` or a controller's `[Authorize]` attributes and
the test fails until this page says the same.

## Roles

- **Member:** every adult who registered. Membership itself is not a role
  grant; it comes with the baseline permissions.
- **Coordinator**, **Moderator**, **Admin:** extra roles held in `role_grants`.
  A role only counts once it is **verified** and **not revoked**.

How a role is granted:

1. A member requests a role (`POST /api/v1/members/me/role-grants`). The
   request gives nothing on its own.
2. An admin verifies the request, or grants a role directly (verified at once).
   An admin can never verify their own request or grant themselves a role.
3. An admin can revoke any verified role, except the last verified admin role
   in the community.
4. The very first admin comes from the `bootstrap-admin <email>` command on
   the server, which refuses to run once any admin exists.

Roles are re-read from the database on every request, so a verify or revoke
applies to sessions that are already signed in. The client never sends roles.

## Permissions by role

<!-- role-matrix:start -->
| Permission | Member | Coordinator | Moderator | Admin |
|---|---|---|---|---|
| `profile.edit` | ✅ | ✅ | ✅ | ✅ |
| `posts.write` | ✅ | ✅ | ✅ | ✅ |
| `exchanges.participate` | ✅ | ✅ | ✅ | ✅ |
| `wallet.view_own` | ✅ | ✅ | ✅ | ✅ |
| `circles.manage` | — | ✅ | — | ✅ |
| `circles.approve_sessions` | — | ✅ | — | — |
| `metrics.view` | — | ✅ | — | ✅ |
| `moderation.review` | — | — | ✅ | ✅ |
| `moderation.appeals` | — | — | ✅ | ✅ |
| `catalog.manage` | — | — | — | ✅ |
| `policies.manage` | — | — | — | ✅ |
| `roles.manage` | — | — | — | ✅ |
<!-- role-matrix:end -->

A member with several roles has the union of their permissions. Permissions
without an endpoint yet (session approval, catalog, policies) are defined now so later
features only add `[Authorize(Policy = ...)]`.

## Endpoint access

"Signed-in adult" is the fallback policy: an authenticated member who
confirmed they are 18 or older. Any endpoint without an explicit attribute
gets it, so a forgotten attribute fails closed.

<!-- endpoint-access:start -->
| Method | Route | Access |
|---|---|---|
| GET | `/api/v1/auth/csrf` | anyone |
| POST | `/api/v1/auth/register` | anyone |
| POST | `/api/v1/auth/sign-in` | anyone |
| POST | `/api/v1/auth/sign-out` | anyone |
| GET | `/api/v1/auth/me` | signed-in adult |
| GET | `/api/v1/members/me/profile` | signed-in adult |
| PUT | `/api/v1/members/me/profile` | `profile.edit` |
| GET | `/api/v1/members` | anyone |
| GET | `/api/v1/members/{memberId}` | anyone |
| GET | `/api/v1/members/me/blocks` | signed-in adult |
| PUT | `/api/v1/members/me/blocks/{memberId}` | signed-in adult |
| DELETE | `/api/v1/members/me/blocks/{memberId}` | signed-in adult |
| GET | `/api/v1/members/me/role-grants` | signed-in adult |
| POST | `/api/v1/members/me/role-grants` | signed-in adult |
| GET | `/api/v1/admin/members/{memberId}/role-grants` | `roles.manage` |
| POST | `/api/v1/admin/members/{memberId}/role-grants` | `roles.manage` |
| POST | `/api/v1/admin/role-grants/{grantId}/verify` | `roles.manage` |
| POST | `/api/v1/admin/role-grants/{grantId}/revoke` | `roles.manage` |
| GET | `/api/v1/skills` | anyone |
| GET | `/api/v1/posts` | anyone |
| GET | `/api/v1/posts/mine` | signed-in adult |
| GET | `/api/v1/posts/{postId}` | anyone |
| POST | `/api/v1/posts` | `posts.write` |
| PUT | `/api/v1/posts/{postId}` | `posts.write` |
| POST | `/api/v1/posts/{postId}/publish` | `posts.write` |
| POST | `/api/v1/posts/{postId}/archive` | `posts.write` |
| GET | `/api/v1/members/me/availability` | signed-in adult |
| PUT | `/api/v1/members/me/availability` | `exchanges.participate` |
| GET | `/api/v1/exchanges` | signed-in adult |
| GET | `/api/v1/exchanges/{exchangeId}` | signed-in adult |
| POST | `/api/v1/exchanges` | `exchanges.participate` |
| POST | `/api/v1/exchanges/{exchangeId}/accept` | `exchanges.participate` |
| POST | `/api/v1/exchanges/{exchangeId}/decline` | `exchanges.participate` |
| POST | `/api/v1/exchanges/{exchangeId}/cancel` | `exchanges.participate` |
| GET | `/api/v1/exchanges/{exchangeId}/events` | signed-in adult |
| GET | `/api/v1/exchanges/{exchangeId}/slot-suggestions` | signed-in adult |
| GET | `/api/v1/conversations` | signed-in adult |
| GET | `/api/v1/conversations/{conversationId}` | signed-in adult |
| GET | `/api/v1/conversations/{conversationId}/messages` | signed-in adult |
| PUT | `/api/v1/conversations/{conversationId}/read` | signed-in adult |
| POST | `/api/v1/conversations` | `exchanges.participate` |
| POST | `/api/v1/conversations/{conversationId}/messages` | `exchanges.participate` |
| GET | `/api/v1/matches` | signed-in adult |
| PUT | `/api/v1/matches/{postId}/feedback/{candidatePostId}` | signed-in adult |
| DELETE | `/api/v1/matches/{postId}/feedback/{candidatePostId}` | signed-in adult |
| GET | `/api/v1/sessions` | signed-in adult |
| GET | `/api/v1/sessions/{sessionId}` | signed-in adult |
| POST | `/api/v1/sessions` | `exchanges.participate` |
| POST | `/api/v1/sessions/{sessionId}/confirm-completion` | `exchanges.participate` |
| GET | `/api/v1/wallet` | signed-in adult |
| GET | `/api/v1/wallet/entries` | signed-in adult |
| POST | `/api/v1/wallet/bootstrap` | `exchanges.participate` |
| GET | `/api/v1/moderation/policy` | anyone |
| POST | `/api/v1/reports` | signed-in adult |
| GET | `/api/v1/moderation/cases` | `moderation.review` |
| GET | `/api/v1/moderation/cases/{caseId}` | `moderation.review` |
| POST | `/api/v1/moderation/cases/{caseId}/decision` | `moderation.review` |
| POST | `/api/v1/moderation/cases/{caseId}/appeal/decision` | `moderation.appeals` |
| GET | `/api/v1/members/me/moderation-decisions` | signed-in adult |
| POST | `/api/v1/members/me/moderation-decisions/{caseId}/appeal` | signed-in adult |
| GET | `/api/v1/circles` | signed-in adult |
| POST | `/api/v1/circles` | `circles.manage` |
| GET | `/api/v1/circles/{circleId}` | signed-in adult |
| PUT | `/api/v1/circles/{circleId}/membership` | signed-in adult |
| DELETE | `/api/v1/circles/{circleId}/membership` | signed-in adult |
| GET | `/api/v1/circles/{circleId}/members` | signed-in adult |
| GET | `/api/v1/circles/{circleId}/events` | signed-in adult |
| POST | `/api/v1/circles/{circleId}/events` | `circles.manage` |
| GET | `/api/v1/circle-events/{eventId}` | signed-in adult |
| POST | `/api/v1/circle-events/{eventId}/cancel` | `circles.manage` |
| PUT | `/api/v1/circle-events/{eventId}/reservation` | signed-in adult |
| DELETE | `/api/v1/circle-events/{eventId}/reservation` | signed-in adult |
| GET | `/api/v1/metrics/community` | `metrics.view` |
| GET | `/health/live` | anyone |
| GET | `/health/ready` | anyone |
<!-- endpoint-access:end -->

"Anyone" routes still apply their own rules: the directory and profile routes
only return what the caller may see ([privacy controls](privacy-controls.md)),
the board and single posts follow the author's profile visibility and blocks,
and register/sign-in are rate limited per IP. Exchanges are visible to their
two participants only, as are their booked sessions, availability only to
its owner, and a wallet only to its member. Conversations (one per accepted
exchange) are visible to their members only; the SignalR hub at
`/hubs/conversations` needs the same signed-in adult session and checks
conversation membership on every join and send. Members can report only
what they can see (a visible post or profile, a message in their own
conversation), never themselves, and at most 20 times in 24 hours (429
`report.limit_reached`). Moderators never see cases about their own content
(404), cannot decide a case they reported (403
`moderation.conflict_of_interest`), and appeals go to a moderator other than
the one who decided (403 `appeal.same_moderator`). Members see decisions about
their own content without the reporters' or moderators' names. A circle is
404 to anyone who blocked its organizer or was blocked by them; only its
organizer schedules or cancels its events (403 `circle.not_organizer`), and
only active members read its member list or take event seats (403
`circle.members_only`). Event responses carry seat counts, never who holds
the seats. Community metrics are weekly aggregates with no member ids, and
counts of 1–4 are withheld.

## Responses when access is refused

| Situation | Status | Code |
|---|---|---|
| Not signed in, or the session's member no longer exists | 401 | `auth.required` |
| Signed in but missing the permission | 403 | `auth.forbidden` |
| Unsafe method without a valid `X-XSRF-TOKEN` header | 400 | `auth.csrf_invalid` |
| A profile the caller may not see | 404 | `profile.not_found` |
| Someone else's post, or one the caller may not see | 404 | `post.not_found` |
| An exchange the caller does not take part in | 404 | `exchange.not_found` |
| Inviting to a post that is not published, not visible or behind a block | 404 | `exchange.post_not_found` |
| A participant taking a step that belongs to the other side | 403 | `exchange.not_allowed` |
| A session the caller does not take part in | 404 | `session.not_found` |
| A circle (or its event) whose organizer and the caller blocked each other | 404 | `circle.not_found` / `event.not_found` |
| Scheduling or cancelling an event of someone else's circle | 403 | `circle.not_organizer` |
| Member list or seat of a circle the caller has not joined | 403 | `circle.members_only` |

The role-permission tests (`Api/RolePermissionTests.cs`) call the protected
routes as each demo role and check these answers.
