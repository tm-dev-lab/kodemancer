"""Blocks `git merge` of a task branch unless its gate file proves review + green tests
on exactly the branch HEAD. Merges of remote-tracking refs (origin/...) and --abort pass."""
import json, os, re, subprocess, sys

root = os.environ.get("CLAUDE_PROJECT_DIR", ".")
cmd = json.load(sys.stdin).get("tool_input", {}).get("command", "")

def block(msg: str) -> None:
    print(f"GATE: {msg}", file=sys.stderr)
    sys.exit(2)

for seg in re.split(r"&&|\|\||;|\||\n", cmd):
    m = re.search(r"^\s*(?:\w+=\S*\s+)*git\b(?:\s+-C\s+\S+)?\s+merge(?:\s+(.*)|$)", seg)
    if not m:
        continue
    rest = m.group(1) or ""
    if "--abort" in rest or "--continue" in rest:
        continue
    args = [a for a in rest.split() if not a.startswith("-") and not a.startswith("2>")]
    if not args:
        block("merge without an explicit branch")
    branch = args[-1]
    if branch.startswith("origin/"):
        continue
    gate = os.path.join(root, ".dev", "gates", branch.replace("/", "_") + ".json")
    if not os.path.exists(gate):
        block(f"no gate file for {branch}; run scripts/gate.sh {branch} APPROVED after review")
    g = json.load(open(gate))
    head = subprocess.run(["git", "-C", root, "rev-parse", branch], capture_output=True, text=True).stdout.strip()
    if g.get("verdict") != "APPROVED":
        block(f"{branch}: verdict {g.get('verdict')} != APPROVED")
    if g.get("tests") != "pass":
        block(f"{branch}: tests {g.get('tests')} != pass")
    if g.get("reviewed_sha") != head:
        block(f"{branch}: reviewed_sha {g.get('reviewed_sha')} != HEAD {head}; review and gate again")
