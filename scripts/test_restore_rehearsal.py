"""Unit tests for the rehearsal scripts (no database needed).

python3 -m unittest discover -s scripts
"""

from __future__ import annotations

import contextlib
import io
import os
import unittest
from unittest import mock

import rehearsal_data
import restore_rehearsal


def run(argv: list[str]) -> tuple[int, str]:
    err = io.StringIO()
    with contextlib.redirect_stderr(err), contextlib.redirect_stdout(io.StringIO()):
        code = restore_rehearsal.main(argv)
    return code, err.getvalue()


class ArgumentTests(unittest.TestCase):
    base = ("--api", "dotnet CircleShift.Api.dll")

    def test_refuses_database_names_that_are_not_plain_identifiers(self) -> None:
        for name in ['circle"shift', "x; DROP DATABASE y", "Upper", "", "a" * 64, "1db"]:
            with self.subTest(name=name):
                code, err = run(["--source-db", name, "--target-db", "target", *self.base])
                self.assertEqual(code, 2)
                self.assertIn("database names", err)

    def test_refuses_restoring_onto_the_source(self) -> None:
        code, err = run(["--source-db", "circleshift", "--target-db", "circleshift", *self.base])
        self.assertEqual(code, 2)
        self.assertIn("must differ", err)

    def test_parallel_runs_are_bounded(self) -> None:
        for parallel in ["0", "17"]:
            with self.subTest(parallel=parallel):
                code, _ = run(["--source-db", "a", "--target-db", "b", "--parallel", parallel, *self.base])
                self.assertEqual(code, 2)

    def test_missing_tools_stop_before_touching_a_database(self) -> None:
        with mock.patch.object(restore_rehearsal.shutil, "which", return_value=None):
            code, err = run(["--source-db", "a", "--target-db", "b", "--pg-bin", "/nonexistent", *self.base])
        self.assertEqual(code, 2)
        self.assertIn("psql not found", err)


class HelperTests(unittest.TestCase):
    def test_npgsql_connection_comes_from_the_libpq_variables(self) -> None:
        env = {"PGHOST": "db.internal", "PGPORT": "6543", "PGUSER": "circleshift", "PGPASSWORD": "secret"}
        with mock.patch.dict(os.environ, env, clear=True):
            text = restore_rehearsal.npgsql_connection("restore_1", "SSL Mode=Require")
        self.assertEqual(
            text, "Host=db.internal;Port=6543;Username=circleshift;Password=secret;Database=restore_1;SSL Mode=Require"
        )

    def test_settled_count_reads_the_cli_summary(self) -> None:
        self.assertEqual(restore_rehearsal.settled_count("Sessions settled: 3"), 3)
        with self.assertRaises(restore_rehearsal.RehearsalError):
            restore_rehearsal.settled_count("Unhandled exception")

    def test_every_audit_query_is_read_only(self) -> None:
        for name, sql in restore_rehearsal.LEDGER_AUDIT.items():
            with self.subTest(name=name):
                self.assertTrue(sql.strip().upper().startswith("SELECT"))
                for word in ("INSERT", "UPDATE", "DELETE", "DROP", "ALTER", "TRUNCATE"):
                    self.assertNotIn(word, sql.upper())


class RehearsalDataTests(unittest.TestCase):
    def test_only_a_local_http_api_is_accepted(self) -> None:
        for url in ["https://127.0.0.1:5080", "http://10.0.0.5:5080", "http://staging.example.test", "ftp://localhost"]:
            with self.subTest(url=url), contextlib.redirect_stderr(io.StringIO()):
                self.assertEqual(rehearsal_data.main(["--api-url", url, "--database", "circleshift"]), 2)

    def test_database_name_is_a_plain_identifier(self) -> None:
        with contextlib.redirect_stderr(io.StringIO()):
            self.assertEqual(rehearsal_data.main(["--api-url", "http://127.0.0.1:5080", "--database", "x'; --"]), 2)


if __name__ == "__main__":
    unittest.main()
