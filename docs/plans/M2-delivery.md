# M2: Delivery with proof

Living plan (ExecPlan style). Update Progress, Decision Log and Surprises as work happens.

## Purpose

Turn the M1 core into the delivery engine of BLUEPRINT §4: a spec with tasks stored as readable
files under `.kodemancer/`, one worktree per task, proof commands run by the app, an independent
reviewer, a squash integration gated in code, a receipt per task, and an idempotent resume after a
killed process. Headless (CLI); no UI (M3, mockups first). Git is embedded through LibGit2Sharp
(BLUEPRINT §3), introduced by M2-01.

Exit criterion (BLUEPRINT §8): delivers a 5-task spec unattended and survives a killed process
mid-run. CI proves it with the scripted fake provider on Linux and windows-latest (M2-14); the
owner runs it once with real models (M2-21).

Starting point (2026-12-10): M1-18b/M1-18c (shell) open, M1 exit eval not run. M2-00..M2-04 can
start now; M2-07 uses whatever shell M1 ships; M2-14 needs M1 closed.

Size (principle 5): shipped code is about 24.7k raw lines (about 19.3k non-blank, non-comment)
before M2. M2 budget: about 6.5k non-blank lines (about 5.3k on the exit path, 1.2k in the tail).
Counting method and v1 target: owner decision O1. A task that exceeds its estimate by 30% stops for
a decision.

Not in M2: media slots, lessons and AGENTS.md updates (RPL-056/057), model-based recovery (Q12),
arbitration (Q10), finding recurrence triggers and executor-run reuse (Q14), renumbering
(DLV-012), parallel tasks, push/PR.

## Tasks

Tier (of the task in this plan, i.e. which Claude Code agent builds it): `mechanical` →
executor-mechanical, `normal` → executor, `complex` → executor-complex. Not the product's task
tiers (`simple`/`normal`/`complex`, BLUEPRINT §4).
Order is dispatch order. "Win CI" = verified on `ci/<id>` before review.

### Exit path

- [x] **M2-00** Size report: `scripts/loc.sh` prints non-blank, non-comment lines per shipped
  project (no `obj`/`bin`); CI prints it, no gate. Tier mechanical. Deps none.
- [x] **M2-01** LibGit2Sharp spike (throwaway, `ci/M2-01`, Linux + Win CI): worktree add/attach/
  remove incl. Windows file locks and retry; in-memory squash (`ObjectDatabase.MergeCommits` →
  tree → single-parent commit, no hooks, no signing); ref advance with old-tip check; autocrlf and
  `.gitattributes`, long paths; nested `.git`; filter drivers and fsmonitor never run; native
  binaries for win-x64/arm64 and publish size; `*.lock` left by a killed call. Numbers in the
  Decision Log; stop and ask on failure. Tier complex. Rules DLV-085, 087, 089; ch03 q3, q4.
- [x] **M2-02** Git core (`Core/Git`): open by explicit path ignoring `GIT_DIR`-style variables
  (DLV-087); validate ids and refs (DLV-007); per-commit identity fallback (DLV-084); broad staging
  through exactly one function, lock-tested (DLV-086); detach nested repos, never stage gitlinks
  (DLV-085); byte-exact rename-aware status (DLV-088); find the integration commit by exact prefix
  across history, reverts excluded (DLV-001/002); in-memory squash into an unreferenced candidate;
  tree compare excluding `.kodemancer/` (DLV-062); ref advance only from the expected tip. Tier
  complex. Deps M2-01. Est. 600.
- [x] **M2-03** Worktree lifecycle: location `<local data>/Kodemancer/worktrees/<repo-hash>/<spec>/
  <task>`; task branch `kodemancer-task/<spec>/<task>`, integration branch `kodemancer/<spec>`
  (distinct prefixes: Git cannot hold `a/b` and `a/b/c`); create, attach or refuse (DLV-021); a
  dirty worktree is never removed (DLV-025); orphan removal confined to the app's root (DLV-026);
  cleanup failure never undoes DONE (DLV-027); worktree then branch (DLV-028); `core.autocrlf=false`,
  `.gitattributes` honoured, long paths (DLV-089); stale `*.lock` cleared only in app-owned git dirs
  after the run lock proves the old process dead. Tier complex, Win CI. Deps M2-02. Est. 400.
- [x] **M2-04** Spec, task and state files: spec = Markdown + YAML front matter (id, title,
  status) with Context, Approach, Assumptions, Global Acceptance Criteria (RPL-015/016, no test
  command fields); task (agent-written): `id`, `title`, `depends_on`, `scope` globs, `tier` (simple|normal|complex),
  `skills`, `proof` (list of commands), `covers`, body with Objective and numbered criteria
  (RPL-017/018); orchestrator state agents never write: `.kodemancer/state/<spec>.json` (status,
  attempts, tier per attempt, tested/reviewed/rejected SHAs, findings, block code and class
  DLV-008/009, needs-you records, approval hash per task file); `spend.jsonl` appended per model
  call; atomic writes with compare-before-write (DLV-005/006); run lock (PID + start time);
  `.kodemancer/.gitignore` for `state/` and logs; receipt model (§6, DLV-090). YamlDotNet (MIT) for
  front matter. Tier normal. Deps none. Est. 550.
- [x] **M2-05** Plan checks and approval: topological order with natural-id ties (DLV-010);
  missing deps and cycles, cycle members only (DLV-011); 6+ criteria = `too_large` (RPL-018); scope
  cites and coverage are warnings (RPL-030/031, DLV-091); scope never covers `.kodemancer/` or
  `.git/`; every task has at least one proof entry that is one command, not denied by the built-in
  list. Autonomy (§4.1): Guided/Supervised wait for `approve`; Autonomous self-approves unless the
  planner has an open question, a threshold is exceeded, or a proof command would not be Allow.
  Approval creates the integration branch and commits spec and tasks there. Tier normal. Deps
  M2-02, M2-04. Est. 350.
- [x] **M2-06** Proof runner: each entry exactly as written, through the command preparation path
  and the Job Object runner, in the task worktree; per-command timeout (600 s default), 64 KiB tail
  (DLV-032); evidence bound to the tested SHA and a hash of the proof list (DLV-031), redacted
  (DLV-048); failure signature = exit code, timeout, failed entry index, normalized lines (DLV-034);
  max 3 cycles, same failure twice → BLOCKED (DLV-033/035); silent pass warns (DLV-040); one flaky
  rerun per attempt, recorded, reviewer must acknowledge (DLV-037); unresolvable/unspawnable
  program = Environmental `missing_program` (DLV-039, Windows signals). Tier normal, Win CI. Deps
  M2-04. Est. 400.
- [x] **M2-07** Executor session: brief (objective, criteria, scope, proof list, task skills 2 KiB
  each, open findings, last failure tail, progress block after interruption; RPL-003, RPL-022);
  scope write gate on `IWriteGate` (outside scope → refused with a hint to submit `needs_scope`);
  `submit_result` (RPL-004: per-criterion status and evidence, finding answers fixed/test_added/
  contested as data, warnings, summary, typed `needs_scope` and `question`); at most 2 re-asks on
  structural gaps (RPL-020 a-c via `IFinalCheck`); the app commits leftovers after verifying
  worktree and branch (DLV-022); per-task budget from persisted spend; `host_setup_needed`,
  `needs_scope`, `question` and pending approvals park the task as Needs you, not an attempt;
  `ask_architect` removed; command settings keyed by the main repo, sandbox root = worktree; prompt
  ≤ 60 lines, tested (RPL-060). Tier complex. Deps M2-03, M2-04, M2-06. Est. 600.
