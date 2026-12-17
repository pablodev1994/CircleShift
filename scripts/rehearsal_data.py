#!/usr/bin/env python3
"""Synthetic data for the restore rehearsal (never for a shared database).

Drives a local API (Development, plain http) to create five fictional pairs of
members, each with a published offer, an accepted exchange, a conversation
with three messages and a booked session. Four sessions are then moved three
days into the past with psql (the API clock can't move) and confirmed by both
members, which settles them; the fourth journal is then deleted again, as if
the process had stopped between completing the session and posting its
credits, so the rehearsal's `settle-sessions` has exactly one session to
recover. The fifth session stays scheduled.

Needs psql and the libpq variables (PGHOST, PGPORT, PGUSER, PGPASSWORD) for the
database behind the API. Only loopback API addresses are accepted.

    python3 scripts/rehearsal_data.py --api-url http://127.0.0.1:5080 --database circleshift
"""

from __future__ import annotations

import argparse
import datetime as dt
import http.cookiejar
import json
import re
import shutil
import subprocess
import sys
import urllib.error
import urllib.parse
import urllib.request
import uuid
from collections.abc import Sequence
from typing import Any

PASSWORD = "rehearsal-only-password"
DAYS = ["monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday"]


class Client:
    def __init__(self, base: str) -> None:
        self.base = base
        self.jar = http.cookiejar.CookieJar()
        self.opener = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(self.jar))

    def call(self, method: str, path: str, body: Any = None, expect: Sequence[int] = (200,)) -> Any:
        data = None if body is None else json.dumps(body).encode()
        request = urllib.request.Request(self.base + path, data=data, method=method)
        if data is not None:
            request.add_header("Content-Type", "application/json")
        token = next((cookie.value for cookie in self.jar if cookie.name.endswith("XSRF-TOKEN")), None)
        if token:
            request.add_header("X-XSRF-TOKEN", token)
        try:
            with self.opener.open(request, timeout=30) as response:
                status, raw = response.status, response.read()
        except urllib.error.HTTPError as error:
            status, raw = error.code, error.read()
        if status not in expect:
            code = json.loads(raw).get("code") if raw.startswith(b"{") else None
            raise SystemExit(f"{method} {path}: {status} {code}")
        return json.loads(raw) if raw else None


def psql(database: str, sql: str) -> str:
    tool = shutil.which("psql")
    if not tool:
        raise SystemExit("psql not found")
    result = subprocess.run(
        [tool, "-X", "-q", "-A", "-t", "-v", "ON_ERROR_STOP=1", "-d", database, "-c", sql],
        capture_output=True,
        text=True,
        check=False,
    )
    if result.returncode != 0:
        raise SystemExit("psql failed: " + result.stderr.strip()[:300])
    return result.stdout.strip()


def member(base: str, label: str) -> Client:
    client = Client(base)
    client.call("GET", "/api/v1/auth/csrf", expect=(200, 204))
    name = f"Rehearsal {label}"
    client.call(
        "POST",
        "/api/v1/auth/register",
        {
            "email": f"rehearsal-{label}-{uuid.uuid4().hex[:8]}@example.test",
            "password": PASSWORD,
            "displayName": name,
            "timeZoneId": "UTC",
            "confirmedAdult": True,
        },
        expect=(201,),
    )
    client.call(
        "PUT",
        "/api/v1/members/me/profile",
        {
            "displayName": name,
            "timeZoneId": "UTC",
            "bio": None,
            "languages": [],
            "areaLabel": None,
            "visibility": "members",
        },
    )
    client.call(
        "PUT",
        "/api/v1/members/me/availability",
        {
            "timeZoneId": "UTC",
            "windows": [{"day": day, "start": "00:00", "end": "24:00"} for day in DAYS],
        },
    )
    client.call("POST", "/api/v1/wallet/bootstrap", expect=(200, 201))
    return client


def main(argv: Sequence[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("--api-url", required=True)
    parser.add_argument("--database", required=True)
    args = parser.parse_args(argv)

    url = urllib.parse.urlsplit(args.api_url)
    if url.scheme != "http" or url.hostname not in ("127.0.0.1", "localhost", "::1"):
        print("only a local API over http is accepted", file=sys.stderr)
        return 2
    if not re.fullmatch(r"[a-z_][a-z0-9_]{0,62}", args.database):
        print("unexpected database name", file=sys.stderr)
        return 2
    base = args.api_url.rstrip("/")

    first_start = (dt.datetime.now(dt.UTC) + dt.timedelta(hours=14)).replace(minute=0, second=0, microsecond=0)
    sessions: list[tuple[Client, Client, str]] = []
    for pair in range(5):
        provider, learner = member(base, f"p{pair}"), member(base, f"l{pair}")
        post = provider.call(
            "POST",
            "/api/v1/posts",
            {
                "kind": "offer",
                "skill": "gardening",
                "title": f"Rehearsal lesson {pair}",
                "body": "Pots, soil and watering.",
                "sessionMinutes": 60,
                "publish": True,
            },
            expect=(201,),
        )
        exchange = learner.call("POST", "/api/v1/exchanges", {"postId": post["id"]}, expect=(201,))
        exchange = provider.call("POST", f"/api/v1/exchanges/{exchange['id']}/accept", {"version": exchange["version"]})
        conversation = learner.call("POST", "/api/v1/conversations", {"exchangeId": exchange["id"]}, expect=(200, 201))
        for n in range(3):
            (learner if n % 2 else provider).call(
                "POST",
                f"/api/v1/conversations/{conversation['id']}/messages",
                {"clientMessageId": str(uuid.uuid4()), "body": f"Rehearsal note {n}"},
                expect=(201,),
            )
        start = (first_start + dt.timedelta(hours=2 * pair)).isoformat().replace("+00:00", "Z")
        session = learner.call(
            "POST",
            "/api/v1/sessions",
            {"exchangeId": exchange["id"], "exchangeVersion": exchange["version"], "start": start},
            expect=(201,),
        )
        sessions.append((provider, learner, session["id"]))

    past = ",".join(f"'{session_id}'" for _, _, session_id in sessions[:4])
    psql(
        args.database,
        f"""
        BEGIN;
        SET LOCAL session_replication_role = replica;
        UPDATE exchange_sessions
           SET start_at = start_at - interval '3 days', end_at = end_at - interval '3 days'
         WHERE id IN ({past});
        UPDATE session_bookings
           SET start_at = start_at - interval '3 days', end_at = end_at - interval '3 days'
         WHERE session_id IN ({past});
        COMMIT;""",
    )
    for provider, learner, session_id in sessions[:4]:
        for client in (provider, learner):
            revision = client.call("GET", f"/api/v1/sessions/{session_id}")["revision"]
            client.call("POST", f"/api/v1/sessions/{session_id}/confirm-completion", {"revision": revision})

    lost = sessions[3][2]
    psql(
        args.database,
        f"""
        BEGIN;
        SET LOCAL session_replication_role = replica;
        DELETE FROM credit_entries WHERE journal_id IN (SELECT id FROM credit_journals WHERE session_id = '{lost}');
        DELETE FROM credit_journals WHERE session_id = '{lost}';
        COMMIT;""",
    )
    settled = psql(args.database, "SELECT count(*) FROM credit_journals WHERE kind = 'session_settlement'")
    print(f"sessions: 5 booked, 4 completed, {settled} settled (1 left for settle-sessions)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
