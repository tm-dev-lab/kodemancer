# Chapter 03: Delivery flow, state machine, gates, Git and recovery

This chapter takes the delivery rules learned in Nants (Rust, `nants-ai`) and states them so they do not depend on any language. They are the acceptance criteria for the Kodemancer delivery engine (C#/.NET 10, WinUI 3, LibGit2Sharp). No Nants code is ported. Every rule names the Nants source it comes from and the failure it prevents, so a reader can judge it.

Vocabulary used here:
- **planner**: writes the spec and tasks, and makes the recovery decisions.
- **executor**: implements one task in its own worktree.
- **reviewer**: an independent, read-only judge of the delivered diff.
- **gate**: a check the app runs itself. Model output can never satisfy a gate.
- **receipt**: the per-task record that proves delivery (see DLV-090).
- **base**: the integration branch for the spec. In Nants this was `settings.base_branch`; per CLAUDE.md the project later used a per-spec `spec/<id>` branch. In Kodemancer it is `kodemancer/<spec>`; at COMPLETED the user's base branch is fast-forwarded to it when safe, including a checked-out base, otherwise the app prints the command (owner decision O4).
- **tier**: the model tier (Deep, Standard or Fast) assigned to the executor for an attempt.

Nants names map to Kodemancer roles as follows: "Arquiteto" = planner, "Desenvolvedor"/"developer" = executor, "Revisor"/"reviewer" = reviewer.

---

## 1. State machine

### 1.1 Task states

```
                 deps integrated (git)
   TODO ───────────────────────────────▶ IN_PROGRESS ◀──────────────┐
    ▲                                       │  executor + test gate │
    │ recovery RETRY / REVISE_TASK          │  (≤ max test cycles)  │
    │ human resume                          ▼                       │
 BLOCKED ◀──── test gate exhausted ─── (tests green) ──▶ IN_REVIEW  │
    ▲  ▲                                                  │         │
    │  └──── attempts == max / no progress ── CHANGES_REQUESTED ────┘
    │                                                     ▲
    │                                    reviewer verdict │
    │                                                     │
    │                         reviewer APPROVED ──▶ APPROVED
    │                                                     │ gates pass, state persisted
    │   squash/base-test/commit failure (rolled back)     ▼
    └──────────────────────────────────────────── INTEGRATING
                                                          │ integration commit on base (git)
                                                          ▼
                                                        DONE (cache of git fact)
```

### 1.2 Transitions table

| From | Event / guard | To | Side effects |
|---|---|---|---|
| TODO | all `depends_on` have an integration commit on base | IN_PROGRESS | create or attach worktree; record branch |
| TODO | a dependency has no integration commit | (stays) | the spec is reported Stalled, not BLOCKED |
| IN_PROGRESS / CHANGES_REQUESTED | executor session ends | (same) | app commits leftovers; runs the test gate |
| IN_PROGRESS | test gate green (tests and blocking checks) | IN_REVIEW | record evidence, `tested_sha`, test signature, tree hash |
| IN_PROGRESS | test gate red, cycles < max, signature new | IN_PROGRESS | failure output goes back to the executor |
| IN_PROGRESS | test gate red and (cycles == max, or the same signature twice) | BLOCKED (quality) | last failure kept as evidence, plus its signature |
| IN_PROGRESS | environment failure (126/127, timeout, app-path fault, docker) | BLOCKED (environmental) | no recovery model call |
| IN_REVIEW | APPROVED | APPROVED | `reviewed_sha` = branch HEAD; open findings cleared |
| IN_REVIEW | CHANGES_REQUESTED | CHANGES_REQUESTED | attempts+1; findings registry updated; `rejected_sha` = HEAD |
| IN_REVIEW | CHANGES_REQUESTED and HEAD == previous `rejected_sha` | BLOCKED (quality, "stalled") | none |
| IN_REVIEW | CHANGES_REQUESTED and attempts == max_attempts | BLOCKED (quality, "rejections") | none |
| APPROVED | verdict ≠ APPROVED, or `reviewed_sha` ≠ branch HEAD | IN_REVIEW | review is mandatory again |
| APPROVED | all pre-integration guards pass | INTEGRATING | persisted before any Git mutation |
| INTEGRATING | squash, base tests, checks and commit all succeed | DONE | finalize: remove worktree and branch (best effort) |
| INTEGRATING | a step fails after the squash | BLOCKED | conservative rollback of the squash first |
| INTEGRATING / BLOCKED / DONE | integration commit found on base | DONE | finalize (no new squash) |
| DONE | no integration commit on base | INTEGRATING | integration redone through all gates |
| BLOCKED | recovery RETRY / REVISE_TASK, or human resume | TODO | attempts reset (see DLV-075) |
| BLOCKED | recovery ESCALATE | BLOCKED | options recorded for the human |

Spec states are `DRAFT → AWAITING_APPROVAL → IN_PROGRESS → COMPLETED`, plus `BLOCKED`. Only the app sets `COMPLETED`, and only after every task is DONE according to Git and the final verification has run (DLV-095).

---

## 2. Persistence and source of truth

### DLV-001 Git is the only truth for "integrated"
**Rule:** A task MUST be considered integrated if and only if the base branch's history reachable from its tip contains a commit whose subject starts exactly with `feat(<spec>): <task> - `. A `DONE` status on disk MUST be treated as a cache of that fact and never as proof of it.
**Why:** Status files and Git diverge after crashes, manual edits and interrupted integrations. Nants made Git authoritative from spec 002 onward. The project's own CLAUDE.md says: "DONE vem do Git (commit `feat(<spec>): <task> - ` na base), nunca do status em disco."
**Source:** runner.rs:10-14, 7112-7123; reconciler.rs:77-81; CLAUDE.md "Procedimento de integração".
**Scenarios:**
- Given T01 is `DONE` on disk with no matching commit on base, when the runner resumes, then T01 goes back to `INTEGRATING` and is re-integrated through all gates (`done_on_disk_without_commit_reintegrates_with_empty_index`).
- Given T01 is `INTEGRATING` and the commit exists on base, when the runner resumes, then T01 is finalized without a new squash (`resume_integrating_with_commit_on_base_finishes_without_new_merge`).

### DLV-002 Exact-prefix commit matching; reverts do not count
**Rule:** Integration-commit matching MUST use the exact prefix `feat(<spec>): <task> - `, including the trailing ` - `, so that `T1` never matches `T10`. Matching MUST search the whole history without a depth limit, and a subject such as `Revert "feat(...)..."` MUST NOT match.
**Why:** If a revert or a partial id counted as a match, an unintegrated task would be marked DONE. A depth limit missed integrations that were older than 500 commits.
**Source:** reconciler.rs:77-81; git.rs:723-736 (`log --fixed-strings --grep`, no limit).
**Scenarios:**
- `commit_match_requires_exact_task_id`, `revert_of_task_commit_is_not_a_squash_commit`.
- `resume_finds_integration_commit_beyond_500_later_commits`.

### DLV-003 Dependencies are released only by Git
**Rule:** A task is eligible only when every id in its `depends_on` has an integration commit on base (DLV-001). A dependency that is `DONE` on disk without the commit MUST NOT release dependents.
**Why:** Without this, a stale cache can start dependent work on code that is not actually in the base.
**Source:** runner.rs:6107-6127 (`check_deps`), 7127-7135 (`is_eligible`).
**Scenarios:** `done_on_disk_without_commit_is_not_released_to_dependents`; `run_spec_stalls_on_missing_dependency_and_run_task_rejects_it`.

### DLV-004 Persist every transition before the next action
**Rule:** Every state transition MUST be written durably before the action it enables starts. The most important case: `INTEGRATING` MUST be persisted before the squash, and `CHANGES_REQUESTED` (with its findings) MUST be persisted before any planner turn that follows a rejection.
**Why:** A crash between two steps has to resume at a well-defined point. Nants hit a bug where a turn interrupted between a rejection and its write re-ran the same review instead of the fix.
**Source:** runner.rs:16-17, 5537-5539, 5675-5677, 7003-7013.
**Scenarios:** Given the process dies after the squash, when it restarts, then the task reads `INTEGRATING`, and Git decides between finalize and retry (DLV-060).

### DLV-005 External-edit detection (optimistic concurrency)
**Rule:** The engine MUST keep the last content it read or wrote for every state file. Before each write it MUST re-read the file and compare. If the content differs, it MUST refuse to write, MUST NOT overwrite, and MUST report the task as BLOCKED (environmental, code `external_edit`). The same baseline set MUST be shared by every writer inside the app (runner, recovery, in-session planner edits).
**Why:** A human or another process editing a task file during a run would otherwise be overwritten without notice.
**Source:** runner.rs:16-19, 7020-7034, 7248-7269.
**Scenarios:** `external_edit_during_review_blocks_without_overwrite`; `external_spec_edit_keeps_the_decision_in_the_task`.

### DLV-006 Writes are atomic, with compensation for multi-file changes
**Rule:** State files MUST be written atomically (write to a temp file, then rename). A change that touches several files, such as a resume reopening many tasks or a renumbering, MUST check beforehand that none of the files changed since it read them, and MUST record a journal so that a partial failure can be undone or completed on the next start.
**Why:** A half-applied plan renumbering or resume leaves dependencies pointing at the wrong ids.
**Source:** server/runs.rs:1643-1800 (renumber journal), 2701-2740 (`check_unchanged`, `write_entries`).
**Scenarios:** Given a resume rewrites T02 and T03 and the write of T03 fails, then T02 is restored to its original text and the API reports a failure.

### DLV-007 Ids are validated before reaching paths or Git
**Rule:** Spec and task ids MUST match `[A-Za-z0-9._-]{1,128}`, MUST NOT start with `.` or `-`, and MUST be validated before they are used in any path, branch name or Git argument. Every Git argument that comes from data (revision, branch, path) MUST be refused if it is empty or starts with `-`.
**Why:** Prevents path traversal and option injection into Git (for example a branch named `--upload-pack=...`).
**Source:** runner.rs:7176-7193; git.rs:131-139; reconciler.rs:255-261.
**Scenarios:** `option_like_revs_and_names_are_rejected_before_running`; `collect_view_rejects_option_like_base`.

### DLV-008 Machine-readable block code, human text separately
**Rule:** Every BLOCKED task MUST carry a stable, language-free `block_code` plus a localized human message. Every decision the machine makes (recovery, resume, UI routing) MUST read the code and never parse the text.
**Why:** Spec 114 T02 found that parsing pt-BR text broke resume once the project language changed.
**Source:** runner.rs:156-213; schema.rs `next_action_code`.
**Scenarios:** Given a task blocked in English with code `tests_failed`, when the UI is switched to pt-BR, then recovery still classifies it correctly.

### DLV-009 Block class decides who acts
**Rule:** Every block MUST have exactly one class:
- **Quality**: the code or delivery is the cause, for example tests exhausted, rejections exhausted, base tests failing after the squash.
- **Environmental**: the base is dirty, an external edit happened, Git or I/O failed, configuration is missing, the program is missing (exit 126/127), a timeout occurred, or the failure is in the app's own environment.
- **Budget**.

Only Quality blocks MAY go to model-based recovery. Environmental and Budget blocks MUST go to the human without a model call. If the class of a task already BLOCKED on disk is unknown, it MUST be inferred as Quality when open findings exist and Environmental otherwise.
**Why:** In spec 141 (rc24, the Mini Street Fighter T07 loop) tokens were spent on two full recovery loops for a fault in the Nants home directory that no model could fix.
**Source:** runner.rs:712-744; server/recovery.rs:1-11, 401-410; nants_fault.rs:1-23.
**Scenarios:** Given a failure that cites the app's own workspace path, when the gate fails, then the task is BLOCKED (environmental, `app_environment`) and no planner turn happens.

---

## 3. Execution order and dependencies

### DLV-010 Topological order with deterministic ties
**Rule:** Tasks MUST run in topological order of `depends_on`. Ties MUST be broken by natural id order: prefix first, then the number compared numerically, so `T9` runs before `T10`. Execution is strictly sequential, one task at a time per spec.
**Why:** Order must be reproducible. Comparing ids as plain strings put `T10` before `T9`.
**Source:** execution_order.rs:1-12, 21-87.
**Scenarios:** `ties_follow_the_id_and_numbers_compare_as_numbers`.

### DLV-011 Plan approval refuses unknown dependencies and cycles
**Rule:** Approving a spec MUST be refused with `dependency_missing` when a `depends_on` names an unknown task, and with `dependency_cycle` when the graph has a cycle. A cycle MUST be reported with its members only, not with tasks that merely depend on it.
**Why:** A cycle discovered at runtime stalls the spec after money has been spent.
**Source:** server/runs.rs:3247-3289; execution_order.rs:68-87.
**Scenarios:** `a_cycle_has_no_order_and_reports_only_its_members`.

### DLV-012 Renumber to execution order at approval (optional)
**Rule:** If the execution order differs from id order and every id has the form `T` + 2 digits, approval MAY renumber the tasks so that ids follow execution order. References MUST be rewritten all at once (no chained replacement) and only on word boundaries outside code fences and inline code. The rewrite MUST be journaled (DLV-006).
**Why:** Humans read `T03` as "third". Chained replacement turned `T02→T03→T04` into the wrong result.
**Source:** execution_order.rs:6-12, 96-239; server/runs.rs:1557-1616.
**Scenarios:** `replacement_is_simultaneous_and_respects_word_boundaries`; `code_blocks_and_backticks_are_kept`.

### DLV-013 Spec run stops at the first BLOCKED task
**Rule:** The spec loop MUST stop and report at the first BLOCKED task that has not been integrated. If no task is eligible and none is blocked (a dependency is missing), it MUST report `Stalled` with the pending ids and MUST NOT mark anything BLOCKED.
**Why:** Sequential delivery: later tasks build on earlier ones.
**Source:** runner.rs:3916-3981.
**Scenarios:** `run_spec_respects_depends_on_and_stops_at_blocked`.

### DLV-014 Preconditions before any task runs
**Rule:** A run MUST refuse to start, with a precise code and before any write, when any of these holds: base branch empty, test command empty or malformed (one line, ≤200 characters, no control characters), settings invalid, the folder is not a Git repository, the index has staged entries, or the base is dirty outside the allowed state paths (DLV-050).
**Why:** Everything after this point assumes a clean, known base.
**Source:** runner.rs:3817-3827; schema.rs:364-390; server/runs.rs:3327-3386.
**Scenarios:** `run_task_rejects_empty_test_command`; Given a staged file in the main checkout, when approving, then the response is 409 `base_dirty` and nothing is written.

### DLV-015 Unborn repository gets an empty initial commit
**Rule:** If the repository has no commits and an empty index, approval MUST create one empty initial commit (no hooks, no signing, with the fallback identity per DLV-084) so that HEAD exists. If the index has entries while there are no commits, the run MUST be refused.
**Why:** Worktrees and squashes need a base commit.
**Source:** server/runs.rs:3292-3317; git.rs:928-934.
**Scenarios:** Given `git init` with nothing committed, when the spec is approved, then `main` has one empty commit and T01 starts.

---

## 4. Worktree lifecycle

### DLV-020 One worktree and one branch per task, deterministic names
**Rule:** Each task MUST run in its own worktree at `<repo>/.kodemancer/worktrees/<spec>/<task>` (the exact path is a Kodemancer choice; Nants used `.sdd/worktrees/<spec>/<task>`), on branch `kdm/<spec>/<task>` (Nants: `sdd/<spec>/<task>`). The worktree area MUST be excluded from Git status in the main checkout. A path MUST never collide across spec and task boundaries.
**Why:** Isolation, and a branch prefix the reconciler can recognise as app-owned.
**Source:** runner.rs:2-4, 86-88, 7171-7173, 7504-7506.
**Scenarios:** `worktree_paths_do_not_collide_across_spec_and_task_boundaries`.

### DLV-021 Create, attach or refuse
**Rule:** When a task enters IN_PROGRESS:
- if the worktree path exists, it MUST be reused only if Git lists it as a registered worktree on the task's branch; any other directory at that path is an error and MUST never receive commits;
- otherwise, if the branch exists, a worktree MUST be attached to it without resetting it (the work is kept);
- otherwise, the branch MUST be created from the current base tip.
**Why:** Commits must not land in a plain folder that only looks like the worktree, and a retry must not throw away work that is already on the branch.
**Source:** runner.rs:6081-6104; git.rs:205-240.
**Scenarios:** `plain_directory_at_worktree_path_is_never_reused_or_committed`; `resumed_in_progress_spec_reuses_worktree_of_reset_task`.

### DLV-022 The app commits executor leftovers; tested = reviewed = integrated tree
**Rule:** After every executor session, the app MUST commit any uncommitted changes in the worktree, with subject `chore(<spec>): <task> - <localized text>`, before running tests. Before committing it MUST verify that the directory is the task's worktree (not the repo root) and is on the task's branch. Tests, review and integration MUST all operate on that committed HEAD.
**Why:** Without this, uncommitted files are tested but never integrated, or integrated but never tested.
**Source:** runner.rs:7205-7238, 4026-4034, 4063-4070.
**Scenarios:** `developer_commit_keeps_the_prefix_and_follows_the_project_language`.

### DLV-023 Automatic formatting is a separate commit before testing
**Rule:** If formatters are configured, they MUST run after the executor's commit and before the test gate, and their changes MUST become a separate commit, so that the HEAD that is tested and reviewed already includes formatting. A formatter that fails MUST NOT block the task; it is reported once per (formatter, message).
**Why:** If formatting ran after review, the reviewed SHA would no longer equal HEAD and review would loop.
**Source:** runner.rs:4071-4072, 3645-3782.
**Scenarios:** `formatters_run_by_module_commit_only_scope_and_failures_do_not_block`.

### DLV-024 Executor cannot integrate, push or switch branches
**Rule:** The executor's tool policy MUST forbid merge, push, rebase, `reset --hard`, clean, branch deletion and checkout or switch to the base, and MUST forbid edits to spec or state files. Only the app integrates.
**Why:** The gate guarantees hold only if the executor cannot get around them.
**Source:** .claude/hooks/guard-developer.py; .claude/agents/developer.md.
**Scenarios:** Given the executor runs `git merge main`, then the tool call is refused with "report to planner".

### DLV-025 Dirty worktree is never removed
**Rule:** Finalization and reconciliation MUST NOT remove a registered worktree that has uncommitted changes outside the state folder. When the integration commit is already present, the task MUST stay in its current on-disk status (it is not written as BLOCKED). The outcome is reported as "finalize blocked: worktree dirty" (code `finalize_dirty`), and the next run finalizes once the human has cleaned the worktree.
**Why:** Removing a dirty worktree destroys the human's or the executor's unsaved work.
**Source:** runner.rs:34-38, 5904-5926; reconciler.rs:15-17, 218-242.
**Scenarios:** `resumed_integration_with_dirty_worktree_blocks_without_removing`; `dirty_worktree_is_flagged_instead_of_cleaned`; `dirty_worktree_of_integrating_task_keeps_branch`.

### DLV-026 Orphan directory removal is confined
**Rule:** A worktree folder that Git no longer registers ("orphan") MAY be deleted only if its canonical path is strictly inside the app's worktree root and it is not a symlink or junction. Otherwise the app MUST refuse. Only a worktree registered to Git counts as dirty, because an orphan folder resolves to the parent repository and would always look dirty.
**Why:** In spec 046 an orphan folder blocked finalization forever. Deleting outside the root would be catastrophic.
**Source:** runner.rs:5899-5903, 5985-5999.
**Scenarios:** `resume_with_orphan_worktree_dir_finishes_and_removes_it`.

### DLV-027 Cleanup failure never undoes DONE
**Rule:** Once the integration commit is on base, a failure to remove the worktree, the branch or the per-workspace home directory MUST be reported as a warning and retried once (after repairing file ownership or attributes). The task MUST still become DONE. A start-up sweep removes what is left.
**Why:** On Windows, open handles and antivirus software often block deletion. The work is already integrated.
**Source:** runner.rs:5927-5953, 6001-6033.
**Scenarios:** `resume_integrating_with_cleanup_failure_is_done_with_warning`.

### DLV-028 Cleanup order: worktree, then branch, then empty spec folder
**Rule:** Cleanup MUST remove the worktree before deleting its branch (Git refuses to delete a branch that is checked out), then delete the spec's worktree folder only if it is empty, without following links.
**Source:** runner.rs:6001-6033; reconciler.rs:6-8.
**Scenarios:** `integrating_with_commit_marks_done_cleans_worktree_and_branch`.

---

## 5. Test gate

### DLV-030 The app runs the tests; executor claims are never evidence
**Rule:** Moving a task to IN_REVIEW REQUIRES a test run executed by the app, in the task's worktree, in the project's approved environment, that passed. Whatever the executor says about tests MUST be treated as data for the reviewer and MUST NOT satisfy the gate.
**Why:** This is the core guarantee of Nants (spec 010, "test_command pelo arquiteto"). Models report "tests pass" when they do not.
**Source:** runner.rs:2-9, 4095-4140; test_levels.rs:14-19.
**Scenarios:** `approves_and_integrates_directly`, where the reviewer receives `$ <command>` followed by the real output.

### DLV-031 Test evidence is bound to SHA, command signature and time
**Rule:** When the gate passes, the app MUST record:
- `tested_sha`, the worktree HEAD;
- `test_signature`, a hash of the test command, the full test command, the blocking checks, the install command and lockfile list, and the environment mode and hash;
- `tested_at`;
- the evidence text (bounded output, checks, flaky or silent warnings).

These fields MUST be cleared at the start of every attempt and on every failure.
**Why:** Evidence that does not record what ran, and on which tree, cannot be reused safely (DLV-062).
**Source:** runner.rs:300-324, 3988-3992, 4213-4235, 4317-4320.
**Scenarios:** `persisted_signature_changes_with_the_commands_checks_and_environment`.

### DLV-032 Bounded run: timeout and output cap
**Rule:** Each test run MUST have a wall-clock timeout (Nants: 600 s, configurable) and MUST keep at most a bounded amount of output (Nants: 64 KiB, tail-biased). A timeout is a failure of type `timeout`, not a pass.
**Source:** runner.rs:79-83, 3083-3160.
**Scenarios:** Given a test that hangs, when 600 s pass, then the run is killed, recorded as "[test failure: timeout]" and counted as a cycle.

### DLV-033 Max test cycles per attempt
**Rule:** Within one attempt, the executor MAY receive the failing output and retry up to `max_test_cycles` times (Nants default 5, range 1 to 10). When the limit is reached the task MUST go to BLOCKED (quality, `tests_failed`, with the count), with the last failure stored as evidence.
**Why:** Without a limit, an unbounded fix-test loop burns budget.
**Source:** runner.rs:83, 4327-4340; schema.rs:86-91, 129-131.
**Scenarios:** Given `max_test_cycles=3`, when tests fail three times, then the task is BLOCKED with "tests failed 3 times".

### DLV-034 Failure signature normalization
**Rule:** A test failure MUST be summarised as a signature made of: exit code, timed-out flag, the failing `&&` step index, and normalized lines (lines carrying failure markers plus the last N non-empty lines). In the lines, durations, clock times and dates, port numbers and the variable part of temp paths (Unix, macOS and Windows `\Temp\`) MUST be replaced by fixed tokens. Only test output may feed the signature, never executor prose. Any noise that survives can only make two failures look different, which is the safe direction.
**Why:** Two runs of the same failure must compare as equal regardless of timing noise.
**Source:** runner.rs:497-516; capabilities.rs:449-486.
**Scenarios:** Given two runs that differ only in "took 1.2s" and "took 0.9s" and in `/tmp/abc123/`, then their signatures are equal.

### DLV-035 Same failure twice in a row escalates early
**Rule:** If two consecutive gate failures in the same attempt have the same signature, the task MUST go to BLOCKED (quality, `tests_failed`) immediately, without spending the remaining cycles. The note MUST say "no progress", and MUST add "tree unchanged" when the tree hash is also the same.
**Why:** Spec 139 T01: the executor was going around in circles on an identical failure and burned all 5 cycles.
**Source:** runner.rs:4245-4300.
**Scenarios:** `same_failure_in_two_cycles_goes_to_recovery_on_the_second`.

### DLV-036 Same failure after a human choice returns to the human
**Rule:** When a task is escalated, the failure signature MUST be stored with the escalation and copied into the resume marker. If the first failure after the human's choice has the same signature (same failure, same commands, same environment), the task MUST go straight back to the human (code `same_failure`) without an executor session and without reopening the recovery budget. A new signature disarms the check. A green run disarms it. A restart before the escalation is written MUST keep the signature.
**Why:** In spec 141 T05 the human chose "new worktree", the cycle counter reset, and the same loop ran again.
**Source:** runner.rs:139-155, 4253-4267, 4642-4650; schema.rs `failure_signature`.
**Scenarios:** `same_failure_after_the_human_choice_stops_at_the_first_repetition`; `restart_before_the_same_failure_escalation_keeps_the_signature`; `a_green_round_after_the_choice_checks_the_signature`.

### DLV-037 Flaky detection: one rerun per attempt, recorded and visible
**Rule:** A failing run (not a timeout, not 126/127) MAY be re-run once per attempt without any change to the tree, and only if the rerun fits in the remaining time limit. If the rerun passes, the result is "flaky pass". The evidence MUST carry a "FLAKY" warning that names the command and lists the failing lines from the first run, and the task MUST record a Flaky Tests entry. The reviewer sees it. A rerun that also fails counts as ONE cycle.
**Why:** Spec 124 T04. Flaky tests were either blocking real progress or quietly hidden.
**Source:** runner.rs:477-491, 4544-4568; capabilities.rs:116-121.
**Scenarios:** `flaky_round_fails_then_passes_on_the_rerun_with_an_alert`; `flaky_rerun_failing_twice_counts_once_and_happens_once_per_attempt`; `flaky_alert_names_the_command_that_failed`.

### DLV-038 Known failure is not rerun
**Rule:** If the executor already ran the same command on the same tree in the same environment and got a failure with the same signature, the app MUST NOT rerun it as possibly flaky. The rerun allowance for the attempt is kept.
**Source:** runner.rs:4533-4538, 4781-4795.
**Scenarios:** Given the executor's own run of `npm test` on tree X failed with signature S, when the app's run on X fails with S, then there is no rerun and the failure goes back to the executor.

### DLV-039 Exit 126/127 is a missing program, not a code defect
**Rule:** Exit codes 126 and 127 MUST NOT be rerun as flaky. A "missing dependency/program" diagnosis (naming the install command, if one exists) MUST be appended to the output, and the install state of that folder MUST be forgotten so that the next run reinstalls. The block class is Environmental.
**Why:** Spec 133 T12 / spec 126 T01: recovery went looking for code bugs when the real cause was a missing tool.
**Source:** runner.rs:4540-4544, 4666-4680.
**Scenarios:** `missing_program_round_is_not_rerun_as_flaky`; `missing_program_is_diagnosed_as_missing_dependency_for_developer_and_recovery`.

### DLV-040 Silent-pass detection
**Rule:** A run that exits 0 but produced no output of its own (empty, or only container-orchestration lines such as "Container X Started") MUST carry a SILENT PASS warning in the evidence, which the reviewer sees. The pass still counts, but it MUST be visible.
**Why:** A misconfigured test command ran nothing and exited 0.
**Source:** runner.rs:585-606, 4142-4143, 4215-4219.
**Scenarios:** `silent_output_ignores_compose_lines_and_warns_in_checks`.

### DLV-041 Failed step of an `&&` chain is a fact
**Rule:** The test command MUST be split into `&&` steps (outside quotes) and the 1-based index of the step that failed MUST be reported to the executor, to recovery and in the evidence.
**Why:** Spec 139 T01: "the tests failed" with no step named sent agents to the wrong place.
**Source:** runner.rs:3001-3080, 4606-4619.
**Scenarios:** Given `npm ci && npm test`, when `npm ci` fails, then the note says "step 1 of 2 failed: npm ci".

### DLV-042 App-environment fault goes to the human, without the model
**Rule:** If the tail of a failing run's own output (last 20 non-empty lines, redacted) cites one of the app's own paths inside the project tree (app home, outputs, read-only environment folder, task worktrees) as a path, the task MUST be BLOCKED as Environmental (`app_environment`) with that path marked, without an executor session and without model-based recovery. The exceptions are: the test command itself cites such a path (a project configuration choice), timeouts and 126/127. For the home mount, which tools legitimately write to, the rule fires only when the same line shows an access error and the previous cycle had the same signature.
**Why:** Spec 141 T03. A broken symlink in the Nants home inside the project tree caused two full recovery loops.
**Source:** nants_fault.rs:1-23, 25-60; runner.rs:4268-4278, 4623-4640.
**Scenarios:** `nants_fault_that_comes_back_after_the_choice_is_the_same_failure`.

### DLV-043 Test levels: fast each cycle, full before review
**Rule:** If a project defines a full test command, the fast command MUST run each cycle, and the full command MUST always run once, by the app, with state recreated and a clean install, before review and again at integration. Without a full command, the test command fills both roles.
**Source:** runner.rs:4098-4140; test_levels.rs:14-19.
**Scenarios:** `test_levels_run_fast_each_attempt_and_full_before_review_and_on_integration`.

### DLV-044 Reuse of an executor run: narrow and conservative
**Rule:** An executor-run result MAY replace the app's run of the fast level or of a blocking check only if ALL of these hold:
- the command text exactly equals the configured command;
- it ran in the same environment (container when the project is containerized; on the host, only commands with no shell metacharacters);
- the approved environment hash is the same;
- it passed within the app's time limit;
- the tree did not change during the run and equals the tree about to be tested;
- no run of the same command on that tree failed;
- the install state is current.

An executor run MUST NEVER replace the clean full run before review. Blocking checks reused this way MUST run again at integration. When in doubt, run.
**Why:** Saves time without letting an executor's claim stand in for app evidence.
**Source:** test_levels.rs:14-29; runner.rs:4854-4877, 5754-5756.
**Scenarios:** `developer_run_never_replaces_the_clean_round_and_checks_run_again_on_integration`.

### DLV-045 Tree hash excludes state, ignored files and app output folders
**Rule:** The tree hash used for reuse decisions MUST be the tree Git would write from the disk content as it is now: tracked and untracked files, excluding `.gitignore`d paths, the app's state folder and the app's output and home folders. It MUST be computed in a temporary index so the real index is never touched, and it MUST NOT descend into nested repositories.
**Source:** test_levels.rs:4-12; git.rs:539-568.
**Scenarios:** `worktree_tree_hash_covers_the_disk_minus_ignored_and_excluded`.

### DLV-046 Install only when lockfiles change; clean install for the final run
**Rule:** If an install command exists, it MUST run before a test run only when the hash of the lockfiles has changed since the last install in that folder and environment, except for the clean final run before review, which MUST reinstall from scratch. An install failure counts as that run's failure. If the test command repeats the install command, the app MUST warn and MUST NOT rewrite the approved command.
**Source:** runner.rs:4580-4604, 4727-4780, 4879-4906; test_levels.rs:307-405.
**Scenarios:** `install_runs_only_when_the_lockfile_changes`; `failed_install_is_the_round_result_and_is_retried`; `test_command_repeating_the_install_is_warned_and_left_unchanged`.

### DLV-047 Failure artifacts are attached to the evidence
**Rule:** Files matching the project's declared failure-artifact globs, written after the run started, MUST be appended to the failure output (bounded and redacted) for the executor, recovery and the evidence.
**Source:** runner.rs:4304-4309; schema.rs `failure_artifacts`.
**Scenarios:** Given a Playwright `error-context.md` written by the failing run, then its content appears in the evidence.

### DLV-048 Secrets are redacted from all evidence
**Rule:** Commands, outputs, findings and histories MUST pass through a secret redactor before they are persisted or sent to a model.
**Source:** runner.rs:3319-3326 (`scrub`), used throughout.
**Scenarios:** Given an output containing a known API key, then the receipt shows `[redacted]`.

---

## 6. Objective checks

### DLV-049 Checks run after green tests; blocking ones gate review and integration
**Rule:** Configured checks (lint, typecheck, build; at most 8) MUST run only after the tests pass. A failing blocking check MUST be treated exactly like a test failure: the output goes back to the executor, it counts as a cycle, and it carries exit code and timeout so that 126/127 are still classified as environmental. Non-blocking checks are input for the reviewer. A non-blocking check that fails on the branch and passes on base MUST be labelled "regression from this task", and its base result MUST be cached per base SHA.
**Source:** runner.rs:4146-4210, 6588-6641; schema.rs:336-360.
**Scenarios:** `without_checks_reviewer_gets_empty_checks`; Given lint fails on the branch but passes on base, then the reviewer sees "lint ✗ (non-blocking, regression from this task)".

---

## 7. Reviewer gate

### DLV-050 Reviewer input is facts assembled by the app
**Rule:** The reviewer MUST receive, assembled by the app: the task objective and acceptance criteria, the diff `base...branch` (within a byte budget, smallest files first, omitted files listed so they can be requested), the app's test output prefixed by the exact command (`$ cmd`), the check results, the previous open findings with their ids, the executor's per-finding responses and declared criteria, and, on re-review, the incremental diff since the last rejected SHA. The reviewer is read-only.
**Source:** runner.rs:5289-5413, 1098-1137; .claude/agents/reviewer.md.
**Scenarios:** Given a diff over budget, then the largest files are listed under "omitted (ask with diff_file)".

### DLV-051 Verdict contract is strict
**Rule:** The reviewer's answer MUST be structured data with `verdict` ∈ {APPROVED, CHANGES_REQUESTED}, a summary, `findings[]` (id, severity ∈ {HIGH, MEDIUM, LOW}, location, description, recommendation, failure_scenario, confidence) and `criteria[]` (criterion, met, evidence). It is invalid, and MUST be re-asked once, when:
- APPROVED contains a HIGH finding;
- CHANGES_REQUESTED has no findings;
- finding ids are duplicated;
- a HIGH finding has no `failure_scenario`.

On the retry only, a HIGH without a scenario is demoted to MEDIUM with a note, while APPROVED with HIGH stays invalid. A `NONE` verdict is an error, never an approval.
**Why:** Verdicts must be machine-checkable and objective (CLAUDE.md: "Só findings bloqueantes e objetivos").
**Source:** llm_agents.rs:3390-3450; runner.rs:5608-5610.
**Scenarios:** Given `{"verdict":"APPROVED","findings":[{"severity":"HIGH",...}]}`, then the parser rejects it and asks again.

### DLV-052 Approval requires every non-manual criterion met
**Rule:** If the reviewer says APPROVED but any non-manual acceptance criterion is `not met`, the app MUST convert the verdict to CHANGES_REQUESTED and generate one HIGH finding per unmet criterion. Criteria marked manual (human verification) or offline are never blocking for the automated verdict. Criteria marked "unverified" (DLV-055) do not block either; they become pending items.
**Source:** runner.rs:1295-1323, 1244-1293.
**Scenarios:** Given APPROVED with criterion 3 `met:false`, then the verdict becomes CHANGES_REQUESTED with F-0n HIGH "criterion not met".

### DLV-053 Severity rules
**Rule:** Only HIGH and MEDIUM findings block, and only when the verdict is CHANGES_REQUESTED. A finding with `confidence: low` MUST NEVER block: it becomes an observation. If nothing else blocks, the verdict becomes APPROVED, unless a criterion is unmet (DLV-052). Findings attached to an APPROVED verdict are observations.
**Source:** runner.rs:1433-1462, 2379-2384.
**Scenarios:** Given CHANGES_REQUESTED with only one low-confidence MEDIUM finding, then the verdict becomes APPROVED and the finding is recorded under observations.

### DLV-054 Finding identity and recurrence
**Rule:** The app MUST keep a per-task registry of findings: a stable id `F-NN`, severity, state (new/open/resolved), first review, first attempt, last review, recurrence count and latest text. On each review:
- a reused id of an open finding is the same finding (latest text wins, recurrence +1);
- a "new" finding with the same location and the same normalized first sentence as an open one IS that open finding;
- the id of a resolved finding coming back reopens it with recurrence 1;
- an id colliding with any registry id gets the next free number, so new ids never reuse old ones;
- an open finding that does not come back becomes resolved;
- approval resolves all open findings.

Review numbering MUST NOT reset when attempts reset.
**Why:** Spec 124 T01. Without identity, "the same problem again" could not be detected, and attempts resetting during recovery scrambled the history.
**Source:** finding_track.rs:1-21, 245-365.
**Scenarios:** `reused_id_keeps_identity_and_counts_recurrence_and_others_resolve`; `new_finding_never_reuses_an_old_id`; `same_text_under_new_id_is_the_open_finding`; `numbering_is_stable_across_recoveries_where_attempts_reset`; `approval_resolves_all_open`.

### DLV-055 Mechanical verification of cited evidence paths
**Rule:** Every path that the reviewer cites in `criteria[].evidence` (for met criteria) and in `findings[].location` MUST be checked against the reviewed tree (Git tree at the branch HEAD for tasks, base for the final verification) and against the worktree disk, including ignored and generated files. Matching is by path suffix. The following are not paths and MUST be skipped: URLs, globs, MIME types, IPs, digests, package coordinates, container images, and absolute routes that do not exist.

The citation is invalid when the path does not exist, when the cited line is past the end of the file, or (for evidence) when none of the cited paths exists. For locations, a missing file without a line number is a legitimate finding.

On invalid evidence, the app MUST send the list back to the reviewer once in the same session. A criterion that is still invalid becomes "unverified": it is not counted as met, does not block, and is recorded as pending.
**Why:** Spec 133 T06. In Test 10 the final verification approved 8 of 8 criteria by citing files that did not exist.
**Source:** evidence_paths.rs:1-18, 507-585; llm_agents.rs:868-906; runner.rs:1613-1635.
**Scenarios:** `missing_path_and_line_past_end_invalidate`; `url_route_glob_and_mime_are_not_checked`; `ignored_and_generated_files_on_disk_count_as_existing`; `final_verification_checks_against_the_base`.

### DLV-056 Demotion only with a reason the app can prove
**Rule:** A blocking finding MAY be demoted to a non-blocking observation by the app only on objective grounds:
- (a) low confidence (DLV-053);
- (b) on re-review, a new MEDIUM or LOW finding whose cited lines lie entirely outside the hunks changed since the last rejection and outside files cited by previous findings, and only if that leaves nothing blocking and no criterion unmet;
- (c) from review 3 onward, a new MEDIUM or LOW finding (nothing similar in the registry) when all criteria are met;
- (d) from review 3 onward, a new MEDIUM or LOW "gap" without a concrete `failure_scenario` (trigger `→` wrong result, both sides non-empty) located on lines that have not changed.

HIGH findings, recurring findings, declared continuations and findings with a concrete failure scenario MUST NEVER be demoted. Demoting MUST NEVER hide findings while the verdict stays CHANGES_REQUESTED. Every demoted item MUST be kept and sent to the final verification.
**Why:** Specs 078, 082, 092, 127 and 131 dealt with the "moving target": reviewers raised new minor issues on every round, so tasks never converged.
**Source:** runner.rs:1552-1611, 1978-2130, 2379-2412.
**Scenarios:** `findings_keep_identity_recurrence_and_order_across_reviews`; Given review 3 with all criteria met and one new LOW finding, then the verdict is APPROVED and the finding is filed for the final verification.

### DLV-057 Rejecting the same HEAD twice is an impasse
**Rule:** When the reviewer returns CHANGES_REQUESTED and the branch HEAD equals the `rejected_sha` of the previous rejection (the executor produced nothing new), the task MUST go to BLOCKED (quality, `stalled`) immediately.
**Why:** Spec 054: a review deadlock repeated forever on unchanged code.
**Source:** runner.rs:5506-5517.
**Scenarios:** `unchanged_branch_between_rejections_blocks_as_impasse`.

### DLV-058 Rejection bookkeeping
**Rule:** On CHANGES_REQUESTED, the app MUST: increment `attempts`; store the open findings ordered by recurrence (oldest-open first); append a compact line to a bounded findings log; set `rejected_sha` to the branch HEAD. On APPROVED, it MUST: set `reviewed_sha` to the branch HEAD; clear `rejected_sha`; clear the open findings; record pending items (environment-declared criteria, executor warnings the reviewer could not confirm, unverified criteria) for the final verification.
**Source:** runner.rs:5473-5506; finding_track.rs:185-196.
**Scenarios:** `changes_requested_then_fix_is_integrated`.

### DLV-059 Executor answers every open finding
**Rule:** The executor brief MUST list the open findings, and the executor SHOULD answer each one with `fixed: <location>`, `test_added: <test>` or `contested (<reason>): <text>`. The answers go to the reviewer. A finding answered as fixed or test_added that stays open MUST have the claim counted. Two such failed claims are a recurrence signal for recovery (see DLV-073).
**Source:** finding_reply.rs:1-20, 300-322.
**Scenarios:** `fixed_claims_count_only_what_stayed_open`.

---

## 8. Integration

### DLV-060 Pre-integration guards (no side effects)
**Rule:** Before integrating, the app MUST check, in this order, and MUST block with no Git mutation if any check fails:
1. the main checkout is on the base branch (`not_on_base`);
2. the task has a branch;
3. the index is empty (`staged_index`), and if it is not, the app MUST NOT touch anything, including a leftover squash: the human resolves it;
4. the base is clean outside the allowed state paths (`base_dirty`, `state_dirty`);
5. the task worktree has no uncommitted changes outside the state folder (`worktree_dirty`);
6. `last_verdict == APPROVED` and `reviewed_sha == HEAD(branch)`, and if either fails, the task MUST go back to IN_REVIEW, not to BLOCKED;
7. the branch does not modify the local settings file (`local_settings`).
**Why:** Every guard corresponds to a past incident. Examples: squashing on top of a human's staged change, integrating an unreviewed commit added after approval, leaking local configuration into base.
**Source:** runner.rs:20-24, 5614-5673; .claude/hooks/gate-merge.py.
**Scenarios:** `staged_human_change_blocks_before_squash`; `dirty_base_blocks_without_touching_repository`; `diverged_reviewed_sha_returns_to_review_before_integrating`; `integration_requires_last_verdict_approved`; `branch_that_changes_settings_is_refused_before_squash`.

### DLV-061 Allowed dirty paths on base are narrow
**Rule:** Unstaged changes in the app's spec/task state, in human-owned skill profiles and in the local settings file MUST NOT count as base dirt. Any other path, including other files inside the app's state folder, MUST block. The worktree area is always excluded.
**Source:** runner.rs:6035-6048; server/runs.rs:3363-3373.
**Scenarios:** `unstaged_spec_edits_do_not_block_next_integration`; `unstaged_human_edit_in_other_sdd_file_blocks_integration`; `dirty_skill_profile_does_not_block_integration`; `unstaged_settings_edit_does_not_block_nor_enter_the_squash_commit`.

### DLV-062 Squash, then reuse tests only when the tree is identical
**Rule:** After the squash, the app MUST run the full test command and the blocking checks on base, EXCEPT when ALL of these hold:
- `tested_sha == reviewed_sha`;
- `tested_signature` equals the current signature;
- the evidence is a pass, non-empty, and includes checks when blocking checks exist;
- the staged tree (excluding the state folder) is byte-identical to the tree of `reviewed_sha`.

In that case the base run MAY be skipped and recorded as "reused from <sha7>". Blocking checks accepted from an executor run MUST still run. Any Git error during the comparison means "run the tests".
**Why:** Spec 068 / CLAUDE.md: repeating an identical suite cost minutes for nothing, while any difference (a base that moved underneath) must be retested.
**Source:** runner.rs:5692-5719, 5754-5756, 5842-5862; git.rs:517-527.
**Scenarios:** `identical_tree_reuses_branch_tests_and_checks_on_base`; `git_error_or_missing_evidence_disables_reuse`.

### DLV-063 Commit contains only the squash; fixed subject format
**Rule:** The integration commit MUST contain exactly the staged squash. Subject: `feat(<spec>): <task> - <title>`. If the squash is empty (base already contains the change), the integration commit MUST still be created as an empty commit, so that DLV-001 holds and the task finishes. `DONE` is written to disk only after the commit exists.
**Why:** Spec 027: an empty squash left the task stuck forever.
**Source:** runner.rs:5803-5838.
**Scenarios:** `empty_squash_integrates_with_empty_commit`.

### DLV-064 Conservative rollback, never `reset --hard`
**Rule:** If anything fails after the squash in the same run (squash conflict, base tests, base checks, commit), the app MUST undo ONLY what its own squash did, using the index status captured immediately after the squash, and MUST refuse to act (changing nothing) if:
- the current index differs from the capture;
- any path outside the state and worktree areas changed but is not in the capture;
- any captured path has a human change (an untracked file at the path, or the worktree differing from the index, except for conflict paths);
- for added paths, the worktree content differs from the index blob.

All of these checks MUST happen before any restore or remove, because the base tests run between the squash and the rollback. Then: modified, deleted, type-changed and conflicted paths present in HEAD are restored from HEAD (index and worktree), and added or conflicted paths absent from HEAD are removed. Paths MUST be treated literally (no glob or magic). If the rollback fails, the task is BLOCKED with code `rollback_failed`, which tells the human to check status.
**Why:** `reset --hard` would destroy human edits made during a 10-minute base test run.
**Source:** runner.rs:26-33, 5864-5884; git.rs:615-701.
**Scenarios:** `failed_base_tests_roll_back_squash_without_human_edits`; `failed_base_tests_roll_back_squash_and_keep_human_edits`; `human_edit_inside_squash_path_during_base_tests_blocks_and_keeps_file`; `squash_conflict_rolls_back_without_escaping`; `rollback_handles_glob_like_names_literally`; `rollback_restores_unmerged_path`.

### DLV-065 Base-test failure after the squash is a quality block with evidence
**Rule:** When tests or a blocking check fail on base after the squash, the failure output (with header and diagnosis) MUST become the task's evidence, the squash MUST be rolled back (DLV-064), and the task MUST be BLOCKED as Quality (`base_tests_failed`/`base_check_failed`). When the tests could not run at all, the block is Environmental (`base_tests_not_run`).
**Source:** runner.rs:5721-5746, 5761-5788.
**Scenarios:** Given the branch passes but the base plus squash fails, then the base is unchanged and T0x is BLOCKED with the base output as evidence.

### DLV-066 Gate bound at the integration API, not by prompt
**Rule:** Integration MUST be impossible through any path (UI action, agent tool, script) unless status ∈ {APPROVED, INTEGRATING}, `reviewed_sha == HEAD(branch)` and the test evidence is a pass. A spec branch MUST be mergeable into main only when every task file of that spec has its integration commit on that branch.
**Why:** In Nants these checks lived in a hook (`gate-merge.py`). In Kodemancer they belong in the one integration service.
**Source:** .claude/hooks/gate-merge.py:1-44.
**Scenarios:** Given T03 APPROVED with `reviewed_sha` ≠ HEAD, when integration is requested, then it is refused with "reviewed_sha ≠ HEAD".

### DLV-067 Persist state, then mutate Git, in separate steps
**Rule:** The INTEGRATING state together with `reviewed_sha` and evidence MUST be persisted (and, if the state lives in Git, committed) in a separate step before the squash. Merge, test and commit form one chain where each step depends on the previous one's success. Cleanup and DONE MUST happen only after confirming that the integration commit is on base, and MUST NEVER be chained after a step that can fail without checking its result.
**Why:** CLAUDE.md "Procedimento de integração (lições)": the gate read stale state, and cleanup chained with `;` ran after failures.
**Source:** CLAUDE.md lines on integration procedure.
**Scenarios:** Given the commit fails, then the worktree and branch still exist and the status is BLOCKED (`commit_failed`).

### DLV-068 Cancellation never interrupts squash or base tests
**Rule:** Cooperative cancellation MUST be checked between steps (before a task, an executor attempt, review, integration), never in the middle of squash, base tests and commit. A cancelled run leaves state resumable and is not BLOCKED.
**Source:** runner.rs:3800-3815; server/runs.rs:21-26.
**Scenarios:** `cancel_during_review_stops_before_squash`.

---

## 9. Attempts, BLOCKED and recovery

### DLV-070 Attempt accounting
**Rule:** `attempts` MUST increase only on a reviewer rejection. Test-gate cycles are counted separately within an attempt. When `attempts` reaches `max_attempts` (Kodemancer: 3), the task MUST go to BLOCKED (quality, `rejections`) on that rejection. `attempts` MUST NEVER exceed `max_attempts`, on any path (arbitration, questions to the planner, recovery).
**Why:** Spec 135 T03: a task reached `attempts: 4` with `max_attempts: 3` through side paths that reopened it.
**Source:** runner.rs:5496, 5518-5524.
**Scenarios:** `third_rejection_blocks_without_merge`; `max_attempts_holds_within_each_cycle_after_arbitration_and_questions`.

### DLV-071 Tier escalation per rejection (Kodemancer)
**Rule:** From the second rejection on, each rejection MUST move the next attempt's executor up one tier (Fast → Standard → Deep, capped at Deep; owner decision O2 (b)). The tier used for each attempt MUST be recorded in the receipt. A test-gate failure within an attempt does not change the tier; exhausting the test cycles blocks the task for the human. When the human reopens a blocked task, the next attempt runs at the planned tier again (retry one tier up sets a floor instead).
**Why:** This is a new product rule. It replaces Nants' arbitration and early-decision machinery as the way to respond to "the executor can't get it".
**Source:** (Kodemancer brief; no Nants equivalent. Nants explicitly avoided cost-based model escalation, per consultant.md.)
**Scenarios:** Given T02 starts on Standard, when it is rejected once, then attempt 2 runs on Standard, and after a second rejection attempt 3 runs on Deep.

### DLV-072 Recovery decision set: RETRY, REVISE_TASK, ESCALATE
**Rule:** For a Quality block, the planner MAY be asked once per block cycle, in a read-only turn that receives facts assembled by the app (the last failure tail, diff, findings, history of past analyses). It MUST return exactly one of:
- **RETRY**: a new strategy note for the executor; the same task and branch; optionally `scope_add` (validated relative paths, never inside state or VCS folders);
- **REVISE_TASK**: a rewritten objective, criteria and scope; the branch is kept;
- **ESCALATE**: a root cause plus 1 to 4 concrete options for the human.

Invalid JSON, a timeout or a provider failure MUST become ESCALATE with a fixed cause. The app, not the model, writes the analysis into the task.
**Why:** It keeps the 2 to 3 decisions that actually unstuck tasks in Nants and drops the rest (see Dropped).
**Source:** server/recovery.rs:1-11, 127-163, 381-627; runner.rs:6774-6866.
**Scenarios:** Given the planner returns unparsable text, then the analysis is recorded as ESCALATE with "analysis unavailable".

### DLV-073 Recovery budget and deterministic escalation
**Rule:** Each task MUST have at most 2 counted model analyses. After that, the app MUST ESCALATE without calling the model. The count MUST be derived from the analysis sections recorded in the task, reset by a "definition revised" or "resumed by human" marker. Deterministic escalations (limit reached, analysis unavailable) MUST NOT count as cycles. History is never deleted.
**Source:** server/recovery.rs:57-58, 425-432, 529-537; runner.rs:7512-7545.
**Scenarios:** Given two RETRY analyses already recorded, when the task blocks again, then the escalation happens without a model call and is marked "not counted".

### DLV-074 Environmental blocks cannot rewrite the task
**Rule:** If the block is environmental, any decision that rewrites the task (REVISE_TASK) MUST be converted to ESCALATE with the cause "rewriting the task does not fix an environment failure (verification cannot be lowered)".
**Source:** server/recovery.rs:98-102, 1352-1360.
**Scenarios:** Given exit 127 and a planner proposal of REVISE_TASK that drops the failing criterion, then the decision recorded is ESCALATE.

### DLV-075 Reopen semantics
**Rule:** RETRY and REVISE_TASK MUST set the task to TODO with attempts = 0, `rejected_sha` cleared and the block code cleared, and MUST keep the branch, the findings registry and the history. A human resume of a BLOCKED task MUST do the same, MUST also clear `tested_*`, and MUST add a "resumed by human" marker that resets the recovery budget and carries the failure signature (DLV-036). Resume MUST skip tasks that are already integrated according to Git.
**Source:** runner.rs:6799-6806, 6851-6856; server/runs.rs:2650-2699.
**Scenarios:** `resumed_in_progress_spec_reuses_worktree_of_reset_task`; Given a BLOCKED task whose integration commit exists, when the human resumes, then it is finalized, not reopened.

### DLV-076 Verification can never be weakened by recovery
**Rule:** No recovery path, model or autonomous, MAY remove or loosen a step of the approved test command, the full test command or a blocking check, or loosen global acceptance criteria. Any proposed change to the test configuration MUST be validated by the app: every original `&&` step must still run intact somewhere; no `||`, `;`, redirection or control words (`exit`, `true`, `:`...) may be added; no exact repeat of the previous command. Such a change MUST require human approval.
**Why:** Models "fix" red tests by deleting them.
**Source:** server/recovery.rs:1363-1528, 1643-1700.
**Scenarios:** Given a proposed `npm test || true`, then it is refused with "the proposal would remove verification".

### DLV-077 Recurrence goes to recovery before attempts run out (simplified)
**Rule:** A finding that has been open for 3 consecutive reviews, or that was claimed fixed twice without closing, SHOULD trigger a Quality block that goes to recovery before the next attempt, instead of another executor attempt. This rule SHOULD fire at most once per finding.
**Why:** Spec 126 T02 / 137 T11. Recurring findings consumed all attempts on the same issue.
**Source:** finding_reply.rs:300-345; runner.rs:5530-5543, 5099-5140.
**Scenarios:** Given F-02 open in reviews 1, 2 and 3, when review 3 rejects, then the task is BLOCKED (`recurring`) and goes to recovery.

---

## 10. Reconciliation and resume

### DLV-080 Reconciler is a pure function of (state, Git view)
**Rule:** At start-up and before acting, the engine MUST compute corrective actions from the task state and a Git view (branches, worktrees with the main one first, base history, dirty worktrees). The actions are: MarkDone, ReopenIntegrating, FlagDivergence, CleanWorktree, ResumeInProgress, DeleteBranch. Computing them MUST be side-effect-free, deterministic and idempotent: applying the actions and recomputing yields no repeat. Informational actions are re-emitted while the condition persists.
**Source:** reconciler.rs:1-23, 84-210.
**Scenarios:** `reconcile_is_idempotent_after_applying_actions`.

### DLV-081 Reconciliation rules
**Rule:**
- INTEGRATING with the commit present: MarkDone, then clean its worktree (or flag it if dirty), then delete its branch, unless the branch is dirty, is the base, or is the main checkout's branch.
- INTEGRATING without the commit: reopen through the integration gates.
- DONE without the commit: flag a divergence. The runner then re-integrates (DLV-001).
- IN_PROGRESS, IN_REVIEW or CHANGES_REQUESTED: if the branch exists, resume it; if the branch is missing, flag it.
- Orphan worktrees (app branch prefix, not owned by any non-DONE task, including the derived name) are cleaned or flagged when dirty.
- The main worktree is never touched.
**Source:** reconciler.rs:84-210.
**Scenarios:** `integrating_without_commit_reopens`; `done_without_commit_is_flagged`; `orphan_worktrees_with_sdd_prefix_are_cleaned_only`; `branch_owned_by_active_task_is_not_orphan`; `main_worktree_is_never_cleaned`; `integrated_task_on_base_branch_never_deletes_base`.

### DLV-082 Fail closed without a base
**Rule:** If the base branch is unknown or empty, INTEGRATING and DONE tasks MUST only be flagged, and orphan cleanup MUST be suspended.
**Source:** reconciler.rs:15-17, 95-96, 120-127.
**Scenarios:** `empty_base_branch_fails_closed`.

### DLV-083 Never force, never rewrite history
**Rule:** The engine MUST NEVER force-push, rewrite already-shared history, delete `main` or tags, or run `reset --hard`/`clean` on the main checkout. Work in progress MUST NOT exist only on disk before a risky operation: the app SHOULD commit WIP on the task branch.
**Source:** CLAUDE.md "Branches e remoto"; runner.rs:31 ("Sem reset --hard").
**Scenarios:** Given a reset of the project's workspace, then the task branch keeps a WIP commit of the current worktree.

---

## 11. Git defenses

### DLV-084 Identity fallback per invocation
**Rule:** Every commit the app makes MUST use the effective user identity when one is configured. For each missing key, `user.name` = "Kodemancer" and `user.email` = "kodemancer@localhost" MUST be used, for that commit only. The fallback MUST NEVER write to the user's configuration.
**Why:** Spec 132 T12: fresh machines without an identity failed every integration.
**Source:** git.rs:26, 891-925.
**Scenarios:** `every_commit_uses_the_fallback_identity_without_one`; `repo_and_global_identity_win_over_the_fallback`; `integrates_with_the_fallback_identity_when_none_is_configured`.

### DLV-085 Nested repositories never become gitlinks or run code
**Rule:** Staging MUST:
- (a) exclude existing gitlinks (submodule pointers) from the pathspec, so their pointers never change;
- (b) for new untracked folders that contain `.git` (created by a generator or an agent), move that `.git` out to the worktree's private Git directory, without following links in any path component, so the files are committed as ordinary files;
- (c) fail with `nested_repo_detach_failed` and change nothing more if moving the `.git` is impossible.

Status, diff and tree-hash operations MUST NOT descend into nested repositories. With LibGit2Sharp: never invoke external `git`, never run filter drivers or fsmonitor defined by a nested config, and never recurse into submodules.
**Why:** Spec 140 T09 (C-10). An agent-made `sub/.git` with `core.fsmonitor` or `filter.*.clean` set ran arbitrary programs on the host during `git add -A`. A gitlink also silently dropped generated files from the commit.
**Source:** git.rs:28-56, 272-406; tests/git_add_lock.rs.
**Scenarios:** `nested_repo_config_runs_nothing`; `nested_repo_from_a_generator_keeps_its_files`; `a_nested_repo_made_by_a_formatter_never_becomes_a_gitlink`; `detach_refuses_a_middle_folder_swapped_for_a_link`.

### DLV-086 Single broad-staging entry point (lock test)
**Rule:** Exactly one function in the codebase MAY stage broadly (the equivalent of `add -A`, `add .` or `add -u`). An architecture test MUST fail the build if any other production code stages broadly.
**Source:** tests/git_add_lock.rs:1-12; git.rs:298-340.
**Scenarios:** Given a new call to `Commands.Stage(repo, "*")` outside `GitStaging.StageAll`, then the lock test fails.

### DLV-087 Repository redirection is neutralized
**Rule:** Every Git operation MUST target an explicit repository path and MUST ignore the environment variables that redirect Git (`GIT_DIR`, `GIT_WORK_TREE`, `GIT_INDEX_FILE`, `GIT_COMMON_DIR`, `GIT_OBJECT_DIRECTORY`, `GIT_NAMESPACE`). Paths captured from Git output MUST be used literally (no pathspec magic).
**Source:** git.rs:105-112, 1001-1012, 1094-1108.
**Scenarios:** `command_removes_repository_redirect_env`; `path_queries_treat_magic_pathspecs_as_literal`.

### DLV-088 Status parsing is byte-exact and rename-aware
**Rule:** Status MUST be read in NUL-separated form, without trimming the first entry. For renames and copies, both source and destination paths MUST be considered: a rename from outside the state folder into it is dirt. Untracked files MUST be listed individually, not folded into their directory.
**Source:** git.rs:168-191, 471-503.
**Scenarios:** Given `R  src/a.rs -> .sdd/x`, then the worktree is not clean.

### DLV-089 Line endings and paths on Windows (new)
**Rule:** The engine MUST make line-ending behaviour explicit for every worktree it creates: it MUST pin `core.autocrlf` (recommended `false`, honouring `.gitattributes`) so that tree hashes, the staged-tree equality check (DLV-062) and rollback blob comparisons (DLV-064) are not distorted by CRLF conversion. It MUST enable long-path support. Path comparisons MUST be case-insensitive where the filesystem is, and MUST canonicalize junctions and symlinks before any containment check (DLV-026).
**Why:** Nants never ran on Windows; it ran Linux and WSL only, and no CRLF handling exists in its Git layer. Every equality-based guard here assumes stable bytes.
**Source:** (gap) git.rs has no autocrlf handling; tools.rs:2287 only tolerates CRLF in patches.
**Scenarios:** Given a repo with `core.autocrlf=true` globally, when the worktree is created, then its local config pins the chosen value and the tree hash of an unchanged checkout equals HEAD's tree.

---

## 12. Receipt and final verification

### DLV-090 Per-task receipt
**Rule:** Each DONE task MUST have a receipt containing:
- spec id, task id and title;
- the attempts with the executor tier and model of each;
- every test run by the app (command, signature, exit code, timeout flag, duration, tree hash, tested SHA, flaky and silent flags, bounded output tail);
- check results;
- reviewer verdicts with finding ids and severities, and the final `reviewed_sha`;
- whether base tests were run or reused (and from which SHA);
- the integration commit SHA and subject;
- pending items carried to the final verification.

The receipt MUST be derivable again from Git plus stored evidence.
**Why:** Nants scattered these facts across frontmatter fields (`tested_sha`, `test_run`, `test_evidence`, ...). Kodemancer's promise is "verifiable delivery".
**Source:** schema.rs:526-584 (TaskMeta), 588-596 (TestRun); runner.rs:5698-5718.
**Scenarios:** Given a DONE task, then its receipt shows `feat(012): T03 - ...` = abc123, "base tests reused from def456", and reviewer APPROVED at def456.

### DLV-091 Global criteria traceability is advisory
**Rule:** Tasks MAY declare `covers: [G1, G3]`, which refers to the spec's global criteria. A missing cover produces a warning only, never a block.
**Source:** coverage.rs:1-4.
**Scenarios:** Given G2 covered by no task, then plan review shows a warning, and approval is still possible.

### DLV-095 Final verification before COMPLETED, at most one fix task
**Rule:** When all tasks are DONE according to Git and the spec has global criteria, the app MUST:
1. run the full tests and checks on base;
2. ask the reviewer to verify the global criteria against the integrated base, with mechanical path checking (DLV-055), the per-task test runs, and the observations and pending items demoted along the way.

If it fails, the app MAY create one final-fix task (kind `final_fix`, next id, union of scopes, the unmet criteria as acceptance criteria), in which Guided and Autonomous (the only modes in Kodemancer) confirm the fix themselves. A mode that confirms the fix itself delivers it in the same run and verifies once more, recording that the mode confirmed it. If the final verification fails again after a fix task, the spec completes with the failure reported and no further task. If the verification itself is unavailable, completion goes ahead with a notice.
**Source:** runner.rs:6350-6587, 3930-3937.
**Scenarios:** Given G2 unmet after all tasks are DONE, then T07 "Fix final verification" is created (after confirmation), runs through the full flow, and the spec completes after the second verification.

---

## Dropped (over-engineering; one line each, with the minimal replacement)

- **26 block codes** (runner.rs:159-186) → about 12 codes grouped by class: `tests_failed`, `stalled`, `rejections`, `recurring`, `base_tests_failed`, `external_edit`, `base_dirty`, `staged_index`, `worktree_dirty`, `rollback_failed`, `app_environment`, `budget`. Fold `sdd_dirty`, `local_settings`, `not_on_base`, `squash_failed`, `commit_failed`, `*_not_run` and `base_check_*` into these with a detail parameter.
- **Six-way recovery** (RETRY, REVISE_TASK, REVISE_CONFIG, SPLIT, ADJUST, ASK, plus MIGRATE_ENVIRONMENT) → RETRY, REVISE_TASK, ESCALATE. A test-configuration change becomes an ESCALATE option that the human approves. ASK is an ESCALATE whose option is a question.
- **SPLIT with dependency rewiring** (recovery_plan.rs, `record_split`) → REVISE_TASK narrows the task; the planner adds follow-up tasks only through a human-approved plan edit.
- **ADJUST / arbitration keep/adjust/manual and contest flow** (finding_reply.rs, `arbitrate`, `rule`, `write_ruling`) → executor answers stay as data for the reviewer; recurring findings go to recovery (DLV-077); a criterion that cannot be proven becomes a human-approved REVISE_TASK.
- **Early decision / `kept_recurring` / `informed_review`** → the single recurrence trigger DLV-077.
- **YOLO / autonomous rounds, env-fix rounds, premise-retry, reinforced prompts** (recovery.rs:58-74, 401-470) → no autonomous override of ESCALATE; the human decides.
- **Plan consensus rounds between reviewer and planner** (plan_consensus.rs, up to 3 internal rounds, "in dispute" tracking) → one plan review pass; its issues are shown to the human at approval.
- **Environment diagnosis sections that don't count as cycles** (`record_diagnosis`) → environmental blocks go to the human with the facts (exit code, failed step, tail).
- **Separate "same failure", "nants fault", "test-first" body markers parsed from Markdown** → typed fields in the task record (`failure_signature`, `resume_marker`, `block_code`) instead of headings and magic lines in the body.
- **Legacy pt-BR text fallbacks** (`REVISED_NEXT_ACTION`, `LEGACY_LIMIT_CAUSE`, legacy YOLO prefixes) → no legacy; codes from day one.
- **Four demotion mechanisms layered on the reviewer verdict** (gaps, late-new, unchanged-files, waived, visual consolidation) → keep DLV-056 (a) to (d) as one ordered function with a test table; drop visual consolidation and waived.
- **Restriction probes run by the server** (`probe_restriction`, the restriction ledger) → a test-command change always needs a human; no probing.
- **Install footprint measurement via `docker diff`** (INSTALL_FOOTPRINT_*) → out of scope for the delivery engine (environment chapter).
- **Offline round for `(offline)` criteria** → environment chapter, not the delivery core.
- **Developer "criteria matrix" and "pending warnings" sections spliced into `test_evidence` with string markers** → structured receipt fields.
- **Session-resume-once-per-attempt on mechanical stops** (spec 133 T05) → the executor runtime's own concern; the delivery engine only sees "attempt produced HEAD X".
- **Renumber journal** → keep only if renumbering (DLV-012) is kept; otherwise display the execution order and never rename files.
- **Gate as a shell hook parsing YAML with regex** (gate-merge.py) → the gate lives inside the integration service (DLV-066).

## Open questions

1. **INTEGRATING without a commit**: the Nants reconciler proposes going back to APPROVED (reconciler.rs:140-145), while the runner keeps INTEGRATING and re-runs the gates (runner.rs:3878-3883). Pick one. The recommendation is to keep INTEGRATING and re-check everything (verdict and SHA included).
2. **Base vs spec branch**: Nants integrated into `base_branch`; the project's process later used `spec/<id>` and a `--no-ff` merge into main at spec end. **Resolved (owner O4):** tasks integrate into `kodemancer/<spec>`; at COMPLETED the base is fast-forwarded to it when safe (a checked-out base too, when clean and unmoved), otherwise the command is printed.
3. **Squash with LibGit2Sharp**: there is no `merge --squash`. Proposal: a three-way merge into the index (`ObjectDatabase.MergeCommits` plus tree), then a commit with a single parent. Conflicts must yield the same "captured index" model for rollback, or rollback becomes "discard the in-memory merge", which removes the need for DLV-064 when nothing was written to the working tree. Decide whether base tests run in a scratch worktree of the merged tree. That would make rollback trivial and remove the "human edits during base tests" class entirely.
4. **Worktrees in LibGit2Sharp**: `Worktrees.Add`/`Prune` exist, but locked or prunable states and Windows file locks need real tests. Should worktrees live outside the repo (for example `%LOCALAPPDATA%`) to avoid antivirus and indexer locks, and to keep them out of the user's tree entirely?
5. **Resume and attempts vs tiers**: when a human resumes a BLOCKED task (attempts reset to 0), does the tier reset to the planned tier or stay at Deep?
6. **max_test_cycles default**: Nants used 5. With the early same-signature stop (DLV-035), is 3 enough?
7. **Flaky rerun policy**: should a flaky pass require reviewer acknowledgement, or block integration until the flakiness is fixed?
8. **Reuse of executor runs (DLV-044)**: is the complexity worth it in v1, or should the app always run the fast level itself?
9. **Recurrence trigger (DLV-077)**: keep it, or rely on tier escalation plus max 3 attempts alone?
10. **Final-fix task**: should it be automatic or always require human confirmation? Nants required confirmation only outside YOLO.
11. **CRLF policy (DLV-089)**: force `autocrlf=false` in worktrees, or follow the user's global setting and normalize hashes?
