# M3: App

Living plan (ExecPlan style). Update Progress, Decision Log and Surprises as work happens.

## Purpose

Put the M2 delivery engine behind a native Windows 11 app: WinUI 3, Fluent, Mica, no web. The
four screens of BLUEPRINT §7 (Conversation/Plan, Board, Review, Settings) plus the three
approved surfaces that hang off them (Host setup, Final verification, Delivery to main), the
approvals and escalations of §4.1 inline under the feature's lane with a "Needs you" count, and
live cost. The app is the product; the CLI stays as the headless twin over the same host code.

Exit criterion (BLUEPRINT §8): WinUI 3 app with the four screens, approvals and live cost. CI
proves it with the keyed fake backend: a scripted delivery of a queued pair of features driven
through the app's view models on Linux and Windows (M3-18), and the real app built, launched,
driven and screenshotted on `windows-latest` for every screen in dark and light (M3-05 harness).
The owner runs it once on Windows 11 with real models (M3-20).

Design source: the approved Design artifact "Kodemancer v1 app mockups"
(https://claude.ai/artifact/G8PbADUo3hgJDmhy8Hpk5o), eight 1440 x 900 frames: 1 Conversation and
plan, 2 Board (dark), 3 Review (Guided, read-only), 4 Settings, 5 Board (light, blocked state),
6 Host setup request, 7 Final verification, 8 Delivery to main. Brand: `docs/brand/identity/`
(`tokens.json`, `guide.md` §4 colour and Mica, §5 type, §6 icons, §7 motion). Principle 7 holds
throughout: no UI is built without an approved mockup; anything the eight frames do not draw is
mocked up and approved first (M3-00a, M3-00b). A deviation from a frame goes back to
the owner before it ships.

Starting point (2026-12-10): M2 exit path done; open in M2: M2-29 (one feature at a time per
project; the app's queue needs its project lock), M2-30 (final fix runs by itself in Guided; frame
7 draws that behaviour) and M2-21 (owner real-model run; not a dependency). No WinUI project, no
view-model project and no Windows-only solution exist. Host wiring the app needs (config,
`ICredentialStore`/`WindowsCredentialStore`, `ModelBinder`, backend services, delivery composition)
lives in `src/Kodemancer.Cli`. The delivery runner has no progress/event seam; nothing persists a
Testing phase or an Idea; `ApprovalBroker` already publishes `PermissionRequested`/`Resolved` events
the app can consume. Shipped code before M3: about 40.2k raw / 31.0k code lines (`scripts/loc.sh`).

Not in M3: packaging (MSIX, signing, auto-update, installer: M4; M3 keeps the zip test package),
tray or background running with the window closed, multiple projects running at once, syntax
highlighting, an embedded terminal, localization, any WebView.

### Architecture

Three layers, so almost everything is built and tested on Linux:

| Project | Target | What |
| --- | --- | --- |
| `src/Kodemancer.Hosting` (new) | `net10.0` | What the CLI and the app share: config load/save, key store (`ICredentialStore`, `WindowsCredentialStore` P/Invoke compiles everywhere and runs on Windows), model binding, backend services, delivery services (plan, approve, deliver, unblock, setup-done, accept) returning results. Extracted from `Kodemancer.Cli` (M3-02). |
| `src/Kodemancer.Presentation` (new) | `net10.0`, no WinUI reference | View models (CommunityToolkit.Mvvm, MIT, source generators run on Linux), projections of `.kodemancer` state to screens, the in-process `ProjectSession`, queue, live spend, diff model, formatting, the motion and keyboard catalogs as data. `IUiDispatcher`, `IClipboard`, `ILauncher`, `IFileWatch` seams so tests need no UI thread. |
| `src/Kodemancer.App` (new) | `net10.0-windows10.0.26100.0`, WinUI 3, unpackaged (`WindowsPackageType=None`, `WindowsAppSDKSelfContained=true`), x64 and arm64 | Thin: XAML views and controls, theme resources generated from `tokens.json`, Mica, Composition and connected animations, the admin-terminal launcher, `Program`/`App`. No business logic: a rule in a code-behind is a review finding. |
| `tests/Kodemancer.Hosting.Tests`, `tests/Kodemancer.Presentation.Tests` (new) | `net10.0` | Linux and Windows, through `scripts/test.sh`. |
| `tests/Kodemancer.App.UiTests` (new) | `net10.0-windows` | FlaUI (UIA3) tests and the screenshot run; Windows CI only. |

Solution layout: `Kodemancer.slnx` keeps every cross-platform project (adds Hosting, Presentation
and their tests), so `dotnet build Kodemancer.slnx` and `scripts/test.sh` stay green on Linux.
A second solution, `Kodemancer.Windows.slnx`, adds `Kodemancer.App` and `Kodemancer.App.UiTests`;
the WinUI XAML compiler does not run on Linux. `ci.yml` gains an `app` job on `windows-latest` that
builds `Kodemancer.Windows.slnx`, runs the UI tests through `scripts/test.sh` (which gains an
optional solution argument) and uploads screenshots. The existing `test` matrix is unchanged.

The app hosts the delivery runner in-process (Decision Log): one `ProjectSession` per open project,
on a background task, cancellable; a crash or a closed window is recovered by the M2 reconciler on
the next open. The app never runs elevated.

### Premium bar: definition of done for every screen task

The owner's quality bar (M2 Decision Log, 2026-12-10) is acceptance criteria, not polish. A screen
task is done only when all of these hold, each checked by the reviewer against the task's evidence:

1. **Faithful to the approved frame**: layout, spacing, type and colour from the brand tokens;
   words exactly as drawn (BLUEPRINT vocabulary: Feature, Task, Proof, Done when, Delivered).
   Screenshot-versus-mockup review (step 9) passes.
2. **Motion spec** of the task implemented, from brand guide §7 and Fluent: Appear 180 ms
   (opacity 0 → 1, 6 px rise, Fluent decelerate `cubic-bezier(0.1, 0.9, 0.2, 1.0)`); Confirm 240 ms
   with a 40 ms stagger, muted → success; Proof moment 320 ms (one hairline sweep brand → success,
   badge locks, SHA settles, no scramble); Deliver 200 ms; exits use Fluent accelerate
   `cubic-bezier(0.7, 0.0, 1.0, 0.5)`; no overshoot, no bounce, no scale pop-ins. Composition
   implicit animations for moves, `ConnectedAnimationService` for navigations that keep an object
   (card → Review), Fluent page transitions elsewhere. Animations run on the composition thread.
   With `UISettings.AnimationsEnabled == false` every translation and sweep becomes a 100 ms
   opacity cross-fade (tested in Presentation through the motion catalog, verified on Win CI).
3. **States**: empty, loading, error and success for the screen and for each live region, each
   from an approved mockup (M3-00a, M3-00b). Errors show the coded error's text and one next action, never a
   stack trace; loading never blocks the shell.
4. **Keyboard**: every action reachable by keyboard in a logical tab order; the keymap of M3-00a
   (screen accelerators, access keys, Esc closes panels, Enter confirms the primary action);
   visible focus.
5. **Accessibility**: every interactive or status element has an `AutomationProperties.Name`
   (what Narrator reads); live regions (`LiveSetting`) for spend and the running line (polite) and
   new Needs-you items (assertive); headings marked; colour never the only signal (badges carry
   words); Windows high-contrast themes use system colours. The UIA test asserts names and order.
6. **High DPI and sizes**: correct at 100, 125, 150 and 200% scale and from the minimum window size
   (set in M3-00a) to 2560 px wide; text never clips; icons from vector or per-scale assets. CI
   renders the screen at three window sizes; the owner checks 150% and 200% on hardware (M3-20).
7. **Light and dark**: both themes, from the same tokens, both fully supported; dark by default,
   with an override in Settings (Dark, Light, System; owner Q2).
8. **Mica**: Mica Alt on the window shell tinted toward `background`, opaque `surface` panels for
   code, diff and proof, Acrylic only for flyouts and menus (guide §4); a solid `background`
   fallback when `MicaController.IsSupported()` is false or transparency is off (Windows 10, remote
   sessions, battery saver).
9. **Screenshot review**: the Win CI run of the task branch uploads the screen's captures (dark,
   light, each state, three sizes). The orchestrator downloads them (`gh run download`), puts each
   next to its reference PNG from `docs/design/mockups/` in a side-by-side sheet, and the reviewer
   judges the pair against items 1-8; differences are findings, or go to the owner as deviations.
   The reviewer agent checks every screen task; the owner signs off the slice (M3-06), the
   finished screens in batches, and the exit (M3-20) (owner Q6).

