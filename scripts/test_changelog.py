"""Tests for changelog.py: python3 -m unittest discover -s scripts -p 'test_*.py'"""

import os
import subprocess
import tempfile
import unittest
from pathlib import Path

import changelog

ENV = {
    **os.environ,
    "GIT_AUTHOR_NAME": "t",
    "GIT_AUTHOR_EMAIL": "t@example.test",
    "GIT_COMMITTER_NAME": "t",
    "GIT_COMMITTER_EMAIL": "t@example.test",
    "GIT_AUTHOR_DATE": "2026-12-01T10:00:00Z",
    "GIT_COMMITTER_DATE": "2026-12-01T10:00:00Z",
    "GIT_CONFIG_GLOBAL": os.devnull,
    "GIT_CONFIG_NOSYSTEM": "1",
}


class ChangelogTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.repo = Path(self.tmp.name)
        self.git("init", "-q", "-b", "main")
        (self.repo / "VERSION").write_text("1.0.0-rc.1\n", encoding="utf-8")
        self.commit("docs: add readme")

    def tearDown(self):
        self.tmp.cleanup()

    def git(self, *args):
        subprocess.run(["git", "-C", str(self.repo), *args], check=True, capture_output=True, env=ENV)

    def commit(self, subject):
        (self.repo / "log.txt").open("a", encoding="utf-8").write(subject + "\n")
        self.git("add", "-A")
        self.git("commit", "-q", "-m", subject)

    def branch(self, name, *subjects):
        self.git("checkout", "-q", "-b", name)
        for subject in subjects:
            self.commit(subject)
        self.git("checkout", "-q", "main")
        self.git("merge", "-q", "--no-ff", "-m", f"Merge branch '{name}'", name)

    def test_merges_are_listed_newest_first_with_their_commits(self):
        self.branch("feat/posts", "feat(posts): add posts", "test(posts): add wildcard search")
        self.branch("fix/login", "fix(auth): reload role per request")
        text = changelog.build(self.repo)
        self.assertTrue(text.startswith("# Changelog\n"))
        self.assertIn("## 1.0.0-rc.1\n", text)
        self.assertLess(text.index("**fix/login**"), text.index("**feat/posts**"))
        self.assertIn("**feat/posts** (2026-12-01, ", text)
        self.assertIn("  - feat(posts): add posts\n  - test(posts): add wildcard search\n", text)

    def test_tagged_merges_go_under_their_tag(self):
        self.branch("feat/a", "feat: a")
        self.git("tag", "v0.9.0")
        self.branch("feat/b", "feat: b")
        text = changelog.build(self.repo)
        self.assertLess(text.index("## 1.0.0-rc.1"), text.index("**feat/b**"))
        self.assertLess(text.index("**feat/b**"), text.index("## 0.9.0"))
        self.assertLess(text.index("## 0.9.0"), text.index("**feat/a**"))

    def test_direct_commits_and_other_merges_are_ignored(self):
        self.commit("chore: direct commit on main")
        self.git("checkout", "-q", "-b", "side")
        self.commit("feat: side")
        self.git("checkout", "-q", "main")
        self.git("merge", "-q", "--no-ff", "-m", "Merge remote-tracking branch 'origin/side'", "side")
        text = changelog.build(self.repo)
        self.assertNotIn("direct commit", text)
        self.assertNotIn("side", text)

    def test_check_mode_reports_a_stale_file(self):
        self.branch("feat/a", "feat: a")
        self.assertEqual(changelog.main(["--repo", str(self.repo), "--check"]), 1)
        self.assertEqual(changelog.main(["--repo", str(self.repo)]), 0)
        self.assertEqual(changelog.main(["--repo", str(self.repo), "--check"]), 0)
        self.branch("feat/b", "feat: b")
        self.assertEqual(changelog.main(["--repo", str(self.repo), "--check"]), 1)

    def test_git_errors_exit_2(self):
        self.assertEqual(changelog.main(["--repo", str(self.repo), "--ref", "no-such-ref"]), 2)


if __name__ == "__main__":
    unittest.main()
