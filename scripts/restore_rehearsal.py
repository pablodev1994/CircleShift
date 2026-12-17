#!/usr/bin/env python3
"""Restore and restart rehearsal for the CircleShift database.

Dumps a source database with pg_dump, restores it into a new database, and
checks that the copy is the same data and that restarting the API's recovery
jobs on it settles nothing twice:

1. Row count and content digest of every table in the source.
2. ``pg_dump -Fc`` → ``pg_restore --exit-on-error`` into the target, which
   must not exist yet (the rehearsal never overwrites a database).
3. The same counts and digests in the target.
4. The read-only ledger audit from docs/wallet/credits-and-settlement.md.
5. "Restart": the API's ``settle-sessions`` and ``relay-messages`` commands
   run against the restored copy, first one at a time, then several at once.
   Settlement journals are compared before and after: at most one per
   session, none for a session that isn't completed, every completed session
   settled, and the second round changes nothing.

Connection settings come from the usual libpq variables (PGHOST, PGPORT,
PGUSER, PGPASSWORD); the API command receives the same values as an Npgsql
connection string. Exit codes: 0 rehearsal passed, 1 a check failed,
2 the rehearsal could not run (bad arguments, missing tools, target exists).

Example:
    PGHOST=127.0.0.1 PGUSER=circleshift PGPASSWORD=… \\
    python3 scripts/restore_rehearsal.py --source-db circleshift \\
        --target-db circleshift_restore_20261217 \\
        --api "dotnet CircleShift.Api.dll" --api-dir /srv/circleshift-api
"""

from __future__ import annotations

import argparse
import os
import re
import shlex
import shutil
import subprocess
import sys
import tempfile
from collections.abc import Sequence
from concurrent.futures import ThreadPoolExecutor

DB_NAME = re.compile(r"^[a-z_][a-z0-9_]{0,62}$")

# Read-only audit queries; each must return no rows on a healthy ledger.
LEDGER_AUDIT = {
    "unbalanced_journal": """
        SELECT journal_id FROM credit_entries
        GROUP BY journal_id HAVING sum(delta_minutes) <> 0""",
    "settlement_wrong_amount": """
        SELECT j.id FROM credit_journals j
        JOIN exchange_sessions s ON s.id = j.session_id
        WHERE j.kind = 'session_settlement'
          AND (NOT EXISTS (SELECT 1 FROM credit_entries e
                           WHERE e.journal_id = j.id AND e.posting_type = 'spend'
                             AND e.member_id = s.learner_id AND e.delta_minutes = -s.minutes)
               OR NOT EXISTS (SELECT 1 FROM credit_entries e
                              WHERE e.journal_id = j.id AND e.posting_type = 'earn'
                                AND e.member_id = s.provider_id AND e.delta_minutes = s.minutes))""",
    "duplicate_settlement": """
        SELECT session_id FROM credit_journals
        WHERE kind = 'session_settlement'
        GROUP BY session_id HAVING count(*) > 1""",
    "settlement_for_unfinished_session": """
        SELECT j.id FROM credit_journals j
        JOIN exchange_sessions s ON s.id = j.session_id
        WHERE j.kind = 'session_settlement' AND s.status <> 'completed'""",
    "negative_wallet": """
        SELECT member_id FROM credit_entries
        WHERE member_id IS NOT NULL
        GROUP BY member_id HAVING sum(delta_minutes) < 0""",
    "ledger_not_zero_sum": """
        SELECT total FROM (SELECT coalesce(sum(delta_minutes), 0) AS total FROM credit_entries) t
        WHERE total <> 0""",
}

UNSETTLED = """
    SELECT s.id FROM exchange_sessions s
    WHERE s.status = 'completed'
      AND NOT EXISTS (SELECT 1 FROM credit_journals j WHERE j.session_id = s.id)"""

SETTLEMENTS = """
    SELECT j.session_id || ':' || j.id FROM credit_journals j
    WHERE j.kind = 'session_settlement' ORDER BY 1"""


class RehearsalError(Exception):
    """The rehearsal could not run (exit 2)."""