## Tasks

Tier (of the task in this plan, i.e. which Claude Code agent builds it): `mechanical` →
executor-mechanical, `normal` → executor, `complex` → executor-complex. Design tasks are run by
the orchestrator as mockups for owner approval. Order is dispatch order. "Win CI" = verified on
`ci/<id>` before review. Estimates are code lines, already multiplied by 1.5 (estimates ran about
1.5x low in M2); a task that exceeds its estimate by 30% stops for a decision.

### Exit path

- [ ] **M3-00a** Reference images and slice mockups (design, owner approval; no code). Export the
  eight approved frames to `docs/design/mockups/<n>-<name>.png` at 1440 x 900 (the reference
  images for every screenshot review) and draw what the vertical slice needs that the frames do
  not: first run and Open project (folder picker, recent projects, a folder without
  `.kodemancer`, not a Git repository); the shell's and the Board's empty, loading and error
  states; non-delivered task cards in every column (Building, Testing, Reviewing, Changes
  requested, Needs you, Blocked); the minimum window size and the compact layout; the shell and
  Board motion storyboard (states, durations, easings from guide §7); the keymap. Gates M3-05 and
  M3-06 only. Tier design (orchestrator). Deps none.
- [ ] **M3-00b** Remaining gap mockups (design, owner approval; no code), each gating only the task
  named: the Needs you page and the budget, scope, question and weakened-checks panels (M3-10);
  Edit the task and Retry with a note (M3-10, M3-11); a host-setup request with several commands
  (M3-11); the final report (M3-13); New feature and Ideas, the planner's thinking and error
  states (M3-14); Add connection, Test results, the allowlist editor, key errors (M3-15); the
  close-while-running dialog (M3-07); empty, loading and error variants and the motion storyboard
  of frames 1, 3, 4, 6, 7 and 8. Runs in parallel with the slice. Tier design (orchestrator).
  Deps M3-00a.
