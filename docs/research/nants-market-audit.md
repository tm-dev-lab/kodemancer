# Nants rulebook vs. market practice (audit, 2026-12-09)

Question asked: before Kodemancer inherits a Nants behavior, what do comparable tools do?

**Verdicts (one per row):**
- **MARKET**: common practice. Follow it.
- **NANTS-JUSTIFIED**: only Nants does it, and the reason is clear. This includes every rule that *is* a Kodemancer pillar (BLUEPRINT §1).
- **QUESTION**: only Nants does it, and its value is doubtful. Every QUESTION row has an entry under "Questions for the owner".
- **DROP**: probably not worth it.
- **SUPERSEDED**: the rule assumes a fixed test command or a toolchain list. Principles 8/9 are already decided, so the row only says how to reframe it.

**How to read this.** Principle 8 still allows safety lists that *recognize* commands in order to ask. The interpreter list (LTP-070) and the publish/global-install exclusions (LTP-081) are therefore fine. For chapters 03/04, "nobody else does it" is expected: no other harness has a delivery state machine (prior research `r3_oss.md` §16.2). So pillar rules are NANTS-JUSTIFIED, and elaborations of a pillar are judged on their own.

**Sources.**
- **[repo]**: public repositories cloned and read on 2026-12-09: openai/codex, google-gemini/gemini-cli, anomalyco/opencode, charmbracelet/crush, RooCodeInc/Roo-Code, cline/cline, Aider-AI/aider.
- **[CC docs]**: code.claude.com, read directly.
- **[snippet]**: a search-result summary only. cursor.com, developers.openai.com and opencode.ai could not be reached from this session, so all Cursor claims, Cline docs claims and some OpenCode claims are snippets.
- **[prior]**: earlier source reading in this scratchpad (`r3_oss.md`, `r6_agents.md`).
- **unverified**: not confirmed.

Granularity: MARKET and NANTS-JUSTIFIED rules are grouped into features. Rows that need a decision are kept separate.

---

## Chapter 01: product policies only (brief)

| Feature | Rule ids | What it does | What other tools do | Verdict |
|---|---|---|---|---|
| Retry/backoff schedules | PRV-014..017 | Transient: 3 retries (2/8/30 s). Throttle: 6 retries (5–60 s). Retry-After is capped. | **Codex** defaults to 4 request retries and 5 stream retries (`model-provider-info/src/lib.rs`) [repo]. All tools retry with backoff. | MARKET |
| Observed-rate pacer | PRV-020 | Pacing per (connection, model), learned only from headers and 429s. Zero wait when there is no signal. | Not found in Codex, Gemini or OpenCode (unverified elsewhere). | NANTS-JUSTIFIED (BYOK, local and "coding plan" endpoints throttle hard; with no signal there is no wait, so it costs nothing) |
| Relax ladder | PRV-025..027, 049 | On a 400 that names an optional field, drop that field once and resend. | The market uses static compatibility data: the models.dev catalog (OpenCode) and LiteLLM `drop_params = True` (Aider `llm.py:41`) [repo]. No reactive ladder found. | NANTS-JUSTIFIED (unknown OpenAI-compatible servers; "any model") |
| Embedded catalog snapshot | M1-12 | Bundled models.dev snapshot. | **OpenCode** ships `core/src/models-dev/snapshot.txt` [repo]. | MARKET |
| Cross-lab reviewer | RPL-012, pillar | The reviewer may require a provider family other than the executor's. | **Codex** `/review` uses its own model (`prompts/templates/review/rubric.md`) [repo]. No tool requires a different lab. | NANTS-JUSTIFIED (pillar; spec 133 saw false approvals by a cheap reviewer from the same family) |

---

## Chapter 02: loop, tools, permissions

### Grouped features that need no decision

