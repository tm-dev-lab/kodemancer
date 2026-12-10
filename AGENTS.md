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
| `src/Kodemancer.PowerShell` | The PowerShell 7.6 parser: shell text to the core's `ShellPlan` (no runspace). |
| `src/Kodemancer.Shell` | The shell helper exe `run_command` runs per command (Windows; copied to `shell\` next to the app). |
| `tests/` | xUnit tests, one project per source project. |
| `scripts/test.sh` | The only way to run tests (isolated temp dir, cleaned up). |

Windows-only projects (WinUI app, Job Object runner) arrive with the milestones that need them and
build in CI on `windows-latest`.

## Commands

- Build: `dotnet build Kodemancer.slnx`
- Tests: `scripts/test.sh` (all) or `scripts/test.sh --filter "FullyQualifiedName~Providers"`
- Windows test package: `.github/workflows/package.yml` (push to `main`/`pkg/**`, or manual) publishes the self-contained CLI, smoke-tests it and uploads the `kodemancer-win-x64` zip (14 days); guide in `docs/TESTING-WINDOWS.md`.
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