- [ ] **M3-01** WinUI 3 CI spike (throwaway, `ci/M3-01`, Win CI). Prove on `windows-latest`,
  numbers in the Decision Log, stop and ask on failure: (a) an unpackaged, self-contained WinUI 3
  app on .NET 10 with the current stable Windows App SDK (1.8.x or 2.x; record which) builds with
  `dotnet build`/`publish` for x64 and arm64, no Visual Studio, no MSIX; (b) it launches on the
  runner and FlaUI (UIA3) finds it, clicks, types, reads `AutomationProperties.Name`; (c) screen
  resolution of the runner's desktop (expected 1024 x 768) and whether it can be raised; (d)
  screenshot paths compared at 1440 x 900: FlaUI window capture, `winapp ui screenshot`, and an
  in-app `RenderTargetBitmap` of the root (renders the XAML tree at layout size, independent of the
  screen, but without the Mica backdrop and system chrome); (e) `MicaController.IsSupported()` and
  whether Mica renders there; (f) a Composition implicit animation and a connected animation run
  without errors; (g) publish size and cold start. Picks the capture path for M3-05. Tier complex,
  Win CI. Deps none. Est. 300 (throwaway).
- [ ] **M3-01b** Administrator-terminal spike (throwaway, `ci/M3-01b`, Win CI, then an owner hand
  check). Prove that an elevated Windows PowerShell 5.1 (`powershell.exe`, owner Q5) can open with a Kodemancer-written
  bootstrap that puts the model-written command(s) at the prompt as typed text without running
  them (for example `-NoExit -EncodedCommand` registering a one-shot `PowerShell.OnIdle` action
  that calls PSReadLine `Insert`). The command travels as inert data (Base64 inside the bootstrap,
  never spliced into code), proven with quotes, newlines, `;`, `$()`, backticks and non-ASCII;
  several commands land as the M3-00b mockup shows; when PSReadLine is missing or the console is
  not interactive, the command is printed with guidance and never run. CI runs the bootstrap
  non-elevated (the runner cannot answer UAC) and reads the prompt buffer; the owner runs it once
  through UAC on Windows 11. Stop and ask if the prompt cannot be filled reliably. Tier complex,
  Win CI. Deps none. Est. 150 (throwaway).
