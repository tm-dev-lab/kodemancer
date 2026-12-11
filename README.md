# Kodemancer

**The coding agent that proves what it delivered.** A [TM Dev Lab](https://tmdevlab.com) solution.

Kodemancer is a native Windows app that runs coding agents with any model provider, and
integrates only work that is proven: tests run by the app, approval by an independent reviewer
(ideally from another AI lab), and a receipt for every task.

Status: early development (milestone M1, headless core). See [BLUEPRINT.md](BLUEPRINT.md).

Site: kodemancer.tmdevlab.com (soon).

## Build

Requires the .NET 10 SDK.

```bash
dotnet build Kodemancer.slnx
scripts/test.sh
```

## Headless CLI

```text
kodemancer run "<task>" --repo <path> [--tier deep|standard|fast] [--mode ask|allowlist|full-auto]
                        [--max-usd N] [--max-steps N] [--config <file>] [--proof "<command>"]...
kodemancer eval [--tier ...] [--scenario <id>] [--scenarios-dir <dir>] [--max-steps N] [--config <file>]
kodemancer models [--provider <id>]
kodemancer config check [--test-keys] [--config <file>]
kodemancer catalog refresh
kodemancer key set <connection> | key list | key remove <connection>   [--config <file>]
```

- `run` runs the Developer agent in the repository with the real file tools, `run_command` behind the
  permission gate, and the model of the tier (default `standard`). `run_command` takes a PowerShell 7 line,
  checked part by part and run by Kodemancer's own PowerShell 7.6 in the `shell` folder next to
  `kodemancer.exe` (Windows only; elsewhere it reports `shell_unavailable`). Progress lines go to stderr, the final
  answer to stdout. Commands that need approval are asked on the console (`o` once, `r` for this run,
  `a` always, `d` deny; a prompt waits for your answer, and Ctrl+C denies it). A path outside the repository or
  a git or search option outside the whitelist is asked with the reason and offers only `o` or `d`; it never
  runs on its own. Only a line typed after a prompt is shown answers it: anything typed or pasted earlier is
  discarded, never read as an allow.
  Without a terminal (stdin redirected) they are denied with a message. Ctrl+C stops the run. `--mode`
  overrides the project's command mode for this run, unless the project's command settings are invalid
  (then Ask stays in force). `--proof "<command>"` (repeatable) names the run's proof commands: each exact
  command runs without a prompt and the agent is told to prove the change with them. There is no fixed
  test command per project; an old `test_command` field in the command settings is ignored with a warning.
- `eval` runs `evals/scenarios` with the real loop against the configured model and prints PASS/FAIL/SKIP per
  scenario and a summary `P passed, F failed, S skipped` (the M1 exit criterion: run it once per provider).
  The scenario scripts are ignored; the configured model works and the checks decide. Each scenario
  declares, as data, the tools it needs (`tools`: an id, probe commands in order, optionally per OS, and the
  pattern the probe output must match) and its proof commands (`proof`), written with `{tool:<id>}`. `eval`
  resolves each tool with the first probe that exits 0 and matches, substitutes the launcher, and lets the
  agent run the proof commands without a prompt. A scenario whose tool is not found is skipped, naming the
  tool and the probes tried; a run
  where no scenario passed exits 9.
- `models` lists the catalog (limits, prices in USD per million tokens, lab) and warns when the snapshot
  is unverified.
- The catalog is live (M3-27): one GET of `https://models.dev/api.json` (no keys, User-Agent `Kodemancer`, at most
  20 MB and 15 s), kept at `%LOCALAPPDATA%\Kodemancer\catalog.json` (Linux: `$XDG_DATA_HOME/kodemancer/catalog.json`
  or `~/.local/share/kodemancer/catalog.json`) with its fetch date and URL. It is refreshed before a run when older
  than 24 h, and fetched at once when a configured model is not in it. Offline or on a bad answer the old copy (else
  the embedded snapshot) is used and a warning names the code; a run is never blocked. `catalog refresh` forces a
  fetch and prints the source, date and model count (exit 5 when the fetch fails). A model with no price found
  counts as $0 and the CLI says so: `price_unknown: No price found for <model> on <connection>; spend shows as $0`
  (in `config check`, after `run`, in `report`, and on stderr with `receipt`; each receipt's `prices` lists the
  source and catalog date of its models). With a spending limit, an unpriced model is still refused. A configured
  model models.dev no longer lists keeps its snapshot entry, and `config check`, `run`, `--max-usd`, `deliver` and `plan` say so
  (`price_unverified`: those prices are unverified). After a failed fetch the automatic refresh waits up to 1 h; a
  fetched document with far fewer models than the copy is refused (`catalog_suspicious`) and the copy kept
  (`catalog refresh --accept-smaller` takes it anyway). A configured model still missing from a copy under 1 h old
  is not fetched for again; `config check` and `run` say how long ago the copy was fetched and how to retry.
- `config check` validates the config, shows the catalog's source and age, whether each connection's key is
  available (never the key), and resolves each tier and the reviewer (cross-lab rule). `--test-keys` also sends one short request per
  connection (through a tier that uses it) and reports OK, `KEY REFUSED` (HTTP 401/403) or `UNREACHABLE`. A 401/403
  is never retried; a 429, 5xx or failed connection may be retried on the transport's usual schedule within the 30 s
  limit. At the limit the last answer is reported, or `UNREACHABLE (timeout)` when a retry was still in flight.
- `key set <connection>` asks for the connection's key with hidden input (with stdin redirected it reads one
  line, for scripts), trims it, refuses an empty one (`key_empty`), warns (`key_shape_unexpected`, still stored)
  when it does not look like the lab's keys (Anthropic `sk-ant-`, OpenAI `sk-`) and stores it in Windows Credential Manager as the
  generic credential `Kodemancer/<connection>` (local machine, never roams). `key list` prints each
  connection's target and `set` or `missing`, never a value. `key remove <connection>` deletes it. An unknown
  connection exits 2.