class Postgres:
    def __init__(self, bin_dir: str | None) -> None:
        self.bin_dir = bin_dir

    def tool(self, name: str) -> str:
        # --pg-bin first (pg_dump must be at least the server's major version), then PATH.
        candidates = [os.path.join(self.bin_dir, name)] if self.bin_dir else []
        candidates.append(shutil.which(name) or "")
        for path in candidates:
            if path and os.path.isfile(path) and os.access(path, os.X_OK):
                return path
        raise RehearsalError(f"{name} not found (put it on PATH or pass --pg-bin)")

    def run(self, args: Sequence[str]) -> str:
        result = subprocess.run(args, capture_output=True, text=True, check=False)
        if result.returncode != 0:
            # pg tools print the failing statement, never row data; keep the first lines.
            detail = (result.stderr or result.stdout).strip().splitlines()[:5]
            raise RehearsalError(f"{os.path.basename(args[0])} failed: " + " | ".join(detail))
        return result.stdout

    def rows(self, database: str, sql: str) -> list[str]:
        out = self.run([self.tool("psql"), "-X", "-q", "-A", "-t", "-v", "ON_ERROR_STOP=1", "-d", database, "-c", sql])
        return [line for line in out.splitlines() if line]


def table_digests(pg: Postgres, database: str) -> dict[str, str]:
    tables = pg.rows(
        database,
        "SELECT tablename FROM pg_tables WHERE schemaname = 'public' ORDER BY tablename",
    )
    if not tables:
        raise RehearsalError(f"database {database} has no tables in the public schema")
    digests: dict[str, str] = {}
    for table in tables:
        quoted = '"' + table.replace('"', '""') + '"'
        (line,) = pg.rows(
            database,
            f"SELECT count(*) || ' ' || md5(coalesce(string_agg(t::text, E'\\n' ORDER BY t::text), '')) FROM {quoted} t",
        )
        digests[table] = line
    return digests


def npgsql_connection(database: str, extra: str) -> str:
    parts = {
        "Host": os.environ.get("PGHOST", "127.0.0.1"),
        "Port": os.environ.get("PGPORT", "5432"),
        "Username": os.environ.get("PGUSER", ""),
        "Password": os.environ.get("PGPASSWORD", ""),
        "Database": database,
    }
    text = ";".join(f"{key}={value}" for key, value in parts.items() if value)
    return f"{text};{extra}" if extra else text


def run_api(api: Sequence[str], command: str, connection: str, cwd: str | None = None) -> str:
    env = dict(
        os.environ,
        ConnectionStrings__Postgres=connection,
        ConnectionStrings__Redis=os.environ.get(
            "CIRCLESHIFT_REHEARSAL_REDIS", "127.0.0.1:1,abortConnect=false,connectTimeout=200"
        ),
        Embeddings__WorkerIntervalSeconds="0",
        Messaging__OutboxIntervalSeconds="0",
    )
    result = subprocess.run([*api, command], capture_output=True, text=True, env=env, cwd=cwd, check=False)
    # relay-messages exits 2 when notices are left to retry; that is not a failure here.
    if result.returncode not in (0, 2):
        raise RehearsalError(f"API {command} exited {result.returncode}: {result.stderr.strip()[:300]}")
    summary = [line for line in result.stdout.splitlines() if ":" in line and not line.startswith(("info", "warn", "fail", " "))]
    return summary[-1] if summary else result.stdout.strip()[-200:]


def settled_count(summary: str) -> int:
    match = re.search(r"Sessions settled: (\d+)", summary)
    if not match:
        raise RehearsalError(f"unexpected settle-sessions output: {summary!r}")
    return int(match.group(1))


