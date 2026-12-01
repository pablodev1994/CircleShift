# ADR 0002: Account lifecycle

- **Status:** Accepted
- **Date:** 2026-12-01

## Context

Week 2 added member accounts, profiles, role grants and blocks. Before more
data hangs off a member (posts, exchanges, the time-credit ledger, messages)
the project needs one agreed answer to: how an account starts, how a session
lives and ends, how roles change over time, and what happens when a member
leaves. The community rules require adults only, no public location data and
human-only moderation decisions.

## Decision

### 1. Joining

- One account per email address. Emails are trimmed and lower-cased before
  they are stored or compared; a unique index backs the check, so two
  simultaneous registrations for one address give one account and one
  `409 account.email_taken`.
- Passwords are 12–128 characters, hashed with ASP.NET Core Identity's
  `PasswordHasher` (PBKDF2). Hashes are upgraded on the next successful
  sign-in when the hasher's settings change.
- The member must confirm they are 18 or older. The time of that confirmation
  is stored, and the fallback authorization policy refuses any member without
  it. There is no age verification beyond this confirmation; members can
  report suspected minors to moderators under the
  [community rules](../community-policy/community-rules.md).
- Account data (email, password hash, sign-in counters) lives in
  `member_accounts`, apart from the profile, so profile queries never load it.
- The profile starts **hidden**. Onboarding step 2 asks the member to choose
  a visibility; nothing about them is listed until they do.

### 2. Signing in and sessions

- Sign-in answers the same `401` for an unknown email, a wrong password and a
  locked account, and verifies a dummy hash for unknown emails so the timing
  is similar.
- Five failed attempts lock the account for 15 minutes. Sign-in and
  registration are also rate limited per IP (10 per minute by default,
  `RateLimits:AuthPermitPerMinute`).
- Sessions are HttpOnly, `SameSite=Lax` cookies (`__Host-` and `Secure`
  outside Development) that last 12 hours, sliding. Unsafe requests need the
  antiforgery header, see [role matrix](../security/role-matrix.md).
- The cookie only carries the member id. Name, adult confirmation and roles
  are read from the database on every request, so a role change or a removed
  member takes effect at once without a session store.
- Sign-out clears the cookie. Sessions are not listed or revoked server-side
  yet (see Consequences).

### 3. Roles over time

- Roles are grants with a history: requested → verified → revoked. A request
  gives nothing; only an admin can verify it, never their own; the last
  verified admin cannot be revoked. Grants are never deleted, so who held a
  role and who approved it stays answerable.
- The first admin comes from the `bootstrap-admin` server command, which
  refuses to run once an admin exists.

### 4. Leaving (planned, not built)

When account deletion is built it will follow these rules, decided now so
that later tables are designed for them:

- **Deactivate** first: the profile becomes hidden, sign-in is refused, and
  open invitations and matches are withdrawn. The member can reactivate
  within 30 days by signing in through a confirmation step.
- **Delete** after 30 days, or at once on request: the email, password hash,
  profile fields, blocks and role grants are removed. Ledger entries and
  completed exchanges keep their amounts so other members' balances stay
  correct, but point to a placeholder "Former member" instead of the person.
- Moderation reports and decisions about the member are kept for the
  retention period the moderation policy sets, then removed.
- **Export** comes before delete: a member can download their profile, posts,
  exchanges and ledger entries as JSON.
- New tables that reference a member must say in their migration which of
  these cases applies (cascade, anonymize or keep).

Email verification and password reset need an outgoing mail service and are
scheduled with the notifications work. Until then the demo accounts and
`bootstrap-admin` are the only ways to reach a known account.

## Consequences

- Reading roles on every request costs one small indexed query; it is cheaper
  than invalidating sessions and is the reason role changes apply at once.
- Without a server-side session list a stolen cookie stays valid until it
  expires or the account is deleted. A session table with "sign out
  everywhere" is the planned fix if this becomes a risk before launch.
- Because deletion anonymizes rather than cascading through the ledger, every
  ledger and exchange table must allow a placeholder member.

## Alternatives considered

- **ASP.NET Core Identity's full user store:** rejected; it brings its own
  schema, UI conventions and claims caching, while CircleShift needs a small
  account table and roles read live from `role_grants`.
- **JWT access tokens:** rejected for the browser app; cookies with
  antiforgery are simpler to revoke and keep tokens out of JavaScript.
- **Hard delete with cascades:** rejected; it would change other members'
  time-credit balances.