**Config.** JSON, shape in [`docs/config.sample.json`](docs/config.sample.json). Default location:
Windows `%APPDATA%\Kodemancer\config.json`; elsewhere `$XDG_CONFIG_HOME/kodemancer/config.json` or
`~/.config/kodemancer/config.json`. A config inside the target repository is refused. Keys are never in
the file and never in environment variables: they live only in Windows Credential Manager, written by
`kodemancer key set`. A connection needs no `keyRef` (default `credman:Kodemancer/<id>`); `"keyRef": "none"`
marks a keyless local server; an explicit `credman:TARGET` is read as written. An `env:` keyRef is refused
(`key_env_removed`, exit 2) naming the connection and `kodemancer key set <connection>`. Per-project command settings (allowed/denied
commands, "always" decisions) are kept in `<config dir>/projects/<hash>.commands.json`.

**Session log.** One JSONL file per run (one line per model call, response, usage, tool call, tool result,
loop event, notice, permission event and the outcome; secrets redacted, including the exact values of the
keys resolved for the run) under `%LOCALAPPDATA%\Kodemancer\sessions\` or `~/.local/share/kodemancer/sessions/`
(files 0600 on Unix). The path is printed at the end.

**Exit codes.**

| Code | Meaning |
| --- | --- |
| 0 | done (final answer; `eval`: at least one scenario passed and none failed) |
| 1 | unexpected internal error |
| 2 | usage or config error (arguments, config file, missing key, `pricing_unknown`, `lab_unknown`) |
| 3 | step ceiling reached (`steps_exhausted`) |
| 4 | budget cap reached (`budget`) |
| 5 | provider failed or broke the protocol (`provider_error`, `port_error`) |
| 6 | cancelled (Ctrl+C) |
| 7 | stopped by repeated permission denials (`denials`): a human decision is needed |
| 8 | repeated or stalled (loop guard) |
| 9 | `eval`: a scenario failed, or none passed (all skipped for a missing capability) |
| 10 | host setup needed (`host_setup_needed`): the agent asks you to run setup it cannot run (what, why, commands, scope, verify command printed on stdout); run it, then run again |
| 11 | needs you: a delivery task is blocked or waits for a human (`status` lists the options) |

### Delivery commands

```
kodemancer plan <spec> ["<request>"] --repo <path> [--answer <question>=<option>]... [--decide] [--restart] [--plan-review]
                [--autonomy guided|autonomous] [--max-usd N] [--config <file>]
