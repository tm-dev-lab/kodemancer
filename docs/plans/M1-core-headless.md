# M1: Core, headless

Living plan (ExecPlan style). Update Progress, Decision Log and Surprises as work happens.

## Purpose

A headless core that can run a coding agent end to end against any of the four wire protocols,
with the file tools, command execution under containment, permissions and a loop that stops for
the right reasons. Driven from a CLI. No UI, no delivery flow yet (that is M2).

Exit criterion (BLUEPRINT section 8): passes the eval set with two providers. Real-model runs
only when the user asks; until then the eval set runs against the scripted fake provider and the
user runs the real-provider pass.

## Tasks

Tier: `mechanical` → executor-mechanical, `normal` → executor, `complex` → executor-complex.
Order is the dispatch order; `deps` must be done first.

- [x] **M1-00** Tooling tidy. Update Microsoft.NET.Test.Sdk and xunit packages to current, remove the
  VSTEST warning, keep `scripts/test.sh` green on Linux and CI green on Windows. Tier mechanical. Deps none.
- [x] **M1-01** Core model types. Messages, content parts (text, image, tool call, tool result,
  opaque provider items that must round-trip), tool definitions with JSON schema, usage and cost,
  stop reasons, the closed provider error vocabulary, effort levels. Immutable records, no I/O.
  Tier normal. Deps M1-00. Rules: PRV-001..PRV-012, PRV-020s (error vocabulary), LTP stop reasons.
- [x] **M1-02** Transport foundation. HttpClient pipeline without redirects, idle timeout, body cap,
  secret redaction in logs and errors, SSE reader (works without Content-Type, diagnoses cut
  streams), retry/backoff with Retry-After caps, rate-limit pacing, billing/quota pauses that do
  not retry. Fully tested with a fake HttpMessageHandler. Tier complex. Deps M1-01. Rules: PRV common layer and failures.
- [x] **M1-03** Fake provider and eval harness. Scripted fake backend (turn scripts, tool calls,
  failures), an eval runner that executes scenarios in temp repos and scores them, and the first
  10 scenarios. Tier normal. Deps M1-01.
- [x] **M1-04** File tools and path sandbox. read, list, glob/grep search, write, str_replace,
  apply_patch; every path resolved inside the workspace root (symlinks, `..`, Windows drive and
  UNC forms, case-insensitivity, long paths, CRLF preserved). Tier normal. Deps M1-01. Rules: LTP file tools, DLV-089.
- [x] **M1-05** Command execution. `ICommandRunner` with a POSIX implementation for tests and a
  Windows Job Object implementation (kill whole tree on close, memory and process limits, NUL
  stdin, explicit environment, timeout), PowerShell host, output spill with head/tail. Windows
  parts compile everywhere and are tested on the Windows CI job. Tier complex. Deps M1-01. Rules: LTP-062, LTP-063 and command section.
- [x] **M1-06** Permissions. allow/ask/deny rules, project allowlist, approval requests with
  timeout-means-deny, dangerous-command classifier, the three modes (Ask, Allowlist, Full auto).
  Tier normal. Deps M1-04, M1-05. Rules: LTP permissions section, BLUEPRINT 4.1.
- [ ] **M1-07** Agent loop. Turn loop over `IModelBackend`, tool dispatch with ids, step ceilings,
  typed stop reasons, repeat detectors, large-output truncation, compaction with prefix-cache
  stability, budget cap. Tested only with the fake provider. Tier complex. Deps M1-03, M1-04, M1-06. Rules: LTP loop, detectors, context.
- [ ] **M1-08** Chat Completions adapter (OpenAI-compatible; covers OpenRouter, Ollama, DeepSeek,
  Qwen...). Tier normal. Deps M1-02.
- [ ] **M1-09** OpenAI Responses adapter (encrypted reasoning round-trip, streaming events).
  Tier complex. Deps M1-02.
- [ ] **M1-10** Anthropic Messages adapter (thinking signatures, prompt caching, streaming).
  Tier complex. Deps M1-02.
