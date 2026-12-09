"""Executors work only on their worktree branch: no integration, publishing or branch switching,
and tests only through scripts/test.sh."""
import json, re, sys

cmd = json.load(sys.stdin).get("tool_input", {}).get("command", "")
bad = r"git\s+(push|merge|rebase|reset\s+--hard|clean|branch\s+-[dD]|checkout\s+main|switch\s+main|worktree\s+remove)\b"
if re.search(bad, cmd):
    print("Executors cannot integrate, publish or switch branches; report to the orchestrator.", file=sys.stderr)
    sys.exit(2)
if re.search(r"\bdotnet\s+test\b", cmd) and "scripts/test.sh" not in cmd:
    print("Run tests through scripts/test.sh (e.g. scripts/test.sh --filter \"FullyQualifiedName~X\").", file=sys.stderr)
    sys.exit(2)
