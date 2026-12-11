# Testing Kodemancer on Windows 11

This covers the headless CLI (sections 1 to 6) and the desktop app (sections 7 to 10). Nothing is installed system-wide and the build is unsigned, so
Windows SmartScreen may warn on first run ("More info", then "Run anyway"). Use a scratch repository, not
real work.

## 1. Unzip

Unzip `kodemancer-win-x64-<sha>.zip` anywhere (for example `C:\tools`). It holds a `kodemancer` folder with
`README.txt`, `Open Kodemancer.cmd`, the `app\` folder (the desktop app: open `app\Kodemancer.App.exe`, see section 8),
the `cli\` folder (`kodemancer.exe` and its `shell\` helper, keep them together), `config.sample.json` and `evals\`.
Double-clicking `cli\kodemancer.exe` only flashes a terminal: the CLI is for a terminal.

These steps use PowerShell (the default Windows 11 terminal). Open it in the `kodemancer` folder and write
`.\cli\kodemancer.exe` wherever this guide writes `kodemancer` (unless the `cli` folder is on your PATH, section 9).

```
.\cli\kodemancer.exe --help
.\cli\kodemancer.exe --version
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

Runs the scenarios in `evals\` (found in the `evals\` folder at the top of the unzipped folder, above `cli\`) with the real loop against the configured model. It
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

## 7. Owner hand check: the administrator terminal (app, M3-11)

CI cannot answer Windows' administrator prompt (UAC), so this is checked by hand once on Windows 11, with the app built
from `main` and a project where a task waits for a host setup (`kodemancer deliver` ended with exit 10, or the
`invoicer-host-setup` fixture from `tests/fixtures/app/`).

1. Open the project in the app. Needs you lists "A step on your computer needs you"; its panel and the stopped feature's
   row both offer "Set up your computer", which opens the step's page: the commands, each with its own Copy, and
   "How to do it".
2. Press "Open administrator terminal". Windows asks; answer **No**. Nothing opens and the app says nothing (a quiet
   no-op).
3. Press it again and answer **Yes**. A window titled "Administrator: Windows PowerShell" (5.1, not `pwsh`) shows one
   guidance line ("… Nothing has run. Copy one command in Kodemancer, paste it here with Ctrl+V …") and an empty
   prompt. Nothing ran, and nothing is typed at the prompt.
4. In the app press Copy on one command, then Ctrl+V in that window: the exact text appears at the prompt without
   running (quotes and line breaks kept). Press Enter to run it only if you mean to.
5. Paste a two-line text with a right-click instead: record whether a line runs before Enter (the reason the page warns
   to paste with Ctrl+V).
6. Back in the app press "Setup done": a passing check marks every command Done and the task goes on where it stopped
   (nothing counted); a failing one shows "Not done yet" and what the check printed.
7. Task Manager (Details, "Elevated" column): `Kodemancer.App.exe` is **No** the whole time; only `powershell.exe` is Yes.

Record the results in `docs/plans/M3-app.md` (M3-11 Progress).

## 8. The desktop app

The same zip holds the app in the `app\` folder, unpackaged and self-contained (no installer, nothing to install, no
.NET needed).

1. Download the `kodemancer-win-x64` artifact from the `package` run on GitHub (Actions, then the run, then Artifacts)
   and unzip the `kodemancer-win-x64-<sha>.zip` inside it. Unzip with right-click, "Extract All", or
   `Expand-Archive`.
2. Open `kodemancer\app\` and double-click `Kodemancer.App.exe` (or double-click `Open Kodemancer.cmd` at the top). To open a project directly, run it from PowerShell
   with the folder: `.\app\Kodemancer.App.exe C:\path\to\a\scratch\repo`.
3. The build is not signed, so on first run Windows SmartScreen may say "Windows protected your PC". That is the
   build having no publisher signature, not a sign of a problem. Choose "More info", then "Run anyway". If you
   downloaded the zip in a browser, you can right-click the zip, "Properties", tick "Unblock" and Apply before
   unzipping, which avoids the warning for every file.
4. The app keeps its keys in Windows Credential Manager and its settings under `%APPDATA%\Kodemancer`, the same places
   the CLI uses (section 3), and its own data (window state, crash report) under `%LOCALAPPDATA%\Kodemancer\app`.

## 9. Put `kodemancer` on your PATH (current user only)

Some app screens show commands such as `kodemancer deliver` that you paste into a terminal; they assume `kodemancer` is
on your PATH. This changes only your user's PATH, not the whole PC, and needs no administrator rights. Run in
PowerShell, with the unzipped `kodemancer` folder in place. The folder to add is its `cli` subfolder, the one that holds
`kodemancer.exe` (replace the example path):

```
$dir = 'C:\tools\kodemancer\cli'
$path = "$([Environment]::GetEnvironmentVariable('Path', 'User'))"
if (($path -split ';') -notcontains $dir) {
    [Environment]::SetEnvironmentVariable('Path', ($path.TrimEnd(';') + ';' + $dir), 'User')
}
```

The quotes make an empty string when your user has no PATH yet. This writes the user PATH as a plain string
(REG_SZ), so entries such as `%USERPROFILE%\bin` in it are no longer expanded; if you rely on one, write it out in full.

Close all terminal windows, then open one (open windows keep their old PATH), then check: `kodemancer --version`. If you move the folder,
undo and redo this with the new path.

To undo it:

```
$dir = 'C:\tools\kodemancer\cli'
$path = "$([Environment]::GetEnvironmentVariable('Path', 'User'))"
$kept = ($path -split ';' | Where-Object { $_ -and $_ -ne $dir }) -join ';'
[Environment]::SetEnvironmentVariable('Path', $kept, 'User')
```

To see what your user PATH holds before or after: `[Environment]::GetEnvironmentVariable('Path', 'User') -split ';'`.

## 10. Owner hand check: the app

CI proves that the app starts, shows its shell and closes (the `package` job) and runs the scripted screens (the `app`
job). These need a person, once, on Windows 11 with the app from `main`:

- **Mica:** the window's background shows a soft tint of your wallpaper, in Dark and in Light (Settings, Theme). With
  Windows' "Transparency effects" off, the window falls back to a plain solid background and stays readable.
- **150% and 200% scale:** in Windows Settings, System, Display, set Scale to 150%, then 200% (sign out and in if
  Windows asks). At each: text is sharp, nothing is cut off or overlaps, the Board, Conversation, Settings and the
  Needs you panel fit at the smallest window size, and clicking lands on what you aim at.
- **Narrator:** press Win+Ctrl+Enter. Tab through the title bar, the sidebar and each screen: every control is read with
  a sensible name and role; the cost chip and "Needs you" count are read; a new approval or a finished task is
  announced without moving focus.
- **High contrast:** Settings, Accessibility, Contrast themes, "Night sky" and "Desert". Every screen stays readable:
  text, borders, focus rings and selected states are visible, and no information relies on colour alone.
- **Administrator terminal and UAC:** follow section 7 (not repeated here).
- **Close while running:** start a feature so a task is running, then close the window with the X and with Alt+F4. The
  app asks first. "Keep working" (the default) changes nothing and the run goes on. "Close when safe" shows "Finishing
  the current step" and the window closes by itself once the run stopped at a safe point; no `Kodemancer.App.exe` is
  left in Task Manager. Reopen the project: the board shows where it stopped.
- **Git name and email (first start):** on a PC whose Git has no name or email, start a feature (or press Continue).
  The form "Add your name and email" appears with "Your name", "Your email" and Save; the footer says "Saved on this
  computer only." Check that nothing is written before you press Save (Cancel leaves Git untouched: run
  `git config --global user.name` in a terminal, it stays empty), a name with `<` or an email without `@` shows a plain
  message, and after Save the bar says "Saved." and the work is signed with that name.
- **A held feature, "Plan the fix":** use a feature whose final check cannot be proven. The feature stays on hold, your
  base branch does not move, and the page says why in plain words. Press "Plan the fix": the conversation opens with
  the unmet goals, the AI proposes a fix, and "Approve fix" builds it; the final check runs again and a proven feature
  is delivered. No Git command is shown anywhere.
- **The same file (the question):** while a feature runs, change in your editor a file the AI is also changing, and
  save. At delivery the card reads "You changed <file> while I was working, and I changed it too." with "Join both",
  "Keep mine" and "Keep the AI's" ("See the differences" behind it); this is asked in Guided and in Autonomous. After
  your choice the version not kept shows a backup with "Restore": press it and check the file is back. A file only
  you changed is left alone.
- **Keyboard:** Tab on the Board visits the cards column by column; arrows, Home and End move between cards; F6 and
  Shift+F6 move between title bar, navigation and page; Alt shows the access keys (Alt, A Allow; Alt, D Don't allow;
  Alt, N New feature; Alt, S Settings) and they do nothing while a dialog is open; Esc closes an open form or dialog and
  puts focus back where it was. The full list is in `docs/design/keymap.md`.
- **Text size and motion:** Windows Settings, Accessibility, Text size at 150%, then 200% (every screen stays
  readable and nothing is cut off). Turn "Animation effects" off in Windows, or "Reduce motion" on in the app's
  Settings: fades replace movement.

Write what you see (and the Windows version, scale and monitor) in `docs/plans/M3-app.md` under M3-17.

## Known limits

- The app is a test build: no installer, no auto-update, x64 only (arm64 is built in CI but never run).
- Windows only (x64).
- Prices and limits come from models.dev (refreshed daily; after a failed refresh the next automatic try waits up to
  1 h, `kodemancer catalog refresh` tries at once). The hand-written, unverified snapshot is used when models.dev was
  never reached (`config check` and `models` warn about it) and, even with a fresh copy, for a configured model
  models.dev no longer lists (a retired id such as `claude-sonnet-4-5`): `config check`, `run`, `deliver`, `plan` and
  `--max-usd` then say `price_unverified` for that model. The cap is only as exact as that price, so for such a model watch your provider's own usage page. `--max-usd` is optional: with none, `run` and `plan` have no cost cap, and `deliver` is capped only by a spending limit set in the app (Settings, or the Autonomous consent). The cap is enforced, but only as exact as the model's price.
- Unsigned, self-contained build (the CLI plus the app, several hundred MB unzipped; the job summary of the `package` run shows the zip size).

## Remove everything

1. `kodemancer key remove <connection>` for each key you set (before deleting the folder).
2. Undo the PATH change if you made it (section 9), then delete the unzipped folder.
3. Delete `%APPDATA%\Kodemancer` (config and project settings) and `%LOCALAPPDATA%\Kodemancer` (session logs and the app's data).
