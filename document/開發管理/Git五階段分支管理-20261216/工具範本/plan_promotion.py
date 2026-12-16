#!/usr/bin/env python3
"""Read-only Git snapshot classifier. Never creates commits, refs or artifacts."""
import argparse
import hashlib
import json
import re
import subprocess
import sys
import unicodedata
from pathlib import Path

COMMON = {"runtime", "build", "public", "license"}
CLASSES = COMMON | {"dev_docs", "dev_tools", "tests", "sit_evidence", "forbidden"}
TARGETS = {"sit", "uat", "preprod", "prod"}
FULL_SHA = re.compile(r"^(?:[0-9a-f]{40}|[0-9a-f]{64})$")
WIN_RESERVED = {"CON", "PRN", "AUX", "NUL"} | {
    f"{name}{i}" for name in ("COM", "LPT") for i in range(1, 10)
}

def canonical(obj):
    return json.dumps(obj, ensure_ascii=False, sort_keys=True,
                      separators=(",", ":")).encode("utf-8")

def digest(obj):
    return hashlib.sha256(canonical(obj)).hexdigest()

def git(repo, *args):
    result = subprocess.run(["git", "--no-optional-locks", "-C", str(repo), *args],
                            stdout=subprocess.PIPE, stderr=subprocess.PIPE, check=False)
    if result.returncode:
        raise ValueError("Git read failed: " + result.stderr.decode("utf-8", "replace").strip())
    return result.stdout

def path_issue(path):
    if not path or path.startswith("/") or path.endswith("/") or "\\" in path:
        return "not a portable relative file path"
    for part in path.split("/"):
        if part in ("", ".", "..") or part.casefold() == ".git":
            return "invalid or reserved path component"
        if part.rstrip(" .") != part or re.search(r'[<>:"|?*\x00-\x1f]', part):
            return "Windows-invalid path component"
        if part.split(".")[0].upper() in WIN_RESERVED:
            return "Windows-reserved path component"
    if unicodedata.normalize("NFC", path) != path:
        return "non-NFC path needs explicit review"
    return None

def secret_name(path):
    parts = path.casefold().split("/")
    name = parts[-1]
    return (name in {".env", "id_rsa", "id_ed25519", "credentials.json"}
            or name.startswith(".env.")
            or name.endswith((".pfx", ".p12", ".pem", ".key"))
            or ".ssh" in parts)

def load_policy(path):
    raw = Path(path).read_bytes()
    p = json.loads(raw.decode("utf-8"))
    if p.get("schema_version") != 1 or p.get("status") not in {"draft", "reviewed"}:
        raise ValueError("unknown policy schema or status")
    if set(p.get("common_classes", [])) != COMMON:
        raise ValueError("common classes must be runtime/build/public/license")
    if set(p.get("targets", {})) != TARGETS:
        raise ValueError("policy must define the four promotion targets")
    for target in TARGETS:
        expected = COMMON | ({"tests"} if target == "sit" else set())
        if set(p["targets"][target]) != expected:
            raise ValueError(f"unsafe target classes for {target}")
    for field in ("max_blob_bytes", "evidence_max_blob_bytes", "evidence_candidate_max_bytes"):
        if type(p.get(field)) is not int or p[field] <= 0:
            raise ValueError(f"invalid limit: {field}")
    if not isinstance(p.get("rules"), list) or not p["rules"]:
        raise ValueError("missing classification rules")
    for r in p["rules"]:
        if r.get("kind") not in {"prefix", "exact"} or r.get("class") not in CLASSES:
            raise ValueError("invalid classification rule")
        path = r.get("path")
        if not isinstance(path, str) or not path:
            raise ValueError("invalid rule path")
        if r["kind"] == "prefix":
            if not path.endswith("/") or path_issue(path[:-1]):
                raise ValueError(f"invalid prefix: {path}")
        elif path_issue(path):
            raise ValueError(f"invalid exact path: {path}")
    return p, hashlib.sha256(raw).hexdigest()

def matches(r, path):
    return path == r["path"] if r["kind"] == "exact" else path.startswith(r["path"])

