#!/usr/bin/env bash
# Records the integration gate for a task branch after the reviewer APPROVED it.
# Runs the full test suite in the branch's worktree at its current HEAD and writes
# .dev/gates/<branch>.json in the main checkout. The gate-merge hook checks this file.
# Usage: scripts/gate.sh <branch> <reviewer-verdict> [reviewer-model]
set -euo pipefail
branch="${1:?branch required}"; verdict="${2:?verdict required}"; reviewer="${3:-reviewer}"
[ "$verdict" = "APPROVED" ] || { echo "gate: verdict must be APPROVED, got '$verdict'" >&2; exit 1; }
main_root="$(git rev-parse --path-format=absolute --git-common-dir)/.."
main_root="$(cd "$main_root" && pwd)"
wt="$(git worktree list --porcelain | awk -v b="refs/heads/$branch" '/^worktree /{p=$2} /^branch /{if($2==b) print p}')"
[ -n "$wt" ] || { echo "gate: no worktree for branch $branch" >&2; exit 1; }
[ -z "$(git -C "$wt" status --porcelain)" ] || { echo "gate: worktree $wt has uncommitted changes" >&2; exit 1; }
sha="$(git -C "$wt" rev-parse HEAD)"
log="$(mktemp)"; trap 'rm -f "$log"' EXIT
if (cd "$wt" && "$main_root/scripts/test.sh") >"$log" 2>&1; then tests=pass; else tests=fail; fi
summary="$( { grep -E '^\s+Failed [A-Za-z]' "$log" | sort -u | head -5; grep -E 'Passed!|Failed!' "$log" | tail -6; } | tr '\n' ' ' | sed 's/"/\\"/g')"
safe="${branch//\//_}"
mkdir -p "$main_root/.dev/gates"
cat > "$main_root/.dev/gates/$safe.json" <<JSON
{
  "branch": "$branch",
  "reviewed_sha": "$sha",
  "verdict": "$verdict",
  "reviewer": "$reviewer",
  "tests": "$tests",
  "test_summary": "$summary",
  "recorded_at": "$(date -u +%Y-%m-%dT%H:%M:%SZ)"
}
JSON
echo "gate: $branch $sha tests=$tests -> .dev/gates/$safe.json"
[ "$tests" = pass ] || { tail -40 "$log" >&2; exit 1; }
