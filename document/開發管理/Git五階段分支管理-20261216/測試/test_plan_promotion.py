#!/usr/bin/env python3
"""Isolated fixture-only tests. No actual autoGame or remote writes."""
import importlib.util
import json
import subprocess
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
spec = importlib.util.spec_from_file_location("plan_promotion", ROOT / "工具範本" / "plan_promotion.py")
tool = importlib.util.module_from_spec(spec)
spec.loader.exec_module(tool)

def git(repo, *args):
    return subprocess.check_output(["git", "-C", str(repo), *args], stderr=subprocess.STDOUT)

class PreviewTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.base = Path(self.tmp.name)
        self.repo = self.base / "repo"
        self.repo.mkdir()
        git(self.repo, "init", "-q")
        git(self.repo, "config", "user.email", "fixture@example.invalid")
        git(self.repo, "config", "user.name", "Fixture")
        for name, data in {"src/Main.cs": "source", "tests/Test.cs": "test", "document/規格/需求.md": "開發規格",
                           "LICENSE": "license", "README.md": "manual", "AGENTS.md": "dev rules"}.items():
            self.write(name, data)
        self.commit()
        self.policy = json.loads((ROOT / "工具範本" / "branch-policy.template.json").read_text(encoding="utf-8"))
        self.policy["status"] = "reviewed"  # synthetic fixture only; not project approval.
        self.policy_path = self.base / "policy.json"
        self.save_policy()

    def write(self, name, data):
        path = self.repo / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(data, encoding="utf-8")

    def commit(self):
        git(self.repo, "add", "--", ".")
        git(self.repo, "commit", "-qm", "fixture")
        self.sha = git(self.repo, "rev-parse", "HEAD").decode().strip()

    def save_policy(self):
        self.policy_path.write_text(json.dumps(self.policy, ensure_ascii=False), encoding="utf-8")

    def run_plan(self, target="sit"):
        return tool.plan(self.repo, self.policy_path, self.sha, target)

    def test_targets_same_common_digest_and_filter(self):
        results = {target: self.run_plan(target) for target in sorted(tool.TARGETS)}
        self.assertEqual(len({r["common_tree_sha256"] for r in results.values()}), 1)
        self.assertEqual(len({r["candidate_id"] for r in results.values()}), 1)
        for target, r in results.items():
            self.assertTrue(r["classification_ok"])
            self.assertFalse(r["promotion_authorized"])
            paths = {e["path"] for e in r["included"]}
            self.assertIn("src/Main.cs", paths)
            self.assertIn("LICENSE", paths)
            self.assertNotIn("document/規格/需求.md", paths)
            self.assertNotIn("AGENTS.md", paths)
            self.assertEqual("tests/Test.cs" in paths, target == "sit")

    def test_readonly_dirty_staged_untracked_refs(self):
        self.write("src/Main.cs", "dirty")
        git(self.repo, "add", "--", "src/Main.cs")
        self.write("src/Main.cs", "staged plus unstaged")
        self.write("private.txt", "untracked")
        before = [git(self.repo, *args) for args in [("status", "--porcelain=v1"),
                  ("show-ref",), ("diff", "--binary"), ("diff", "--cached", "--binary")]]
        files = {p: p.read_bytes() for p in (self.repo/"src/Main.cs", self.repo/"private.txt")}
        r = self.run_plan()
        after = [git(self.repo, *args) for args in [("status", "--porcelain=v1"),
                 ("show-ref",), ("diff", "--binary"), ("diff", "--cached", "--binary")]]
        self.assertEqual(before, after)
        self.assertEqual(files, {p: p.read_bytes() for p in files})
        self.assertTrue(r["classification_ok"])
        self.assertNotIn("private.txt", [x["path"] for x in r["included"]+r["excluded"]])

    def test_unknown_path(self):
        self.write("unknown.txt", "new")
        self.commit()
        r = self.run_plan()
        self.assertFalse(r["classification_ok"])
        self.assertIn("unknown.txt", [b["path"] for b in r["blockers"]])

    def test_overlapping_rules(self):
        self.policy["rules"].append({"path": "src/Main.cs", "kind": "exact", "class": "dev_docs"})
        self.save_policy()
        self.assertFalse(self.run_plan()["classification_ok"])

    def test_draft_is_blocked(self):
        self.policy["status"] = "draft"
        self.save_policy()
        self.assertFalse(self.run_plan()["classification_ok"])

    def test_secret_and_oversized(self):
        self.write("config/.env", "synthetic not an actual secret")
        self.write("assets/large.bin", "x"*1024)
        self.commit()
        self.policy["max_blob_bytes"] = 512
        self.save_policy()
        r = self.run_plan()
        self.assertFalse(r["classification_ok"])
        self.assertEqual({"config/.env", "assets/large.bin"}, {b["path"] for b in r["blockers"]})

    def test_reject_branch_alias(self):
        with self.assertRaises(ValueError):
            tool.plan(self.repo, self.policy_path, "HEAD", "sit")

    def test_reject_insecure_target_policy(self):
        self.policy["targets"]["prod"].append("dev_docs")
        self.save_policy()
        with self.assertRaises(ValueError):
            self.run_plan("prod")

    def test_windows_collision(self):
        self.write("src/Other/a.cs", "a")
        self.write("src/OTHER/b.cs", "b")
        self.commit()
        self.assertFalse(self.run_plan()["classification_ok"])

    def test_special_mode(self):
        # POSIX-only synthetic symlink fixture. On Windows skip when not allowed.
        try:
            (self.repo/"src/link").symlink_to("Main.cs")
        except OSError:
            self.skipTest("symlinks not available")
        self.commit()
        self.assertFalse(self.run_plan()["classification_ok"])

if __name__ == "__main__":
    unittest.main(verbosity=2)