- [ ] **M1-11** Gemini adapter (thought signatures, function calling, streaming). Tier complex. Deps M1-02.
- [ ] **M1-12** Optional-field rejection fallback and model catalog (models.dev snapshot, tiers to
  connection+model binding). Tier normal. Deps M1-08..M1-11.
- [ ] **M1-13** Headless CLI. `kodemancer run "<task>" --repo <path>`: config file for
  connections and tiers (keys from environment or Windows Credential Manager, never files in the
  repo), JSONL session log, exit codes by stop reason. Tier normal. Deps M1-07, M1-12.

## Progress

- 2026-12-09: plan written. Repository scaffolded (solution, scripts, gates, agents, CI).
- 2026-12-09: M1-00 done (test packages, VSTEST artifacts inside the run temp dir).
- 2026-12-09: M1-01 done after one review round (F-01: Result could not hold interface types; fixed with non-generic Result.Ok/Fail factories, executor moved up to complex tier).
- 2026-12-09: M1-02 done after one review round (F-01: pacer clamp let bursts exceed the ceiling).
- 2026-12-09: M1-03 done after one review round (F-01 process tree left running on timeout/cancel, F-02 vacuous check in scenario 008, F-03 duplicate fake tool-call ids, F-04 bad scenario data aborting the run). Scenarios 005-010 use guessed tool names; align them in M1-04/M1-05/M1-07.
- 2026-12-09: M1-04 done after one review round (F-01 HIGH: `GIT~1` 8.3 alias bypassed the .git exclusion; F-02 FIFO lstat offset and silent fallback; F-03 lone surrogate escaping the registry). Windows path verified on CI, including a probe that proved the 8.3 test runs instead of skipping on the runner.
- 2026-12-09: M1-05 done after one review round (F-01 HIGH: the opt-in PowerShell host skipped the cmd metacharacter refusal and was not flagged as a shell wrapper, reopening BatBadBut through npm.cmd-style shims and quote splitting). Windows CI found two test bugs before review (no product bugs); process and memory limits, job tree kill and NUL stdin verified on windows-latest. CI now logs failure details (console verbosity normal).
- 2026-12-09: M1-06 done after one review round, fixed one tier up (complex): F-01 HIGH a path-qualified, agent-built program inherited a bare-name allow pattern (`bin/.../git status` allowed by `git status`); F-02 Full-auto protected-folder and root-cover checks bypassed through cwd or absolute paths; F-03 an approval waiter could hang forever when persisting "always" threw. Windows CI green.

## Decision Log

- 2026-12-09: the eval set runs on the fake provider in CI; real providers only on the user's
  request (repository rule). The two-provider exit criterion is checked by the user.
- 2026-12-09 (M1-02): HTTP 429 follows the throttle schedule, not the transient one; 529 is transient.
- 2026-12-09 (M1-02, F-01): the pacer's request ceiling always wins. Queue waits may exceed the 60 s wait cap; they stay cancellable and announce a wait notice refreshed every 15 s. The cap only bounds waits derived from quota headers.
- 2026-12-09 (M1-02): the pacer exists but adapters must wire it (reserve, mark sent, complete, observe headers and throttles).

