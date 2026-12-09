"""SessionStart: show the active plan's open tasks and any gate files waiting for integration."""
import glob, os, re

plans = sorted(glob.glob("docs/plans/*.md"))
print("## Kodemancer status (Git wins over docs: reconcile before acting)")
for p in plans:
    text = open(p, encoding="utf-8").read()
    open_tasks = re.findall(r"^- \[ \] (.+)$", text, re.M)
    done = len(re.findall(r"^- \[x\] ", text, re.M))
    if open_tasks:
        print(f"- {os.path.basename(p)}: {done} done, {len(open_tasks)} open; next: {open_tasks[0][:100]}")
for g in sorted(glob.glob(".dev/gates/*.json")):
    if not os.popen(f"git ls-files {g}").read().strip():
        print(f"- gate not yet integrated: {g}")