| Feature | Rule ids | What it does | What other tools do | Verdict |
|---|---|---|---|---|
| Loop plumbing | LTP-002, 006..009, 011 | Typed stop reasons. Cancellation checkpoints. Exactly one result per call. Tool errors returned as data. Id hygiene. Strip refused images and retry. | **Cline SDK** has typed finish reasons including `max_iterations` (`shared/src/agents/types.ts:550`) [repo]. Errors come back as tool results everywhere. **Pi** normalizes call ids and swaps images for placeholders [prior]. | MARKET |
| Exhaustion endings | LTP-003..005 | One warning near the step cap. On exhaustion, one call without tools asks for a summary (executor) or a verdict in JSON (reviewer). | unverified elsewhere: Claude Code `-p` and Gemini simply stop. | NANTS-JUSTIFIED (M2 needs a summary or a verdict to continue; spec 081) |
| Same-call repeat detector | LTP-012, 014 | The same (tool, canonical args, result) gets a note on the 3rd call and stops the session on the 5th. | **Gemini**: `TOOL_CALL_LOOP_THRESHOLD = 5`, plus an LLM loop check after 30 turns (`loopDetectionService.ts`) [repo]. **Crush**: 5 repeats in a window of 10 (`loop_detection.go`) [repo]. **Roo**: 3 consecutive (`ToolRepetitionDetector.ts`) [repo]. **OpenCode**: a `doom_loop` permission at 3 identical calls asks the user [repo/snippet]. | MARKET |
| Denial counter | LTP-018 | After 3 denials, a note says not to work around them. After 5, the session stops. | **Claude Code** auto mode: after 3 blocks in a row or 20 in total, it pauses and prompts the human [CC docs permission-modes]. | MARKET (consider CC's variant: hand off to the human instead of stopping) |
| Context management | LTP-022..027, 030, 035..038 | Token estimate anchored on reported usage. Old tool outputs become index notes; the unseen batch is never touched. Cache-aware compaction. Summary near the limit, plus a breaker. Reactive summary on overflow. | **Gemini** masks old outputs, keeps the latest turn, and stores the full text in `tool-outputs/` (`toolOutputMaskingService.ts`); it compresses at 50% (`chatCompressionService.ts`) [repo]. **OpenCode** has reduction levels and compacts only while the cache is warm (`compaction.ts`) [repo]. **Claude Code** auto-compacts, then re-reads 5 files [CC docs context-window]. | MARKET (the thresholds are calibration, rulebook q5) |
| Reminder after compaction | LTP-021 (b), RPL-024 | Re-inject the criteria and open findings after compaction. | **Claude Code** re-injects CLAUDE.md, the plan and skills after compaction [CC docs]. | MARKET |
| Output truncation + spill to file | LTP-031..034, 050 (cap), 059, 061 | 16 KiB per result, 48 KiB per response. Head/tail cut. The full text goes to a private folder that `read_file` can read. Timeout returns partial output. | **Claude Code** keeps ~30k chars inline and saves the full output to a file, showing a preview [CC docs tools-reference]. **OpenCode**: "the full result is saved to a file" (`shell.ts`) [repo]. **Codex** truncates the middle (`utils/output-truncation`) [repo]. | MARKET |
| Role tool matrix, enforced twice | LTP-039, RPL-014 | A tool list per role, and a refusal at execution. | **Claude Code** subagent `tools` [CC docs]. **OpenCode** plan/explore agents deny edits [prior]. | MARKET |
| Path sandbox | LTP-040, 042, 043 | Canonical containment. Windows device, UNC, alternate-stream and 8.3 forms. Regular files only. Scope globs. | **Claude Code**: working-directory boundary and symlink-resolved deny rules [CC docs permissions]. **Codex**: workspace-write sandbox [repo]. | MARKET |
| Protected paths | LTP-041 | `.git`, the settings file and the app folder are never writable. | **Claude Code**: `.git`, `.claude`, `.vscode`, `.idea`, `.husky`, `.devcontainer`, `.gitconfig`, `.gitmodules`, `.npmrc`, `.mcp.json`, shell rc files [CC docs permission-modes]. **Codex**: `.git`, `.codex` (`protocol/src/permissions.rs`) [repo]. **Cursor**: `.git/hooks`, `.vscode` [snippet]. | MARKET (widen Kodemancer's list to match) |
| Read-before-overwrite | LTP-045 | Overwriting an unread file fails. A stale stamp fails. | **Claude Code** requires a read before editing, but newer models may now edit unread files; a stale file can still be edited when `old_string` matches the current content [CC docs tools-reference]. | MARKET |
| Tolerant patch, EOL/BOM preserved | LTP-046..048 | Exact match first, then a unique window that tolerates trailing whitespace. CRLF and BOM are kept. The reply shows numbered context. | **OpenCode**: fallback match with `trimEnd` and Unicode normalization (`edit.ts`) [repo]. **Gemini**: an LLM edit fixer (`llm-edit-fixer.ts`) [repo]. **Claude Code**: exact match only [CC docs]. | MARKET |
| Untrusted content labeling | LTP-052, RPL-013 | Fetched pages and images are labeled DATA. Secrets are scrubbed, and URLs that carry secrets are refused. | **Goose** has a prompt-injection scanner [prior]. **Claude Code** auto mode blocks "sending sensitive data to external endpoints" [CC docs]. A labeling convention elsewhere: unverified. | MARKET |
| Process control and environment | LTP-062, 065 | The whole tree is killed (Job Object). Stdin is NUL. Secrets are dropped from the environment. Live progress is shown. | **Codex** `shell_environment_policy` excludes `*KEY*`, `*SECRET*` and `*TOKEN*` by default (`protocol/src/shell_environment.rs:148`) [repo]. **Gemini** `environmentSanitization.ts` does the same [repo]. | MARKET |
| Resource caps + "which limit killed it" | LTP-063, 064 | Job memory and process limits derived from RAM. The result names the limit that tripped. | **Codex** uses job objects in its Windows sandbox [prior]. Others: none. | NANTS-JUSTIFIED (fork-bomb incident 2026-10-29; v1 has no container) |
| Command evaluator | LTP-066..068, 071 | A pure evaluator. Deny beats allow. Compound commands are split, and every part must be allowed. It fails closed. | **Claude Code**: "deny, then ask, then allow", and every subcommand must match; deny also applies inside subshells [CC docs permissions]. **Codex** execpolicy [repo]. **Cursor** calls its allowlist "best-effort" [snippet]. | MARKET |
| Interpreters and wrappers never auto-allowed or saved | LTP-070, 072 | Shells, interpreters, `env`, `xargs` and `find -exec` never get Allow and are never persisted. | **Codex** `BANNED_PREFIX_SUGGESTIONS` (`core/src/exec_policy.rs`) bans `python -c`, `node -e`, `pwsh -Command`, `bash -c`, bare `git` and `npm run` [repo]. **Claude Code**: exec wrappers and `find -exec` can't be approved by a prefix rule [CC docs]. | MARKET |
| Approval scopes once / run / always | LTP-073, 078 | `once`; `run`, held in memory; `always`, persisted only if it qualifies. | **Codex**: `ApprovedForSession`, `ApprovedExecpolicyAmendment` [repo]. **Gemini**: ProceedOnce, ProceedAlways, ProceedAlwaysAndSave (`tools.ts:1112`) [repo]. **OpenCode**: replies `always` and `reject` (`permission.ts`) [repo]. **Claude Code**: "don't ask again" [CC docs]. | MARKET |
| Full auto with exclusions, path facts, LLM judge, announced | LTP-080..085 | Full auto still sends these to the human: publish, login, global install, `push`, `reset --hard` and paths outside the root. A judge model decides ambiguous cases, and its failure goes to the human. | **Claude Code** auto mode: a classifier model blocks force push, `reset --hard`, `clean -fd`, `curl \| bash` and destroy; unparseable output means block [CC docs]. **Codex Guardian**, **Goose** `permission_judge.rs` [prior]. | MARKET |

### Rows that need a decision

| Feature | Rule ids | What it does | What other tools do | Verdict |
|---|---|---|---|---|
| Step ceiling defaults | LTP-001 | 150/40/25/15 steps, clamped to 10..1000. | **Claude Code** `--max-turns`: "No limit by default" [CC docs cli-reference]. **Gemini** `maxSessionTurns` defaults to -1 [repo]. **Cline** removed its max-requests limit in v3.35 [snippet]. | QUESTION (Q5) |
| Extra loop detectors | LTP-013, 015..017, 019, 021 (a) | Counts by args only, with an Explore reset. A-B alternation. A note after 10 reads in a row. A stall stop at 2/3 of the steps. A reminder every 25 steps. | None found elsewhere. | QUESTION (Q6) |
| Unchanged re-read marker | LTP-029 | A re-read with the same hash becomes "unchanged, see above". | Not found in Gemini or OpenCode. Claude Code: unverified (closed source). | QUESTION (Q6) |
| "Before finishing" check | LTP-010, RPL-020 | A local check before the executor's "done" is accepted. | **Claude Code** Stop hooks can do this, but they are configured by the user [CC docs]. **OpenHands** critic `empty_patch` [prior]. | QUESTION (Q6) |
| Count-based trim | LTP-028 | Over 320 messages, keep the head and the last 200. | unverified elsewhere. | QUESTION (Q6) |
| Search tool: literal + fixed skip list | LTP-049 | Literal substring search; skips `target`, `node_modules`, `bin`, `obj`. | **Claude Code**, OpenCode and Gemini use ripgrep regex plus glob and respect `.gitignore` [CC docs, repo]. | QUESTION (Q8; the skip list is also a principle-8 leak) |
| Report host read allowlist | LTP-050 | The report agent may read only manifest names and source extensions. | The market uses deny rules for secret files instead (`Read(./.env)` in CC) [CC docs]. | SUPERSEDED (the manifest list names toolchains; keep generic secret-file deny patterns) |
| ask_architect | LTP-051, RPL-029 | The executor asks the planner live (≤2 times); the answer may widen the scope. | **Codex** `request_user_input` asks the *user* [prior]. Subagent-to-parent questions elsewhere: unverified. | QUESTION (Q9) |
| No shell: tokenize and spawn | LTP-053, 069 | No pipes, redirects, `&&` or `$`. M1 ships direct spawn; `PowerShellHost` is opt-in, with literal arguments. | Every tool gives the model a real shell. **Claude Code** (bash + PowerShell) splits compound commands and checks each part and redirect target [CC docs]. **Codex** parses bash and PowerShell with tree-sitter [repo]. **Crush** embeds a POSIX interpreter [prior]. | QUESTION (Q1) |
| Argument paths must stay in root | LTP-054 | Every positional or `--opt=` value must resolve inside the root, or the command is refused. | **Claude Code** checks only recognized file commands and redirects, and leaves the rest to the sandbox or classifier [CC docs]. | QUESTION (Q7) |
| Whitelists that give Deny, not Ask | LTP-055..057 | git subcommands, grep/find flags and the planner's command set: anything else is refused with no prompt. | **Claude Code** auto-allows a read-only set and *asks* for the rest [CC docs]. **Codex** prefix rules allow `git status` and prompt for others [repo]. | QUESTION (Q7) |
| Privilege escalation refused outright | LTP-058 | sudo, runas, gsudo and RunAs are refused before any approval, in every mode. | **Codex** treats `sudo <cmd>` as dangerous and goes to approval (`is_dangerous_command.rs`) [repo]. **Claude Code** sends it to the classifier [CC docs]. | QUESTION (Q2) |
| Foreground servers refused | LTP-059 note, RPL-027 | On timeout: "do not run servers in the foreground". | **Claude Code** moves a timed-out command to the background and offers `run_in_background` [CC docs]. | QUESTION (Q16) |
| Approval timeout means deny | LTP-076 | No answer within 300 s → deny. Stop → deny. | **Claude Code** ordinary prompts wait. A 2-minute auto-block exists only after 3 classifier blocks, and `askUserQuestionTimeout` is opt-in [CC docs]. | QUESTION (Q3) |
| Where "always" is saved | LTP-078, 079 | Appended to the project settings file. | **Claude Code** saves to an uncommitted `.claude/settings.local.json` [CC docs]. **Codex** appends to a rules file in the user's home [repo]. | QUESTION (Q4) |
| Approval broker HTTP semantics | LTP-075, 077 | CSPRNG ids, 422/404 codes, at most 64 pending. | Not applicable: this belonged to Nants' web server. | DROP (Kodemancer is in-process; keep redaction and the atomic write) |

---

## Chapter 03: delivery flow and Git (feeds M2)

### Grouped features that need no decision

| Feature | Rule ids | What it does | What other tools do | Verdict |
|---|---|---|---|---|
| Git is the truth; persist before acting | DLV-001..004, 006 (atomic write), 066..068, 083 | DONE exists only as a `feat(...)` commit on base. State is written before each action. The gate lives in the integration API. Nothing is forced or rewritten. | None has a delivery state machine [prior §16.2]. | NANTS-JUSTIFIED (principle 3, pillar) |
| Block codes and classes | DLV-008, 009 | Stable codes. Quality blocks may go to a model; Environment and Budget blocks go to the human. | none | NANTS-JUSTIFIED (spec 141 burned tokens on a fault in Nants itself) |
| Order and preconditions | DLV-010, 011, 013, 015, 014 (minus test cmd) | Topological order. Cycles are refused. The run refuses to start on a staged index or a dirty base. | **Gemini** tracker has dependencies [prior]. | NANTS-JUSTIFIED |
| Worktree per task, lifecycle | DLV-020, 021, 025..028 | One worktree and one branch per task. A dirty worktree is never removed. A cleanup failure never undoes DONE. | **Claude Code** `--worktree` → `.claude/worktrees/<name>`; on exit it asks before removing a worktree with work in it [CC docs worktrees]. **Cursor** worktrees under `~/.cursor/worktrees` [snippet]. **Qwen** Arena [prior]. | MARKET (answers ch03 q4: both in-repo and home-folder layouts are in use) |
| App commits executor leftovers | DLV-022 | Uncommitted changes are committed so that tested = reviewed = integrated. | **Aider** auto-commits each edit, with the author marked "(aider)" (`repo.py`) [repo]. | MARKET |
| Agents cannot integrate or push | DLV-024 | No merge, push, rebase or `reset --hard` for agents. | **Claude Code** auto mode blocks force push and `reset --hard` [CC docs]. | MARKET |
| App runs the proof; bound to SHA | DLV-030..032, RPL-042 | Gate = an app-run pass on the reviewed SHA. Executor claims are only data. | **Aider** `--auto-test` runs `test_cmd` itself [repo]. Nobody binds the result to a SHA. | NANTS-JUSTIFIED (pillar) |
| Test cycles and same failure twice | DLV-033..036 | At most N proof round-trips. The same normalized failure twice → BLOCKED. | **Aider** `max_reflections = 3` (`base_coder.py:101`) [repo]. | MARKET (answers ch03 q6: 3 is in line with Aider; the same-failure stop is already in BLUEPRINT §4) |
| Secret redaction in evidence | DLV-048 | Redact before persisting or sending to a model. | **Codex** and **Gemini** scrub the environment [repo]. **Claude Code** blocks printing live credentials [CC docs]. | MARKET |
| Reviewer facts and verdict contract | DLV-050..053, RPL-005, 006, 040, 043, 044, 048 | The app assembles the facts. Strict JSON. Every criterion must be met. Low confidence never blocks. Only this task's scope. Manual criteria never block. | **Codex** review rubric: JSON findings with `priority` P0–P3 and `confidence_score`; "pre-existing bugs should not be flagged" [repo]. | NANTS-JUSTIFIED (pillar; RPL §0 shows prompt-only convergence regressed 5 times) |
| Mechanical evidence-path check; stalled HEAD | DLV-055, 057, RPL-023, 038 | Cited paths must exist. The same HEAD rejected twice → BLOCKED. | none | NANTS-JUSTIFIED (spec 133: 7 invented paths; spec 054) |
| Integration gate | DLV-060..063 | Guards with no side effects. Squash, with a fixed subject. The base proof is skipped when the tree equals the tested SHA. | Squash merge is ordinary Git practice; no agent tool gates it. | NANTS-JUSTIFIED (pillar: approved SHA = integrated SHA) |
| 3 rejections → BLOCKED | DLV-070 | `max_attempts` = 3, enforced in code. | **Aider** `max_reflections` = 3 [repo]. **OpenHands** critic `max_iterations` [prior]. | MARKET |
| Verification never weakened | DLV-076, RPL-052 | No path may loosen a proof or a criterion. | none | NANTS-JUSTIFIED (BLUEPRINT escalation list) |
| Reconciler and resume | DLV-080..082 | A pure function of (state, Git view), run at start-up. | **Pi** `durable` [prior]; other tools resume the chat, not the delivery state. | NANTS-JUSTIFIED (M2 exit criterion) |
| Git defenses | DLV-084..086, 089 | Fallback identity per commit. Nested repos never become gitlinks. One function stages broadly. Explicit CRLF policy. | **Aider** marks the author [repo]. | NANTS-JUSTIFIED |
| Receipt | DLV-090, 091 | Per task: attempts, tiers, proofs, verdicts, SHA and cost. | Nobody keeps a receipt derivable from Git; claims about Codex cloud logs are unverified. | NANTS-JUSTIFIED (pillar) |

### Rows that need a decision

| Feature | Rule ids | What it does | What other tools do | Verdict |
|---|---|---|---|---|
| External-edit detection on state files | DLV-005 | Refuse to overwrite a state file that a human edited. | none | NANTS-JUSTIFIED (cheap compare-before-write; protects the user's edits to task files) |
| Renumbering + multi-file journal | DLV-006 (journal), 012, RPL-035 | Renumber task ids to execution order, with a journal to undo it. | none | DROP (show execution order on the board; ids stay stable; no journal needed) |
| Formatter commit | DLV-023, RPL-049 | Configured formatters run before the gate, as a separate commit. | **Aider** auto-lint [repo]. **Claude Code** PostToolUse hooks [CC docs]. | SUPERSEDED (a per-project toolchain setting; formatting becomes part of the task's proof or an AGENTS.md convention) |
| Fast/full levels, install on lockfile change, checks, failure artifacts | DLV-043, 046, 047, 049 | Fast tests each cycle; full tests plus a clean install before review; lint checks; artifact globs. | — | SUPERSEDED (principle 9: "full before review" = the app reruns the task's whole proof list on the final HEAD) |
| Test-gate elaborations | DLV-037..041, 044, 045 | Flaky rerun. Exit 126/127 means a missing program. Silent-pass warning. Index of the failed `&&` step. Reuse of the executor's own run. | none | QUESTION (Q14) |
| App-environment fault heuristic | DLV-042 | A failure tail that cites app paths → BLOCKED without a model. | none | DROP (text heuristic; Kodemancer state lives outside the worktree, so the risk is lower) |
| Finding registry, demotion, recurrence | DLV-054, 056, 077, RPL-039 | Stable F-NN identity matched by text; the app demotes findings; a recurring finding triggers recovery. | none | QUESTION (Q14) |
| Executor answers findings; contest and arbitration | DLV-059, RPL-010, 041 | fixed/test_added/contested; contested findings go to planner arbitration. | none | QUESTION (Q10; contradicts the ch03 Dropped list) |
| Rollback after base-test failure | DLV-064, 065 | Undo only the app's own squash, using the captured index. | not applicable | QUESTION (Q15) |
| Tier escalation per rejection | DLV-071 | Every rejection moves up one tier. | Not found in any tool. **Aider** architect mode pairs two models but does not escalate [repo]. Cursor: unverified. | QUESTION (Q13) |
| Model recovery after BLOCKED | DLV-072..075, RPL-009, 050..054 | The planner chooses RETRY, REVISE_TASK or ESCALATE, with at most 2 analyses. | none | QUESTION (Q12; RPL-009 lists 7 decisions, DLV-072 has 3) |
| Final verification + one fix task | DLV-095, RPL-045 | The reviewer checks the global criteria on base; at most one fix task. | none | QUESTION (Q17) |

---

## Chapter 04: roles, prompts, lessons (feeds M2)

| Feature | Rule ids | What it does | What other tools do | Verdict |
|---|---|---|---|---|
| Structured output, explicit finish tool | RPL-004, 006, 062 | JSON or tool-call schemas for every output a machine reads; a `submit_result` tool. | **Trae** `task_done`, **Cline** `submit_and_exit`, **Gemini** `complete-task` [prior]. **Codex** review JSON [repo]. | MARKET |
| Requirements discovery round | RPL-033 | At most 4 structured questions, each with options and a recommendation. | **Claude Code** AskUserQuestion [CC docs]. **Codex** `request_user_input`, **Gemini** `ask_user` [prior]. | MARKET |
| Short prompts, parallel calls, capability block | RPL-026, 060, 061, 065 | Under 60 lines per role. One line asking for parallel calls. A factual block on the environment. | **Claude Code** cut its system prompt by more than 80% for advanced models [prior r6] and injects environment info [CC docs]. | MARKET |
| Skills and AGENTS.md | RPL-055, 057 | Small, concrete skills approved with the spec; a short AGENTS.md. | Agent Skills standard (Claude Code, Codex, Gemini) [prior]. **Codex** caps AGENTS.md size (`project_doc_max_bytes`) [prior]. | MARKET |
| Lessons only with an origin | RPL-056 | At most 5 lessons per skill, each citing its task and finding. | Auto memory exists (Claude Code); an origin requirement: unverified elsewhere. | NANTS-JUSTIFIED |
| Minimal spec/task format; deterministic plan checks; state snapshot | RPL-015..018, 030..032, 036 | Only the fields code reads; short criteria; plan checks in code; the planner works from a snapshot. | **Gemini Conductor** tracks [prior]. | NANTS-JUSTIFIED (headline lesson 1) |
| Interrupted session skips review | RPL-022 | A capped or looping session that says it is incomplete → a new session, not a review. | none | NANTS-JUSTIFIED (spec 133 burned retries) |
| Plan review rounds | RPL-007, 008, 034 | The reviewer flags plan issues; the planner accepts or rejects; up to 3 rounds. | **Codex** plan mode is "decision complete" in one pass [prior]. | QUESTION (Q11; contradicts the ch03 Dropped list) |
| T01 test infra, README, exact versions | RPL-019, 025, 037 | The first task makes `test_command` pass; every plan has a README; dependency versions are pinned. | The market relies on lockfiles. | SUPERSEDED (keep only "each proof command must be runnable by the task that uses it"; the README is Q18; exact versions are dropped) |
| Visual finding; offline criteria | RPL-046, 047 | One consolidated screenshot finding; offline proofs run with the network disabled. | — | DROP (v1 excludes running the user's app and has no network sandbox) |
| Spec sections never cut | RPL-058 | Heading index plus a `read_spec_section` tool. | none | DROP (Kodemancer specs are short; `read_file` on the spec is enough) |

---

## Questions for the owner

Each question has options and a recommendation. Rulebook open-question numbers are given where they apply.

1. **Shell or no shell (LTP-053/069; ch02 q3).** BLUEPRINT §3 says commands run "directly on the host through PowerShell". M1 ships direct spawn, and `PowerShellHost` is opt-in with literal arguments only, so the BLUEPRINT text changes whichever option is chosen. Every competitor gives the model a real shell.
   - (a) Keep no shell. Safest, but models trained on `| head`, `&&` and `2>&1` will waste steps.
   - (b) **(Recommended)** Extend the existing `PowerShellHost` to accept pipelines and redirects checked on the PowerShell AST, with each sub-command and redirect target evaluated, as Claude Code does. Measure failed command shapes in the eval set first.
   - (c) Embed a POSIX interpreter, as Crush does.
2. **Privilege escalation (LTP-058 vs. BLUEPRINT §4.1).** DECIDED (user, after a Fable consult): hybrid, neither option below. Never elevate inside the agent; the need becomes a host-setup request the user performs, then the app verifies and resumes.
   - (a) **(Recommended)** Refuse outright. On Windows, elevation pops a UAC prompt on the user's desktop anyway, so "escalate" adds nothing, and the product promises never to change the host. Reword BLUEPRINT §4.1 to say so.
   - (b) Escalate to the human like other dangerous commands, as Codex and Claude Code do.
3. **Unanswered approval (LTP-076).**
   - (a) Deny after 300 s.
   - (b) **(Recommended)** Wait as a "Needs you" card, as Claude Code's prompts do. Stop still denies.
   - (c) A per-project timeout, off by default.
4. **Where "always" is stored (LTP-078/079).**
   - (a) The shared project file.
   - (b) **(Recommended)** A per-user local file that is not committed, like Claude Code's `settings.local.json`. The shared list stays a committed file that people review.
5. **Step ceiling defaults (LTP-001).**
   - (a) 150/40/25.
   - (b) **(Recommended)** Higher runaway guards (e.g. executor 300, reviewer 80), with the per-task cost cap as the real brake.
6. **Nants-only loop extras (LTP-010, 015..017, 019, 021a, 028, 029).** These are already built in M1.
   - (a) Keep them all.
   - (b) **(Recommended)** Put each behind a flag and keep it on only where the eval set shows a gain (principle 2). Keep the count-trim as a cheap last line.
   - (c) Remove them and keep only the same-call detector, which is market practice.
7. **Strict command structure (LTP-054 out-of-root arguments; LTP-055..057 whitelists).**
   - (a) Deny (Nants).
   - (b) **(Recommended)** Ask, with the reason shown. It still never auto-runs, and it matches Claude Code and Codex.
8. **Search tool (LTP-049).**
   - (a) Literal search with a fixed skip list.
   - (b) **(Recommended)** Regex search (.NET Regex with a timeout) plus glob, respecting `.gitignore`. This also removes the toolchain names.
9. **ask_architect (LTP-051).**
   - (a) A live tool for asking the planner.
   - (b) **(Recommended)** The executor ends with a typed `needs_scope` or `question` result, and the planner or the human answers between attempts.
10. **Contested findings (DLV-059, RPL-041 vs. the ch03 Dropped list).**
    - (a) Contest, with planner arbitration.
    - (b) **(Recommended)** No arbitration. The executor's answers go to the reviewer as data, and the 3rd rejection → BLOCKED → human.
    - (c) Arbitration only for `out_of_scope` contests.
11. **Plan review (RPL-034 vs. the ch03 Dropped list).**
    - (a) A 3-round consensus.
    - (b) **(Recommended)** One pass, with open issues and both positions shown at approval.
12. **Recovery after BLOCKED (DLV-072..075 vs. RPL-009; ch03 q9-related).**
    - (a) 7-way.
    - (b) 3-way with 2 analyses.
    - (c) **(Recommended for v1)** No model recovery. BLOCKED goes to the human with facts and 1–4 options generated by code. Add (b) later if evals show it helps.
13. **Tier escalation (DLV-071; ch03 q5).**
    - (a) Escalate on every rejection.
    - (b) **(Recommended)** Escalate on the 2nd rejection or on a test-gate block, and reset to the planned tier when the human resumes.
    - (c) Never escalate.
14. **Test-gate and finding elaborations.** These are flaky rerun (q7), exit 126/127, silent pass, failed-step index, executor-run reuse (q8), finding registry, demotion and recurrence (q9).
    - (a) Port them all.
    - (b) **(Recommended)** Keep silent pass. Make a flaky pass visible and require the reviewer to acknowledge it. Keep the "missing program" class with Windows signals instead of 126/127. Keep a simple by-id finding list that the reviewer closes or keeps. Keep one demotion: a finding on a file outside the diff becomes an observation. Drop executor-run reuse, the recurrence trigger and the step index (the proof command index is enough).
    - (c) Drop them all for v1.
15. **Rollback (DLV-064; ch03 q3).**
    - (a) Port the captured-index rollback.
    - (b) **(Recommended)** Merge in memory with LibGit2Sharp and run the base proof in a scratch worktree, so rollback = discard.
16. **Long-running processes (LTP-059, RPL-027).**
    - (a) **(Recommended for v1)** Refuse servers in the foreground; running the user's app is out of v1 scope.
    - (b) Background processes, as in Claude Code.
17. **Final verification (DLV-095; ch03 q10).**
    - (a) **(Recommended)** Keep it, with the fix task always confirmed by the human.
    - (b) Make the fix task automatic in Autonomous mode.
    - (c) Drop it for v1.
18. **README deliverable (RPL-037).**
    - (a) Always.
    - (b) **(Recommended)** Only for greenfield projects, or when the repo has no run instructions.

Smaller items, with a recommendation each:
- **Widen protected paths** to Claude Code's list (`.vscode`, `.husky`, `.gitmodules`, `.github/workflows`): yes.
- **Stale-file rule.** Adopt Claude Code's "edit allowed if `old_string` matches the current content" for `apply_patch`, not for `write_file`: yes.

## M1 features already implemented that are DROP, QUESTION or SUPERSEDED

Confirmed in `src/Kodemancer.Core`.

| M1 task | Implemented | Verdict | Note |
|---|---|---|---|
| M1-04 | `SearchTool`: literal search; skip list `target node_modules bin obj .vs` (SearchTool.cs:19) | QUESTION (Q8) / SUPERSEDED (skip list) | Use `.gitignore`; fold into M1-14. |
| M1-05 | `CommandEnvironment` pins `PYTHONUTF8=1` and `DOTNET_CLI_UI_LANGUAGE=en` | SUPERSEDED | A principle-8 leak; fold into M1-14. |
| M1-05 | Direct-spawn runner, opt-in `PowerShellHost` with literal arguments | QUESTION (Q1) | — |
| M1-05/06 | Structural refusal of argument paths outside the root (LTP-054) | QUESTION (Q7) | — |
| M1-06 | Git and search-flag whitelists give Deny | QUESTION (Q7) | — |
| M1-06 | Privilege-escalation hard refusal | QUESTION (Q2) | Conflicts with the BLUEPRINT §4.1 wording. |
| M1-06 | `ApprovalBroker.Timeout = 300 s` → deny (ApprovalBroker.cs:54) | QUESTION (Q3) | — |
| M1-06 | "Always" persisted to the project policy file | QUESTION (Q4) | — |
| M1-06 | Broker HTTP-style statuses (422/404), 64-pending cap | DROP | In-process app. |
| M1-07 | Step ceilings 150/40/25/15 | QUESTION (Q5) | The value only. |
| M1-07 | `LoopGuard`: args-only counts, alternation window 6, explore streak 10, late stall; 25-step reminder | QUESTION (Q6) | — |
| M1-07 | `RereadCache` | QUESTION (Q6) | — |
| M1-07 | `FinalCheck` ("Before finishing") | QUESTION (Q6) | Overlaps the M2 gates. |
| M1-07 | Count-based trim 320/200 | QUESTION (Q6) | Recommend keep. |

Everything else in M1-04..M1-13 is MARKET or NANTS-JUSTIFIED. That covers adapters, retries, pacer, relax ladder, catalog, path sandbox, protected paths, read-before-write, tolerant patch, spill, compaction, summary, evaluator, interpreter list, once/run/always, full-auto exclusions, judge, Job Object limits and env scrubbing.

---

## Sources (beyond the cloned repos)
- Claude Code docs: https://code.claude.com/docs/en/permissions , /permission-modes , /tools-reference , /context-window , /cli-reference , /worktrees
- OpenCode doom_loop (snippet): https://claudeissues.com/issue/73307-feature-request-doom-loop-style-permission-gate-to-guard-against-runaway-agent-l , https://gh.r-mj.com/AltimateAI/altimate-code/pull/658
- Cursor (snippets): https://cursor.com/docs/agent/security/run-modes , https://cursor.com/blog/agent-sandboxing , https://forum.cursor.com/t/how-does-command-allowlist-denylist-really-work/102782
- Cline (snippets): https://docs.cline.bot/features/auto-approve , https://cline.bot/blog/cline-v3-35 , https://docs.cline.bot/features/checkpoints
- Prior research in this scratchpad: `r3_oss.md` (15 harnesses read from source), `r6_agents.md`.
