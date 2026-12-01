# Privacy controls

What a member can control about their profile, who sees what, and where the
API enforces it. Applies to the code as of week 2 (accounts, profiles,
directory and blocks). Posts, matches, invitations and messages arrive in
later weeks and must follow the same rules; each section notes what is still
to come.

## What a profile contains

| Field | Rules | Shown to others |
|---|---|---|
| Display name | 2–60 characters, single line | Yes, when the profile is visible |
| Time zone | An IANA zone such as `America/Bogota`, checked against the server's zone database | Yes |
| Languages | Up to 8 BCP 47 tags, stored normalized (`ES` → `es`, `pt-br` → `pt-BR`) | Yes |
| Area | Optional, single line, coarse (a city or "Online only") | Yes, if set |
| Bio | Optional, up to 500 characters, no control characters | Yes, if set |
| Visibility | `hidden`, `members` or `public` | Never |
| Email, password hash, adult confirmation time | Account data | Never |

There is no field for an address, coordinates, birth date or phone number,
and the API has no way to store one. The area hint in the editor says
"Never your address".

## Visibility levels

| Level | Who can open the profile or find it in the directory |
|---|---|
| `hidden` (default) | Only the member themselves |
| `members` | Signed-in, adult-confirmed members, except anyone in a block with them |
| `public` | Anyone, including visitors who are not signed in, except blocked members |

- Every new account starts `hidden`, including accounts that existed before
  profiles were added (the `MemberProfilesRolesAndAccounts` migration set
  them all to hidden). Onboarding step 2 says so and asks the member to choose.
- The directory never lists the caller, and a hidden profile never appears in
  it for anyone.

## Blocking

- Any member can block any other member from that member's profile page. The
  confirmation step explains the effect; the blocked member is not told.
- A block hides both members from each other, whichever of them blocked.
  Today that covers the directory and profile pages; search, match
  suggestions, invitations and messages must apply the same filter when they
  are built (see [community rules](../community-policy/community-rules.md#location-and-privacy)).
- Only the blocker can lift a block, from **Your profile → Blocked members**.
  Blocking and unblocking are idempotent, and nobody can block themselves.

## One answer for "not visible"

`GET /api/v1/members/{id}` answers `404 profile.not_found` when the profile
does not exist, is hidden, is members-only and the caller is a visitor, or is
on either side of a block. The web app shows the same "Profile not available"
page for all of these, so nobody can tell a hidden or blocking member from a
missing id. The E2E test `e2e/hidden-profile.spec.ts` checks this from the
browser.

## Where it is enforced

- `ProfileService.VisibleTo` builds the visibility and block conditions into
  the SQL query, so a profile the caller may not see is never loaded into
  memory for them. The directory and the single-profile route both use it.
- Writes only go through `members/me/...`; no route accepts another member's
  id for editing (`PUT /api/v1/members/{id}` is 405).
- Directory search text is matched literally: `%` and `_` are escaped, not
  wildcards.
- The Angular guards and hidden navigation only improve the experience; the
  API makes every decision.

## What is logged

Logs name members by id only: registration, failed and locked sign-ins,
role-grant changes and blocks (`Member {BlockerId} blocked member
{BlockedId}`). Emails, passwords, display names, bios and search text are not
logged. Error responses carry a `requestId` to match a report with the log
line.

## Not built yet

- Exporting your data and deleting your account (see
  [ADR 0002](../adr/0002-account-lifecycle.md)).
- Per-field visibility (for example hiding the area from members). Today the
  whole profile follows one visibility level.
- Blocking inside posts, matches, invitations and messages, which do not exist
  yet.
