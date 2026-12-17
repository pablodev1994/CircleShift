# Staging deployment

Staging runs the same container images as a later production setup, with
synthetic data only. Nothing here is deployed automatically; these are the
steps an operator follows.

## Parts

```mermaid
flowchart LR
  browser[Browser] -- https --> edge[TLS edge / load balancer]
  edge -- http --> web["web container<br/>nginx: Angular build,<br/>/api and /hubs proxy"]
  web -- "http (WebSockets)" --> api["api container<br/>ASP.NET Core, 1 instance"]
  api --> pg[(PostgreSQL 17<br/>+ pgvector)]
  api --> redis[(Redis 7.4)]
```

| Part | Image / service | Notes |
|---|---|---|
| Web | `Dockerfile` target `web` (nginx-unprivileged, port 8080) | Serves the Angular build; forwards `/api/` and `/hubs/` (WebSocket upgrade, 120 s read timeout for long polling) to `API_UPSTREAM`; `/healthz` for the platform; `/health/live` (status + version only) is public, other `/health/` paths are not; HSTS when the edge forwarded https. |
| API | `Dockerfile` target `api` (aspnet 9, non-root, port 8080) | `ASPNETCORE_ENVIRONMENT=Staging`. Commands: no argument = serve; `migrate`; `seed`; `relay-messages`; `settle-sessions`; `reembed`. |
| PostgreSQL | managed PostgreSQL 17 with the `vector` extension | The only source of truth. Back it up daily. |
| Redis | managed Redis 7.4 | Readiness checks it; not yet a SignalR backplane. |

**Run exactly one API instance.** SignalR groups live in the API process and
there is no backplane yet (see
[delivery guarantees](../realtime/delivery-guarantees.md)); a second instance
would miss `MessageCreated` notices for clients connected to the other one.
Messages would still be stored and come back through history, but live chat
would look broken. The outbox relay itself is safe to run in several
processes (`FOR UPDATE SKIP LOCKED` + lease).

## Configuration

API environment variables (secrets come from the platform's secret store,
never from the image or the repository):

| Variable | Staging value |
|---|---|
| `ConnectionStrings__Postgres` | `Host=…;Port=5432;Database=circleshift;Username=…;Password=…;SSL Mode=Require` |
| `ConnectionStrings__Redis` | `<host>:6379,ssl=true,password=…,abortConnect=false` |
| `Auth__SecureCookies` | `true` (default) — session and CSRF cookies are `Secure` |
| `Deployment__TrustedProxyHops` | `1` — the web container is the one proxy in front of the API; it passes the edge's `X-Forwarded-Proto: https` on. Allowed 0–5; 0 ignores forwarded headers. |
| `Embeddings__Provider` | `mock` (no external model calls on staging) |
| `Messaging__*` | defaults (see the delivery-guarantees settings table) |

Without `Deployment__TrustedProxyHops` the API sees plain http behind the
proxy and refuses to issue Secure cookies (sign-in fails), which is the safe
failure. Never set it higher than the number of proxies you control: each
trusted hop lets a client choose the scheme and address the API records.

Web container: `API_UPSTREAM` (default `http://api:8080`).

## Release steps

1. **Build and tag images** from a clean checkout of `main`, tagged with the
   commit SHA (never `latest`):
   ```bash
   sha=$(git rev-parse HEAD)
   docker build --target api -t <registry>/circleshift-api:$sha .
   docker build --target web -t <registry>/circleshift-web:$sha .
   docker push <registry>/circleshift-api:$sha && docker push <registry>/circleshift-web:$sha
   ```
2. **Back up the database** (platform snapshot) before migrating.
3. **Migrate** with the new API image as a one-off job, before the new API
   starts. The API never migrates on start-up:
   ```bash
   docker run --rm --env-file staging-api.env <registry>/circleshift-api:$sha migrate
   # Migrations applied: N
   ```
4. **Seed the skill catalog** (idempotent; demo members are Development only):
   ```bash
   docker run --rm --env-file staging-api.env <registry>/circleshift-api:$sha seed
   ```
5. **Roll the API** (stop the old instance, then start the new one — one
   instance at a time, see above), then the web container.
6. **Check health** from the private network: `GET /health/live` → 200,
   `GET /health/ready` → 200 with `database` and `redis` Healthy. From outside:
   `GET https://<staging host>/healthz` → `ok`.
7. **First admin** (once per fresh database): register through the web app,
   then `docker run --rm --env-file staging-api.env <image> bootstrap-admin <email>`.
8. **Walk through an exchange** (below) and record the result in the
   release notes.

Rollback: redeploy the previous image tags. Migrations are forward-only on
staging; if a migration must be undone, restore the snapshot from step 2
(some `Down` methods refuse once data exists, e.g. `SessionsAndCreditLedger`).

## Exchange walkthrough on staging

Two synthetic adult accounts, Ana and Ben, in two browsers:

1. Both join, fill in a profile (visibility *members*), and set weekly
   availability.
2. Ana publishes an *offer*; Ben finds it on the board and sends an invitation.
3. Ana accepts → the conversation opens for both. Ben sends a message; Ana's
   thread shows it without reloading (live) and the inbox badge updates.
4. Turn Ana's network off for a minute (browser devtools), have Ben send two
   messages, turn it back on: the thread shows *Reconnecting…*, then both
   messages, once each.
5. Ana sends a message while offline; it stays *Sending…*, then posts once on
   reconnect (same delivery id).
6. Ben books a suggested slot; after the session time (or with a shortened
   test session), both confirm completion; the wallet shows the settlement.
7. Check the API logs: no message bodies, no passwords, no cookies.

## Local rehearsal with Compose

The `staging` profile in `compose.yaml` builds both images and runs migrate →
seed → api → web against the local PostgreSQL and Redis:

```bash
cp .env.example .env                       # set POSTGRES_PASSWORD
STAGING_SECURE_COOKIES=false docker compose --profile staging up -d --build --wait
open http://localhost:8080                 # WEB_PORT
```

`STAGING_SECURE_COOKIES=false` is only for browsing over plain http on your
own machine; keep it `true` behind TLS. Stop with
`docker compose --profile staging down`.

## Not done yet

- No hosted staging environment exists; these steps have been rehearsed
  locally (published API + nginx config) but not on a cloud platform. The
  [public demo](public-demo.md) adds a TLS edge and a smoke check on top.
- No SignalR Redis backplane (single API instance), no push notifications.
- No automated image build/publish workflow.
