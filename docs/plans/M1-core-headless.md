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
- [x] **M1-07** Agent loop. Turn loop over `IModelBackend`, tool dispatch with ids, step ceilings,
  typed stop reasons, repeat detectors, large-output truncation, compaction with prefix-cache
  stability, budget cap. Tested only with the fake provider. Tier complex. Deps M1-03, M1-04, M1-06. Rules: LTP loop, detectors, context.
- [x] **M1-08** Chat Completions adapter (OpenAI-compatible; covers OpenRouter, Ollama, DeepSeek,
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
- 2026-12-09: M1-07 done after one review round (F-01 a Stop during the Developer's exhausted summary was reported as an exhaustion, and a budget stop there as Exhausted; F-02 the budget check ignored the completion, so a call could cross the cap). Evals 001-010 pass through the real loop and tools on the fake provider. Carried to M1-08..M1-11: adapters map provider overflow wording to `context_length_exceeded` and mirror synthetic tool-call ids into opaque items.
- 2026-12-09: M1-08 done, approved on first review. Follow-ups from review (non-blocking): relax ladder PRV-025/026 (servers rejecting `reasoning_effort`/`stream_options`) goes into M1-12; revisit DeepSeek `reasoning_content` round-trip at real validation; accept a streamed response that has `finish_reason` but ends before `[DONE]`; tool-call chunks without `index` or with a repeated `function.name` (older Ollama/vLLM) need a test.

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
- 2026-12-09 (M1-07, LTP-002): `LoopOutcome` keeps Final/Exhausted as the two ways a session runs to its end and adds four interruptions with their own stop codes: `Cancelled` (`cancelled`, LTP-006), `BudgetExceeded(Tokens|Cost)` (`budget`, the BLUEPRINT 4.1 escalation, matching the DLV `budget` block code), `ProviderFailed` (`provider_error`) and `ProtocolViolation` (`port_error`, duplicate tool-call id, LTP-009). A budget stop is not an exhaustion: no extra summary or verdict call is made past the cap.
- 2026-12-09 (M1-07, budget; revised in review round 1): the per-run cap (`RunBudget`: tokens = prompt + completion, and/or USD through a host pricer) is checked before every call, summary and exhausted calls included, against spend plus the call's worst case: the estimated prompt plus a completion reserve (`MaxOutputTokens` when set, otherwise `AgentLoopOptions.DefaultCompletionReserve` = 4096, the usual provider default output limit). The reserve is priced as completion tokens for the USD cap. A call whose worst case would pass the cap is not made (reaching it exactly is allowed). Without `MaxOutputTokens` a reply longer than 4096 tokens can still pass the cap by its excess, so tight caps should set it. A budget stop on any exhausted-path call ends `BudgetExceeded` for both Developer and Reviewer (no fallback summary), and a Stop there ends `Cancelled` (LTP-006); the LTP-004 fixed summary is only for a provider failure or an empty reply. `MaxUsd` without a `Pricer` is a programming error: the `AgentLoop` constructor throws `ArgumentException`.
- 2026-12-09 (M1-07, LTP-018): denials are counted by a typed flag, `ToolOutput.PermissionDenied`, set only by `run_command` when the M1-06 gate denies (policy/whitelist Deny, privilege escalation, human deny or timeout). Structural refusals stay plain `error:` results. A Stop that releases an approval ends the session before the denial is counted.
- 2026-12-09 (M1-07, LTP-013): detection kinds use the built names: Explore `read_file list_dir search diff_file view_screenshot`, Edit `write_file apply_patch str_replace generate_image`, Act `run_command run_browser_tests write_sdd_artifacts`, Other the rest (`ask_architect`).
- 2026-12-09 (M1-07, LTP-019): "within the last 20 steps" is inclusive (a signal exactly 20 steps old still stalls; 21 does not).
- 2026-12-09 (M1-07, LTP-004/005): the Developer summary and the Reviewer forced-JSON verdict run for every exhaustion reason (steps, repeated, stalled, denials), naming the reason; the Architect ends with no extra call. The exhausted texts are returned as `AgentLoopResult.FinalText`; JSON extraction and validation of the verdict belong to M2 (RPL-006).
- 2026-12-09 (M1-07, LTP-010): the final check is the `IFinalCheck` seam (input: final text, commands run, history); the loop applies the at-most-2 / only-while-steps-remain rules. Gaps a..g are M2's.
- 2026-12-09 (M1-07, LTP-011): on refusal, images are removed and the notice is appended as a text part of the same message (the message's own text, e.g. a briefing, is kept rather than replaced). No tool produces images yet, so the LTP-007 trailing image message has nothing to carry.
- 2026-12-09 (M1-07, LTP-022/030): the loop calls `CompleteAsync` (streaming is a UI concern for M3). History bytes = text + tool-call arguments + tool-result contents. The prefix invariant is tested on a canonical per-message serialization: request n+1 starts with request n except after a declared `LoopEvent.PrefixChanged` (trim, compaction, summary, image refusal, reasoning release), where it matches up to the first changed message; model, tools, cache key and options never change. Cache key = `km-<sha256(root)[12]>-<session>-<sha256(opening)[8]>`, session hashed (16 hex) over 64 chars.
- 2026-12-09 (M1-07, LTP-026): with or without cache prices, compaction is refused while the session is ending (last assistant turn has no tool calls, i.e. a final-check continuation). Cold cache = last usage with no cached and no cache-write tokens.
- 2026-12-09 (M1-07, LTP-031..034): `ToolRegistry` keeps its 16 KiB head/tail cut when no store is configured; with a `IOutputSpillStore` the loop raises the registry cap to the LTP-050 64 KiB (`WithResultCap`) and applies the 16/48 KiB response budget itself, storing the full text. Folder `.kodemancer-outputs/<session>/` (search and list_dir skip it; read_file reads it). The `[output cut: ...]` / ` is at <path> and can be read by line ranges]` texts are the parsed contract.
- 2026-12-09 (M1-07, LTP-038): `ProviderError` carries no body text (PRV-007), so overflow = HTTP 413, or 400/422/stream error with code `context_length_exceeded`. The M1-08..M1-11 adapters must map their providers' wording ("prompt is too long", "maximum context", ...) to that code.
- 2026-12-09 (M1-07, evals): `LoopAgentRunner` runs the Developer loop with the real file tools and `run_command` behind the real `PolicyCommandGate` (Allowlist mode, `python3 -m unittest *` and `python3 -m py_compile *`, a broker that denies at once). Scenarios 001-004 now read the file before overwriting it (LTP-045); 005-010 already used the built names/args and now also require `python3`, a capability the runner reports only when `python3 --version` exits 0 (so a Windows store alias skips them).
- 2026-12-09 (M1-07, accepted gaps): (1) LTP-033 Windows note: the spill folder refuses links/junctions (FileKind) and retries deletion, but sets no protected owner-only DACL; it inherits the workspace ACL (Unix gets 0700/0600). (2) LTP-009: synthetic ids are not mirrored into opaque provider items; the loop cannot edit protocol JSON, so adapters that keep opaque call items (M1-09/M1-10) must fill missing ids themselves or accept the loop's ids. (3) LTP-028: no Architect project-state block exists yet, so there is nothing to re-pin after a trim.

- 2026-12-09 (M1-08, PRV-028): Chat sends no `temperature` and no `tool_choice` (the canonical request has neither; server defaults apply). `MaxOutputTokens` goes to `max_tokens`, or `max_completion_tokens` (OpenAI reasoning models reject `max_tokens`); without an explicit `MaxTokensField` the connection picks `max_completion_tokens` only for host `api.openai.com`. No OpenRouter-specific headers (the rulebook names none; PRV-005 says only Bearer); a null key (Ollama) sends no `Authorization`.
- 2026-12-09 (M1-08, reasoning): Chat `reasoning_content`/`reasoning` (DeepSeek, Qwen, OpenRouter) is streamed as `ReasoningDelta` and dropped from the message, blocking and streaming alike (PRV-001 equality). There is no canonical reasoning part, so it is never resent; revisit if DeepSeek thinking-with-tools requires resending it.
- 2026-12-09 (M1-08, PRV-027/LTP-038): `ContextOverflowWording` (shared by every adapter) reads only `error.code`/`error.type` and `error.message` (PRV-073, stricter than "body contains"): a 400/422 becomes `HttpStatus(status, context_length_exceeded)`, a 200-body or stream error `BadResponse(provider_error, context_length_exceeded)`. Overflow and limits are returned as terminal attempt values, so the executor never retries them.
- 2026-12-09 (M1-08, PRV-057/058): Chat also fails locally (`InvalidConfig`) on a tool result without call id or an assistant tool call without id. Chat has no opaque call items, so mirroring is the loop's filled id sent back in `tool_calls[].id` and `tool_call_id`; a provider-omitted id is parsed as empty for the loop to fill.
- 2026-12-09 (M1-08, PRV-016/055): new `StreamEvent.Retrying(attempt)` tells the consumer to discard deltas shown by an earlier attempt; transport notices and cut diagnoses (PRV-056) go to `ChatCompletionsBackendOptions.OnNotice`/`OnCut`. The relax ladder (PRV-025/026, incl. `stream_options`/`stream` refusals) is left to M1-12. Fixed in passing: `ImagePart.Data` returned an empty buffer instead of null for URL images.
## Surprises

- PRV-017's listed throttle waits sum to 230 s while its scenario says 285 s. Implementation follows the list; rulebook to be corrected when the chapter is next revised.

## Outcomes

(filled at the end of the milestone)