- [ ] **M3-02** `Kodemancer.Hosting`: move from the CLI the config model and its atomic save
  (unknown fields kept), `ICredentialStore`/`WindowsCredentialStore` (`Kodemancer/<connection>`,
  `CRED_PERSIST_LOCAL_MACHINE`; M1-19), `ModelBinder`, backend services, and the delivery
  composition behind `deliver`/`approve`/`plan`/`unblock`/`setup-done`/`accept` as services
  returning results (no console). The CLI becomes a thin shell over them; behaviour and exit codes
  unchanged, CLI tests green, tests for the moved code move to `Kodemancer.Hosting.Tests`. Tier
  normal. Deps none. Est. 450 (mostly moved, about 150 new).
- [ ] **M3-03** Runner events and persisted phase (Core, Linux): an `IDeliveryEvents` seam on
  `DeliveryRunner`, reconcile, planner and final verification (task phase changed, attempt started,
  proof entry started/finished, review started/verdict, integrated, needs-you raised/cleared,
  spec status changed, spend appended); `TaskState.Phase` (`executing`, `proving`, `reviewing`,
  `integrating`) written at each transition so a reopened app draws the Testing column without
  live events; old state files load without it; spend totals per model (`SpendSummary.PerModel`)
  for the lane's tokens per model. No behaviour change to the gates. Tier complex. Deps none.
  Est. 350.
- [ ] **M3-04** Board projection (Presentation, Linux): `ProjectSnapshot` read from spec and task
  files, `state/<spec>.json`, `spend.jsonl` and Git (DONE from the integration commit, never from
  the file; principle 3); the mapping from task status and phase to the BLUEPRINT columns (Todo →
  Ready; executing or changes requested → Building; proving → Testing; reviewing, approved,
  integrating → Reviewing; DONE → Delivered; Needs you and Blocked keep their column with a badge),
  as a tested table; the lane (progress "n of m delivered", running line, spend against cap,
  tokens per model), the queue and ideas lists; `IFileWatch` with debounce and reload; a corrupt
  or half-written file shows the coded error state, never a crash. Fixtures: a generic repo
  builder in `Kodemancer.Testing` (names no tool or language; M1-14) fed by data files under
  `tests/fixtures/app/` with the mockups' content ("invoicer", 011, 012, 013, their proof lines as
  plain strings). Tier complex. Deps M3-03. Est. 650.
- [ ] **M3-05** App shell and UI-test harness (Win CI): `Kodemancer.App` and
  `Kodemancer.Windows.slnx`, the `app` CI job; custom title bar (project, branch, feature status
  chip, spend chip as drawn); `NavigationView` (Conversation, Board, Review, Needs you with count,
  Settings); theme resources generated from `tokens.json` by a Linux-tested generator (fails on a
  missing token); Segoe UI Variable for chrome, JetBrains Mono and Space Grotesk embedded (OFL,
  notices recorded for M4); Fluent System Icons; Mica Alt with fallback; Open project and first run
  per M3-00a (the app also opens a path given on the command line); the reduced-motion switch.
  Motion: page navigation with the Fluent entrance transition (Appear, 180 ms, 6 px rise), the nav
  selection indicator slides, chips update by cross-fade, the first-run panel Appears.
  `tests/Kodemancer.App.UiTests` with FlaUI, a scene runner that
  opens fixture repos from M3-04 and the capture path chosen in M3-01, writing
  `screens/<screen>-<state>-<theme>-<size>.png` uploaded as `kodemancer-screens-<sha>`; UIA checks
  that every focusable element has a name. Premium bar 1-9 for the shell. Tier complex, Win CI.
  Deps M3-00a, M3-01, M3-04. Est. 700.
- [ ] **M3-06** Board, read-only (frames 2 and 5 without actions; Win CI). **Vertical slice:** the
  app opens a real `.kodemancer` project and shows the active lane, cards, queue and ideas, live
  from the file watcher while a CLI `deliver` runs on the same repository. Motion: a card moving
  column uses a Composition implicit offset animation (240 ms decelerate) with the Confirm colour
  resolve; the progress text and spend update by cross-fade with tabular figures, no counting
  animation; the lane's Needs-you panel area reserves its slot. Premium bar 1-9; states from M3-00
  (no project, no feature, loading, error). Tier complex, Win CI. Deps M3-00a, M3-04, M3-05.
  Est. 600.
