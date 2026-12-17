# Backup, restore and restart rehearsal

PostgreSQL is the only source of truth: members, posts, exchanges, sessions,
the credit ledger, messages and moderation cases all live there. Redis holds
nothing that has to survive (readiness checks it; no SignalR backplane yet).
A backup is therefore one logical dump of the CircleShift database.

## Taking a backup

```bash
pg_dump -Fc --no-owner --no-privileges -d circleshift -f circleshift-$(date -u +%Y%m%dT%H%MZ).dump
```

- Use a `pg_dump` of at least the server's major version (17 for the Compose
  and staging databases).
- The dump contains personal data (emails, profiles, messages). Store it
  encrypted, with the same access rules as the database, and delete it when
  the retention period ends.
- Managed staging databases also keep the provider's daily backups; the dump
  is the copy you can restore anywhere.

## Restoring

Always restore into a **new** database, check it, then point the API at it.
Never restore over the live database.

```bash
createdb -T template0 circleshift_restore
pg_restore --exit-on-error --no-owner --no-privileges -d circleshift_restore circleshift-….dump
```

Then, with the API stopped (one instance only, see [staging](staging.md)):

1. Run the ledger audit queries from
   [credits and settlement](../wallet/credits-and-settlement.md#checking-the-ledger-by-hand);
   they must return no rows.
2. Point `ConnectionStrings__Postgres` at the restored database.
3. Run `settle-sessions` (posts journals for sessions completed but not yet
   settled when the backup was taken) and `relay-messages` (re-sends pending
   real-time notices; clients drop repeats by message id).
4. Start the API and check `/health/ready`.

Migrations are part of the dump (`__EFMigrationsHistory`). If the release you
start is newer than the backup, run `migrate` before step 3.

## Rehearsal script

`scripts/restore_rehearsal.py` does the whole drill against a copy and
checks the result. It never writes to the source and refuses a target
database that already exists.

```bash
PGHOST=127.0.0.1 PGPORT=5432 PGUSER=circleshift PGPASSWORD=… \
python3 scripts/restore_rehearsal.py \
  --source-db circleshift --target-db circleshift_restore_20261217 \
  --api "dotnet CircleShift.Api.dll" --api-dir /path/to/published/api
```

| Step | Check |
|---|---|
| Before the dump | Row count and an md5 over every row of every table in the source. |
| `pg_dump -Fc` → `pg_restore --exit-on-error` | The restored copy has the same tables, counts and digests. |
| Ledger audit | Unbalanced journals, settlements with the wrong amount or direction, more than one settlement per session, settlements of unfinished sessions, wallets below zero, a ledger that doesn't sum to zero: none. |
| Restart: `settle-sessions` once | Settles exactly the completed sessions that had no journal. |
| Restart: `settle-sessions` × 4 at once | Settles nothing more; the settlement journals are unchanged. |
| `relay-messages` twice | Runs; the ledger is still clean afterwards. |
| Whole restart | Only `credit_journals`, `credit_entries` and `message_outbox` changed. |

Exit codes: 0 passed, 1 a check failed, 2 the rehearsal couldn't run (bad
arguments, missing tools, target exists).

`scripts/rehearsal_data.py` fills a **local** database through a local API
(Development, plain http) for the drill: five fictional pairs with an
accepted exchange, three messages and a booked session each; four sessions are
moved three days into the past with psql and confirmed by both members, and
the fourth journal is removed again — the state left by a process that stopped
between completing a session and posting its credits. The CI job
`restore-rehearsal` runs both scripts on the Compose PostgreSQL 17.

### Last local run (2026-12-17)

PostgreSQL 16.16 cluster with the 16 client tools (no `pg_dump` 17 on the
machine), Release API build:

- 30 tables restored with identical counts and digests (dump ≈ 138 kB).
- All six ledger audit queries empty.
- One completed session waiting → the first `settle-sessions` settled 1;
  four parallel runs settled 0; journals unchanged.
- A copy whose earn entry was raised by 30 minutes (written with triggers off)
  failed the rehearsal: unbalanced journal, wrong settlement amount and a
  non-zero ledger, exit 1.
- Restoring onto an existing database name was refused with exit 2.