- [x] **M2-08** Verdict contract (pure): strict JSON (RPL-006 without arbitration fields), one
  repair request (RPL-005); invalid: APPROVED with a HIGH, CHANGES_REQUESTED without findings,
  duplicate ids, HIGH without `failure_scenario` (DLV-051); every non-manual criterion met
  (DLV-052, RPL-044, RPL-048); low confidence never blocks (DLV-053); findings list by id kept or
  closed; one demotion (finding on a file outside the diff → observation); `weakens_checks` raises
  the §4.1 escalation; flaky pass must be acknowledged. Tier normal. Deps M2-04. Est. 300.
- [x] **M2-09** Reviewer session: facts assembled by the app (DLV-050): criteria, `base...HEAD`
  diff within a budget (smallest files first, omitted listed), each proof entry as `$ cmd` plus the
  app's output (RPL-042), executor claims labelled as claims, open findings, other tasks out of
  scope (RPL-043); read-only tools plus `diff_file`, no `run_command` (LTP-039; O3); cross-lab
  through `TierResolver`; cited evidence paths checked against the reviewed tree with one re-ask,
  still invalid = unverified = not met (DLV-055, RPL-038). Tier complex. Deps M2-02, M2-06, M2-08.
  Est. 400.
- [x] **M2-10** Integration service: side-effect-free guards (APPROVED and `reviewed_sha` == HEAD,
  else back to IN_REVIEW; clean worktree; branch exists); persist INTEGRATING first (DLV-004/067);
  candidate squash `feat(<spec>): <task> - <title>` with the receipt in its tree (DLV-063, O4); tree
  minus `.kodemancer/` equal to the tested tree → reuse evidence (DLV-062), else rerun the proof in a
  scratch worktree of the candidate and on failure discard and BLOCK `base_tests_failed` (Q15,
  replaces DLV-064); advance the ref only from the expected tip; DONE after that; then cleanup; the
  only path to integration (DLV-066), never cancelled mid-way (DLV-068). Tier complex. Deps M2-02,
  M2-03, M2-06. Est. 450.
- [x] **M2-11** Delivery runner (state machine, ch03 §1.2 minus model recovery): one task at a time
  in topological order, stop at the first BLOCKED or report Stalled (DLV-013, DLV-003); test cycles
  inside an attempt; attempts counted on rejection only, max 3 (DLV-070); tier escalation as a
  policy parameter, default BLUEPRINT §4 (O2); rejection on the same HEAD → BLOCKED `stalled`
  (DLV-057); interrupted session → new session, not a review (RPL-022); task and spec budget caps
  escalate; Supervised waits before integration; BLOCKED carries facts and 1-4 code-generated
  options (Q12), resumed by `unblock`. Tier complex. Deps M2-05, M2-07, M2-09, M2-10. Est. 500.
- [x] **M2-12** Reconciler and resume: pure (state, Git view) → actions, deterministic and
  idempotent (DLV-080/081); INTEGRATING without commit stays and rechecks every guard (ch03 q1);
  DONE without commit → reintegrate (DLV-001); IN_PROGRESS → commit WIP, new session with progress
  block; orphan sweep; fail closed without a base (DLV-082); stale run lock and git `*.lock`; named
  crash-point seam for tests. Tier complex. Deps M2-11. Est. 350.
- [x] **M2-13** CLI delivery commands: `plan` (stub until M2-16, reads a hand-written spec folder),
  `approve`, `deliver` (reconcile then run; re-running = resume), `status`, `unblock <spec> <task>
  --option <id>`, `accept` (Supervised), `receipt`, `report` (code-generated from receipts: cost,
  pending; RPL-011 facts); exit code 11 "needs you"; one JSONL log per task session; README and
  `--help`. Tier normal. Deps M2-11, M2-12. Est. 450.
- [x] **M2-14** Scripted exit eval (CI): keyed fake backend answering from (role, task, attempt,
  cycle), correct after restart; fixture repo and 5-task spec with dependencies (one proof failure
  once, one rejection once, then pass), proofs from data via `{tool:<id>}` (principle 8); asserts 5
  DONE, one `feat(...)` per task, receipts consistent with Git, no leftover worktrees/branches,
  spend recorded. Kill tests: (a) in-process crash at every named checkpoint → `deliver` → same end
  state; (b) real kill of a test-only host at seeded random times on Linux and windows-latest until
  COMPLETED, final tree equal to an uninterrupted run, receipts equal apart from timestamps. Tier
  complex, Win CI. Deps M2-13, M1 closed. Est. 250 (Testing).
- [x] **M2-15** Host-setup resume (Decision Log M1 Q2): the parked task waits;
  `kodemancer setup-done <spec> <task>` refreshes the environment from the registry (HKCU/HKLM
  `Environment`), runs the verify command non-elevated, resumes the same attempt; nothing counted.
  Tier normal, Win CI. Deps M2-11. Est. 150.

### Tail (off the exit path; Nants-only parts behind a flag and measured)

- [x] **M2-16** Planner (triage and spec): Deep tier, read-only tools plus `write_plan` (only
  under `.kodemancer/specs/<id>/` and proposed skill files); at most 4 questions with options and a
  recommendation, answered interactively or with `--decide` (RPL-033); state snapshot per turn
  (RPL-036); one in-turn correction from plan checks (RPL-030); README rule as one prompt line
  (Q18); proof chosen per task (principle 9); prompt ≤ 60 lines. Tier complex. Deps M2-05. Est. 450.
- [x] **M2-17** One plan-review pass (Q11): reviewer `issues` JSON (RPL-007 kinds, max 8) shown at
  approval, no rounds; flag, default off until M2-21 shows a gain. Tier normal. Deps M2-16. Est. 150.
- [x] **M2-18** Final verification (O5): rerun every proof list on the integration tip in a scratch
  worktree; reviewer judges global criteria with the evidence check; failure → one `final_fix` task
  confirmed by a human; second failure → complete with the failure reported (DLV-095, RPL-045);
  flag. Tier normal. Deps M2-11, M2-09. Est. 300.
- [x] **M2-19** Deliver to the user's branch (O4): at COMPLETED fast-forward the user's base branch
  only if it has not moved and the checkout is clean, else leave the branch and say so; never
  touches a dirty checkout. Tier normal, Win CI. Deps M2-13. Est. 150.
- [x] **M2-20** Plan and docs sync: rulebook ch03/ch04 notes, BLUEPRINT wording after O1-O5
  (principle 5 loses the line number). Tier mechanical. Deps owner answers (given 2026-12-10).
- [ ] **M2-21** Real-model exit run (owner): plan a 5-task spec on a sample repo, approve,
  `deliver`; kill the process tree mid-executor, mid-review and mid-integration, `deliver` again;
  record cost, receipts, reruns, loop extras on/off (M1 Q6), M2-17/M2-18 on/off. Deps M2-14, M2-16.