- [ ] **M3-07** In-process delivery host (Presentation, Linux): `ProjectSession` owns one
  `DeliveryRunner` per open project on a background task: open = reconcile then resume (M2-12);
  `IDeliveryEvents` and `PermissionEvent`s marshalled through `IUiDispatcher`; the project-level
  lock of M2-29 shared with the CLI (an app and a CLI on the same project: the second one refuses
  with the coded error naming the active spec); cancel at the next safe point on close (the
  close-while-running dialog of M3-00b); every exception surfaced as a coded error state and
  logged, never swallowed. Tier complex. Deps M2-29, M3-02, M3-03, M3-04; the dialog's view also
  M3-00b and M3-05. Est. 500.
- [ ] **M3-08** Queue and ideas (Hosting + Presentation, Linux): queue order persisted in
  `.kodemancer/state/queue.json` (ignored by Git, like all state); Move up; an approved feature
  waits, the next approved one starts by itself when the active one reaches COMPLETED (after the
  hand-off of M2-19/25), a BLOCKED or needs-you feature holds the queue (owner decisions,
  2026-12-10); an idea is a spec folder with status `IDEA` (title, date) that planning turns into
  a draft. Tier normal. Deps M3-07. Est. 300.
- [ ] **M3-09** Live cost (Presentation, Linux, Win CI for the chip): incremental tail of
  `spend.jsonl` (partial last line, file rotation, a skipped bad line counted); title-bar chip and
  lane spend update within one second of a model call; tokens per model; per-task spend on cards;
  the cap shown as drawn; the budget escalation lands in Needs you (M3-10). Tier normal. Deps
  M3-03, M3-06, M3-07. Est. 250.
- [ ] **M3-10** Needs you and inline approvals (frames 2 and 5; Win CI): the command approval panel
  under the lane (Allow once, For this run, Always, Deny; Always disabled with the broker's reason
  when not offered; protected-file writes once-only), its parts list for composite commands; the
  Blocked panel (root finding, attempts and tiers, the 1-4 code-generated options; Retry one tier
  up hidden when the last attempt ran on Deep); budget, scope, question and weakened-checks
  escalations with their M3-00b mockups; the Needs you page and the nav count. Motion: panel enters
  with Appear (clip reveal plus 6 px rise on the composition thread), resolves with Confirm, exits
  with accelerate; the nav badge count cross-fades. Narrator announces a new item (assertive).
  An unanswered approval waits (M1 Q3): the panel shows only the wait time ("waiting 0:42"), no
  deny countdown. Mockup correction (owner Q1): frame 2's "no answer in 10:00 means deny" is
  dropped; the screenshot review treats its absence as intended. Premium bar 1-9. Tier complex, Win CI.
  Deps M3-00b, M3-06, M3-07. Est. 650.
- [ ] **M3-11** Host setup and the administrator terminal (frame 6; Win CI): the screen (what,
  why, where the need came from with the failing proof output, the exact commands, scope, the four
  steps, attempt paused, nothing counted); a request with several commands as in M3-00b;
  `AdminTerminal` in the app layer launches the mechanism proven by M3-01b through `ShellExecuteEx`
  verb `runas`; the command-line and bootstrap builder lives in Hosting and is Linux-tested: the
  model-written text is inert data until the user presses Enter (quotes, newlines, `;`, `$()`,
  backticks, non-ASCII); UAC cancelled (`ERROR_CANCELLED`) is a quiet no-op; the app process never
  elevates and never runs the command itself; Copy as secondary. Setup done → `HostSetupResume`
  (M2-15) with its check output shown when it still fails; Edit the task and Retry with a note per
  M3-00b. The terminal is always Windows PowerShell 5.1 (owner Q5); the `request_host_setup` tool
  description says its commands are written for and run in Windows PowerShell 5.1 (one line of Core tool text, inside the prompt-size test). Motion: the request card
  Appears; the four steps resolve with the Confirm stagger as the check runs; a still-failing check
  brings its output in with Appear. Premium bar 1-9; UAC itself is an owner hand check in
  `docs/TESTING-WINDOWS.md`. Tier complex, Win CI. Deps M3-00b, M3-01b, M3-10. Est. 450.
