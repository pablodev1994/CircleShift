# Public HTTPS demo

The public demo is the [staging deployment](staging.md) with a TLS edge in
front, the fictional demo members seeded, a published demo password and a
nightly reset. It holds synthetic data only: anyone can sign in as a demo
member, and everything they write disappears at the next reset.

## Parts

```mermaid
flowchart LR
  browser[Browser] -- "https :443<br/>(http :80 → 301)" --> edge["edge<br/>nginx: TLS, X-Forwarded-Proto https"]
  edge -- "http + WebSocket upgrade" --> web["web<br/>nginx: Angular build,<br/>/api, /hubs, /health/live"]
  web -- "http + WebSocket upgrade" --> api["api (1 instance)<br/>CIRCLESHIFT_PUBLIC_DEMO=true"]
  api --> pg[(PostgreSQL 17)]
  api --> redis[(Redis 7.4)]
  cron["host cron<br/>demo-reset"] -. "reset-demo --yes" .-> pg
```

| File | Purpose |
|---|---|
| `compose.demo.yaml` | Overrides the `staging` profile of `compose.yaml`: public-demo environment for migrate/seed/api, `seed --demo-members`, web no longer published, `edge` and `demo-reset` services (profile `demo`). |
| `infra/public-demo/edge.conf.template` | TLS edge: certificate from `DEMO_CERT_DIR`, http → https redirect (except `/.well-known/acme-challenge/`), WebSocket upgrade, 120 s read timeout for long polling, replaces any client `X-Forwarded-For`. |
| `infra/staging/nginx/default.conf.template` | Web container: HSTS when the edge forwarded https, `/health/live` (status + version only) public, other `/health/` paths 404. |
| `scripts/demo_smoke.py` | Outside-in check (below). |
| `.github/workflows/demo-monitor.yml` | Runs the smoke check every 30 minutes. |

## Safety settings the API enforces

With `CIRCLESHIFT_PUBLIC_DEMO=true` outside Development the API refuses every
command — serve, `migrate`, `seed`, `reset-demo` — and prints only codes
(`public_demo: <code>`, exit 1) while any of these hold
(`services/api/src/CircleShift.Api/Deployment/PublicDemoChecks.cs`):

| Code | Cause | Fix |
|---|---|---|
| `insecure_cookies` | `Auth__SecureCookies=false` | Leave it `true`; the demo is https only. |
| `forwarded_headers_off` | `Deployment__TrustedProxyHops` < 1 | `2` with the edge + web proxies of `compose.demo.yaml`. Without it the API sees plain http and Secure antiforgery refuses every sign-in. |
| `weak_demo_password` | `CIRCLESHIFT_DEMO_PASSWORD` missing or shorter than 16 characters | The password is published; make it long and unique to this install. |
| `embeddings_not_mock` | `Embeddings__Provider` is not `mock` | Visitors' posts are never sent to an outside model service. |

The public-demo flag is also what lets `seed --demo-members` and
`reset-demo --yes` run outside Development. `reset-demo` still refuses a
database that holds any non-demo member (see
[v1 scope](../release/v1-scope.md)), so pointing the demo settings at a real
database deletes nothing.

## Setting it up on one host

1. DNS: point `DEMO_HOST` at the host; open ports 80 and 443 only.
2. Certificate: e.g. `certbot certonly --standalone -d $DEMO_HOST` before the
   first start (later renewals: webroot `/var/www/acme` or a short stop);
   copy or link `fullchain.pem` and `privkey.pem` into `DEMO_CERT_DIR`
   (readable by uid 101, the nginx-unprivileged user).
3. `.env` next to `compose.yaml`:
   ```bash
   POSTGRES_PASSWORD=<random>
   CIRCLESHIFT_DEMO_PASSWORD=<random, 16+ characters; this one is published>
   DEMO_HOST=demo.example.org
   DEMO_CERT_DIR=/etc/circleshift-demo/certs
   ```
4. Start (builds the images, migrates, seeds the catalog and demo members):
   ```bash
   docker compose -f compose.yaml -f compose.demo.yaml --profile staging --profile demo up -d --build --wait
   ```
5. Nightly reset (host crontab, 04:00 UTC):
   ```cron
   0 4 * * * cd /srv/circleshift && docker compose -f compose.yaml -f compose.demo.yaml --profile demo run --rm demo-reset >> /var/log/circleshift-demo-reset.log 2>&1
   ```
   The reset empties every table in one transaction and seeds the demo
   scenario again; the running API keeps serving (sessions of deleted rows
   simply sign out). Exit 1 = refused, nothing deleted.
6. Run the smoke check (below) and publish the demo URL with the sign-in
   list from [demo profiles](../product/demo-profiles.md) and the password.

Keep exactly one API instance (no SignalR backplane, see
[staging](staging.md)).

## Smoke check

```bash
DEMO_SMOKE_PASSWORD=<published password> python3 scripts/demo_smoke.py https://$DEMO_HOST \
  --expect-version "$(cat VERSION)" --check-redirect
```

Read-only and standard library only. Ten checks (eleven with
`--check-redirect`): `/healthz`; `/health/live` healthy with the expected
version; `/health/ready` not public; app shell with `nosniff` and
`X-Frame-Options: DENY` exactly once and HSTS; http → https redirect; CSRF
cookie (Secure); demo sign-in with a Secure, HttpOnly session cookie; hub
negotiate refused without a session; **SignalR over WebSockets through both
proxies** (upgrade 101 + JSON protocol handshake); **SignalR over long
polling** (handshake reply on a poll); sign-out, after which `/api/v1/auth/me`
is 401. It creates no posts, exchanges or messages. Exit 0 all passed, 1 a
check failed, 2 usage error or demo unreachable. Plain http is accepted only
for loopback hosts; `--ca-file` trusts a self-signed rehearsal edge. The
password, cookies and tokens are never printed.

`demo-monitor.yml` runs it every 30 minutes (and on demand) with repository
variables `DEMO_URL` and `DEMO_EXPECT_VERSION` (optional) and the secret
`DEMO_SMOKE_PASSWORD`; it does nothing until `DEMO_URL` is set. A failed run
is the alert (GitHub notifies on failed scheduled workflows).

## Rehearsal (2026-12-17)

On one machine without Docker: the published Release API
(`ASPNETCORE_ENVIRONMENT=Staging`, public-demo settings, PostgreSQL 17 +
Redis 7.0), nginx 1.24 running the web template (Angular build, upstream the
API) and the edge template (self-signed certificate) on loopback ports.

- Unsafe settings → `public_demo: insecure_cookies`, `forwarded_headers_off`,
  `weak_demo_password`, exit 1, nothing started.
- `migrate`, `seed --demo-members` twice (second run adds nothing); without
  the flag, Staging refuses demo members.
- Smoke check 10/10 through the edge, including WebSockets and long polling;
  wrong password → `sign_in` fails, exit 1; no password → exit 2.
- `reset-demo --yes` while the API served (29 tables emptied, demo seeded
  again) → smoke check 10/10 again. The API log holds no password.
- Plain http on the edge → 301 to https.

## Not done

- No hosted instance exists yet; the steps above have only been rehearsed
  locally (the Compose files have not been run with Docker here).
- Certificate renewal is the operator's (certbot) job; the edge only reads
  the files. Reload the edge after renewal:
  `docker compose -f compose.yaml -f compose.demo.yaml exec edge nginx -s reload`.
- No rate limit at the edge beyond the API's own sign-in limit.