def read_tree(repo, sha):
    if not FULL_SHA.fullmatch(sha):
        raise ValueError("source must be an explicit full lowercase commit SHA")
    if git(repo, "cat-file", "-t", sha).strip() != b"commit":
        raise ValueError("source is not a commit")
    result = []
    for item in git(repo, "ls-tree", "-r", "-z", "-l", sha).split(b"\0"):
        if not item:
            continue
        meta, raw_path = item.split(b"\t", 1)
        mode, kind, oid, size = meta.decode("ascii").split()
        try:
            path = raw_path.decode("utf-8", "strict")
        except UnicodeDecodeError as exc:
            raise ValueError("non-UTF-8 tracked path requires review") from exc
        result.append({"path": path, "mode": mode, "type": kind, "oid": oid,
                       "size": int(size) if size != "-" else None})
    return sorted(result, key=lambda row: row["path"].encode("utf-8"))

def windows_collisions(entries):
    seen = {}
    errors = []
    for e in entries:
        path = e["path"]
        parts = path.split("/")
        for i in range(1, len(parts)+1):
            actual = "/".join(parts[:i])
            key = actual.casefold()
            previous = seen.setdefault(key, actual)
            if previous != actual:
                errors.append(f"Windows case collision: {previous} vs {actual}")
    return sorted(set(errors))

def plan(repo, policy_path, source, target):
    p, policy_sha = load_policy(policy_path)
    if target not in TARGETS:
        raise ValueError("unknown target")
    entries = read_tree(repo, source)
    include, exclude, blockers, common = [], [], [], []
    for e in entries:
        path = e["path"]
        rules = [r for r in p["rules"] if matches(r, path)]
        problems = []
        issue = path_issue(path)
        if issue:
            problems.append(issue)
        if secret_name(path):
            problems.append("possible secret filename; review without disclosing value")
        if e["mode"] not in {"100644", "100755"} or e["type"] != "blob":
            problems.append("special Git mode (symlink/submodule/other) needs explicit review")
        if len(rules) != 1:
            problems.append("unclassified path" if not rules else "overlapping classification rules")
            category = None
        else:
            category = rules[0]["class"]
            if category == "forbidden":
                problems.append("forbidden tracked path; preserve history and review")
            if e["size"] is not None and e["size"] > p["max_blob_bytes"]:
                problems.append("blob exceeds draft/reviewed policy limit; review external or LFS handling")
        row = dict(e, classification=category)
        if problems:
            blockers.append({"path": path, "reasons": problems})
            exclude.append(row)
        elif category in p["targets"][target]:
            include.append(row)
            if category in COMMON:
                common.append({k: e[k] for k in ("path", "mode", "oid")})
        else:
            exclude.append(row)
    blockers.extend({"path": None, "reasons": [msg]} for msg in windows_collisions(include))
    if not common:
        blockers.append({"path": None, "reasons": ["empty common release projection"]})
    if p["status"] != "reviewed":
        blockers.append({"path": None, "reasons": ["draft policy is not approved for integration"]})
    common_hash = digest(common)
    return {
        "tool": "read-only-classification-preview",
        "source_sha": source, "target": target, "policy_sha256": policy_sha,
        "common_tree_sha256": common_hash,
        "candidate_id": digest({"source_sha": source, "policy_sha256": policy_sha,
                                "common_tree_sha256": common_hash}),
        "included": include, "excluded": exclude, "blockers": blockers,
        "classification_ok": not blockers,
        "promotion_authorized": False,
        "limitations": [
            "No branch/ref writes, commits, network, builds or tests.",
            "No remote SHA/approval/protection checks, target diff or SIT evidence verification.",
            "Path/size checks are not full secret, LFS, dependency or licensing scans.",
            "Evidence files belong to controlled target-specific report commits, not this source projection."
        ],
    }

def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--repo", required=True)
    ap.add_argument("--policy", required=True)
    ap.add_argument("--source", required=True)
    ap.add_argument("--target", required=True, choices=sorted(TARGETS))
    args = ap.parse_args()
    try:
        result = plan(args.repo, args.policy, args.source, args.target)
    except (ValueError, OSError, KeyError, TypeError, json.JSONDecodeError) as exc:
        print(json.dumps({"error": str(exc), "promotion_authorized": False}, ensure_ascii=False))
        return 2
    print(json.dumps(result, ensure_ascii=False, indent=2))
    return 0 if result["classification_ok"] else 2

if __name__ == "__main__":
    sys.exit(main())
