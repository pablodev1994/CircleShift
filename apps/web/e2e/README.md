# Browser tests

Playwright tests for onboarding, profile privacy and keyboard use:

- `onboarding.spec.ts`: the adult confirmation stops registration in the
  browser, a new profile starts hidden, the profile editor works with the
  keyboard only, sign-in returns to the page that asked for it, the skip link
  and focus after navigation.
- `hidden-profile.spec.ts`: hidden and members-only profiles stay out of the
  directory and answer like a missing profile, and blocking (done with the
  keyboard) hides both members from each other until unblocked.

Each test registers its own members with unique names, so the tests need a
migrated database but no seed, and can be rerun against the same database.

## Running

1. Start PostgreSQL, apply migrations and run the API on
   `http://localhost:5080` as in [dev setup](../../../docs/setup/dev-setup.md).
   Sign-in and registration are rate limited per IP (10 per minute); for
   repeated local runs start the API with
   `RateLimits__AuthPermitPerMinute=1000`.
2. Install the browser once: `pnpm --filter @circleshift/web exec playwright install chromium`.
3. From the repository root: `pnpm --filter @circleshift/web e2e`.

Playwright starts `ng serve` (which proxies `/api` to the API) unless
`CIRCLESHIFT_WEB_URL` points at an app that is already running.