- [ ] **M3-12** Review: task view, diff and proof (frame 3; Win CI): header with status words as
  drawn, reviewer verdict summary (reviewer and builder model and lab), attempts timeline with
  findings, the Delivered line; the native diff view (Presentation diff model from LibGit2Sharp:
  files, hunks, unified and side-by-side line pairs, `+/-` counts; WinUI virtualized
  `ItemsRepeater`, JetBrains Mono, no syntax highlighting, so no language list; principle 8); the
  Proof panel (Done when with evidence, commands the app ran with exit code, duration and output
  tail, tested SHA = reviewed SHA); Copy commit, Open in editor (the file's default Windows app);
  the Supervised bar (Accept and deliver, Retry with a note) only in Supervised. Motion: connected
  animation from the Board card to the Review header; Proof moment (320 ms) when a task the user is
  watching becomes Delivered; attempts resolve with the Confirm stagger; switching unified and
  side-by-side cross-fades. Premium bar 1-9; states from M3-00b. Tier complex, Win CI. Deps M3-00b,
  M3-06, M3-07. Est. 800.
- [ ] **M3-13** Final verification and Delivery to main (frames 7 and 8; Win CI): proofs rerun table,
  Done when judged with evidence, the final-fix task card ("Fix confirmed automatically" in Guided
  and Autonomous; the Supervised inset), the second-failure outcome; Delivery to main with per-task
  SHAs and spend, "main advanced to", the fallback (reason from the hand-off facts, exact PowerShell
  command and folder, Copy, Check again, Open folder; never a stash) and the final report per
  M3-00b. Motion: rerun rows resolve with the Confirm stagger; Done when items resolve to met or
  not met with Confirm; the fix-task card Appears; "main advanced to" is the Proof moment (320 ms
  hairline sweep, SHA settles). Premium bar 1-9. Tier complex, Win CI. Deps M2-30, M3-00b, M3-12.
  Est. 500.
- [ ] **M3-14** Conversation and plan (frame 1; Win CI): the planner (M2-16) in-process behind a
  question seam (questions with 2-4 options, Recommended and why, answered ones stay visible, a
  note per answer), reply box, planning spend; the proposed feature pane (Done when, tasks in
  delivery order with tier, dependency and proof command, estimate, cap, skills, autonomy for this
  feature); Approve plan (the one primary action), Ask for changes, Open task files; the plan-check
  warnings of M2-05; New feature from the Board and from an idea. Motion: planner messages Appear,
  answered options resolve with Confirm, the plan pane fills task rows with the 40 ms stagger.
  No inline editing (owner Q4): the plan changes only through chat (Ask for changes) or the task
  files (Open task files); the plan checks run again on approval. Premium bar 1-9; states from M3-00b. Tier complex, Win CI. Deps M3-00b, M3-05,
  M3-06, M3-07, M3-08. Est. 800.
- [ ] **M3-15** Settings (frame 4; Win CI): connections with protocol, endpoint and key status;
  Add connection and Test per M3-00b; key entry in a `PasswordBox` written straight to Windows
  Credential Manager by the app, never shown again, never in logs, proofs or config, never read
  from environment variables (M1-19); tiers table (connection, model from the catalog, effort, used
  for); reviewer rule (different lab, fallback, the drawn explanation); autonomy and its thresholds;
  command permissions with the allowlist editor (M3-00b); budget caps per task and per feature;
  theme override (Dark default, Light, System; owner Q2); About with the TM Dev Lab lockup.
  Autosave as drawn, no Save button and no price column in M3 (Q3); invalid input shows inline and
  is not saved. No hard-coded model, stack or test command lists (principles 8, 9): models come
  from the catalog and the connection. Motion: a saved field confirms with a Confirm tick (240 ms);
  a saved key swaps "No key" for "Key saved" by cross-fade; a Test result Appears inline; Add
  connection expands with Appear. Premium bar 1-9. Tier complex, Win CI. Deps M3-00b, M3-02, M3-05.
  Est. 750.
- [ ] **M3-16** Cross-screen motion, keyboard and accessibility pass (Win CI): the motion catalog
  audited on every screen against the M3-00a and M3-00b storyboards, the keymap complete, a scripted UIA
  walkthrough of every screen in tab order with names (what Narrator reads), high-contrast run,
  three-size and reduced-motion captures; fixes go to the owning screen's code. Tier complex,
  Win CI. Deps M3-10..M3-15. Est. 250.
- [ ] **M3-17** Windows test package with the app (Win CI): `package.yml` also publishes
  `Kodemancer.App` unpackaged and self-contained for win-x64 into the zip, smoke-launches it
  (window appears, UIA finds the shell, exits clean); `docs/TESTING-WINDOWS.md` gains the app
  section and the owner's hand-check list (Mica, 150/200% scale, Narrator, high contrast, the UAC
  terminal, close while running). No installer or signing (M4). Tier mechanical, Win CI. Deps
  M3-05, M3-11. Est. 120 (YAML and docs).
