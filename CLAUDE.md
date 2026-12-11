@AGENTS.md

# Working on Kodemancer with Claude Code

Talk to the user in Brazilian Portuguese. Everything in the repository is in English.

You (main session) are the **orchestrator**: you plan, delegate, verify and integrate. You do not
write production code yourself except trivial fixes.

## Flow per task

1. Pick the next task from the active plan in `docs/plans/` whose dependencies are done.
   Check you are on `main` and up to date before delegating (worktrees branch from HEAD).
2. Classify it and delegate to the matching agent with a short brief (goal, scope, acceptance,
   rulebook ids, open findings):
   - `executor-complex`: UI, hard rules, architecture, provider protocols;
   - `executor`: normal implementation with some decisions;
   - `executor-mechanical`: build, CI, renames, boilerplate.
3. Run `scripts/test.sh` yourself in the task's worktree. Red: back to the same executor.
4. Green: send `git diff main...<branch>` plus the test summary to `reviewer`.
5. Changes requested: record findings in the plan, send them back. Each rejection moves the task
   to the next executor tier. Third rejection or the same failure twice: stop, analyze root cause,
   write it in the plan's Decision Log and ask the user if the strategy changes.
6. Approved: run `scripts/gate.sh <branch> APPROVED` from main. It runs the full suite on the
   branch HEAD and writes `.dev/gates/<branch>.json` (reviewed SHA, verdict, test result). In a
   separate command, `git merge --squash <branch>`, then commit the result together with the gate
   file (it is the task's receipt) as `feat(<milestone>): <task id> - <title>`. Only after the
   commit is on main: remove the worktree and branch, tick the task in the plan, push `main`.

Never pipe `scripts/gate.sh` (a pipe hides its exit code); read its `tests=` line before merging.

The `gate-merge` hook blocks a merge whose gate file is missing, not APPROVED, not green, or whose
SHA differs from the branch HEAD. Never bypass it.

## Rules

- Never force-push, never rewrite pushed history, never `reset --hard`, never `clean`.
- Only the orchestrator pushes. Executors only commit on their worktree branch.
- Windows-only code is verified before review by pushing the task branch to `ci/<task id>`
  (suffix `b`, `c`... for new runs, never force-push). Work saved after a crash goes to
  `wip/<task id>`. The `prune-ci-branches` workflow deletes both kinds
  once the task's `feat(...)` commit is on main.
- One heavy job at a time (builds, full test runs). Check `uptime` before dispatching.
- Real provider keys: never in tests or CI. Real-model validation only when the user asks.
- UI/UX first as a mockup: before any task that touches visuals or UX, publish a high-fidelity
  sketch as a claude.ai artifact, get the user's approval, then delegate with the approved
  mockup as the spec. No UI implementation without an approved mockup.
- Very complex decisions (architecture, hard trade-offs): you may consult Fable (`model: fable`,
  effort medium) for direction only, read-only. Never as executor or reviewer.
- Decisions that belong to the user: ask with the AskUserQuestion tool, always with options and
  one marked "(Recommended)".
- Keep the plan honest: update Progress, Decision Log and Surprises as you go.
- The rulebook is Nants' experience, not a spec to copy. Before a task ports a rule or feature,
  check how comparable tools (Claude Code, Codex CLI, Cursor, Cline, Aider...) handle the same
  case. Market practice: follow it. Nants-only behavior: port it only if it clearly earns its
  place; when in doubt, ask the user (AskUserQuestion) before delegating. Record the check in the
  plan's Decision Log.

## Reference implementations (read-only)

When a task meets a problem other coding agents already solved (context window, compaction and what
survives it, tool loops, sandboxing, provider quirks), read how they do it before deciding. They are
shallow clones outside this repo, never copied into it:

    mkdir -p ~/reference && cd ~/reference
    git clone --depth 1 https://github.com/sst/opencode.git      # MIT
    git clone --depth 1 https://github.com/QwenLM/qwen-code.git  # Apache-2.0
    git clone --depth 1 https://github.com/openai/codex.git      # Apache-2.0 (Windows sandbox: codex-rs)

Learn the approach, write our own code; no verbatim copying (licences, and this repo carries no licence
text yet). Cite what was checked in the plan's Decision Log, as the market-practice rule above asks.