def main(argv: Sequence[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("--source-db", required=True)
    parser.add_argument("--target-db", required=True, help="new database to restore into (must not exist)")
    parser.add_argument("--api", required=True, help="command that runs the API, e.g. 'dotnet CircleShift.Api.dll'")
    parser.add_argument("--api-dir", help="working directory for the API command (where its appsettings.json is)")
    parser.add_argument("--pg-bin", help="directory searched first for psql, pg_dump and pg_restore")
    parser.add_argument("--npgsql-extra", default="", help="extra Npgsql settings for the API, e.g. 'SSL Mode=Require'")
    parser.add_argument("--parallel", type=int, default=4, help="concurrent settle-sessions runs in the restart round")
    parser.add_argument("--keep-dump", help="also keep the dump at this path")
    args = parser.parse_args(argv)

    failures: list[str] = []

    def check(condition: bool, message: str) -> None:
        print(("ok   " if condition else "FAIL ") + message)
        if not condition:
            failures.append(message)

    try:
        for name in (args.source_db, args.target_db):
            if not DB_NAME.match(name):
                raise RehearsalError(f"database names must match {DB_NAME.pattern}: {name!r}")
        if args.source_db == args.target_db:
            raise RehearsalError("source and target must differ")
        if not 1 <= args.parallel <= 16:
            raise RehearsalError("--parallel must be 1-16")
        api = shlex.split(args.api)
        if not api:
            raise RehearsalError("--api is empty")

        pg = Postgres(args.pg_bin)
        if pg.rows("postgres", f"SELECT 1 FROM pg_database WHERE datname = '{args.target_db}'"):
            raise RehearsalError(f"target database {args.target_db} already exists; pick a new name")

        before = table_digests(pg, args.source_db)
        print(f"source {args.source_db}: {len(before)} tables")

        with tempfile.TemporaryDirectory(prefix="circleshift-restore-") as work:
            dump = os.path.join(work, "circleshift.dump")
            pg.run([pg.tool("pg_dump"), "-Fc", "--no-owner", "--no-privileges", "-f", dump, "-d", args.source_db])
            if args.keep_dump:
                shutil.copyfile(dump, args.keep_dump)
            print(f"dump: {os.path.getsize(dump)} bytes")
            pg.rows("postgres", f'CREATE DATABASE "{args.target_db}" TEMPLATE template0')
            pg.run([pg.tool("pg_restore"), "--exit-on-error", "--no-owner", "--no-privileges", "-d", args.target_db, dump])

        after = table_digests(pg, args.target_db)
        check(sorted(after) == sorted(before), "restored copy has the same tables")
        changed = [table for table in before if after.get(table) != before[table]]
        check(
            not changed, "every table has the same rows (count + digest)" + (f"; differ: {', '.join(changed)}" if changed else "")
        )

        for name, sql in LEDGER_AUDIT.items():
            found = pg.rows(args.target_db, sql)
            check(not found, f"ledger audit {name}: {len(found)} rows")

        connection = npgsql_connection(args.target_db, args.npgsql_extra)
        waiting = len(pg.rows(args.target_db, UNSETTLED))
        print(f"completed sessions waiting for settlement: {waiting}")

        first = settled_count(run_api(api, "settle-sessions", connection, args.api_dir))
        check(first == waiting, f"first settle-sessions after restore settled the {waiting} waiting session(s) (got {first})")
        settlements = pg.rows(args.target_db, SETTLEMENTS)

        with ThreadPoolExecutor(args.parallel) as pool:
            runs = [pool.submit(run_api, api, "settle-sessions", connection, args.api_dir) for _ in range(args.parallel)]
            again = [settled_count(run.result()) for run in runs]
        check(sum(again) == 0, f"{args.parallel} concurrent settle-sessions runs settled nothing more ({again})")
        check(pg.rows(args.target_db, SETTLEMENTS) == settlements, "settlement journals unchanged by the repeated runs")
        check(not pg.rows(args.target_db, UNSETTLED), "every completed session has its settlement")

        relay = [run_api(api, "relay-messages", connection, args.api_dir) for _ in range(2)]
        print("relay-messages: " + " / ".join(relay))
        for name in ("duplicate_settlement", "unbalanced_journal", "ledger_not_zero_sum"):
            check(not pg.rows(args.target_db, LEDGER_AUDIT[name]), f"after restart: {name} still clean")

        final = table_digests(pg, args.target_db)
        moved = sorted(table for table in final if final[table] != after[table])
        allowed = {"credit_journals", "credit_entries", "message_outbox"}
        check(
            set(moved) <= allowed,
            "restart touched only settlement and outbox tables" + (f" (changed: {', '.join(moved)})" if moved else ""),
        )
    except RehearsalError as error:
        print(f"cannot run the rehearsal: {error}", file=sys.stderr)
        return 2

    if failures:
        print(f"{len(failures)} check(s) failed", file=sys.stderr)
        return 1
    print("restore rehearsal passed")
    return 0


if __name__ == "__main__":
    sys.exit(main())