- [ ] **M3-18** Scripted app exit eval (CI, Linux and Win): with the keyed fake backend (M2-14), drive
  the Presentation layer end to end: plan (questions answered), approve, deliver a 5-task feature
  with one command approval answered Allow once, one rejection, one host-setup resume; a second
  approved feature in the queue starts by itself; live spend equals `spend.jsonl`; a killed
  session reopened resumes and the board equals an uninterrupted run. On Win CI the same scenario
  runs through the real app with FlaUI and captures every screen. Tier complex, Win CI. Deps
  M3-08..M3-15. Est. 350 (Testing).
- [ ] **M3-19** Plan and docs sync: AGENTS.md map (new projects, `Kodemancer.Windows.slnx`, app job),
  BLUEPRINT wording if owner answers change it, rulebook notes. Tier mechanical. Deps M3-18.
  Est. docs only.
- [ ] **M3-20** Real-model exit run (owner, Windows 11 hardware): open a sample repository, plan in
  Conversation, approve, watch the Board, answer a command approval, a host setup with the
  administrator terminal, review, final verification, delivery to main; the hand-check list of
  M3-17; record cost, defects and deviations from the mockups. Tier owner. Deps M3-17, M3-18.
  Est. none (owner run).

### Tail (off the exit path)

- [ ] **M3-21** Startup and memory budget: cold start to an interactive Board under 1.5 s on the
  owner's machine and the CI runner (measured, ReadyToRun), board with 50 tasks and a 5,000-line
  diff scroll without dropped frames; numbers in the Decision Log. Tier normal, Win CI. Deps M3-12.
  Est. 150.
- [ ] **M3-22** Edge-state hardening from M3-20 (owner findings), each with its mockup first if it
  changes visuals. Tier per finding. Deps M3-20. Est. per finding.

## Open decisions (owner)

None open. Q1-Q6 were answered on 2026-12-10 (see Decision Log).

## Progress

- 2026-12-10: plan written by a planning agent from the BLUEPRINT, the M1/M2 plans and Decision
  Logs, the brand folder, the CI workflows, the solution layout and the eight approved frames of
  the "Kodemancer v1 app mockups" artifact (read directly: frame HTML and canvas notes).

## Decision Log