- [x] **M2-22** Command-check hardening (follow-up from M2-06 review; Core/Permissions and
  Tools/Commands): cap `CommandShape.Expand` (wrapper count and expansion count; over the cap the
  command is refused, never approved: `env` x150 did not finish in 200 s); refuse
  `git -c alias.*=!…`, `wsl` without `-e`/`--exec` and `conhost <cmd>` as inline-shell wrappers;
  deny a force push through a `+refspec`; mask the credential after `Authorization: Basic`;
  have `HeadTailBuffer` return the real head/tail cut positions so `DropCutLines` cannot be fooled
  by a forged marker. Tier complex. Deps M2-06. Before M2-05 reuses `ProofEntryCheck`.
- [x] **M2-23** State file contention on Windows (follow-up from the M2-18 CI flake, DLV-006): our
  own concurrent loads must never make a save or a load fail; robust retry or in-process
  coordination, stronger sharing test. Tier normal, Win CI. Deps M2-04. Est. 80.

- [x] **M2-24** Escalation policy per O2: default `TierEscalation.FromSecondRejection` (a test-gate
  block counts as a rejection); when the human resumes a BLOCKED task, the tier resets to the
  planned tier. Tier normal. Deps M2-11. Est. 60.
- [x] **M2-25** Advance a checked-out base (O4): when the user's base branch is checked out, has not
  moved, and the checkout is clean (no tracked changes, no untracked or ignored files the
  fast-forward would overwrite), fast-forward it and update the working tree; any doubt → keep the
  printed command (M2-19). Never overwrite a user file. Tier complex, Win CI. Deps M2-19. Est. 200.
- [x] **M2-26** Automatic final fix in Autonomous mode (O5): the `final_fix` task is created and
  delivered without confirmation in Autonomous mode; other modes keep the confirmation; the second
  failure still completes with the failure reported. Tier normal. Deps M2-18. Est. 80.

- [x] **M2-27** Deterministic state sharing test (follow-up from two Windows CI failures of the M2-23
  test): release the contending handle from a dedicated thread once the save is seen retrying;
  limits relative to `SharedFile.Budget`. Tier mechanical. Deps M2-23.
- [x] **M2-28** Stale lock of the worktree-add branch after a kill (found by the M2-14 kill eval on
  Windows): after a proven takeover, clear `refs/heads/<AdminName(spec, task)>.lock` for the spec's
  task ids only; never `packed-refs.lock` or the main `index.lock`. Tier normal. Deps M2-12, M2-14.
- [x] **M2-29** One feature at a time per project (owner, mockup review): a project-level delivery
  lock so only one spec delivers at a time; `deliver` on another spec while one is active (running,
  or BLOCKED/needs-you) refuses with a coded error naming the active spec, or queues it (the CLI
  refuses; the app's queue is M3); crash takeover follows the existing run-lock rules. Tier normal.
  Deps M2-12, M2-13.

- [x] **M2-30** Final fix runs by itself in Guided (owner, revises O5): the automatic confirmation of
  M2-26 applies to every mode except Supervised; `ConfirmedBy` stays `Mode`; rulebook DLV-095 and
  BLUEPRINT step text updated. Tier normal. Deps M2-26, M2-29.

## Open decisions (owner)

Answered by the owner on 2026-12-10 (see Decision Log):

- **O1 Line budget:** dropped. The product is not limited by a line count; principle 5 keeps
  "small on purpose" as a design value without a number (M2-20 rewords the BLUEPRINT).
- **O2 Tier escalation:** (b) from the 2nd rejection or a test-gate block; reset to the planned
  tier when the human resumes (M2-24).
- **O3 Reviewer commands:** (a) read-only; the app's proof output is the evidence (as built).
- **O4 Where delivery lands:** (a) as built, plus: also fast-forward a checked-out base when it is
  safe (M2-25).
- **O5 Final verification:** (b) in Autonomous mode the `final_fix` task is created and run
  without asking (M2-26); in other modes it stays human-confirmed. Still behind the flag until
  M2-21.

## Progress

- 2026-12-10: M2-20 done (docs only; follow-up commit: no test-gate escalation wording, owner mockup decisions). BLUEPRINT: principle 5 without a line count; §4 step 6
  escalation from the second rejection, human reopen returns to the planned tier; reviewer reads the
  app's proof output (O3); new steps for final verification (flag; Autonomous confirms the fix) and
  landing on `kodemancer/<spec>` with a safe fast-forward of the base (O4). Rulebook ch03: glossary "base" and open question 2 record O4; DLV-071, DLV-095 and the
  reviewer entries (DLV-045 area, RPL-014) already agree. Repo `CLAUDE.md` left unchanged: its tier
  line is the orchestrator's process rule, not the product's runner behaviour.
- 2026-12-10: plan written (drafted by a planning agent from the BLUEPRINT, the rulebook, the
  market audit and the M1 Decision Log; reviewed by the orchestrator).
- 2026-12-10: M2-00 done (`scripts/loc.sh`; src 24,659 raw / 19,265 code lines). Approved first
  review.
- 2026-12-10: M2-04 done after one review round, fixed one tier up (complex). Size stop at ~890
  lines accepted (Decision Log); final +1,139 code lines in Core. Windows CI first caught test
  fixtures depending on LF checkouts and run-lock contention reported as `io_error`. Review F-01
  HIGH a recursive YAML key overflowed the stack inside YamlDotNet and F-02 HIGH an alias bomb as a
  key hung the CPU (front matter is now read from parser events: no anchors, aliases, tags,
  non-scalar keys, depth over 2); F-03 deep nesting threw; F-04 Windows device names passed as ids;
  F-05 readers and writers of state and spend blocked each other on Windows; F-06 state load
  accepted unknown versions and bad task ids. Windows fact: a replace is blocked by any open handle,
  even one sharing Delete; a bounded retry (~0.45 s) is the mechanism, then `file_busy`. New codes:
  `file_busy`, `lock_unverifiable`. Noted: an unknown nested front matter field fails the file
  (`invalid_yaml`) instead of warning; a read-only target on Windows reports `file_busy`; a residual
  race when two contenders clear a crash-left takeover marker at the same instant.
- 2026-12-10: M2-02 done after one review round (same complex executor). `Core/Git`: open by path,
  name/SHA validation, identity (config read only on the main repository), one staging function
  (repeats detach until no nested repository is left, into `<GitDir>/kodemancer-nested/`; handles
  file/dir/link shape changes; verifies the index before writing), rename-aware status,
  integration-commit search with revert detection, in-memory squash, tree compare, native ref CAS
  with reflog identity and native worktree prune (11 `LibraryImport`s, one library-name constant).
  Review F1 nested-in-nested repos failed staging; F2 a tracked file turned into a folder failed
  staging; F3 the detach target could be inside the working tree and get staged; F4 bad paths threw.
  +624 code lines. Windows CI green. Noted for M2-03: moving a nested `.git` cannot cross volumes
  (repo on `D:`, worktrees under `%LOCALAPPDATA%` on `C:`): add a copy-then-delete fallback or
  choose worktree locations on the repo's volume.
- 2026-12-10: M2-03 done, approved first round (one Windows-only fixture fix). `Git/Worktrees`:
  worktrees under `<local data>/Kodemancer/worktrees/<repo-hash>/`, create/attach/refuse (DLV-021),
  pins in `config.worktree` plus a second checkout, `unsupported_repo_config` for a local
  `core.worktree`/`core.bare`, kill-safe `<task>.removing` marker, remove (dirty check DLV-025,
  prune → folder → branch, `cleanup_incomplete`), orphan sweep (only marked orphans deleted, only
  admin entries inside the app root pruned), stale-lock clearing only with a `StaleRunTakeover`
  proof from `RunLock`, cross-volume copy-verify-delete fallback. +532 code lines (estimate 400,
  accepted under the 1.5x factor). Windows CI green, including a >300-char worktree path.
  Notes for later tasks: M2-12 must not sweep while another spec's create runs (run the sweep only
  when no other run lock is live); M2-10 reports `worktree_unverified` as a DLV-027 warning after
  DONE, never a block.
