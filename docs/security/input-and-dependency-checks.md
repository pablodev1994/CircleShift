# Input abuse and dependency checks

## Input scan (`Api/InputScanTests.cs`)

The test builds the route list from the API's `EndpointDataSource`, so a new
endpoint is scanned without editing the test (the inventory must stay above 60
routes, more than 20 of them reading a JSON body). Signed in as a member
(admin when the fixture can grant it), each route gets:

| Input | Values |
|---|---|
| Path segments | Script tags, attribute breakouts, SQL injection, path traversal, template and JNDI strings, bidi/zero-width characters, huge numbers, `NaN`, CR/LF header injection, 5,000 characters. Route ids are `guid`-constrained, so these never reach a handler. |
| Query strings | The same values in every query name the API reads (`q`, `limit`, `cursor`, `kind`, `after`, …). |
| Headers | Hostile `X-Forwarded-For`/`-Proto`, `Accept-Language`, `User-Agent`. |
| JSON bodies | Every known field name as a hostile string, as arrays/objects, empty/`null`/scalar bodies, truncated JSON, out-of-range numbers, prototype-pollution keys, duplicate keys, a lone surrogate, nesting 200 deep, 2,000 fields. |
| Other content types | `text/plain`, XML with an external entity, form posts, multipart — refused (4xx) on every route that reads a body. |
| Other methods | `GET/POST/PUT/DELETE/PATCH/TRACE` not registered on a path → 404/405. |

Every answer must be below 500; any body must be JSON (`application/json`
or `application/problem+json`) with `X-Content-Type-Options: nosniff`; no
`<script`/`<img`, no exception names, stack frames, `Npgsql` or `System.` type
names; no injected response header.

Found and fixed by the scan:

- Validation errors quoted the submitted value (`The value '<script>…' is not
  valid for mine.`) and JSON reader errors named .NET types and positions.
  The binding messages now name the field only and the JSON input formatter
  uses its generic message (`Program.cs`).
- API responses had no `X-Content-Type-Options`. `UseCircleShiftSecurityHeaders`
  adds `nosniff`, `X-Frame-Options: DENY` and `Referrer-Policy: same-origin`
  when the response starts (headers set earlier are cleared by the exception
  handler, which writes error envelopes). The staging nginx hides the API's
  copies and sends its own, so each header appears once.

## Concurrency

Races on the money and seat paths (concurrent bookings, completion
confirmations, `settle-sessions` runs, circle seat reservations) were checked
against PostgreSQL when each feature was built; the database constraints that
decide them are listed in the wallet and circles docs. The
[restore rehearsal](../operations/backup-and-restore.md) repeats the
settlement race on a restored copy: four `settle-sessions` processes at once
post nothing twice.

## Dependencies

CI's API job fails when `dotnet list package --vulnerable --include-transitive`
reports anything. Triage on 2026-12-17:

| Package | Finding | Action |
|---|---|---|
| `Microsoft.AspNetCore.SignalR.Common` 9.0.4 (transitive, tests only, via `SignalR.Client`) | High, GHSA-334f-vvp4-7g6p | All `Microsoft.*` 9.0.4 packages and the `dotnet-ef` tool moved to 9.0.23; the scan is clean. The running API uses the shared framework of the `aspnet:9.0` image, which carries the current patch. |

The web app has no committed lockfile yet, so `pnpm audit` is not part of CI;
add it with the lockfile.
