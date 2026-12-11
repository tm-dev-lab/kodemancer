# Kodemancer: agent map

Kodemancer is a native Windows app (C#, .NET 10, WinUI 3) that runs provider-agnostic coding
agents and integrates only work that is proven: tests run by the app, independent review,
a receipt per task. Read `BLUEPRINT.md` for the what and why.

## Where things are

| Path | What |
| --- | --- |
| `BLUEPRINT.md` | Master spec: thesis, decisions, scope, milestones. |
| `docs/rulebook/` | Hard-won rules distilled from the previous product. Read the chapter for the area you touch. |
| `docs/plans/` | Living plan per milestone: tasks, progress, decision log, surprises. |
| `src/Kodemancer.Core` | Cross-platform core: providers, agent loop, tools, flow. No Windows APIs. |
| `src/Kodemancer.Hosting` | What the CLI and the app share, console-free: config load and atomic save, key store (`ICredentialStore`, `WindowsCredentialStore`), `ModelBinder`, backend services, delivery services (`plan`, `approve`, `deliver`, `unblock`/`accept`, `setup-done`) returning results. |
| `src/Kodemancer.Presentation` | What the app shows, as data, no WinUI (builds and tests on Linux): the Board projection (`ProjectSnapshotReader`, `BoardMapping` status and phase to columns, lane, queue, ideas, needs-you) and the live feed (`IFileWatch`, `BoardFeed` debounced reload); the in-process delivery host (`ProjectSession`: the Hosting runner on a background task, events and approvals marshalled through `IUiDispatcher`, the project lock shared with the CLI, close at a safe point). Codes and numbers only; display words are the app's. |
| `src/Kodemancer.Testing` | Test support shared by test projects: fake model backend, eval harness, `FixtureRepo` (temp Git repositories built from data layers, optionally checked out), `ManualTimeProvider`. |
| `tests/fixtures/app/` | Data layers for `FixtureRepo`: the mockups' project ("invoicer") and the states of frames 2 and 5. |
| `src/Kodemancer.Cli` | Headless CLI: a thin shell over Hosting and the core (parses, prints, maps exit codes). |
| `src/Kodemancer.App` | The WinUI 3 desktop app (Windows only; XAML views, platform glue, keyboard and access keys). It holds no rules: words come from Presentation, behaviour from Hosting. Not in `Kodemancer.slnx`. |
| `src/Kodemancer.PowerShell` | The PowerShell 7.6 parser: shell text to the core's `ShellPlan` (no runspace). |
| `src/Kodemancer.Shell` | The shell helper exe `run_command` runs per command (Windows; copied to `shell\` next to the app). |
| `tests/Kodemancer.*.Tests` | xUnit tests, one project per source project: `Core.Tests`, `Hosting.Tests`, `Presentation.Tests`, `Cli.Tests`, `PowerShell.Tests`, `Shell.Tests`, `Testing.Tests`. |
| `tests/Kodemancer.EvalHost` | Small host the CLI tests run as a child process (the CLI exit evals: `deliver` killed and resumed, M2-14). |
| `tests/Kodemancer.App.UiTests` | Windows-only UI tests of the real app (FlaUI, UI Automation): scenes with screenshots, a Tab walk per screen, real keypresses, plus the `a11y-passes.ps1`, `display-mode.ps1` and `smoke-app.ps1` scripts. |
| `tests/Kodemancer.AdminTerminal.Spike` | Windows-only spike tests for the administrator-terminal hand-off (M3-01b); built and run by the `admin-terminal` job. |
| `Kodemancer.slnx` | Cross-platform solution: Core, Hosting, Presentation, Cli, PowerShell, Shell, Testing and their tests (builds on Linux and Windows). |
| `Kodemancer.Windows.slnx` | Windows-only solution (build with `-p:Platform=x64` or `ARM64`): the app, the UI tests and every project they reference. Guarded by `SolutionClosureTests`. |
| `.github/workflows/` | CI, see "CI jobs" below. |
| `scripts/test.sh` | The only way to run tests (isolated temp dir, cleaned up). |

The WinUI app and its UI tests build and run only on `windows-latest` (the XAML compiler does not run on Linux).

## CI jobs (`.github/workflows/`)

| Workflow | Runs on | What it covers |
| --- | --- | --- |
| `ci.yml` | push to `main` and `ci/**`, pull requests; Ubuntu and Windows | Release build of `Kodemancer.slnx`, then `scripts/test.sh` (all cross-platform tests); size report on Linux. |
| `app.yml` (jobs `app`, `admin-terminal`) | Windows; push to `main` and `ci/M3-*`, or manual | `app`: builds `Kodemancer.Windows.slnx` for x64 (ARM64 non-blocking), runs the UI tests (scenes, screenshots, Tab walk) and the accessibility passes (text size, reduced motion, high contrast; non-blocking). `admin-terminal`: the M3-01b spike tests. |
| `package.yml` | Windows; push to `main` and `pkg/**`, or manual | Publishes the self-contained CLI (`cli\`) and app (`app\`), smoke-tests both (the app starts, shows its shell, closes), uploads the `kodemancer-win-x64` zip. |
| `prune-ci-branches.yml` | push to `main`, or manual | Deletes `ci/<task>`, `wip/<task>` and `pkg/<task>` branches once the task's `feat(...)` commit is on `main`. |

## Commands

- Build: `dotnet build Kodemancer.slnx` (cross-platform); on Windows the app: `dotnet build Kodemancer.Windows.slnx -p:Platform=x64`
- Tests: `scripts/test.sh` (all) or `scripts/test.sh --filter "FullyQualifiedName~Providers"`
- Windows test package: `.github/workflows/package.yml` (push to `main`/`pkg/**`, or manual) publishes the self-contained CLI (`cli\`) and app (`app\`), smoke-tests them and uploads the `kodemancer-win-x64` zip (14 days); guide in `docs/TESTING-WINDOWS.md`.
- Size report: `scripts/loc.sh` (raw and code lines per `src/` project; `--tests` adds `tests/`).
- Never call `dotnet test` directly: tests create temp folders and the script cleans them.

## Conventions

- C# latest, nullable enabled, warnings as errors. File-scoped namespaces.
- No exceptions for expected control flow; return results. Never swallow exceptions silently.
- Tests live next to the behavior they prove (same folder structure under `tests/`).
  Name them `Method_Condition_Expected`. Use fakes for providers; never call a real model in tests.
- No secrets in code or tests. Build keys at runtime in tests (`"sk-" + "test"`).
- Every rule taken from the rulebook is cited in a comment or test name by its id (e.g. `PRV-012`).
- Keep files under ~400 lines; split by responsibility, not by layer.
- English everywhere: code, comments, docs, UI text.