- 2026-12-10: M2-30 done after two review rounds (round-1 fix one tier up: README `deliver` bullet
  still told Guided users to answer `unblock`). The automatic final-fix confirmation now skips only
  Supervised; Guided and Autonomous confirm the one fix themselves. `FinalVerificationState.ConfirmedMode`
  names the mode in status/report text (old states read "by the run's mode"). DLV-095, BLUEPRINT and
  README updated. Windows CI: one unrelated CheckEvaluatorTests flake (pids not recorded), green on rerun.
- 2026-12-10: M2-29 done after two review rounds (round-1 fix one tier up, complex). A project lock
  (`.kodemancer/state/project.runlock`, a RunLock) is taken before the spec lock; a spec that has not
  started is refused (`another_feature_active`, exit 2) while another is active (state not
  COMPLETED and `Delivering`, or older state BLOCKED / past TODO), with advice by label. Round 1
  (F-01 HIGH): two started specs refused each other with no way out; now resuming an active spec is
  not starting, so each finishes one run at a time. `status` shows the active feature.
- 2026-12-10: M2-28 done in one review round. After a proven takeover the stale lock of Add's stray
  branch is cleared by recomputing `AdminName(spec, task)` for the spec's task ids (from task refs,
  spec-dir folders and markers), so a look-alike user lock never matches. Follow-up (not fixed): a
  stale `packed-refs.lock` from a kill during a packed-ref deletion would still block resume; it is
  shared with the user, so clearing it needs its own design (age or git-process check).
- 2026-12-10: M2-27 done in one review round. Cause confirmed: the test released its FileShare.None
  handle through a thread-pool continuation that a loaded runner delayed to the end of (or past) the
  3 s retry budget; no product bug. 20/20 stress runs under full CPU load.
- 2026-12-10: M2-25 done after one review round plus a requested hardening round. A checked-out
  base is fast-forwarded only after every check passes (HEAD symbolic at the expected tip; no
  gitlink, sparse checkout, index.lock, filter or working-tree-encoding attribute, including
  core.attributesFile; no in-progress operation; no assume-unchanged, skip-worktree or intent-to-add
  entry; no tracked change; nothing untracked or ignored in the way, file/folder clashes included),
  then a safe path-limited checkout, then the CAS ref move; any doubt keeps the M2-19 printed
  command. The index flags are read by a native helper at the libgit2 1.8 struct offsets (pinned
  native build name). Follow-ups: wrap that helper in GitBoundary; a test that pins the native
  version; `$XDG_CONFIG_HOME/git/attributes` is not read.
- 2026-12-10: M2-26 done in one review round. Autonomous mode confirms the proposed final fix through
  the human's own path (one atomic save), delivers it and verifies once more in the same `deliver`
  (at most two passes); `ConfirmedBy` (human/mode) in state, receipt, status and report. Windows CI
  failed once on the M2-23 sharing test (unrelated; rerun green), which led to M2-27.
- 2026-12-10: M2-24 done in one review round. Default escalation is now from the second rejection;
  a reopen returns to the planned tier (already the case, now tested). Finding: a test-gate block
  never escalates, since running out of test cycles always BLOCKs for the human, so the "or a
  test-gate block" half of O2 has nothing to act on. BLUEPRINT.md and CLAUDE.md still say "every
  rejection" (M2-20).
- 2026-12-10: M2-14 done after two review rounds and one Windows CI failure. Round 1 (F-01): the
  leftover check was too narrow (stray Add branch, admin dir without gitdir); now exact branch set,
  `.git/worktrees` read on disk, recursive worktree-root listing (only the empty per-repo folder is
  allowed). Windows: `{tool:check}` was substituted unescaped into a double-quoted YAML proof, so a
  backslash path broke YamlDotNet and `approve` exited 2; now JSON-escaped as in
  `ToolSpecs.Substitute`. PruneWorktree keeps `locked` entries. Merged tree: Core 2737, Cli 158.