- 2026-12-10 (owner answers Q1-Q6): Q1 (a) an unanswered approval waits and shows only the wait
  time, no deny countdown; frame 2's "no answer in 10:00 means deny" is a mockup correction (M3-10).
  Q2 (b) dark theme by default, override in Settings (Dark, Light, System); light stays fully
  supported (premium bar 7, M3-05, M3-15). Q3 (a) Settings autosave as drawn, no price column in M3
  (orchestrator's decision; M3-15). Q4 (a) the plan changes only through chat (Ask for changes) or
  the task files, no inline editing (M3-14). Q5 (a) the administrator terminal is always Windows
  PowerShell 5.1 and host-setup commands are written for it (orchestrator's decision; M3-01b,
  M3-11). Q6 (a) the reviewer agent checks each screen task; the owner signs off the slice (M3-06),
  the finished screens in batches, and the exit (premium bar 9).
- 2026-12-10 (owner): the repository is now public, so GitHub Actions minutes are no longer the
  constraint: Windows CI runs (`ci/<id>`, the `app` job, screenshot runs at three sizes and both
  themes) are planned freely; one heavy job at a time still applies to the local machine.

- 2026-12-10 (planner): the runner runs in-process in the app, not as a CLI child process. Reasons:
  approvals and events are direct calls (`ApprovalBroker`, `IDeliveryEvents`), no second protocol
  to keep in step with the CLI's; the runner is already async and cancellable; a crash or a closed
  window is the same case M2's reconciler already proves (M2-12, M2-14 kill tests); the project
  lock (M2-29) keeps a CLI and the app from delivering on one project at once. Cost: a runner bug
  can take the window down; recovery is the reconcile on reopen. Background running with the window
  closed is M4 or later.
- 2026-12-10 (planner): app logic lives in `net10.0` projects with no WinUI reference (Hosting,
  Presentation) and is tested on Linux; the WinUI project is thin and built only on Windows CI via a
  separate `Kodemancer.Windows.slnx`. The Linux build and `scripts/test.sh` keep working as today.
- 2026-12-10 (planner, CI research; M3-01 decides): GitHub's `windows-latest` is Windows Server 2025
  since September 2025 ([changelog](https://github.blog/changelog/2025-07-31-github-actions-new-apis-and-windows-latest-migration-notice/)).
  The image ships WinAppDriver 1.2.2009.02003, the Windows SDK 10.0.26100 and the Visual Studio
  Windows App SDK C# components ([image readme](https://github.com/actions/runner-images/blob/main/images/windows/Windows2025-Readme.md)).
  Microsoft's winapp CLI docs point UI tests at `windows-latest` because they need a graphical
  session, and the CLI has `winapp ui screenshot` ([testing](https://learn.microsoft.com/en-us/windows/apps/develop/ai-assisted/testing),
  [ui automation](https://learn.microsoft.com/en-us/windows/apps/dev-tools/winapp-cli/ui-automation);
  search snippets, pages not opened: learn.microsoft.com is outside this session's network).
  Service-session desktops are fixed at 1024 x 768 ([GitLab runner issue](https://gitlab.com/gitlab-org/gitlab-runner/-/issues/37955),
  self-hosted context; the hosted runner's real size is unproven), smaller than the 1440 x 900
  frames, so screen capture may clip. WinAppDriver is not actively developed
  ([status, 2026](https://katalon.com/resources-center/blog/winappdriver), snippet) and needs a
  server and Developer Mode; a 2022 report shows a WinAppDriver launch failing on a hosted
  `windows-2022` runner ([discussion #36704](https://github.com/orgs/community/discussions/36704),
  snippet). FlaUI's own UI tests run on AppVeyor, not GitHub Actions (repository page, opened).
  No cited source shows a WinUI 3 UI test passing on a GitHub-hosted runner, so M3-01 is the proof. FlaUI (UIA3, MIT) is an in-process .NET library and needs neither. Candidate: FlaUI for
  driving and UIA assertions, an in-app `RenderTargetBitmap` capture for 1440 x 900 screenshots
  (independent of the screen size; it does not draw the Mica backdrop, so Mica is checked by
  `IsSupported()` on CI and by the owner on hardware), `winapp ui screenshot` as the alternative.
  `MicaController.IsSupported()` only reports the OS
  ([API](https://learn.microsoft.com/en-us/windows/windows-app-sdk/api/winrt/microsoft.ui.composition.systembackdrops.micacontroller.issupported));
  remote sessions can still turn transparency off, so the fallback is required either way. Unpackaged
  self-contained apps set `WindowsPackageType=None` and `WindowsAppSDKSelfContained=true`
  ([unpackaged guide](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/unpackage-winui-app));
  no source confirms Windows App SDK with .NET 10 under plain `dotnet build`, so M3-01 proves it.
  Not chosen: the WinUI unit-test app template (UI-thread MSTest, `UITestMethod`;
  [devblog, Oct 2026](https://devblogs.microsoft.com/dotnet/testing-uwp-and-winui-3-apps-with-mstest/),
  snippet). It needs a packaged test app, which is packaging (M4); revisit in M4. Search results reached only part of the sources, so the spike numbers
  decide.
- 2026-12-10 (planner): frame 6 says "Kodemancer never runs anything elevated". Precisely: the app
  process never elevates and never runs the requested command. The "Open administrator terminal"
  button starts an elevated Windows PowerShell through the UAC prompt the user answers, and that
  shell runs a short Kodemancer-written bootstrap whose only job is to put the command at the
  prompt as inert text; the user reads it and presses Enter. M3-01b proves it, M3-11 tests the
  builder, and the owner checks it once through UAC. If no reliable prefill exists, the button
  falls back to opening the elevated shell with the command shown and Copy (owner asked first).
- 2026-12-10 (planner): the mockups draw the diff without syntax colouring; the app keeps it that
  way (no language list, principle 8). Fixture data that names `npm` and Node.js is test data that
  matches the frames. The product never names a stack.
- 2026-12-10 (planner): minimum OS follows BLUEPRINT §3 (Windows 10 and 11, x64 and ARM64). Mica on
  Windows 11 only, with the solid fallback elsewhere. M3 CI builds x64 and arm64 and runs x64.

## Surprises

(none yet)

## Outcomes

(filled at the end of the milestone)