kodemancer approve <spec> --repo <path>
kodemancer deliver <spec> --repo <path> [--autonomy ...] [--mode ...] [--max-usd N] [--final-verification] [--config <file>]
kodemancer status <spec> --repo <path>
kodemancer unblock <spec> <task> --option <id> [--note "<text>"] --repo <path>
kodemancer accept <spec> <task> [--note "<text>"] --repo <path>
kodemancer receipt <spec> <task> --repo <path>
kodemancer report <spec> --repo <path>
kodemancer setup-done <spec> <task> [--repo <path>]
```

- `plan` runs the planner (Deep tier) and writes `.kodemancer/specs/<spec>/`. Questions are printed and the command
  exits 11; answer them on the next `plan` with `--answer` or take the recommendations with `--decide`. A new request while questions are
  pending is not used (`planning_pending`): answer the questions, or start over with `--restart "<request>"`, which
  discards that spec's pending planning and its draft, including your edits (refused on an approved spec,
  `restart_refused_approved`; without a request, `restart_needs_request`; with `--answer` or `--decide`,
  `restart_with_answer`; nothing is discarded when refused). A repository with
  no commits is refused (`repo_no_commits`). With
  `--autonomy autonomous` the plan approves itself when §4.1 allows. `--plan-review` adds one advisory review pass.
- `approve` checks the plan, commits it to `kodemancer/<spec>` and records each task file's hash. Run it again after
  editing a task (`unblock --option revise_task`). On a spec that already has a state, `approve` refreshes every task's
  hash and resumes the tasks parked for an external edit (`external_edit`); the branch keeps the first approved copy.
- `deliver` reconciles the state with Git, then runs the tasks one at a time. Running it again resumes.
  `--max-usd` caps the whole spec. There is no Supervised mode: `--autonomy supervised` runs Guided, with a warning. A delivery an earlier version left waiting for your OK, or with a final fix not yet confirmed, goes on by itself at the next `deliver`.
  `--final-verification` checks the spec's global criteria at the end. On a failure, the run creates and runs one
  final-fix task itself and verifies once more; a second failure completes the spec with the failure reported. A
  proposed fix that was not confirmed (an interrupted run) is confirmed by the next `deliver`, or answered with
  `unblock <spec> <fix task> --option confirm_final_fix|complete_with_failure`.
- `status` shows the stored state and each waiting task's options. `receipt` prints a task's committed receipt;
  `report` lists status, cost (from the spend log), receipts and pending items, all from recorded facts.
- `setup-done` answers a host-setup wait (exit 10): after you run the printed setup, it re-reads the environment,
  runs the verify command and resumes the same attempt; a failed or refused verify exits 10 again (use `unblock`
  with `retry` or `revise_task` if it cannot pass). `deliver` also refreshes the environment after such a wait.
- A command the executor needs approved parks the task (11); add it to `allowed_commands` in the project's command
  settings (`status` prints the file), then `unblock <spec> <task> --option continue`.
- Before running, `deliver` checks that every tier a task can escalate to (and its reviewer) is configured
  (`tier_unbound`, exit 2).
- Per-session logs (JSONL, secrets redacted): `.kodemancer/logs/<spec>/<task>/`. The state and the logs only land under
  `.kodemancer/` once its `.gitignore` exists; whichever command runs first writes it (no ignore file, no log or state).
- `deliver` exit codes: 0 completed, 4 a task waits on a budget cap, 8 stalled on a dependency, 10 a task waits for host
  setup (also after a failed verify), 11 needs you,
  2 not approved, invalid plan, another feature active or the project paused (`project_paused`, also when a pause
  stops a run at its next safe point), 1 a retryable stop (run again).
- `plan` exit codes: 0 planned (and approved in Autonomous), 11 questions or approval needed, 4 budget, 6 cancelled,
  2 refused before any model call (`restart_refused_approved`, `spec_in_delivery`, `restart_needs_request`,
  `restart_with_answer`, `repo_no_commits`, an invalid spec id or a spec folder the planner did not write), 1 an I/O
  error (run again), 5 the planner stopped or its tier could not be bound (`planner_stopped`, `planner_unavailable`).

### Windows quick start with real keys

1. Build: `dotnet build Kodemancer.slnx -c Release` (the CLI is `src\Kodemancer.Cli\bin\Release\net10.0\kodemancer.exe`).
2. Copy `docs\config.sample.json` to `%APPDATA%\Kodemancer\config.json`, keep the connections you have keys
   for and point the tiers at them.
3. Store each key: `kodemancer key set claude` (and so on per connection; `kodemancer key list` shows which are set).
4. `kodemancer config check` until it says `config OK`.
5. `kodemancer run "Add a --verbose flag to the CLI" --repo C:\src\myproject --max-usd 2`
6. Install the tools the scenarios declare (their `tools` blocks; scenarios 005-010 probe for Python 3).
   `eval` names each tool it found or the probes it tried.
7. `kodemancer eval --tier standard` (from the repository root, or pass `--scenarios-dir`), then again with
   the standard tier pointed at a second provider. The stderr header names the tools it resolved; `0 skipped` in the
   summary confirms every scenario ran.