- 2026-12-10: M2-19 done after two review rounds (fixed one tier up, complex). `approve` records
  `BaseBranch`/`BaseSha` (new state only; a resumed approve takes the plan commit's parent). At
  COMPLETED, under the run lock, `BaseHandoff` decides once per integration tip (`HandoffState.Tip`):
  `delivered` (CAS fast-forward of the base ref, expected = its current SHA) only when the base has not
  moved (moving only along the integration branch counts as unmoved), the tip descends from it, the
  checkout is clean outside `.kodemancer/`, and the base is not checked out, rebased or bisected in any
  worktree; otherwise a coded outcome (`base_unknown`, `base_moved`, `not_fast_forward`,
  `checkout_dirty`, `base_checked_out`, `checkout_files_in_the_way`, `handoff_git_failed`) shown as a
  warning with a command; exit stays 0. Decision (orchestrator): the app never moves a checked-out
  base nor updates the user's working tree (libgit2 checkout may overwrite ignored files); auto-update
  of a checked-out base is an owner question. `.kodemancer/.gitignore` now also ignores `specs/` (the
  untracked spec copies otherwise block `git merge --ff-only`); a legacy app-written file is upgraded,
  user content kept; an untracked copy that differs from the tip is listed, never overwritten. Printed
  commands: `git switch <base> && git merge --ff-only <branch>` (sh) or `git switch X; if ($?) { git
  merge ... }` (Windows PowerShell 5.1 and 7), printed only for names matching `[A-Za-z0-9._/-]+`,
  with the folder to run in; real-shell tests run the exact string (powershell.exe on Windows CI).
  Round 1: F-01 HIGH the printed command failed on the untracked spec folder, F-02 commands could act
  on the wrong branch, F-03 outcome reused after new integration, F-04 a rebased branch read as not
  checked out. Round 2: G-01 PowerShell typographic quotes in branch names, G-02 `&&` fails in
  PowerShell 5.1. Open: after `revise_task` the branch keeps the first approved copy, so the hand-off
  reports `checkout_files_in_the_way` for that file; a non-delivered outcome keeps its command until
  the tip changes. Windows CI green.
- 2026-12-10: M2-13 done after one review round (fixed one tier up, complex) plus a merge of main.
  CLI: `plan` (drives the M2-16 planner; answers via `--answer`/`--decide`, no prompt), `approve`
  (M2-05 checks; on an existing state refreshes task hashes and resumes `external_edit` parks, the
  branch keeps the first approved copy), `deliver` (reconcile then run; re-running resumes; warnings
  printed once per code), `status`, `unblock <spec> <task> --option <id>` (also
  `confirm_final_fix`/`complete_with_failure` for the proposed fix only), `accept`, `receipt`,
  `report` (from receipts on `kodemancer/<spec>`, the state and the spend log; "no record of
  execution" otherwise, RPL-011). Opt-ins off by default: `--plan-review`, `--final-verification`;
  `--autonomy`, `--max-usd`. `RefreshHostEnvironment` wired. Exit codes by wait kind
  (`RunReport.Wait`): 10 host setup, 4 budget, 11 other needs-you/blocked, 8 stalled, 6 cancelled, 2
  invalid input/`tier_unbound`/`base_missing`, 1 retryable stop. Unbound escalation tiers refused up
  front; mid-run `tier_unbound` blocks the task (no exception). Executor approvals park NeedsYou and
  `status` points to `allowed_commands` (no console prompt mid-`deliver`). One JSONL log per session
  under `.kodemancer/logs/<spec>/<task>/`, written only once `.kodemancer/.gitignore` exists. Round 1:
  F-01 a host-setup wait after a failed verify exited 11; F-02 state and logs landed without the
  ignore file on a hand-written spec. Windows CI caught test cleanup failing on read-only Git objects
  (fixed). Size: about +703 Cli code lines against a 675 stop line, accepted. Open: no end-to-end
  `deliver` test with a fake model (M2-14); an edited `.kodemancer/.gitignore` is not checked.
- 2026-12-10: M2-23 done after one review round (fixed one tier up, complex). Root cause of the
  M2-18 CI flake: starvation, a reader looping Load reopened the file right after each close, so a
  save's bounded retry (~0.45 s) kept meeting an open handle (a Windows replace fails with any handle
  open). `SharedFile.Guard(path)`: one in-process lock per full path (case-insensitive on
  Windows/macOS) around each load's open+read and each save's compare+replace; across processes a
  3 s jittered exponential retry, then `file_busy` as before. Compare-before-write (DLV-005) is now the
  only compare, under the guard right before the move. Round 1 F1: a nested retry slept up to 3 s
  while holding the guard and read contention never reached the outer retry; now a retry under the
  held guard runs once and propagates, only the outermost one sleeps (after releasing). Tests: 2
  readers x 500 saves, read-side contention during a save, nested retry, `SleepsUnderGuard == 0`.
  Notes: an external_edit save may leave an empty folder; `Locks` never pruned. Windows CI green.
- 2026-12-10: M2-15 done after one review round (fixed one tier up, complex) plus a merge of main.
  The runner now keeps the request on the parked task (`TaskState.HostSetup`, fields redacted at park
  time; a verify changed by redaction is `VerifyWithheld` and never run). `HostSetupResume` behind
  `kodemancer setup-done <spec> <task>`: shared run lock (`ReconcileStep.Lock`, takes over a dead
  run), verify through `ProofRunner` (all checks, project policy, secret env dropped, never elevated)
  with the registry environment; pass → same attempt resumes, nothing counted; fail →
  `host_setup_verify_failed`, still waiting. `RegistryEnvironment.Compose` (pure): raw values merged,
  user wins, PATH machine then user, REG_EXPAND_SZ expanded against the merged map; logon-session
  variables (USERNAME, USERDOMAIN, USERPROFILE, COMPUTERNAME, PROCESSOR_ARCHITECTURE) kept from the
  process. `request_host_setup` refuses at request time a verify the proof path would refuse
  (`ProofEntryCheck`, shared with `ProofRunner` in the same order). Round 1: F-01 HIGH a refused or
  always-failing verify left the wait with no way out (now `unblock` offers `retry`/`revise_task`, not
  `continue`); F-02 expansion against the stale process env; F-03 request stored unredacted; F-04
  `USERNAME=SYSTEM` from HKLM. Open for M2-13: wire `RefreshHostEnvironment` in `deliver`, CLI
  `unblock`, exit codes (setup-done uses 10). Windows CI green; merged tree identical to the gated SHA.
- 2026-12-10: M2-12 done after two review rounds plus one integration round (same complex
  executor). `Delivery/Runner/Reconciler` (pure: tasks, tiers, Git view → typed actions MarkDone,
  Cleanup, Reopen, CommitWip, Block; flags and sweep decision kept apart, so a second plan has no
  actions) and `ReconcileStep` (reads Git, applies, clears stale git `*.lock` only with the takeover
  proof, sweeps orphans only while no other spec's run lock is live; `RunLock.IsLive` read-only, fail
  safe). Runs in `RunAsync` after lock, base check and state load. Git wins (DLV-001/081): a commit on
  base → DONE, then Cleanup only when the branch tip is null or equals `reviewed_sha`, otherwise
  `branch_kept`; dirty worktree → `worktree_kept`; DONE without commit → APPROVED when tip =
  `reviewed_sha` (proof reruns) else IN_REVIEW; IN_PROGRESS dirty → progress block, then WIP commit
  (RPL-022). Decisions beyond the brief, accepted by the reviewer: DONE without commit and without
  branch blocks `done_without_commit`; IN_REVIEW/APPROVED without branch blocks
  `task_branch_missing` (resuming would review an empty diff); a failed stale-lock clear keeps the
  run lock (wedges a long-lived host until exit; revisit with the app). M2-11 follow-up done: a
  reviewer budget stop gives `review_budget` and parks as Budget. Round 1 RCN-01 HIGH: Cleanup
  deleted a branch holding a human's later commit. Integration round: squash conflicted with M2-18 in
  `DeliveryRunner`; the reviewer found INT-01 (a stored final verdict was reused after a reopen
  reintegrated work); main merged into the branch and the reconciler now resets `Final` before
  applying a Reopen (FixConfirmed kept only when the fix task is in the state). Merged tree identical
  to the gated SHA. Open for M2-13: show warnings; `unblock`/`status` do not reconcile; a `continue`
  after a reviewer budget park parks again unless the cap is raised. Windows CI green.
- 2026-12-10: M2-18 done after one review round (same executor). `Delivery/Runner/FinalVerification`
  behind `RunnerOptions.FinalVerification` (default off until M2-21): at Completed, every task's proof
  list reruns on the integration tip in a `final-verify` scratch worktree (always removed); one
  reviewer pass judges only the global criteria (RPL-045) with the evidence check (DLV-055,
  unverified criteria become pending, not blocking). First failure → one `final_fix` task, NeedsYou
  `final_fix_proposed`; `ConfirmFinalFix` (one atomic write) or `complete_with_failure`; second
  failure → COMPLETED with `final_verification_failed`; verification that cannot run →
  `final_verification_unavailable` warning (DLV-095). Spend as `final_verification` against the spec
  budget. Round 1: F1 a cancel was saved as Unavailable and completed the spec; F2 unmet/pending
  text unredacted; F3 a pass recorded with criteria never judged. Also fixed `TaskWorktrees.Remove`
  throwing on a missing marker. Open before M2-21 turns it on: committed receipt for the final
  outcome, carry observations/pending/test runs to the final reviewer (DLV-095 step 2), the
  `final_fix` task has no task file or kind field, CLI wiring (M2-13). Windows CI: one rerun after
  `StateStoreSharingTests.Save_WhileOurLoadsRunConcurrently` failed with `file_busy` (M2-04 code,
  untouched here; see Surprises).
- 2026-12-10: M2-17 done after one review round (same executor). `Delivery/Planner`: one advisory
  plan-review pass behind `PlannerOptions.PlanReview` (default off until M2-21 shows a gain); strict
  `issues` parser (RPL-007 kinds, at most 8, `too_many_issues`), one repair, no rounds; reviewer
  from `ResolveReviewer(authorTier)` (Standard, cross-lab when available); spend recorded as
  `plan_reviewer` with `SpendError` surfaced; input and issue Text/Task/Ref redacted; an issue
  naming an unknown task id gives an `issue_task_unknown` warning. Round 1 F-01: a spend-log error
  was dropped. Open: issues are not yet shown or persisted at approval, no rerun on resume, no CLI
  wiring (M2-13). Windows CI green.
- 2026-12-10: M2-11 done after one review round (same complex executor). `Delivery/Runner`: one
  task at a time in topological order, released only when Git has each dependency's integration
  commit (DLV-003/013); dispatch on persisted status, every transition saved before its action
  (DLV-004), four crash points; proof cycles inside the attempt; attempts only on rejection, max 3
  (DLV-070); same-HEAD rejection → `stalled` (DLV-057); `TierEscalation` option, default every
  rejection (O2); interrupted session → new session with progress (RPL-022), 3 in a row block;
  reviewer Unverified/invalid retried twice per attempt, never an attempt; parking (host setup,
  scope, question, approval, task/spec budget, Supervised acceptance, weakened checks) never an
  attempt; sessions capped by the smaller task/spec remainder; run lock for the run and `unblock`;
  approval-hash mismatch or missing hash parks `external_edit`; worktree clean before and after
  proof. BLOCKED options from code (Q12): retry, retry_higher_tier, revise_task; continue/accept
  while waiting. Decision (orchestrator, for the owner's veto): no skip/abandon option, because a
  skipped task never gets an integration commit and its dependents could never be released.
  Review round 1: F-01 a crash between APPROVED and the weakened-checks park integrated without a
  human; F-02 the spec budget was only checked between sessions. +744 code lines (stop line 750).
  Windows CI green. Follow-ups: a reviewer that stops on budget blocks `review_failed` instead of
  parking Budget and resuming IN_REVIEW (M2-12/M2-13); reconciler cases (DONE without commit,
  commit without DONE leaves the worktree) for M2-12; per-tier spend is empty in the receipt.
- 2026-12-10: M2-16 done after one review round (same complex executor). `Delivery/Planner`: Deep
  tier session with read_file, list_dir, search, `write_plan` and `ask_questions` (until questions
  exist), no `run_command`; `write_plan` takes the whole plan as contents, builds paths from
  validated ids, parses everything with the M2-04 parsers before any write, refuses links and a
  task id differing only by case, replaces the previous draft (stale files deleted only after the
  same checks as writes); at most 4 questions with 2-4 options and a recommendation (RPL-033),
  `--decide` takes the recommended options; app-built snapshot and persisted progress per turn
  (RPL-036); one in-turn correction from `PlanCheck` (RPL-030), warnings never cost a turn;
  refuses a spec in delivery or a folder it did not write; ~50-line prompt with no technology or
  test-command names (principles 8/9, RPL-060, Q18 README line); free text redacted. Review round
  1: F1 stale skill cleanup followed a linked folder and could delete a file outside the spec.
  +666 code lines. Windows CI green. For M2-13: approval does not commit proposed skills; the
  budget cap is per call; a new request is ignored on resume (re-plan needs a CLI decision). Docs
  still naming `write_sdd_artifacts`: M1 plan, rulebook ch02 (M2-20).
- 2026-12-10: M2-05 done, approved first round; two follow-up rounds on the reviewer's notes (the
  first fix of the reserved-scope check over-matched file names). `Delivery/Plan`: natural-id
  topological order (DLV-010), missing deps and SCC cycle members only (DLV-011), `too_large` at 6+
  counted criteria (RPL-018), scope cites and coverage as warnings (RPL-030/031, DLV-091),
  `scope_reserved` when a folder segment reaches `.git`/`.kodemancer`, proof entries checked with
  `ProofEntryCheck` in the runner's order. §4.1: Guided/Supervised wait; Autonomous self-approves
  only with no open question, no threshold flag and every proof Allow (Ask and FullAuto without
  allowlist never count). Approval commits spec and tasks onto `kodemancer/<spec>` by
  create-only-if-absent CAS, idempotent on resume, `integration_branch_differs` and
  `spec_folder_exists` otherwise; `GitFileCommit.Create` restricted to `PlanApproval` by an
  architecture test. Windows CI green. For M2-13: write the approval hash into state; the cost
  threshold is a caller flag (no setting yet).
- 2026-12-10: M2-07 done after one review round (same complex executor). `Delivery/Executor`:
  pure brief (objective, criteria, scope, proof list, skills cut at 2 KiB, open findings, failure
  tail, progress block; all free text through the fail-closed redactor, DLV-048), 29-line prompt
  (RPL-060), strict `submit_result` (RPL-004; duplicate ids refused), RPL-020 a-c gaps through
  `IFinalCheck` (d dropped: the app runs the proof), scope write gate on every write tool (globs
  anchored at the worktree root, real path checked, `.kodemancer/` always refused; refusal points
  to `needs_scope`), leftovers committed after every ending by CAS on a verified linked worktree
  (DLV-022), budget from persisted `spend.jsonl`, parking (host setup, `needs_scope`, `question`,
  pending approval) as Needs you, not an attempt. `ask_architect` removed from every role.
  Review round 1: F-01 brief and returned progress were not redacted. +~640 code lines (accepted).
  Windows CI green. For M2-11: persist contested finding ids, progress and the executor result;
  `BaseSha` = the task branch's creation SHA. Open: files written by `run_command` outside the
  scope are committed as leftovers without a flag; the M1 loop reminder still mentions a Criteria
  section.
- 2026-12-10: M2-09 done after one review round (same complex executor). `Delivery/Review`:
  facts built by the app from the reviewed commit (DLV-050: criteria, smallest-first diff within a
  48 KiB budget with omitted patches listed, proof as `$ cmd` plus output, executor claims labelled
  as claims, open findings, other tasks out of scope), all free text through the fail-closed
  redactor (DLV-048); read-only tools plus `diff_file` (served from the app's diff), no
  `run_command` (LTP-039, O3 default); reviewer bound through `TierResolver` (RPL-012); reviewed SHA
  must equal the proof's tested SHA (`evidence_stale`); one contract repair plus one evidence
  re-ask; still-invalid criteria become not met and an APPROVED ends `Unverified`, never approved
  (DLV-055, RPL-038). Review round 1: F-01 a missing file cited as `path:line:col` was skipped
  (fail-open), F-02 `diff_file` could not reach a path that is a suffix of another, F-03 claims and
  finding texts were not redacted. +676 code lines (over the 600 line; accepted, the last 45 were
  review fixes). Windows CI green. For M2-11: whether `Unverified` counts as an attempt; the caller
  guarantees a clean worktree (tools read it live). Open: `@` in a path-shaped citation is skipped.
- 2026-12-10: M2-22 done, approved first round. Root cause of the `env` chain blow-up: each
  wrapper suffix re-walked its own suffixes (exponential); now walked once. Caps (fail closed on
  every consumer: run_command deny `command_too_complex`, proof refusal, danger classifier excluded,
  "always" never granted): 8 wrappers, 256 walks, 64k expanded tokens, 4096 bytes. Git `!` aliases
  (`-c`, `--config-env`, leading `GIT_CONFIG*`) are inline shell: proof refuses, run_command asks a
  human once. `wsl` without `-e` is shell code; `conhost` is a wrapper; `git push … +ref` denied;
  credentials after `Authorization` schemes masked; `HeadTailBuffer` reports real cut offsets.
  +148 code lines. Windows CI green. Accepted cost: ~350+ arguments behind one wrapper is a hard
  deny. Open: global options before `push` bypass the force-push deny (`git -C . push +main`);
  `core.sshCommand`/`include.path` config vectors; `GIT_CONFIG_NOSYSTEM` also prompts.
- 2026-12-10: M2-10 done, approved first round. `Delivery/Integration`: Git checked first (an
  existing integration commit finishes as DONE, no second commit); side-effect-free guards (status,
  `reviewed_sha` == tip else IN_REVIEW, clean worktree, branches); INTEGRATING persisted before any
  Git write; unreferenced candidate squash of the reviewed SHA; evidence reused only when passed,
  SHAs agree, proof hash matches and the tree outside `.kodemancer/` equals the reviewed tree,
  else the proof reruns in a scratch worktree of the candidate (`base_tests_failed` Quality,
  `base_tests_not_run` Environmental); receipt built by a callback (it needs the reuse fact) under
  `.kodemancer/`; ref advanced only by CAS (`base_moved` keeps INTEGRATING); DONE, then cleanup with
  errors as DLV-027 warnings. Crash-point Theory over five points. +307 code lines. Windows CI green.
  Decision (orchestrator): a task worktree found dirty after its commit is on base is DONE with a
  `worktree_dirty` warning and the folder kept (DLV-025's "status unchanged" applies before
  integration only); M2-12's sweep flags such folders, never cleans them. Review notes for later:
  `GitSquash.WithFile` should refuse a receipt path that is a tracked folder; the production proof
  and receipt callbacks must return results, never throw. Run lock is the caller's (M2-11).
- 2026-12-10: M2-06 done after one review round (complex fix agent). `Delivery/Proof`: each proof
  entry runs exactly as written through the command preparation path; refused before program
  resolution when it hits a hard denial (`denied_command`) or carries inline shell code
  (`shell_wrapper`, every `CommandShape.Expand` form; any `pwsh`/`powershell` with arguments);
  optional project deny list; partial lines at capture cuts dropped before redaction; every text
  redacted through one fail-closed helper (regex timeout → `Unredactable`); `SecretAssignment`
  linear (keyword-anchored, 64-char name cap); failure signature normalizes ports. Review round 1:
  F-01 wrappers/denials ran, F-02 a secret split at the cut leaked, F-03 regex backtracking and an
  escaping timeout. Accepted limits: interpreter inline code (`python -c`), `find -exec sh -c`,
  `busybox sh -c`, `env -S`; names over 64 chars before `=` unmasked. Round 2 notes became M2-22.
  Windows CI green.
- 2026-12-10: M2-08 done after one review round (same complex executor). `Delivery/Review`:
  strict verdict parser (unknown, duplicate and mistyped fields all coded, one repair), contract
  validation and evaluation (criteria, open findings, demotion, observations, `weakens_checks`,
  flaky acknowledgement). Round 1 fixed a fail-open (low-confidence HIGH converted to APPROVED)
  and duplicate JSON keys. src ~476 code lines, tests 113.

## Decision Log

- 2026-12-10 (owner): the repository is made public while the app is built, to keep GitHub Actions
  free; it is closed again at the right moment. History scanned before the switch: no keys, no
  personal data, all commits by noreply@anthropic.com.
- 2026-12-10 (owner): M3 mockups approved (artifact "Kodemancer v1 app mockups"). Quality bar for
  the M3 implementation: premium UI and UX, not a basic form app. Polished motion and transitions
  (purposeful, not showy), fluid state changes on the Board and Review, careful typography and
  spacing from the brand tokens, Fluent/Mica on Windows 11. The M3 plan carries this as acceptance
  criteria per screen (motion spec, states, empty/loading/error, keyboard, high-DPI, light/dark).
- 2026-12-10 (owner): the default flow is agent-driven; the human looks only if they want to. In
  Guided the final fix now runs by itself (once), as in Autonomous; only Supervised asks (follow-up
  M2-30, revises O5). Guided keeps the human only for plan approval, commands outside the allowed
  list, BLOCKED tasks and host setup. The Review screen is read-only by default; "Accept" exists
  only in Supervised.
- 2026-12-10 (owner, mockups approved; second review of the new screens): the next approved
  feature in the queue starts by itself when the active one is delivered; host setup offers an
  "Open administrator terminal" button (elevated PowerShell via the Windows prompt, command typed
  but not run; the app itself never runs anything elevated), plus Copy (superseded by M3's Decision
  Log, 2026-12-10: no prompt prefill; the terminal opens with guidance only and the user pastes
  the command copied in the app); the final-fix task is not
  editable before it runs; the base-branch fallback offers "Check again" and never a stash. The
  owner notes the project is built by agents, so fallback reasons must not assume human edits.
- 2026-12-10 (owner, mockup review): (1) one feature (spec) is delivered at a time per project; the
  others wait in a queue, and a blocked feature does not let another start. Not enforced yet: run locks are per spec, so two specs can run at
  once today; M2-29 adds the project-level queue. (2) On-screen words
  follow the BLUEPRINT table ("Proof", "Delivered"); the brand voice examples no longer say
  "receipt" or "Integrate". (3) Approvals and blocks appear inline under the feature's lane, plus a
  "Needs you" count in the navigation.
- 2026-12-10 (owner): keep the name Kodemancer. INPI Brazil searched directly (exata and radical,
  classes 9 and 42, database to 2026-12-08): no conflict. USPTO, EUIPO and WIPO sit behind bot
  challenges, so the owner checks them by hand before the beta. Known prior use without a registration
  found: "Codemancer", a dormant GPL AI coding CLI (npm, since 2024), and a children's coding game.
- 2026-12-10 (owner): the trademark check is our own registry search (INPI, USPTO, EUIPO, WIPO);
  no lawyer (owner: the team is just us). Third-party notices (LibGit2Sharp, libgit2, OFL fonts,
  PowerShell) ship with the installer.
- 2026-12-10 (owner answers O1-O5): O1 no line budget at all ("limiting the product by lines of
  code makes no sense"); O2 (b); O3 (a); O4 auto-advance a checked-out base too, when safe; O5
  automatic fix task in Autonomous mode. Follow-ups M2-24, M2-25, M2-26; M2-20 rewords the docs.
- 2026-12-10 (market check, `docs/research/nants-market-audit.md`): the items below follow the
  audit's recommendation without asking; each simplifies Nants-only machinery or matches the
  BLUEPRINT and the ch03 Dropped list. The owner may veto.
- Q9: no live `ask_architect`; the executor ends with typed `needs_scope` or `question`, which parks
  the task for the human in every mode (BLUEPRINT §4.1 already escalates scope changes).
- Q10 (resolves RPL-041 vs ch03 Dropped): no arbitration; contested answers go to the reviewer as
  data; 3rd rejection → BLOCKED → human.
- Q11 (resolves RPL-034): no consensus rounds; at most one review pass (M2-17), flag, measured.
- Q12 (resolves RPL-009 vs DLV-072): no model recovery in M2; BLOCKED goes to the human with facts
  and 1-4 code-generated options (retry with a note, retry one tier up, revise and re-approve,
  abandon).
- Q14: kept silent-pass warning, visible flaky pass acknowledged by the reviewer, missing program as
  Environmental (Windows signals instead of 126/127), finding list by id, one demotion; dropped
  executor-run reuse (DLV-038/044), recurrence trigger (DLV-077), `&&` step index (proof entry index
  replaces it), convergence demotions (DLV-056 b-d).
- Q15 (ch03 q3): no rollback; the squash is an unreferenced candidate, base proof in a scratch
  worktree only when the tree differs from the tested one; failure discards the candidate. Depends
  on M2-01.
- Q18: README only for greenfield projects or repos without run instructions; one planner prompt
  line, no code check (principle 2).
- LTP-039: the reviewer keeps no `run_command`; the app runs the proof (O3 for the §4.1 wording).
- ch03 q1: INTEGRATING without its commit stays INTEGRATING and rechecks every guard.
- ch03 q4: worktrees outside the repo in local app data (like Cursor's `~/.cursor/worktrees`):
  away from the user's tree, search and indexers; short Windows paths.
- ch03 q6: at most 3 test cycles per attempt (Aider `max_reflections = 3`) plus same-failure-twice.
- ch03 q11: worktrees pin `core.autocrlf=false` and honour `.gitattributes` (DLV-089).
- DLV-012/RPL-035: no renumbering; ids stable, the CLI shows execution order.
- DLV-005: compare-before-write kept; an agent-written task file edited after approval parks that
  task as `external_edit` until re-approved.
- Proof (principles 8/9): one entry = one command, run exactly as written through the command
  preparation path (direct spawn, Job Object); entries with shell operators fail the plan check;
  the proof list is the receipt's test command; nothing stored per project.
- Unattended approvals: in `deliver`, an ask prompts on an interactive terminal and waits; without
  a terminal the task parks as Needs you with the exact command (not a denial, not an attempt); the
  next `deliver` starts a new session with a progress block. `run`/`eval` keep "non-interactive
  denies at once".
- State and Git: spec, tasks and receipts committed (O4 decides where); volatile state, logs and
  spend ignored; the integration SHA comes from Git, never stored in the receipt inside it; spend
  appended per model call so caps survive a kill.
- Reports in M2 are code-generated from receipts (RPL-011 facts); a model narrative waits for
  measured value.
- Fake provider for resume: keyed by (role, task, attempt, cycle); `FakeScript` is a turn cursor.
- M2-01 spike (2026-12-10; Linux local 50 PASS / 0 FAIL, windows-latest and ubuntu-latest CI
  green; code kept on branch `ci/M2-01`, not merged). LibGit2Sharp 0.32.0 (libgit2 1.8.6, natives
  for win-x64/arm64/x86; +2.5 MB to a self-contained win-x64 publish). Facts: in-memory squash of
  1,000 files median 7-9 ms Linux, 116 ms Windows; no hooks, no signing even with
  `commit.gpgsign=true`, candidate unreferenced; conflicts return `Conflicts` without throwing.
  Filter drivers and fsmonitor never run (LFS repos get pointer files: warn at triage). `GIT_*`
  variables are ignored when opening by path (DLV-087). No identity fallback: always pass an
  explicit `Signature` (DLV-084). Stale `index.lock`/ref locks fail at once with
  `LockedFileException`; deleting them recovers. Problems and decisions (orchestrator, low risk,
  owner may veto):
  (1) `Refs.UpdateTarget` is not a compare-and-swap (both writers won in 98 of 100 Windows
  rounds); M2-02 advances refs with libgit2's native `git_reference_create_matching` (-15 moved,
  -14 locked; exactly one winner in 100 rounds on both OSes), one `LibraryImport` file, library
  name in one constant with a smoke test, plus native `git_worktree_prune`; 3-4 native functions.
  (2) Touching `.Config` on a `Repository` opened on a worktree drops the shared config (the
  autocrlf pin is lost): never read config on a worktree repository; regression test.
  (3) Worktree API gaps: `Add` creates a stray branch named after the worktree (delete it), needs
  the parent folder, fails on an unborn base (refuse); enumerating worktrees throws once a folder
  is gone (list `.git/worktrees/*`, prune natively); `Prune` removes a dirty worktree (DLV-025 is
  ours: check status first). On Windows a file held open makes `Prune` remove the admin dir and
  only part of the folder (180 files left); deleting the folder again after the handle closes
  works: removal must be retried and an orphan folder swept later (DLV-026/027).
  (4) Line endings: worktrees pin `core.autocrlf=false` through `extensions.worktreeConfig` +
  `config.worktree` (the user's checkout and global config untouched; the shared-config option
  made the user's files show as modified), also written to `<admin>/config` as a guard. Checkout
  byte-exact and status clean with and without `.gitattributes` on both OSes.
  (5) Long paths: on Windows a 339-char path fails without `core.longpaths=true`; worktrees pin it
  in `config.worktree` too.
  (6) Nested `.git`: `Stage` of a directory holding one throws `invalid path` and stages nothing;
  detach nested repositories first, then verify index entries (no gitlinks).
- M2-08 review round 1 (orchestrator, 2026-12-10): F-01 a low-confidence HIGH under
  CHANGES_REQUESTED converted to APPROVED (fail-open). Decision: a HIGH blocks at any confidence
  (DLV-056); only MEDIUM/LOW with low confidence become observations (DLV-053). F-02 duplicate
  JSON keys were accepted silently; now `duplicate_field`, collected for the single repair.
- M2-08 size stop (orchestrator, 2026-12-10): ~465 code lines against 300 (150 of them
  brace-only lines; the hand-walked JSON parser gives one coded error per problem for the single
  repair, RPL-005). Accepted without a split. Estimates in this plan undercount C# brace and
  validation lines by about 1.5x; later tasks are judged against 1.5x the plan figure before
  stopping. Contract decisions: an unmet or missing criterion under APPROVED is invalid (RPL-006,
  not DLV-052's conversion); CHANGES_REQUESTED with nothing blocking converts to APPROVED only if
  the approval rules hold (DLV-053); APPROVED with any HIGH is invalid; out-of-diff demotion only
  for MEDIUM/LOW, by path-suffix match; reviewer picks finding ids, reuse is invalid (DLV-054).
- M2-04 size stop (orchestrator, 2026-12-10): the executor stopped at ~890 code lines against an
  estimate of 550 (stop line ~715). Accepted without a split: nothing is extra; the estimate missed
  the run lock, the spend log and the Markdown section parser. Task tier values follow BLUEPRINT
  §4 (`simple`/`normal`/`complex`); the task field is `scope` (not Nants' `allowed_scope`); ids are
  letters, digits, `-`, `_`, max 64 (stricter than DLV-007, keeps state file names unambiguous).

## Surprises

- 2026-12-10 (M2-18 Windows CI): `StateStoreSharingTests.Save_WhileOurLoadsRunConcurrently_EverySaveAndLoadSucceeds_DLV006`
  failed once on `windows-latest` with `file_busy` (a save or load outlasted the ~0.45 s bounded
  retry while a reader looped); the rerun passed. A real DLV-006 risk under load, not a test bug:
  follow-up to measure and widen the retry or share-mode handling.

- M2-03: the app's long-path pin lands in `config.worktree` after `Worktrees.Add` has done its
  first checkout. Windows CI proves long paths when the user's repository already sets
  `core.longpaths` (it must, to check them out at all); a repository whose deep paths exist only on
  the task branch and lacks the setting could still fail at Add. Fix if it shows up: native add
  without checkout, then pin, then checkout.

- Shipped code is already near the principle-5 target before M2 (see O1).
- `FakeScript` replays turns in order and cannot drive a resumed run; M2-14 adds a keyed fake.

## Outcomes

(filled at the end of the milestone)