- 2026-12-09 (M1-04): Core may call Windows APIs through guarded P/Invoke (`OperatingSystem.IsWindows()` plus `[SupportedOSPlatform]`), tested on the Windows CI job. AGENTS.md wording to follow.
- 2026-12-09 (M1-04): `apply_patch` is snippet replacement (path, old, new, replace_all), not unified diff.
- 2026-12-09 (M1-04): eval scenarios 001-004 write over unread files, which LTP-045 rejects under the real tools; fix them in M1-07.
- 2026-12-09 (M1-05, rulebook ch. 02 open question 1): the child environment is an allowlist (`CommandEnvironment.PassThrough`: PATH/PATHEXT, OS and profile folders, HOME/USERPROFILE/APPDATA, locale, toolchain homes, proxy variables) plus pinned values (GIT_CONFIG_NOSYSTEM, GIT_TERMINAL_PROMPT=0, pagers off, TERM=dumb, NO_COLOR, PYTHONUTF8, DOTNET_CLI_UI_LANGUAGE=en); TEMP/TMP/TMPDIR point to a per-command folder that `run_command` deletes afterwards. Everything else, API keys included, is dropped.
- 2026-12-09 (M1-05): when a Job Object limit trips (process count or job memory), the runner records it and terminates the whole job at once, so the result names the cause (LTP-064) instead of a tree limping on failed allocations or spawns. The main process ending also terminates the job (leftover background processes die, as with kill-on-close).
- 2026-12-09 (M1-05): the POSIX runner (tests and dev only) isolates the tree with `setsid` and kills the group; it enforces no memory/process caps (that would need cgroups) and infers limits only from output markers.
- 2026-12-09 (M1-05, open questions 3 and 6): PowerShell is an opt-in host set by the app (`RunCommandOptions.Host`), never chosen by the model; tokens become single-quoted literals and the script goes through `-EncodedCommand`. Model-facing command strings are English; `exit: ` stays the parsed marker.
- 2026-12-09 (M1-05, review F-01): PowerShell rebuilds native command lines with Legacy argument passing (always on Windows PowerShell 5.1, and for .bat/.cmd on pwsh 7.3+): it quotes only arguments with spaces and never escapes an embedded `"`, and it resolves `npm` to `npm.cmd` itself. So the PowerShell host refuses every token with `"`, a cmd metacharacter (`& | < > ^ % ! \n \r`) or a trailing backslash, and marks the command as a shell wrapper for the M1-06 gate.
- 2026-12-09 (M1-05): LTP-054 argument check resolves each path-like argument against the cwd and requires it inside the root (links followed), so `../README` from a subfolder is fine; the program token itself may never contain `..`. Absolute program paths are accepted here; role limits (Architect, trusted dirs) belong to M1-06's gate.
- 2026-12-09 (M1-06, LTP-067/LTP-069): the evaluator works on the LTP-053 token list, not shell text. "Subcommands" are the command plus what it may run: after `VAR=x`, every token suffix behind a wrapper (LTP-068), and the code of `sh -c`, `cmd /c` and `powershell -Command`, split on `; & |` and newlines, up to depth 4 (deeper or unclosed quotes = opaque, never Allow). Since nothing reaches a shell, LTP-069 Deny keeps only control characters (newline, CR, tab, NUL) and a leading `~`; other shell characters (`$`, backtick, `;`, quotes inside a token, spaces inside a token) only block Allow (approval). `\` is allowed in arguments (Windows paths). Encoded PowerShell (`-EncodedCommand`, `-enc`, `-e`, `-ec`) is denied.
- 2026-12-09 (M1-06, LTP-068/LTP-071): deny matching is case-insensitive on every OS and folds the program to basename without PATHEXT, with delete aliases (`rm del erase rd rmdir ri Remove-Item`) collapsed to one form. Allow matching uses the raw program token (review round 1, F-01: never the basename, so `/ws/bin/git status` does not match `git status`); on Windows it folds case, `/` to `\` and PATHEXT; arguments stay case-sensitive. The embedded-code test (pattern pieces in order) applies only to arguments with spaces of a wrapper/interpreter and the first piece must start a word, so `--format` does not hit the built-in `format *`. Built-in denies are a short catastrophic list (root wipes, mkfs, dd to devices, shutdown, format, diskpart, bcdedit, shadow-copy deletion, `git push --force`, `reg delete HK*`).
- 2026-12-09 (M1-06, LTP-055..LTP-058): the git whitelist, search flag whitelists and the Architect set give Deny (no prompt), checked on every expanded subcommand, so `env git -c ...` and `sh -c "git push"` are denied. Privilege escalation is denied before everything else, in every mode and role. `git push` is therefore denied for every role (LTP-056 lists no push), not just escalated; Full auto's LTP-081 git rules only matter for subcommands that are whitelisted.
- 2026-12-09 (M1-06, BLUEPRINT 4.1): Ask mode asks even for allowlisted commands; the project test command (Developer only, matched by grant key) and "run" grants still skip the prompt in every mode. Full auto: LTP-081 exclusions and protected paths (`.git`, `.kodemancer`) go to the human; LTP-083 doubts (wrappers, interpreters, shell-wrapper prepared commands, `$`/backtick/`%VAR%`, paths covering the root) go to the `ICommandJudge` seam (not implemented; null judge = human). Every auto-approval publishes `run.auto_approved` with the redacted command (LTP-085). LTP-082 disk resolution is not repeated (LTP-054 already keeps arguments inside the root, links followed), but placement is (review round 1, F-02): `PathFacts` joins relative candidates (whole token, `--opt=`/`VAR=` value, a short option's attached value) to the working directory and compares absolute ones with the root, so a cwd inside `.git`/`.kodemancer`, a protected component (on Windows also the 8.3 aliases `GIT~n`, `KODEMA~n` and the hashed `GIxxxx~n`/`KOxxxx~n`) go to the human, and the root or an ancestor, relative or absolute (`rm -rf /abs/root`, `C:\ws\root`), or an absolute path that cannot be placed (or any absolute path when the root is unknown) goes to the judge. The earlier accepted gap (absolute root paths not covered) is closed. `CommandGateRequest` gained an optional `Root`, set by `run_command`.
- 2026-12-09 (M1-06, LTP-074 c): the gate re-reads the settings store on every command, so an "always" saved earlier in the run and a new denylist entry apply at once; the evaluator runs once against those current settings. Invalid settings (bad JSON, unknown mode, null entries, a link) fall back to Ask with empty lists and warn once per run (LTP-080).
- 2026-12-09 (M1-06, LTP-075..LTP-079): `ApprovalBroker` is in-process and multi-project; HTTP status codes map to `ResolveStatus` (InvalidId=422, NotFound=404). The raw command stays only in the in-memory pending entry (needed to persist "always"); events and `Pending` carry the redacted, 2 KiB-truncated text. `CommandGateRequest` gained an optional `CommandText` (the model's string) because grant keys and "always" literals depend on quoting the tokens lost. Settings live in a JSON file (`mode`, `allowed_commands`, `denied_commands`, `test_command`; unknown fields kept) written atomically by `FilePolicyStore`.
- 2026-12-09 (M1-06 review round 1, F-01, LTP-054): a path-qualified program is Allow only inside a trusted system directory (`TrustedLocations`: `/bin /sbin /usr/bin /usr/sbin /usr/lib/dotnet /usr/share/dotnet`; Windows `System32` and the Program Files folders), matched lexically with no `..`, and only with its own path pattern. The gate also refuses Allow when the resolved program (links followed) lies under the root, which covers a bare name found through a PATH entry inside the workspace. The Architect may name a program by path only in those directories (Deny otherwise). Deny, wrapper and whitelist checks keep basename folding (fail-closed). "Always" stores the raw literal, so a trusted path is saved as itself and an untrusted one is not saved (`generic`), never as the bare name.
- 2026-12-09 (M1-06 review round 1, F-03, LTP-076/LTP-079): `Resolve` completes the entry it took in a `finally` (Deny when nothing was applied), store failures (including exceptions from the store lookup or `TryAddAllowed`) become `persisted: false` with a settings warning event, and an abandoned waiter honors a resolution in progress for at most `ResolveGrace` (10 s) before denying. `FilePolicyStore.SafeParent` no longer throws. Ended runs are remembered up to 4096, oldest forgotten first.
- 2026-12-09 (M1-06, LTP-039): the role matrix is enforced by `ToolRegistry.ForRole` over the tool names as built (`search` = rulebook `search_code`; `str_replace` added for the Developer). Planned tools (`write_sdd_artifacts`, `diff_file`, `ask_architect`, `run_browser_tests`) are listed so they appear when registered.

## Surprises

- PRV-017's listed throttle waits sum to 230 s while its scenario says 285 s. Implementation follows the list; rulebook to be corrected when the chapter is next revised.

## Outcomes

(filled at the end of the milestone)
