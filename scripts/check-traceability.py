#!/usr/bin/env python3
"""Acceptance-test traceability (spec 10: 'every required release test maps to evidence').

Every row in planning/acceptance-tests.csv must be backed by one of:
  * an automated test whose name or [Trait]/title carries the ID
      C#  : method named  FND_001_A_Something      or  [Trait("AcceptanceId","FND-001-A")]
      TS  : it()/test() title beginning with        FND-001-A
  * an evidence file docs/evidence/<ID>.md containing a line  `Result: PASS | BLOCKED | FAIL`
    (REQUIRED for layers 'manual' and 'ops': they cannot be proven by a unit run).

Modes
  (default)           report only; fails only on IDs referenced by tests that do not exist in the CSV
  --through T03       additionally fail if any test validated by a task <= T03 is unmapped
                      (manual/ops tests need evidence; BLOCKED evidence is reported, not failed)
  --release           every test must be mapped; every manual/ops test must have Result: PASS
"""
import argparse
import csv
import json
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
SKIP_DIRS = {"bin", "obj", "node_modules", ".git", "wwwroot", "dist", "TestResults"}

CS_METHOD = re.compile(r"\b(?:async\s+)?(?:Task|void)\s+([A-Z]{3,4})_(\d{3})_([A-Z])(?:_\w*)?\s*\(")
CS_TRAIT = re.compile(r"\[Trait\(\s*\"AcceptanceId\"\s*,\s*\"([A-Z]{3,4})-(\d{3})-([A-Z])\"\s*\)\]")
TS_TITLE = re.compile(r"\b(?:it|test)(?:\.\w+)*\(\s*[\"'`]([A-Z]{3,4})-(\d{3})-([A-Z])\b")
ANY_ID = re.compile(r"\b([A-Z]{3,4})[_-](\d{3})[_-]([A-Z])\b")


def files(base: Path, suffixes: tuple[str, ...]):
    if not base.exists():
        return
    for p in base.rglob("*"):
        if p.is_file() and p.suffix in suffixes and not (set(p.relative_to(ROOT).parts) & SKIP_DIRS):
            yield p


def scan_tests() -> dict[str, list[str]]:
    mapped: dict[str, list[str]] = {}
    sources = list(files(ROOT / "tests", (".cs", ".ts", ".tsx"))) + list(files(ROOT / "src/web/src", (".ts", ".tsx")))
    for path in sources:
        text = path.read_text(encoding="utf-8", errors="replace")
        patterns = (CS_METHOD, CS_TRAIT) if path.suffix == ".cs" else (TS_TITLE,)
        for pattern in patterns:
            for m in pattern.finditer(text):
                tid = f"{m.group(1)}-{m.group(2)}-{m.group(3)}"
                mapped.setdefault(tid, []).append(str(path.relative_to(ROOT)))
    return mapped


def scan_evidence() -> dict[str, str]:
    result: dict[str, str] = {}
    for path in files(ROOT / "docs/evidence", (".md",)):
        m = re.search(r"^Result:\s*(PASS|BLOCKED|FAIL)\b", path.read_text(encoding="utf-8"), re.MULTILINE)
        if m:
            result[path.stem] = m.group(1)
    return result


def referenced_ids() -> set[str]:
    ids: set[str] = set()
    for path in list(files(ROOT / "tests", (".cs", ".ts", ".tsx"))) + list(files(ROOT / "src/web/src", (".ts", ".tsx"))):
        for m in ANY_ID.finditer(path.read_text(encoding="utf-8", errors="replace")):
            ids.add(f"{m.group(1)}-{m.group(2)}-{m.group(3)}")
    return ids


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--through", help="require mapping for tests validated by tasks up to and including this ID, e.g. T03")
    ap.add_argument("--release", action="store_true")
    args = ap.parse_args()

    cases = list(csv.DictReader((ROOT / "planning/acceptance-tests.csv").open(encoding="utf-8")))
    features = {f["id"]: f for f in json.loads((ROOT / "planning/features.json").read_text())["features"]}
    case_ids = {c["testId"] for c in cases}
    mapped, evidence = scan_tests(), scan_evidence()

    limit = int(args.through[1:]) if args.through else (99 if args.release else 0)
    rows, failures = [], []
    for c in cases:
        tid, layer = c["testId"], c["layer"]
        task = int(features[c["featureId"]]["validationTaskId"][1:])
        needs_evidence = layer in {"manual", "ops"}
        ev, tests = evidence.get(tid), mapped.get(tid, [])
        if needs_evidence:
            state = {"PASS": "evidence-pass", "BLOCKED": "BLOCKED", "FAIL": "FAILED"}.get(ev or "", "no-evidence")
        else:
            state = "automated" if tests else ("evidence-pass" if ev == "PASS" else "unmapped")
        rows.append((tid, layer, f"T{task:02d}", state, len(tests)))
        in_scope = task <= limit
        if args.release and state != ("automated" if not needs_evidence else "evidence-pass"):
            failures.append(f"{tid} [{layer}] release requires {'passing evidence' if needs_evidence else 'an automated test'}; state={state}")
        elif in_scope and state in {"unmapped", "no-evidence", "FAILED"}:
            failures.append(f"{tid} [{layer}] validated by T{task:02d} is {state}")

    unknown = sorted(i for i in referenced_ids() if i not in case_ids)
    for i in unknown:
        failures.append(f"tests reference {i}, which is not in acceptance-tests.csv (typo?)")

    counts: dict[str, int] = {}
    for _, _, _, state, _ in rows:
        counts[state] = counts.get(state, 0) + 1
    print(f"Acceptance tests: {len(rows)} | " + ", ".join(f"{k}={v}" for k, v in sorted(counts.items())))
    for tid, layer, task, state, n in rows:
        if state != "unmapped" or (args.through and int(task[1:]) <= limit):
            print(f"  {tid:<10} {layer:<11} {task} {state}" + (f" ({n} test{'s' if n != 1 else ''})" if n else ""))
    if failures:
        print("\nTRACEABILITY FAILED", file=sys.stderr)
        for f in failures:
            print(f" - {f}", file=sys.stderr)
        return 1
    print("TRACEABILITY OK" + (f" through {args.through}" if args.through else ""))
    return 0


if __name__ == "__main__":
    sys.exit(main())
