# Testing Kodemancer on Windows 11

This is the headless CLI only: no UI yet. Nothing is installed system-wide and the build is unsigned, so
Windows SmartScreen may warn on first run ("More info", then "Run anyway"). Use a scratch repository, not
real work.

## 1. Unzip

Unzip `kodemancer-win-x64-<sha>.zip` anywhere (for example `C:\tools`). It holds a `kodemancer` folder with
`kodemancer.exe`, the `shell\` helper (keep it next to the exe), `config.sample.json` and `evals\`.

These steps use PowerShell (the default Windows 11 terminal). Open it in the `kodemancer` folder and write
`.\kodemancer.exe` wherever this guide writes `kodemancer` (unless the folder is on your PATH).

```
.\kodemancer.exe --help
.\kodemancer.exe --version
```

## 2. Config

Every command except `--help` and `--version` reads the config first, so create it before setting keys:

```
New-Item -ItemType Directory -Force "$env:APPDATA\Kodemancer"
Copy-Item .\config.sample.json "$env:APPDATA\Kodemancer\config.json"
notepad "$env:APPDATA\Kodemancer\config.json"
```

In the file:

- Keep in `connections` only the providers you have a key for (plus `local` if you use it). The sample has
  `claude`, `openai`, `gemini`, `deepseek` and `local` (keyless).
- Point each tier in `tiers` (`deep`, `standard`, `fast`) at a connection you kept and a model that provider
  offers.
- With only one provider, also set
  `"review": { "tier": "deep", "requireDifferentLab": false, "fallbacks": [] }`. Otherwise `config check`
  reports the reviewer as an error (it wants a different lab). `run` does not use the reviewer.

A config inside the target repository is refused.

## 3. Provider key

Keys live only in Windows Credential Manager (generic credential `Kodemancer/<connection>`), never in a file
or an environment variable.

```
kodemancer key set claude
kodemancer key list
```

`key set` asks for the key with hidden input. `key list` shows set or missing per connection, never values.
Set a key for every keyed connection left in the config. Then check everything:

```
kodemancer config check
```

It prints the model catalog's source and age (`models.dev ..., fetched <date>` or `embedded snapshot`), each connection
(key available or missing), each tier and the reviewer; a model with no price found gets the line
`price_unknown: No price found for <model> on <connection>; spend shows as $0`. Exit 0 means config OK;
exit 2 means a problem (for example a missing key, or a reviewer that needs a second lab).
`kodemancer config check --test-keys` also makes one short (paid, tiny) request per connection and reports OK,
`KEY REFUSED` (the provider answered 401/403) or `UNREACHABLE`, so a wrong key shows before the first run. A refused
key is never retried; a 429, 5xx or failed connection may be retried on the usual schedule within the 30 s limit.

## 4. First run

Use a scratch git repository you do not mind changing.

```
kodemancer run "add a README line describing this repo" --repo C:\path\to\a\scratch\repo --max-usd 0.50 --max-steps 20
```

Options of `run`: `--repo <path>` (required), `--tier deep|standard|fast` (default standard),
`--mode ask|allowlist|full-auto`, `--max-usd <amount>` (cost cap), `--max-steps <n>`, `--config <file>`, and
`--proof "<command>"` (repeatable): a proof command the run may execute without a prompt, for example:

```
kodemancer run "fix the failing test" --repo C:\path\to\a\scratch\repo --max-usd 0.50 --proof "dotnet test"
```

Progress goes to stderr, the final answer to stdout. Ctrl+C stops the run (exit 6).

### Approval prompts

When the agent wants a command that is not already allowed, the console asks. Type the key and press Enter:

| Key | Meaning |
| --- | --- |
| `o` (also `y`, `once`, `yes`) | allow this one time |
| `r` (also `run`) | allow for the rest of this run (not offered for once-only requests) |
| `a` (also `always`) | allow always for this project, saved (only when `[a] always` is shown) |
| `d`, Enter, or anything else | deny |

Changes to protected files are once-only (`o` or `d`). If input is redirected (not a terminal), every
request is denied.

### Exit codes

0 done, 1 internal error, 2 usage or config error, 3 step ceiling, 4 budget cap reached, 5 provider failed,
6 cancelled, 7 repeated permission denials, 8 stalled loop, 9 eval failed, 10 host setup needed.
`kodemancer --help` prints the same table.

## 5. Eval (optional)

Runs the scenarios in `evals\` (found next to the exe) with the real loop against the configured model. It
spends real money on your key. A scenario whose needed tool is missing is skipped.

```
kodemancer eval --tier standard
kodemancer eval --tier standard --scenario 001
```

Other options: `--scenarios-dir <dir>`, `--max-steps <n>`, `--config <file>`, `--loop-off <extra>` (repeatable).
`eval` has no cost cap, so try one scenario first. Exit 0 needs at least one pass and no failures.

`kodemancer models [--provider <id>]` lists the model catalog (limits and prices).

`kodemancer catalog refresh` fetches the catalog from models.dev now (one GET, no keys) and prints its source, date
and model count; the copy is kept at `%LOCALAPPDATA%\Kodemancer\catalog.json`. Without it, the copy is refreshed
before a run once it is older than 24 h. Offline, the old copy (or the built-in snapshot) is used and a warning says so.

## 6. Logs

Each run writes one JSONL session log (secrets redacted) under `%LOCALAPPDATA%\Kodemancer\sessions\`. The path
is printed at the end of the run. Per-project command settings ("always" decisions) are kept under
`%APPDATA%\Kodemancer\projects\`.

## Known limits

- Headless CLI only; there is no UI yet.
- Windows only (x64).
- Prices and limits come from models.dev (refreshed daily; after a failed refresh the next automatic try waits up to
  1 h, `kodemancer catalog refresh` tries at once). The hand-written, unverified snapshot is used when models.dev was
  never reached (`config check` and `models` warn about it) and, even with a fresh copy, for a configured model
  models.dev no longer lists (a retired id such as `claude-sonnet-4-5`): `config check`, `run`, `deliver`, `plan` and
  `--max-usd` then say `price_unverified` for that model. Treat `--max-usd` as approximate and watch your provider's own usage page.
- Unsigned, self-contained build (about 350 MB unzipped).

## Remove everything

1. `kodemancer key remove <connection>` for each key you set (before deleting the folder).
2. Delete the unzipped folder.
3. Delete `%APPDATA%\Kodemancer` (config and project settings) and `%LOCALAPPDATA%\Kodemancer` (session logs).
