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

- [x] **M3-00a** Reference images and slice mockups (design, owner approval; no code). Export the
  eight approved frames to `docs/design/mockups/<n>-<name>.png` at 1440 x 900 (the reference
  images for every screenshot review) and draw what the vertical slice needs that the frames do
  not: first run and Open project (folder picker, recent projects, a folder without
  `.kodemancer`, not a Git repository); the shell's and the Board's empty, loading and error
  states; non-delivered task cards in every column (Building, Testing, Reviewing, Changes
  requested, Needs you, Blocked); the minimum window size and the compact layout; the shell and
  Board motion storyboard (states, durations, easings from guide §7); the keymap. Gates M3-05 and
  M3-06 only. Tier design (orchestrator). Deps none.
- [x] **M3-00b** Remaining gap mockups (design, owner approval; no code), each gating only the task
  named: the Needs you page and the budget, scope, question and weakened-checks panels (M3-10);
  Edit the task and Retry with a note (M3-10, M3-11); a host-setup request with several commands
  and the Copy flow (M3-11; owner chose option c after M3-01b: the commands stay in the app with a
  Copy button, "Open administrator terminal" opens Windows PowerShell with guidance only, and frame
  6 changes accordingly: no "typed at the prompt" wording); the final report (M3-13); New feature and Ideas, the planner's thinking and error
  states (M3-14); Add connection, Test results, the allowlist editor, key errors (M3-15); the
  close-while-running dialog (M3-07); the project intake flow and the existing-project edge states (M3-23); empty, loading and error variants and the motion storyboard
  of frames 1, 3, 4, 6, 7 and 8. Runs in parallel with the slice. Tier design (orchestrator).
  Deps M3-00a.
- [x] **M3-01** WinUI 3 CI spike (throwaway, `ci/M3-01`, Win CI). Prove on `windows-latest`,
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
  Win CI. Deps none. Est. 150 (throwaway). **Outcome:** the prompt could not be filled reliably on
  PSReadLine 2.0.0 (Surprises); the owner chose option (c), the Copy button, and the spike now proves
  the guidance-only terminal instead (Progress, Decision Log).
- [x] **M3-02** `Kodemancer.Hosting`: move from the CLI the config model and its atomic save
  (unknown fields kept), `ICredentialStore`/`WindowsCredentialStore` (`Kodemancer/<connection>`,
  `CRED_PERSIST_LOCAL_MACHINE`; M1-19), `ModelBinder`, backend services, and the delivery
  composition behind `deliver`/`approve`/`plan`/`unblock`/`setup-done`/`accept` as services
  returning results (no console). The CLI becomes a thin shell over them; behaviour and exit codes
  unchanged, CLI tests green, tests for the moved code move to `Kodemancer.Hosting.Tests`. Tier
  normal. Deps none. Est. 450 (mostly moved, about 150 new).
- [x] **M3-03** Runner events and persisted phase (Core, Linux): an `IDeliveryEvents` seam on
  `DeliveryRunner`, reconcile, planner and final verification (task phase changed, attempt started,
  proof entry started/finished, review started/verdict, integrated, needs-you raised/cleared,
  spec status changed, spend appended); `TaskState.Phase` (`executing`, `proving`, `reviewing`,
  `integrating`) written at each transition so a reopened app draws the Testing column without
  live events; old state files load without it; spend totals per model (`SpendSummary.PerModel`)
  for the lane's tokens per model. No behaviour change to the gates. Tier complex. Deps none.
  Est. 350.
- [x] **M3-04** Board projection (Presentation, Linux): `ProjectSnapshot` read from spec and task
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
- [x] **M3-05** App shell and UI-test harness (Win CI): `Kodemancer.App` and
  `Kodemancer.Windows.slnx`, the `app` CI job; custom title bar (project, branch, feature status
  chip, spend chip as drawn); `NavigationView` (Conversation, Board, Review, Needs you with count,
  Settings); theme resources generated from `tokens.json` by a Linux-tested generator (fails on a
  missing token); Segoe UI Variable for chrome, JetBrains Mono and Space Grotesk embedded (OFL,
  notices recorded for M4); Fluent System Icons; Mica Alt with fallback; Open project and first run
  per M3-00a (the app also opens a path given on the command line); the reduced-motion switch.
  Motion: page navigation with the Fluent entrance transition (Appear, 180 ms, 6 px rise), the nav
  selection indicator slides, chips update by cross-fade, the first-run panel Appears.
  `tests/Kodemancer.App.UiTests` with FlaUI, a scene runner that
  opens fixture repos from M3-04 and the capture path chosen in M3-01 (display raised to 1920 x 1080, 1440 x 900
  client area, PrintWindow cropped to the client rectangle, settled states only; M3-01 proved PrintWindow for a
  window half off screen, but Windows clamped a 2576 px window to 1940 px on the 1920 px desktop and no wider
  display mode is offered, so for the Premium bar's 2560 px width the app either accepts a larger window in test
  mode (capture proven) or CI sizes stop at what fits and 2560 px goes to the owner; a screenshot mode that draws the
  solid `background` token instead of Mica; theme set on the window's root content so the backdrop follows it, with
  the root's `ActualTheme`, the system theme and the window's activation state recorded in the run's report; the
  app shell-executed and killed in `finally`, the CI step with a timeout; no process dumps in public artifacts:
  `--blame-hang-dump-type none` and a results directory outside the uploaded paths), writing
  `screens/<screen>-<state>-<theme>-<size>.png` uploaded as `kodemancer-screens-<sha>`; UIA checks
  that every focusable element has a name. Premium bar 1-9 for the shell. Tier complex, Win CI.
  Deps M3-00a, M3-01, M3-04. Est. 700.
- [x] **M3-06** Board, read-only (frames 2 and 5 without actions; Win CI). **Vertical slice:** the
  app opens a real `.kodemancer` project and shows the active lane, cards, queue and ideas, live
  from the file watcher while a CLI `deliver` runs on the same repository. Motion: a card moving
  column uses a Composition implicit offset animation (240 ms decelerate) with the Confirm colour
  resolve; the progress text and spend update by cross-fade with tabular figures, no counting
  animation; the lane's Needs-you panel area reserves its slot. Premium bar 1-9; states from M3-00
  (no project, no feature, loading, error). Tier complex, Win CI. Deps M3-00a, M3-04, M3-05.
  Est. 600.
- [x] **M3-07** In-process delivery host (Presentation, Linux): `ProjectSession` owns one
  `DeliveryRunner` per open project on a background task: open = reconcile then resume (M2-12);
  `IDeliveryEvents` and `PermissionEvent`s marshalled through `IUiDispatcher`; the project-level
  lock of M2-29 shared with the CLI (an app and a CLI on the same project: the second one refuses
  with the coded error naming the active spec); cancel at the next safe point on close (the
  close-while-running dialog of M3-00b); every exception surfaced as a coded error state and
  logged, never swallowed. Tier complex. Deps M2-29, M3-02, M3-03, M3-04; the dialog's view also
  M3-00b and M3-05. Est. 500.
- [x] **M3-08** Queue and ideas (Hosting + Presentation, Linux): queue order persisted in
  `.kodemancer/state/project.queue.json` (ignored by Git, like all state); Move up; an approved feature
  waits, the next approved one starts by itself when the active one reaches COMPLETED (after the
  hand-off of M2-19/25), a BLOCKED or needs-you feature holds the queue (owner decisions,
  2026-12-10); an idea is a spec folder with status `IDEA` (title, date) that planning turns into
  a draft. Tier normal. Deps M3-07. Est. 300.
  - Notes (executor): `QueueOrder` (Hosting) owns `state/project.queue.json` (atomic write; missing or
    corrupt reads as spec order, corrupt with `queue_unreadable`); membership comes from disk (not
    ideas, not COMPLETED), persisted ids reconciled (unknown dropped, new appended by spec id).
    `ProjectSession` chains the next approved feature on the same background task and launch path
    (`RunSpecAsync`, the runner's locks) once the state says COMPLETED and the hand-off was delivered;
    any active feature (BLOCKED, needs-you, another run) holds it; a pending close stops the chain. A
    finished feature whose hand-off was not delivered (`IsDelivered` false: base moved, dirty checkout,
    files in the way, ...) also holds it (orchestrator decision on a review note): nothing else starts,
    and its report stays as `Status.LastReport` so the user sees why. Known limitation: during a chain
    `Status.LastReport` and `Status.Error` reflect only the last spec run; earlier features' reports are
    in their state and logs, not in the session status. `IdeaService`:
    `Create` writes an IDEA spec.md (next numeric id, UTC date); `ToDraft` is the transition only
    (planner progress with the title as request, IDEA spec.md removed); running the planner is
    later. Surprise: `ProjectGate.FindActive` and the planner snapshot list every valid-id
    `state/*.json` as a spec state, so a plain `queue.json` read as spec "queue" (review F-01); the
    file is `project.queue.json` instead (see the Decision Log), which no listing takes for a spec.
- [x] **M3-09** Live cost (Presentation, Linux, Win CI for the chip): incremental tail of
  `spend.jsonl` (partial last line, file rotation, a skipped bad line counted); title-bar chip and
  lane spend update within one second of a model call; tokens per model; per-task spend on cards;
  the cap shown as drawn; the budget escalation lands in Needs you (M3-10). Tier normal. Deps
  M3-03, M3-06, M3-07. Est. 250.
  Done 2026-12-11. Follow-ups: (a) `PriceLog.Read` returns an empty list when the price file cannot be read (an
  error swallowed; the no-price line can vanish until the next read): return a result and keep the last no-price
  list; (b) the lane's "no announcement when Autonomous" check reads the feature's own consent, not the project's:
  align it with the M3-24 notice so 80% is heard once; (c) when the Board's full read cannot read the spend log the
  lane shows $0 with the reason only behind Show details (M3-04): give it a visible line; (d) screenshot review: the
  lane's Show details block opens right-aligned above the columns and pushes them down with an empty left half;
  M3-16's visual pass places it under the spend figure; (e) the Windows-only flake
  `SystemProcessRunnerTests.RunAsync_CallerCanceled_IsCanceledNotATimeout` (Dispose deletes the temp folder while
  the cancelled process still holds it): wait for the exit or retry the delete.
- [x] **M3-10** Needs you and inline approvals (frames 2 and 5; Win CI): the command approval panel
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
- [x] **M3-11** Host setup and the administrator terminal (frame 6; Win CI): the screen (what,
  why, where the need came from with the failing proof output, the exact commands, scope, the four
  steps, attempt paused, nothing counted); a request with several commands as in M3-00b;
  the commands stay visible in the app with a Copy button (owner option c, M3-01b): "Open
  administrator terminal" makes `AdminTerminal` in the app layer start
  `%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe -NoLogo -NoProfile -NoExit
  -EncodedCommand <guidance-only bootstrap>` through `ShellExecuteEx` verb `runas`; the bootstrap
  only prints a constant guidance line (paste with Ctrl+V, read, press Enter) and never carries the
  command; nothing is typed at the prompt; the builder lives in Hosting and is Linux-tested (ASCII,
  the guidance only); Copy puts the exact command text on the clipboard (quotes, newlines, `;`,
  `$()`, backticks, non-ASCII kept); how several commands are copied (one block, or one Copy each)
  follows M3-00b and the multi-line paste risk in Surprises; UAC cancelled (`ERROR_CANCELLED`) is a
  quiet no-op; the app process never elevates and never runs the command itself. Setup done → `HostSetupResume`
  (M2-15) with its check output shown when it still fails; Edit the task and Retry with a note per
  M3-00b. The terminal is always Windows PowerShell 5.1 (owner Q5); the `request_host_setup` tool
  description says its commands are written for and run in Windows PowerShell 5.1 (one line of Core tool text, inside the prompt-size test). Motion: the request card
  Appears; the four steps resolve with the Confirm stagger as the check runs; a still-failing check
  brings its output in with Appear. Premium bar 1-9; UAC itself is an owner hand check in
  `docs/TESTING-WINDOWS.md`. Tier complex, Win CI. Deps M3-00b, M3-01b, M3-10. Est. 450.
  Done 2026-12-11 (the owner's UAC hand check, `docs/TESTING-WINDOWS.md` section 7, still open). Follow-ups:
  (a) `OpenTerminal` calls ShellExecuteEx on the UI thread (the window does not repaint behind UAC; confirm in the hand
  check); (b) guard an empty Windows folder path into `AdminTerminalResult.Failed` instead of an exception;
  (c) "Press Setup done again in a moment" while the app's own run holds the lock can mean minutes: key the words on
  `lock_held` ("when the current work pauses"); (d) Gone is sticky if an item returns under the same key; (e) the
  failed check line can announce twice at a minute boundary.
- [x] **M3-12** Review: task view, diff and proof (frame 3; Win CI): header with status words as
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
- [x] **M3-13** Final verification and Delivery to main (frames 7 and 8; Win CI): proofs rerun table,
  Done when judged with evidence, the final-fix task card ("Fix confirmed automatically" in Guided
  and Autonomous; the Supervised inset), the second-failure outcome; Delivery to main with per-task
  SHAs and spend, "main advanced to", the fallback (reason from the hand-off facts, exact PowerShell
  command and folder, Copy, Check again, Open folder; never a stash) and the final report per
  M3-00b. Motion: rerun rows resolve with the Confirm stagger; Done when items resolve to met or
  not met with Confirm; the fix-task card Appears; "main advanced to" is the Proof moment (320 ms
  hairline sweep, SHA settles). Premium bar 1-9. Tier complex, Win CI. Deps M2-30, M3-00b, M3-12.
  Est. 500.
  Done 2026-12-11 (3 review rounds). A FAILED final verdict holds the feature (`held_not_proven`), an
  UNAVAILABLE one holds it unchecked (`held_not_checked`); the base branch never moves in either case. TO CONFIRM
  WITH THE OWNER: this hold (against BLUEPRINT section 4 step 6 and DLV-095); a held feature as a Needs you item
  while the queue goes on; Check again reruns the final check for `held_not_checked`; the no-price "partly" rule;
  the Supervised inset and the report path `.kodemancer/reports/<id>.md`. Follow-ups: how a held item is cleared
  (Dismiss? owner); what "Proven" means for a feature with no goals (owner); Check again shows no busy state;
  the "main" fallback in `NeedsYouText.Held`/`HeldBody`; on the held delivery page "Run it in" shows no folder and
  a green success icon sits on the held title (small polish task).
- [x] **M3-14** Conversation and plan (frame 1; Win CI): the planner (M2-16) in-process behind a
  question seam (questions with 2-4 options, Recommended and why, answered ones stay visible, a
  note per answer), reply box, planning spend; the proposed feature pane (Done when, tasks in
  delivery order with tier, dependency and proof command, estimate (void: M3-35, never estimate), cap, skills, autonomy for this
  feature); Approve plan (the one primary action), Ask for changes, Open task files; the plan-check
  warnings of M2-05; New feature from the Board and from an idea. Motion: planner messages Appear,
  answered options resolve with Confirm, the plan pane fills task rows with the 40 ms stagger.
  No inline editing (owner Q4): the plan changes only through chat (Ask for changes) or the task
  files (Open task files); the plan checks run again on approval. Premium bar 1-9; states from M3-00b. Tier complex, Win CI. Deps M3-00b, M3-05,
  M3-06, M3-07, M3-08. Est. 800.
- [x] **M3-15** Settings (frame 4; Win CI): connections with protocol, endpoint and key status;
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
- [x] **M3-16** Cross-screen motion, keyboard and accessibility pass (Win CI): the motion catalog
  audited on every screen against the M3-00a and M3-00b storyboards, the keymap complete, a scripted UIA
  walkthrough of every screen in tab order with names (what Narrator reads), high-contrast run,
  three-size and reduced-motion captures (the runner has system animations off, so reduced motion is CI's default;
  full-motion checks try enabling animations in the job, else they are the owner's); fixes go to the owning
  screen's code. Tier complex,
  Win CI. Deps M3-10..M3-15. Est. 250.
- [x] **M3-17** Windows test package with the app (Win CI): `package.yml` also publishes
  `Kodemancer.App` unpackaged and self-contained for win-x64 into the zip, smoke-launches it
  (window appears, UIA finds the shell, exits clean; the M3-01 spike's app alone published to 234 MB unzipped for x64 (252 MB for arm64),
  untrimmed); `docs/TESTING-WINDOWS.md` gains the app
  section and the owner's hand-check list (Mica, 150/200% scale, Narrator, high contrast, the UAC
  terminal, close while running). No installer or signing (M4). Tier mechanical, Win CI. Deps
  M3-05, M3-11. Est. 120 (YAML and docs).
  Done 2026-12-11 (2 review rounds). The app publish now carries the PowerShell helper (`app\shell\`,
  self-contained; the package step fails if it is missing). Package run green: the smoke found the Board and the app
  closed with exit code 0; the zip is 344.7 MB (268.3 MB before the helper was added). Follow-ups: `smoke-app.ps1`
  deletes the data folder it is given, so refuse a path outside `TEMP`/`RUNNER_TEMP` before someone runs it by hand;
  the "Platform is removed too" comment in `ShellHelper.targets` belongs next to the ProjectReference.
- [x] **M3-18** Scripted app exit eval (CI, Linux and Win): with the keyed fake backend (M2-14), drive
  the Presentation layer end to end: plan (questions answered), approve, deliver a 5-task feature
  with one command approval answered Allow once, one rejection, one host-setup resume; a second
  approved feature in the queue starts by itself; live spend equals `spend.jsonl`; a killed
  session reopened resumes and the board equals an uninterrupted run. On Win CI the same scenario
  runs through the real app with FlaUI and captures every screen. Tier complex, Win CI. Deps
  M3-08..M3-15. Est. 350 (Testing).
  Done 2026-12-11 for the view-model eval (`tests/Kodemancer.Presentation.Tests/Eval/`, Linux and Win CI); the
  owner agreed (2026-12-11) that the real-app run with FlaUI is its own task, M3-32. Found and fixed: an answered
  Needs-you panel could stay under the lane for good (the linger timer was not re-armed). Follow-ups: `BoardSnapshot`
  hides duplicate waits (`Distinct`); the lane is compared by spec id only; the stale Continue offered for a moment
  after the last run ends is unchecked (pin what a click does); `CloseShellAsync` discards the close task.
- [ ] **M3-32** Real-app exit eval (owner, 2026-12-11; App + Testing, Win CI): the M3-18 scenario through the real
  app with FlaUI, capturing every screen, with a `Process.Kill` and relaunch on the same `--data-dir`. Needs: the
  keyed fake reachable from the app only in test mode (next to `SimulatedRuns` behind `--runs`, refused without
  `--screenshot`/`--data-dir` as today; packaging never enables it), a scene command runner that lets proofs pass, a
  scene planner that asks and plans, and `ShellWindow` routing CheckSetup, AnswerWait, ContinueWait, ReviewAnswer and
  CheckHandoff through the scene's host. Tier complex, Win CI. Deps M3-18.
- [x] **M3-33** Plan the fix for a held feature (owner, 2026-12-11; mockup first, Presentation + App + Hosting, Win
  CI): when the final check does not prove a feature, the base branch stays where it was (owner confirmed) and the
  app explains why in plain words and directs the person: a primary "Plan the fix" on the held Delivery panel, the
  Final check page and the Needs-you item opens Conversation seeded with the unmet goals and the reviewer's reason;
  the AI explains and proposes a fix task the person approves; it builds, the final check runs again, and a proven
  feature is delivered. For `held_not_checked` the primary is Check again. The manual Git command is removed
  entirely (owner, 2026-12-11). Also fixes the held page's empty "Run it in" folder and its green success icon.
  Mockups: gap3 HeldPlanFix frames, approved by the owner on 2026-12-11. Tier complex. Deps M3-13, M3-14.
- [x] **M3-35** Plain words and no estimates (owner, 2026-12-11; Presentation + App + Hosting, Linux + Win CI):
  from the simplicity audit (owner direction: show only what was spent, never estimate; the app abstracts Git and
  the terminal away). (a) No estimate anywhere: the intake offer's time and cost, the large-project part costs, the
  "Usually under 5 seconds" line, "about to pass its limit"; a large project is decided by file count; the intake's
  $2.00 cap goes (no limit by default); the Decision Log entry that allowed planner estimates is revoked and the
  mockups' Estimate tiles are void. (b) No codes, paths, ids or engine detail on the main path: every snake_case
  code, "Feature 012", state-file paths and parser errors, rule ids, PATH and "allowlist" move behind Show details
  or go; the screen shows only dictionary text. (c) Plain words: no hard-coded "main" (say "your project"), no
  "your usual Git tool"; (d) fewer first-layer choices: a command request shows Allow / Don't allow ("Always" in
  details); the intake result is one confirmation; host setup states the need in plain words with the commands
  folded. Tier complex. Deps M3-34.
- [x] **M3-36** The app resolves it itself (owner, 2026-12-11; Core + Hosting + Presentation, Linux + Win CI): work
  that weakens checks is always rejected and redone (Guided too; "Accept anyway" goes); a stuck task and a plan with
  problems get one automatic retry (and a stronger model where configured) before the person is asked; the final
  check that could not run retries by itself; a moved or diverged base is re-integrated locally and checked again
  (no push, no rewrite); damaged or partly integrated state is rebuilt from Git; damaged settings are copied aside
  and reset. What reaches the person is the audit's six questions: the plan; something risky (Guided only); could
  not finish (Plan the fix / Try again with a note / Leave it); you and the AI changed the same file (M3-39); needs
  you outside the app (computer setup, Git name, AI service refused); the spending limit (only if set). Tier
  complex. Deps M3-33.
- [x] **M3-37** Guided and Autonomous only (owner, 2026-12-11; Core + Presentation + App): the Supervised mode
  leaves v1 with its screens (acceptance, final-fix inset, Supervised bar on Review); existing projects set to
  Supervised read as Guided. Tier normal. Deps M3-36.
- [x] **M3-38** Git name and email form (owner, 2026-12-11; mockups gap3 GitName, approved 2026-12-11; Hosting + App): when Git has no name or
  email, the app asks once per computer with two fields and Save, and writes the global Git setting only after the
  click (never silently); replaces the `git config` command shown today. Tier normal. Deps M3-35.
- [x] **M3-39** You and the AI changed the same file (owner, 2026-12-11; mockups gap3 SameFile, approved 2026-12-11; Core + Hosting +
  Presentation + App, Linux + Win CI): at delivery, asked only when the person changed a file the AI also changed
  (a file only the person changed is left alone; ignored files never count). One card: "You changed README.md
  while I was working, and I changed it too." Join both (recommended; the AI combines them) / Keep mine / Keep
  the AI's; "See the differences" behind details; one choice for all files, per file behind Show details. Nothing
  is ever lost: the version not kept goes to a backup with Restore. Join or Keep mine changes what was proven, so
  the final check runs again before delivery; a goal no longer met goes to Plan the fix. Asked in every mode,
  Autonomous included: the app never resolves this collision by itself (owner, 2026-12-11). Replaces the "files in the way" and "uncommitted changes" stops. Tier
  complex. Deps M3-36.
- [x] **M3-34** Allow extra files for one task (owner, 2026-12-11; Core + Presentation, Linux + Win CI): when the
  AI asks to change files outside a task's scope, the primary answer is the approved mockup's "Allow these N files"
  (replacing M3-10's "Go on without them"): the engine grants those exact paths to that task only, recorded with the
  answer and shown in the review; "Change the task" stays. Tier complex. Deps M3-10.
  Done 2026-12-11 (2 review rounds): a grant covers exactly the files the person was shown (a changed request is
  refused, nothing granted); unsafe or protected names are never offered. Follow-ups: case-only differences on
  Linux collapse in the guard and de-duplication; "The AI asked for different files since." reads better with
  "since you opened this"; the "Allowed by you" capture rides on the Supervised review fixture, which M3-37 removes;
  the CLI grants without `--paths` keep a small race (documented).
- [x] **M3-19** Plan and docs sync: AGENTS.md map (new projects, `Kodemancer.Windows.slnx`, app job),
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
  Owner run 2026-12-11 (empty repo, Node/TypeScript shop, Autonomous, one model on every tier with different
  effort) stopped at 0 of 6. Owner decisions: one batch for everything (2026-12-11); the project's setup
  commands come approved with the plan (below); the same model on several tiers is intended, never warned
  about. Broken into:
  - [x] **M3-22a** Setup and commands in Autonomous (blocker). Root cause: with Node from winget, `npm`
    resolves to `npm.ps1` beside `npm.cmd`, a never-auto part (LTP-070), so in Autonomous every npm line was
    denied, and the proofs ran on a checkout with no dependencies ("'tsc' is not recognized"). (1) The plan
    carries the project's setup commands (e.g. `npm ci` / `npm install`, `dotnet restore`) next to the proofs;
    approving the plan approves them, like proof lines (LTP-074). (2) The app runs them itself in each task
    workspace before the agent's session and before the proofs, again when the manifest or lockfile changes;
    the agent is told plainly which commands it may run. (3) The careful answer never picks an option the
    app cannot carry out; a command the policy blocks routes to a plain Needs-you or host setup, never a
    question loop. (4) The task rewrite sees the command denials and the setup result. (5) Proof and command
    output decoded with the console's code page (no "não" mojibake). (6) Pure-read PowerShell idioms
    (`Select-Object a, b`, `if (Test-Path x) { Get-Content x }`) judged as reads; a denied part names only
    itself. Tier complex.
  - [x] **M3-22b** Session logs that explain a stop: tool calls, command and proof lines with exit code and
    output tail, the agent's question and the answer taken, setup runs (all redacted). Tier normal.
  - [x] **M3-22c** Plan honesty: no "Planning stopped before the plan was ready" beside an approvable plan;
    scope warnings name the file, merge duplicates, never count generated or ignored folders (`dist/`,
    `node_modules/`), and the planner fixes them itself before showing the plan. Tier normal.
  - [x] **M3-22d** Screens (mockups first, owner approval): Ready cards with number, wrapped title and
    order; "Decided alone" opens what was decided; the stopped feature keeps its lane on the Board; title bar
    names a stopped feature; the stuck panel shows the agent's last summary and question, the answer the app
    took, the real failure line, and Open the log / Copy details; tries show model and effort ("Haiku 5.5 ·
    high effort"); the expanded sidebar overlay has its own background; the plan shows "Prepare the project";
    the "what Done when means" copy bug. Tier per part.
  - [x] **M3-22e** Package layout: the app is the obvious thing to open in the zip (the CLI sits in its own
    folder). Tier mechanical.
  - [x] **M3-22f** Narrow windows (owner, 2026-12-11): lower the window minimum below 1024 px, hide the title bar chip below 600 px, check every screen's layout at narrow widths and add a narrow UI scene. No mockup: responsive only (owner, 2026-12-12). Tier complex.
  - [x] **M3-22g** Planner questions follow the project's context and goal (owner, 2026-12-12): no fixed topics; ask what is open, material or costly to reverse, never what the repository settles. Tier normal.
  - [x] **M3-22h** Delivery ending (gap5 BoardFinalCheck, DeliveredBanner, DeliveredTransition, DeliveredToasts): the final-check panel on the Board, every Delivered card full, the Final report opening by itself on the Board when idle, the banner elsewhere, one Windows notification when not in front. Tier complex.
  - [x] **M3-22i** Try it (gap5 FinalReportTryIt a/b/c, PlanTryIt, PlanTryItNothing): the planner's "How to try it" in the spec, approved with the plan; the final check confirms it against the delivered files and README, correcting or dropping what it cannot find; the report's "Try it" with copyable commands. Tier complex.
  - [x] **M3-22j** Who is working (gap5 BoardWhoIsWorking, Flyout, Light, Narrow): role, model, effort and current step on live cards, the flyout with skills, try, spend, last steps and the log; effort and skills in the session start events (builder and reviewer); plain step words from tool calls ("Working on the code" otherwise). Tier complex.
  - [x] **M3-22k** Skills per role, kept in the project: the planner proposes builder and reviewer skills for the project's needs, approved with the plan; each role's session gets its own; approved skills live in `.kodemancer/skills/` and later planners see, reuse or propose improvements. Tier complex.
  - [x] **M3-22l** From the second run: in Autonomous the builder's brief says writes outside the scope go ahead and the reviewer judges them (no question for it); the question panel shows the question as plain text, without a "question:" prefix or a repeated bare line. Tier normal.

- [x] **M3-23** Project intake for existing codebases (owner, 2026-12-10): on the first open of a
  repository with code and no `.kodemancer`, the app offers "Analyze project" with a cost estimate
  first (estimate removed by M3-35); a read-only agent (Deep tier, no writes outside `.kodemancer`) reads the repository and
  writes `.kodemancer/project.md`: what the project is, its layout, how it builds and proves itself
  as discovered from the repository's own files (no stack list, principles 8 and 9), conventions,
  and a proposed command allowlist. Existing agent instructions (`AGENTS.md`, `CLAUDE.md`,
  `.cursor/rules`, `.github/copilot-instructions.md` and similar) are read as context and listed as
  read; never rewritten. The owner reviews and changes the profile only through the conversation
  (Q4); the planner (M2-16 triage) reads it for every feature and flags it stale when the repository
  moved far from it. Edge cases, each with a coded state and a next action, never fixed silently:
  a project that already uses Kodemancer (opens directly, reconcile; cloned on another machine
  without local state: the specs and history are read from Git, the local state is rebuilt by the
  reconciler); a large repository or monorepo (analysis in parts under a cost cap, choose a
  subfolder as the project); a repository with no commits, uncommitted changes, a detached HEAD or
  no upstream (explained, next step offered). Mockups first (M3-00b). Convention check in the Decision Log. Tier
  complex. Deps M3-00b, M3-07, M3-14, M3-15. Est. 600.
  First-run order (owner, 2026-12-10): the start screen's checklist (frame S1) guides 1) Connect a
  model (Add connection, key tested; M3-15), 2) Open project, 3) Analyze project (existing code) or
  plan the first feature. Nothing is locked: a project opens and its Board reads without a model;
  "Analyze project" and planning are disabled with the reason and a "Connect a model" action until
  a connection tests green. The intake mockups (M3-00b) draw this, including the disabled state.
  Done 2026-12-11 (4 review rounds; the third rejection's root cause is in the Decision Log, TO CONFIRM WITH THE
  OWNER). Proposed commands pass one shared Core check (`ProposedCommands`) both when the analysis writes them and
  when Looks right saves them; notes files are read inside the repository only, bounded; an unpriced run never says
  $0; a cloned project's delivered features are found from the checked-out history and saved Completed.
  Follow-ups: (a) an allowlisted command is allowed before the dangerous-command classifier runs in Guided mode, so
  `cargo build *` can still carry options it would question (gate-level task, predates M3-23); (b) a
  `partly_integrated` problem shows on every open until the history is fixed (owner: once?); (c) skipped linked notes
  are named only to the model, not under Show details; (d) `GitIntegrationRefs.FindReachable` has no commit cap;
  (e) quiet errors: a failed offer read or survey hides the panel with no code, `spending.Error` is never shown;
  (f) `IntakePanel.xaml` is about 530 lines, split per card; (g) a `.kodemancer` folder that is itself a link sends
  writes outside the repository (older code: `AtomicFile`, `DeliveryPaths`).
- [x] **M3-24** Autonomous is autonomous (owner, 2026-12-10; Core + Hosting + Presentation, Linux; the
  consent dialog with its M3-00b mockup on Win CI). In Autonomous mode nothing waits for a person; every
  decision taken alone is recorded in the task's receipt and shown on its card:
  (0) turning Autonomous on (project or feature) shows a consent dialog the user accepts: what runs alone,
  what it may cost (the cap), how to stop; the acceptance is recorded;
  (1) commands: Autonomous implies Full auto: every command runs inside the Job Object limits (processes,
  memory, time; not where files are written) and the gate's static check of the command text against the
  project folder; only what is irreversible or reaches outside the project (the dangerous class, and any
  target computed at run time) is denied automatically and the agent goes another way;
  (2) scope: a change outside the task's scope is accepted when the reviewer approves; the receipt lists
  the files;
  (3) blocked: after the third rejection (or the same failure twice) the planner rewrites the task once
  with the findings, and it gets one more attempt;
  (4) agent question: the most conservative option, recorded;
  (5) weakened checks: an automatic rejection with the reason; the agent redoes the work without
  weakening the check (nothing weakened is ever integrated);
  (6) budget cap: the feature stops at the cap the user set and the queue goes on with the next feature;
  (7) no way out alone (an administrator step, which the app never runs; a task still failing after the
  rewrite; the cap): the feature is parked in Needs you and the queue goes on (changes M3-08's hold rule
  for Autonomous only).
  Supervised and Guided are unchanged. Convention check before delegating (done 2026-12-10, Decision Log). Also, from that check:
  (8) the card warns at 80% of the spending limit; (9) a visible "Autonomous" badge on the lane and project,
  and one always-reachable Pause for everything; (10) the dangerous class is enforced by the gate: the
  LTP-080..083 classifier and the project-folder boundary, a static check of the command text (review round 2,
  F-07: no OS-level write confinement exists; the Job Object limits processes, memory and time; code the gate
  cannot read is the accepted residual risk of Full auto); network access stays as in Full auto
  today (package installs need it). Tier complex. Deps M3-08. Est. 650.
- [x] **M3-25** CLI fixes from the owner's first Windows run (2026-12-10; Core + Hosting + Cli, Linux):
  (1) the model catalog gains the Claude 5 family (`claude-opus-5-5`, `claude-sonnet-5-5`, `claude-haiku-5-5`,
  lab anthropic) with limits and prices from a verified source (models.dev or the provider's page; never from
  memory), so `--max-usd`, spend and reports work (today: `pricing_unknown`, cost shown as $0);
  (2) `plan <spec> "<new request>"` on a spec with pending questions says so and offers to restart planning
  instead of silently repeating the old questions (the request is ignored today);
  (3) `plan` on a repository with no commits says so plainly (today it asks where the code is);
  (4) `key set` refuses an empty key and warns on an unexpected shape; `config check --test-keys` makes one
  minimal request per connection and reports a refused key (401) before the first run;
  (5) review the `scope_cite` warning for a task citing a tool name such as `Node.js` (noise for the user).
  Tier normal. Deps none. Est. 300.

- [~] **M3-26** (DROPPED by the owner, 2026-12-11; see Decision Log) OS-level write confinement for commands (Windows; Core + Shell + App runner, Win CI + owner hand
  check): every command the app runs for an agent (any mode, Full auto included) runs with a token that can
  write only inside the task's worktree and the app's own temp folder (restricted token / AppContainer or low
  integrity with the worktree's access rights).
  Writes outside fail at the OS, not by text matching, so interpreter code the gate cannot read (`python x.py`,
  `node -e`) is bounded too. Reads stay allowed; network unchanged. When it lands, review the interim text rules
  of M3-24 F-07 (`$`/`~`/folder changes denied in Autonomous) and relax those the sandbox makes redundant.
  The consent text states what is and is not confined. Linux (`PosixCommandRunner`): Landlock where available,
  else documented as unconfined (dev only). Tier complex. Deps M3-24. Before M3-17. Est. 500.

- [x] **M3-27** Live model catalog (owner, 2026-12-10; Core + Hosting + Cli + app Settings, Linux + Win CI): the
  app and CLI read prices and limits from models.dev at run time instead of only the embedded snapshot. A local
  copy (`%LOCALAPPDATA%\Kodemancer\catalog.json`, with the fetch date and source) is refreshed when older than
  24 h (at app start or before a run) and fetched at once when a configured model is not in it (setting a
  model, `config check`). Offline or a failed fetch never blocks a run: the local copy, else the embedded
  snapshot, is used, and the age is shown behind "Show details" ("prices as of <date>"). Each task receipt
  records the price source and date, so the spend is provable. Fetch: one GET of the public JSON, bounded size
  and time, parsed by the existing tolerant loader (a bad entry is skipped, a bad document keeps the old copy);
  no keys, no telemetry. `config check` shows the catalog's source and age; a `catalog refresh` CLI command
  forces a fetch. The embedded snapshot stays as the first-run offline fallback. Any provider and model
  the person picks is looked up by its connection (OpenRouter's hundreds of models included; models.dev lists
  OpenRouter, and an OpenAI-compatible connection's own model list may be read where it gives prices). A model
  with no price found counts as $0 and the app says so plainly wherever spend shows ("No price found for
  <model> on <connection>; spend shows as $0"), in `config check`, the run summary and the receipt; never a
  silent $0 (today's CLI behaviour). Tier normal. Deps M3-25.
  Before M3-17. Est. 300.
  Done 2026-12-11: the last missing piece, the "No price found ... spend shows as $0" line on the Board, the run
  summary and the delivery page, landed with M3-13.
- [x] **M3-28** Build from the app: wire `ProjectSession` into the shell (orchestrator, 2026-12-10; Presentation +
  App, Linux + Win CI): no task owned this, so the app could plan and approve but not build. The shell hosts one
  `ProjectSession` per open project: Approve plan queues the feature and the session runs it (Guided or
  Autonomous per the consent); the Board and the title-bar chip follow the session's live events instead of only
  re-reading files; Pause and the M3-24 withdraw stop the hosted run at a safe point; closing the project or the
  window stops at a safe point; the project lock stays shared with the CLI (a CLI run in progress shows as such
  and the app does not start a second one). Restore the mockup wording that M3-14 F-04/F-05 replaced ("You
  approve the plan, then it runs.", "waits for its turn on the Board") and drop the interim `kodemancer deliver`
  hint. Approvals and Needs-you items stay M3-10's; this task only makes the run real and its states honest.
  Feed the Board's and the session's run cap from one source (M3-24 follow-up c). Simulated model only in tests and
  scenes. The shell passes the app's live catalog as `ProjectSessionOptions.Catalog` (`SessionModels.DefaultCatalog`
  stops reading only the snapshot), from the local copy or snapshot when the fetch has not landed; this closes
  M3-27's box. Tier complex, Win CI. Deps M3-07, M3-14, M3-15, M3-24. Before M3-10. Est. 500.
  Done 2026-12-11. Opening a project never starts a run; a previously approved or part-way feature shows a
  "Continue" action (owner decision). Follow-ups: (a) Start after approve runs the queue head in M3-08 order,
  not necessarily the plan just approved; (b) switching a stopped run's feature to Guided restarts it at once
  (to confirm with the owner); (c) the Continue line has no live region (by design, it is static);
  (d) `ConversationViewModel.cs` is 459 lines, split it when M3-10 touches it. M3-27's box stays open: the
  Board and the run summary still lack the "No price found ... spend shows as $0" line; M3-13 takes it.
- [x] **M3-29** Finish a half-removed task worktree (orchestrator, 2026-12-11; Core, Linux + Win CI): see Surprises
  2026-12-11. In `TaskWorktrees.Remove`, when the removal marker already exists (the worktree was proven clean when
  removal began) skip the dirt check, and when the prune fails on a registered worktree delete its admin dir directly
  (as `Undo` does), then the folder and the branch; `GitRefs.PruneWorktree` treats a missing `commondir` like a
  missing `gitdir`. A Completed run makes one more idempotent pass removing the branch of every DONE task whose tip
  equals its `ReviewedSha`. Tests: a half-pruned admin dir (marker written, `commondir` deleted) is removed with its
  branch and folder; a reconcile run on that state completes with no task branch left; a crash point inside
  `Remove` after the marker (`after_removal_marked`) joins the exit eval's points. Tier normal. Est. 150.
  Done 2026-12-11. Follow-ups (pre-existing, narrow): (a) `Undo` ignores the prune's `Locked` result and still deletes
  the folder, so a worktree the person locked can go through `CreateOrAttach` or the unregistered path; stop on a
  `locked` file and dirt-check in `CreateOrAttach` as `Remove` now does (reachable only via DLV-001's Reopen after a
  base reset); (b) `DropDoneBranches` drops the branch of a DONE task whose unregistered folder reconcile kept, so a
  later `git worktree repair` points at a missing branch: skip the drop while the folder exists; (c) a DONE task kept
  dirty reports `worktree_kept` and `branch_kept` on every Completed run (noisy, harmless).
- [x] **M3-30** CI build race on the PowerShell helper (orchestrator, 2026-12-11; build + test support, Linux + Win CI):
  since M3-17 the `ci` build of `Kodemancer.slnx` intermittently failed on both OSes (Windows CS2012 on
  `Kodemancer.Shell.dll`, Linux MSB4018 in `GenerateRuntimeConfigurationFiles`): `Kodemancer.Shell` was built by two
  project instances into one `obj/` (Decision Log). `ShellHelper.targets` now passes the importer's Configuration and
  Platform through and adds nothing, except `Platform=AnyCPU` for a non-AnyCPU importer (the x64/ARM64 app, M3-17) and,
  in a solution that does not list the helper (`Kodemancer.Windows.slnx`), the importer's Configuration put back after
  `AssignProjectConfiguration` unset it (`KmPinShellHelperReference`); the copy and publish calls add the same.
  `ShellHelperTargetsTests` guards it. Also two CI flakes: `Evaluate_ArgumentsJustUnderTokenCap_InspectedWellUnderOneSecond`
  takes the best of 3 timed runs after a warm-up of the same work (bound stays 1 s), and `TempTree.Delete` retries a
  sharing violation briefly (10 x 100 ms) and clears read-only attributes. Review round 1 (F-01): an always-on
  Platform/Configuration pin added globals that flowed to the helper's references in single-project builds and moved the
  race to Kodemancer.PowerShell and Kodemancer.Core; now conditional. Follow-ups (pre-existing, not fixed here): (a)
  `package.yml`'s Cli publish still builds PowerShell and Core twice (with and without `PublishReadyToRun=true`, the
  reference removes it), same `obj/`, since M1-18c; (b) in `app.yml`'s `Kodemancer.Windows.slnx -c Release` build the
  app's other references (Presentation, Hosting, Core, PowerShell) build Debug through the same
  `ShouldUnsetParentConfigurationAndPlatform`. Tier mechanical. Est. 60.
- [x] **M3-31** Release builds are really Release (orchestrator, 2026-12-11; build, Win CI): M3-30's follow-ups.
  (a) `package.yml`'s Cli publish no longer passes `-p:PublishReadyToRun=true`; the Cli project sets
  `PublishReadyToRun` when `_IsPublishing` (the global `dotnet publish` sets) and a RID are set, so it does not flow to
  the Cli's references and Kodemancer.PowerShell and Kodemancer.Core are one build instance again (the helper's own
  publish still passes ReadyToRun). (b) `Kodemancer.Windows.slnx` lists every project the app, its UI tests and the
  helper reference (Core, Hosting, PowerShell, Presentation, Shell, Testing; AnyCPU on x64 and ARM64), so `app.yml`'s
  Release build builds them Release instead of Debug. `SolutionClosureTests` guards both solutions' closure, the
  AnyCPU mapping, the Cli property and the absence of the flag in workflows. Windows CI confirms the real WinUI build,
  the helper copy, `dotnet test --no-build` on the larger solution and a cold-cache ReadyToRun restore. Tier mechanical.
  Est. 40.
- [x] **M3-40** Steady tests on Windows CI (orchestrator, 2026-12-11; tests, two clock seams and one runner fix, Win CI): tests that failed on the
  loaded 2-core `windows-latest` runner almost every run (Linux green) made deterministic without weakening what they
  prove. CheckEvaluator command limit on an injected `TimeProvider` (`EvalRunner`/`EvaluateAsync`), moved by hand once the
  command recorded its pids; ApprovalBroker `Clock` for `Timeout`/`ResolveGrace`, the stuck-resolve test ordered by
  signals; FrontMatter hostile-YAML parse on its own thread; `SystemProcessRunner` waits (bounded) for a killed tree
  (product fix); a blank UI capture is taken again until drawn (bounded); the memory test prints stage markers. No test
  skipped, quarantined or made Linux-only. Tier normal.

## Open decisions (owner)

None open. Q1-Q6 were answered on 2026-12-10 (see Decision Log).

## Progress

- 2026-12-10: plan written by a planning agent from the BLUEPRINT, the M1/M2 plans and Decision
  Logs, the brand folder, the CI workflows, the solution layout and the eight approved frames of
  the "Kodemancer v1 app mockups" artifact (read directly: frame HTML and canvas notes).
- 2026-12-10: M3-01 spike written on `ci/M3-01` (Windows App SDK 2.7.2, the current stable line;
  CommunityToolkit.Mvvm 8.4.2; FlaUI.UIA3 5.0.0). Throwaway code where the plan puts the real thing:
  `src/Kodemancer.App` (unpackaged, self-contained, `net10.0-windows10.0.26100.0`, real XAML, x:Bind to toolkit
  partial properties), `tests/Kodemancer.App.UiTests` (FlaUI; finds the exe through `KODEMANCER_APP_EXE`, no project
  reference), `Kodemancer.Windows.slnx` (x64 and ARM64 platforms; the runtime identifier follows `Platform`, since a
  solution build cannot take `-r`), and `.github/workflows/app.yml` (`windows-latest`, pushes to `main` and
  `ci/M3-*`): build x64 through the solution; arm64 (also through the solution), publish and a smoke launch of the
  published exe as non-blocking steps; a display-mode raise attempt; the UI test against the build output; and the
  artifact `m3-01-spike-<sha>` (`report.md`, `app-report.json`, `uia-report.json`, `runner.json`, `publish.json`,
  `display-mode.json`, `eventlog.txt` on a crash, the PNGs, plain-text build and test logs; no binlogs, the repository is public). `Kodemancer.slnx` and `scripts/test.sh`
  unchanged; Linux build and full suite green. Results in the next entry.
- 2026-12-10: M3-01 results (`app` workflow; run 48534311403 failed in the test's cleanup, run 48542431107 green on
  `841a5c0`, run 48545702790 green on `ff5410f` with the review probes). Runner: `windows-latest` = Windows Server 2025 Datacenter 10.0.26100, interactive session 2
  (`runneradmin`), .NET SDK 10.0.405. Verdicts later M3 tasks can rely on:
  (a) **Build and publish: proven for x64 and arm64; arm64 execution not tested.** Windows App SDK 2.7.2 (2.x
  line), unpackaged and self-contained, builds with plain `dotnet build Kodemancer.Windows.slnx -p:Platform=x64`
  (45-61 s over three runs) and `-p:Platform=ARM64` (23-24 s), 0 warnings with warnings as errors on. `dotnet
  publish` succeeds for both: x64 520 files, 234.1 MB; arm64 (run 3) 515 files, 252.0 MB; both write the same five
  PRI files (`Kodemancer.App.pri`, `Microsoft.UI.pri`, `Microsoft.UI.Xaml.Controls.pri`,
  `Microsoft.Windows.Workloads.pri`, `Microsoft.WindowsAppRuntime.pri`). No Visual Studio, no MSIX. The slnx maps
  the app to x64/ARM64 and the csproj derives the runtime identifier from `Platform`. The arm64 output was built
  and published on the x64 runner but never launched; running it is an owner check on ARM64 hardware.
  (b) **Launch and UIA: proven.** FlaUI (UIA3) finds the main window 445-548 ms after start (process start to the
  stage's `Loaded` 335-465 ms), finds elements by AutomationId and by Name, reads `AutomationProperties.Name`
  ("Your name", "Greet"), types with the real keyboard ("Kodemancer"), invokes the button (UIA Invoke) and clicks it
  with the real mouse; all round trips correct in runs 2 and 3; the window closed cleanly. Synthetic input works in the runner's
  session, so M3-05 needs no ValuePattern fallback. Start the app with shell-execute (no inherited handles) and
  kill it in `finally` (run 1's lesson, see Surprises).
  (c) **Screen: 1024 x 768 by default, raisable.** Hyper-V video at 1024 x 768; `ChangeDisplaySettings` switches
  it to 1920 x 1080 in a job step (offered modes include 1440 x 900 and 1920 x 1080). After the raise the app
  gets exactly a 1440 x 900 client area (window 1456 x 939 at 0,0: 8 px side and bottom borders, 31 px caption),
  96 DPI, scale 1.0. M3-05 keeps the raise step before the UI tests; other scales are an owner check (M3-20).
  (d) **Capture path for M3-05: PrintWindow cropped to the client area; proven on screen and half off screen,
  not for a window wider than the desktop.** PrintWindow with `PW_RENDERFULLCONTENT` and FlaUI's window capture
  both return 1456 x 939 with identical pixel samples, so the window draws fully (backdrop, chrome) at that size.
  Off screen (run 3, `printWindowMoved`): with the pointer parked outside the window, the window moved to x = -728
  (its left half, which holds the control pane, off the desktop) gave a PrintWindow image whose identical-pixel
  share against the on-screen capture is 1 for the whole image and 1 for the off-screen half (rounded to four
  decimals), so PrintWindow draws the part of the window that is off screen. Not tested: a window covered by
  another window. Oversize: a resize to 2576 x 939 was clamped by Windows to 1940 x 939 (the 1920 px desktop plus
  20 px); PrintWindow drew the clamped window (returned true; pane #202020, backdrop #E8E8E8 at x = 1881, which is
  still on screen), so the 20 px beyond the desktop edge are not separately evidenced. On this runner the widest
  display mode offered is 1920 px (modes include 1600 x 1200 and 1920 x 1080, nothing wider), so a 2560 px client
  width cannot be reached by resizing; M3-05 must either make the app accept a larger window (and prove the
  capture) or cap CI sizes at what fits in 1920 px and leave 2560 px to the owner on hardware. The in-app
  `RenderTargetBitmap` is not the reference path: with the stage's `ActualSize` and the `XamlRoot` both
  1440 x 900, the default render returned 1416 x 900 (24 px narrow, in both themes, all three runs), and asking for
  1440 x 900 explicitly returns 1440 x 900, but those arguments scale the render to fit, so that image is most
  likely the 1416-wide render stretched by 1.7 %, which is useless for pixel comparison. The 24 px cause is not
  established; it does not matter for M3 once window capture is the path. `RenderTargetBitmap` stays usable for
  per-element crops where size is not compared. `winapp ui screenshot` was not needed and not tried.
  (e) **Mica: supported and applied; whether it renders is still not determined on CI; screenshots use a
  deterministic backdrop.** `IsSupported()` true, transparency on (`EnableTransparency` 1,
  `AdvancedEffectsEnabled` true), `MicaBackdrop` (BaseAlt) set without error. The backdrop region sampled #E8E8E8 in
  every window capture of runs 2 and 3 (on screen, off screen and oversize) while the dark pane sampled #202020
  (the dark `SolidBackgroundFillColorBaseBrush`). Why light, now measured (run 3): the runner uses the light theme
  (`AppsUseLightTheme` 1, `SystemUsesLightTheme` 1, `UISettings` background colour #FFFFFF), the application theme
  is Light, and the window's root content has `RequestedTheme` Default and `ActualTheme` Light; only the stage was
  set to Dark. So the backdrop was drawn in the root's light theme under a dark child; that `MicaBackdrop` follows
  the root's theme is the consistent reading, not separately tested with a dark root. Activation: the window was
  activated once (`CodeActivated` at 119 ms) with no deactivation recorded up to the report, and it was the
  foreground window immediately before the captures (`foregroundAtCapture` true), so "an inactive window draws the
  fallback" does not explain #E8E8E8. Still open: whether #E8E8E8 is rendered Mica Alt over the runner's wallpaper
  or a fallback drawn for another reason (the colour was not checked against a source, and a 20 x 20 average cannot
  show Mica's texture). Our #0D1015 fallback was not drawn because `MicaBackdrop` was set. For M3: the theme goes on
  the window's root content so the backdrop follows the app theme; Mica rendering is an owner hand check (M3-17,
  M3-20); screenshot runs set a screenshot mode that replaces the backdrop with the solid brand `background` token,
  so captures are deterministic across runners and comparable to the mockups.
  (f) **Motion: Composition runs, XAML motion is cut short on the runner.** `UISettings.AnimationsEnabled` is
  false on the runner. A Composition implicit Offset animation took 247-260 ms and the explicit control 250-264 ms
  for a 240 ms spec, so composition-thread motion runs. A connected animation starts (`TryStart` true) and completes
  without error, but in 44-48 ms against its 300 ms default (three runs): XAML motion obeys the system setting. CI therefore
  exercises the reduced-motion path; screenshot runs capture settled states, never mid-motion; full-motion checks
  are M3-16's (try enabling animations in the job) or the owner's.
  (g) **Size and cold start.** Publish (self-contained, untrimmed, no ReadyToRun): x64 520 files, 234.1 MB; arm64
  515 files, 252.0 MB. Cold start to a visible window 445 ms (run 2) and 548 ms (run 3) on the runner for a trivial
  window (build output, UI test). The published smoke wrote its report 3.04 s (run 1), 3.07 s (run 2) and 3.09 s
  (run 3) after start. About 2 s of that is the probes' own waiting: 1.4 s of
  fixed delays in `MainWindow.xaml.cs` (500 + 300 + 300 + 300 ms) and about 0.55 s of measured animations
  (implicit 247-259 ms, explicit 250 ms, connected 44-48 ms); in run 2's UI test, `Loaded` (376 ms) to probes done
  (2689 ms) took about 2.3 s, the rest being the captures and the report. So the published app most likely reached
  `Loaded` in roughly 0.7-0.8 s on its cold start; that is an inference across two launches (published smoke,
  build-output UI test) with 100 ms polling, not a measurement. M3-21 measures the real Board.

- 2026-12-10: M3-01 review fixes: the UI-test step writes no dumps (`--blame-hang-dump-type none`, results
  directory under the runner's temp, only `.trx` copied into the artifact); a non-blocking arm64 publish with its
  size; verdicts (a), (d), (e) and (g) corrected or hedged; recorded-only probes for theme, activation, foreground
  at capture and PrintWindow off screen and oversize. Run 48545702790 (`ff5410f`) carried them; the results are
  folded into (a), (d) and (e) above.
- 2026-12-10: M3-03 written (Core, Linux; not yet reviewed). `IDeliveryEvents` (one `Publish(DeliveryEvent)`, sealed
  records carrying ids and codes only, `NoDeliveryEvents` by default) in `Core/Delivery/Events`, passed through
  `RunnerOptions.Events`, `PlannerOptions.Events`, an optional `HostSetupResume`/`PlanReviewer` argument; the CLI and
  composition compile unchanged with no listener. An `EventGuard` wraps the listener: a throw is traced and becomes an
  `event_listener_failed` warning on the run's report (traced only where there is no report), never thrown into the
  engine. Task phase changed, attempt started, needs-you raised/cleared, integrated and spec status changed are derived
  from the state before and after each durable save (`StateEvents.Diff` in `RunState`), so they are raised after the
  write by construction and cover reconcile, `unblock`/`accept`, `setup-done` and final-fix answers; the integration
  service's own writes reach the same diff through `IntegrationRequest.Saved`, so INTEGRATING shows live. Proof entry
  started/finished come from a per-call `Action<ProofEntryProgress>` on `ITaskProof.RunAsync` (index, rerun, outcome code,
  exit code); review started/verdict around each review (every start gets a coded end: approved, changes_requested, a
  review error code, cancelled; the final verification's carries its status code and no task id); spend appended after
  each successful `spend.jsonl` append (executor via `ExecutorRequest.SpendAppended`, reviewer, final verification,
  planner, plan review). `TaskState.Phase` (`EXECUTING`, `PROVING`, `REVIEWING`, `INTEGRATING`, upper case like every
  delivery enum) is folded into the existing writes (attempt start, executor result, green proof, retry, rejection,
  INTEGRATING, reopen) plus two new ones so a resume redraws what reruns (a resumed IN_PROGRESS writes EXECUTING before
  the executor, a resumed review writes PROVING before it proves the HEAD again); it is kept through NEEDS_YOU and BLOCKED
  and cleared at DONE and at a reopen to TODO. Display only: dispatch still reads the status, no gate changed.
  `SpendSummary.PerModel`. Judgment calls: BLOCKED raises needs-you (kind null, the block code) and a proposed final fix
  raises needs-you (kind null, `final_fix_proposed`); the planner raises needs-you for its questions (no task id) and
  spec status `DRAFT` once the checked plan is saved (what `spec.md` holds; approval comes next); plan approval (spec
  state creation) raises nothing yet; the final verification's budget wait writes no state, so it raises nothing; the
  integration's base proof on the candidate raises no proof-entry events (the `IntegrationProof` delegate has no
  observer); a review whose following save fails (a Stopped run) gets no verdict event; `Integrated` carries the
  reviewed SHA, the listener reads the integration commit from Git (DLV-001); the verdict event is `ReviewVerdictGiven`
  (`ReviewVerdict` is the reviewer's enum). For M3-04: the phase wins over the status for active work (IN_REVIEW with
  PROVING is Testing), a null phase maps by status. Tests: event order on the happy path with a listener that reloads
  the state on every task event, rejection and retry, Supervised wait and accept, last rejection, final verification,
  phase at seven crash points and the first move after resume, reconcile's mark-done, throwing listener, no listener,
  old-state JSON, phase round trip, `PerModel`, `ProofRunner` progress, planner questions, `setup-done`.
- 2026-12-10: M3-04 written (Presentation, Linux; not yet reviewed). New `src/Kodemancer.Presentation` (`net10.0`, Hosting
  only, no WinUI, no MVVM package yet: nothing here is a view model) and `tests/Kodemancer.Presentation.Tests`, both in
  `Kodemancer.slnx`. `ProjectSnapshotReader.Read(repo, SnapshotOptions)` returns a `ProjectSnapshot` (project name, branch,
  whether `.kodemancer` exists, the active `LaneView`, queue, ideas, needs-you items, spec problems) read only through
  Core/Hosting readers: `SpecFolder.Load`, `StateStore`, `PlannerStore`, `SpendLog.Read` (`PerModel`), `ProjectGate.IsActive`
  and `RunLock.IsLive` (probe injectable), `GitRefs.Tip` and `GitHistory.FindIntegrationCommit` on `kodemancer/<spec>`. Delivered
  is the integration commit, never the file (principle 3): a commit with a non-DONE state is Delivered, DONE without the
  commit stays in Reviewing with a `done_without_commit` lane problem. `BoardMapping.Place(status, phase, resume, integrated)`
  is the tested table: Todo → Ready; then the phase wins when set (Executing → Building, Proving → Testing, Reviewing and
  Integrating → Reviewing), a null phase maps by status (InProgress, ChangesRequested → Building; InReview, Approved,
  Integrating → Reviewing); NEEDS_YOU and BLOCKED take their phase's column, else their resume status's, else Ready, with a
  badge; integrated → Delivered whatever the rest; a test walks every status × phase × resume value. The lane carries
  "n of m delivered" as numbers (the final-fix task counts once proposed), the running line as data (`RunningKind` Running
  when the lock is live, on the first task in flight that is not waiting, since only that task waits; else Blocked,
  WaitingForYou or Stopped; task, attempt, tier, model, phase), spend against cap (USD,
  cap, unclamped fraction, skipped spend lines) and tokens per model ordered by model name. No display strings: words stay
  the app's (premium bar 1); codes, ids, numbers and the user's titles travel. A corrupt or half-written file becomes a
  `SpecProblem` (its Core code: `invalid_state`, `unterminated_front_matter`, `empty_proof`...) in place of what it would
  draw, a bad task file is left off the lane and reported there, an unreadable folder is `io_error` for that spec only; only
  a folder Git cannot open fails the read (`not_a_git_repository`). `IFileWatch` (real: `FileSystemFileWatch`, recursive,
  renames count for atomic saves, buffer overflow → full reload) and `BoardFeed`: one read on `Start`, then a reread after a
  250 ms quiet period when a board file moves (`.kodemancer/` except `logs/`, `.git/HEAD`, `.git/refs/`, `packed-refs`);
  `BoardState` keeps the last good snapshot next to the coded error, a throwing reader becomes `reload_failed`, a watch that
  cannot start leaves the board readable with `watch_failed`. `Changed` is raised on the timer's thread (M3-07 marshals it).
  Fixtures: `Kodemancer.Testing/Repos/FixtureRepo` builds a real temp repository from data layers (`git.json` commits and
  `files/` copied over, later layers winning; names no tool, M1-14) and `Fakes/ManualTimeProvider` drives the debounce
  without real time; `git.json` may name the folder (the project name on screen). Data under `tests/fixtures/app/` (pinned
  `-text` in `.gitattributes`: the state carries SHA-256 hashes of the LF task files): `invoicer` (specs 011 approved and
  queued, 012 planned with T01-T05, 013 the planner's two questions, 014 the idea, `kodemancer/012` with the T01 and T02
  integration commits), `invoicer-live` (frame 2: running, T03 IN_PROGRESS/EXECUTING at attempt 2, $4.68 of $15.00,
  450k/742k/249k tokens) and `invoicer-blocked` (frame 5: T03 integrated, T04 BLOCKED after three rejections, phase REVIEWING
  as `TaskRun.Reject` leaves it, so the Reviewing column the frame draws); proof lines are plain strings in the task files.
  Frame 2's "Waiting for you" on T03 and its "1 needs you" are not on disk: a command approval waits live in the broker, and
  a parked approval is saved only when the run ends (`TaskRun.Park` returns, the lock goes), so a live lock and a persisted
  NEEDS_YOU never coexist for one run; M3-10 adds the badge from the broker's `PermissionRequested` events. A persisted
  NEEDS_YOU (run ended) is tested separately: Building with the badge, WaitingForYou, a needs-you item. Core: `SpecHeader` (public front-matter read of `spec.md`, so an IDEA spec is told apart before
  `SpecDocument.Parse` asks for sections) and `ProjectGate.Activity` made public. Judgment calls: the cap and the autonomy
  mode are run settings (`deliver --max-usd`, `--autonomy`), not on disk, so the cap is a `SnapshotOptions` input and the mode
  is left to the app; the idea format (status `IDEA`, `title`, `date`) is read here and written by M3-08; queue order is by
  spec id until M3-08's `project.queue.json`; queue status: plan approved (state with an approval), planning (planner in Planning or
  AwaitingAnswers, or no spec.md yet; title from the planner's request), awaiting approval (a spec.md the planner checked,
  still DRAFT on disk because approval hashes it); planner questions count on the queue item, not in needs-you, as frame 2
  draws "1 needs you" with 013's two questions open (M3-10 decides); the fixtures carry no `.kodemancer/.gitignore` (it would
  ignore the fixture's own `specs/` and `state/` in this repository) and the fixture repository is never checked out (fine
  for the read-only board; M3-07's in-process runner will need a checkout and the ignore file); titles follow the long
  forms (frames 2 and 5 abbreviate T03 and T04 differently). For later: each read walks the history once per task
  (`FindIntegrationCommit`), a cost for M3-09's one-second updates and M3-21's measurements. Full suite green on Linux:
  Core 2820, Cli 146, Hosting 46, PowerShell 264, Presentation 65 (new), Testing 81, Shell 14.
- 2026-12-10: M3-07 written (Presentation, Linux; not yet reviewed). `Presentation/Session`: `ProjectSession` (one per open
  project, `IAsyncDisposable`), `IUiDispatcher` (`Post` only, FIFO; the WinUI one is M3-05's), `SessionStatus` (phase, spec,
  last `RunReport`, coded `SessionError`, version) and `SessionRelay` (the one ordered path to the UI thread). The run is the
  real Hosting composition: `DeliveryService.Prepare(..., DeliveryListeners)` and `RunAsync` on a background task, nothing
  composed twice. Hosting gains `DeliveryListeners` (events, an `IApprovalBroker` human, an `IPermissionEventSink`) on
  `Prepare` and `DeliveryComposer.Build` (optional; the CLI passes none and still parks approvals); before it, `Prepare`
  dropped the events and every executor approval parked. State machine: NotOpened → Opening (spec lookup, composition) →
  Running (the runner reconciles, M2-12, then resumes, both under its locks) → Idle (run ended, refused, not ready or
  faulted; `Error` says which); Opening/Running → `RequestClose` → CloseRequested → `KeepRunning` (back) or `ConfirmClose` →
  Cancelling (token cancelled; the runner ends `Cancelled`/`run_cancelled` at its next safe point, an integration's base proof
  is never cut, DLV-068) → Closed; a run that ends by itself while close is requested goes straight to Closed;
  NotOpened/Idle close at once; `CloseAsync`/`DisposeAsync` cancel and await. Closed is the last notification (the relay is
  sealed after it). `Open` resumes `ProjectGate.FindActive`'s spec (none: Idle; one whose run lock is live: refused
  `lock_held` before composing); `Start(spec)` delivers a chosen spec (M3-08's queue, M3-14). Refusals keep Core's codes
  (`lock_held`, `another_feature_active`) and add `ActiveSpecId` (the live spec lock, else the other active spec), since
  Core's same-spec `lock_held` text names a PID; a `Stopped` report with either code (the race past the pre-check) maps to
  the same state. Exceptions: a requested cancellation is a close; anything else is `session_faulted` (redacted
  `Type: message`), traced and written to `.kodemancer/logs/app/session/*.jsonl` (git-ignored, created on the first
  problem); a refused `Post` (`dispatch_failed`) or a throwing subscriber (`session_listener_failed`) is logged and the run
  goes on. Approvals: one `ApprovalBroker` per session ("always" saved in the project's settings), `PendingApprovals` and
  `Resolve(request, decision)` for M3-10. Testing: `FixtureRepo.BuildCheckedOut` (HEAD's tree checked out before the
  layers' files, so worktrees and the hand-off see a clean folder); fixture `tests/fixtures/app/session` ("notes", 021 with
  T1→T2, 022 with T1; proof `git --version`, run by a passing fake runner, resolved on PATH as proofs are). Tests (21, the
  keyed fake of the exit eval behind a `TaskCompletionSource` gate, a queued dispatcher drained on the test thread, no
  sleeps): nothing active stays Idle; a full delivery with every event in runner order on the UI thread and nothing before
  the drain; a kill after T1's integration commit, then open reconciles (T1 DONE from Git, never attempted again) before
  T2; approval requested → pending → denied → resolved, in order; the CLI delivering → app `Open` refused `lock_held`
  naming 021 with the state untouched, app `Start` of 021 (`lock_held`) and 022 (`another_feature_active`) naming 021; the
  app delivering → CLI 022 `another_feature_active` naming 021 and CLI 021 `lock_held`; a BLOCKED 021 refuses 022; close
  asked then kept, confirmed (cancelled, locks free, reopen completes), and overtaken by the run's end; close confirmed while an approval waits (denied, resolved before
  Closed, nothing pending, locks free); a throwing runner
  (faulted, redacted, logged, locks free, reopen completes); dispose mid-run (no task left, idempotent); throwing subscriber;
  refusing dispatcher. Judgment calls: `Open` resumes whatever spec is active, BLOCKED or waiting included (the runner only
  reconciles and stops there, calling no model), and starts nothing when none is (the queue is M3-08's); run settings
  (autonomy, cap, mode) are a `ProjectSessionOptions.Settings` function, not read from disk (M3-04: not stored); the close
  dialog's view is not here, only the phases and `RequestClose`/`ConfirmClose`/`KeepRunning` it binds to; `BoardFeed.Changed`
  is not wrapped here: M3-06 posts it through the same `IUiDispatcher`. Full suite green on Linux: Core 2820, Cli 146,
  Hosting 46, PowerShell 264, Presentation 86 (+21), Testing 83 (+2), Shell 14.
- 2026-12-10: M3-02 written. New `src/Kodemancer.Hosting` (`net10.0`, Core + PowerShell, no console) and
  `tests/Kodemancer.Hosting.Tests`, both in `Kodemancer.slnx` (so `scripts/test.sh` runs them unchanged). Moved with
  `git mv`: `CredentialStore.cs` (`ICredentialStore`, the guarded `WindowsCredentialStore`), `ModelBinder.cs`,
  `ConfigFile.cs` (was `CliConfig.cs`: `CliPaths` renamed `HostPaths`, `KeyResolver`, `ConfigFile.Load`),
  `SessionLog.cs` (plus `SessionLogs`), `Delivery/SpecFolder.cs`; lifted from the commands: `ProjectPolicy` and
  `ModeOverrideStore` (from `RunCommand`), `Delivery/DeliveryComposer.cs` (runner options, composition,
  `LoggedExecutor`/`LoggedReviewer`), `ApprovalService`, `DeliveryService` (`Prepare` then `RunAsync`, so the
  CLI's header still prints before the run; `Unblock`), `PlanService` (loop events to a caller sink) and
  `SetupDoneService`. Services take a console-free `HostContext` (`CliHost.Context` builds it from the CLI's host)
  and return results that carry warnings and the approval commit alongside any error, so the CLI prints the same
  lines in the same order; `HostingError.Binding` keeps config errors worded by the CLI. New: `ConfigFile.Save`,
  an atomic save (temp file and replace through `AtomicFile`, refused as `config_changed` when the file's hash moved)
  that edits the file's JSON tree and keeps every unknown field; comments are not kept, a byte order mark is read
  and not written back, a root that is not an object is refused. `ConfigFile.Load` now also returns the hash of the
  bytes it read, for `Save` to compare. 15 tests moved from `Kodemancer.Cli.Tests`, 21 new. Full suite green:
  Core 2792, Cli 146, Hosting 36, PowerShell 264, Testing 69, Shell 14. Windows not run here (needs `ci/M3-02`).
- 2026-12-10: M3-01b final result (spike on `ci/M3-01b`; app runs 48549421561, 48551157982, 48551857215,
  48553445326 for the prefill, then 48560546370 on `0136d23` for the guidance-only path). Four runs tried to type the command at an
  elevated-style Windows PowerShell 5.1 prompt (runner: 5.1.26100.33822, PSReadLine 2.0.0, launched non-elevated
  through shell-execute in a new console, prompt buffer read back by a test-only probe and the console screen
  read through `AttachConsole`): best result 12 of 14 buffers right with 2 hangs and nothing visible on screen;
  evidence and causes in Surprises. Nothing ran in any of the 56 launches (sentinel marker absent, positive
  control green every time). Shell-execute accepted a 23,923-character command line. The owner chose option (c)
  (Decision Log). The spike now proves that path: `tests/Kodemancer.AdminTerminal.Spike` (plain `net10.0`, in
  neither solution) builds `powershell.exe -NoLogo -NoProfile -NoExit -EncodedCommand <bootstrap>` whose bootstrap
  only prints a constant guidance line; the `admin-terminal` job in `app.yml` launches it five times in a new
  console, waits for the guidance and the prompt on the console screen, checks the shell is still at the prompt
  2 s later, kills it (process tree, must exit within 5 s), and proves the command the user would copy did not
  run (marker absent, positive control creates it). It prints `guidance.json` and `manual-check.ps1` in the step
  "Findings". Result of run 48560546370: 3 of 3 tests passed; `guidance.json` 5 of 5, every run with the guidance
  and the prompt on screen (ready in 512-809 ms), still alive 2 s later, exited within 5 s of the kill, marker absent
  and the positive control creating it (runner 5.1.26100.33822, PSReadLine 2.0.0). The owner hand check below is still
  open.
  **Owner hand check (Windows 11, once, through UAC).** Copy `manual-check.ps1` from the job log and paste its lines
  into a normal, non-elevated Windows PowerShell window (not `pwsh`). (1) UAC asks; answer Yes. (2) A window
  titled "Administrator: Windows PowerShell" shows the guidance line and an empty prompt; nothing ran. (3) Copy
  `([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole('Administrators')`,
  paste it with Ctrl+V: it appears at the prompt without running; press Enter: `True`. (4) Copy two lines
  (`Write-Host one` and `Write-Host two` on separate lines) and paste them once with Ctrl+V and once with a right
  click: record whether either runs a line before Enter (the multi-line paste risk in Surprises). (5) Run the
  script again and answer No: `Start-Process` reports the operation was cancelled and nothing opens. Record the
  results here.
- 2026-12-10: M3-05 written on `worktree-agent-a4a187cc9e5e51d31` (not yet run on Windows CI, not reviewed). The
  M3-01 spike is gone (probes, `MainWindow`, `SpikeTests`); the shell replaces it.
  **Presentation (Linux).** `Shell/` holds the view models and every rule, with CommunityToolkit.Mvvm:
  - `ShellViewModel` covers the page, project, branch, title chip, Needs-you summary, history and Alt+Left, the
    reduced-motion switch (saved preference; the command line wins for the run and is never saved), and the scene word
    the harness waits on.
  - `StartViewModel` drives S1-S3b. The checklist follows the owner's order. `CanPlan` and
    `PlanBlockedCode = no_model_connection` stay off until a connection exists. "Open Settings" navigates to Settings.
  - `BoardHostViewModel` hosts S4, S5 and S7 plus a coded failure; lanes, cards, queue and ideas stay M3-06's.
  - `GitRepositoryCreator` reads `user.name`/`user.email`, then runs exactly `git init` and
    `git commit --allow-empty -m "Initial commit"`, with no shell, no prompts and a 30 s kill.
    - A missing identity stops with `git_identity_missing` before anything is written. The app never sets the identity.
    - Other failures: `git_not_found`, `git_init_failed`, `git_commit_failed`. A repository or a subfolder of one is
      refused with `git_init_refused`.
  - `ProjectOpener` sorts a folder into: repository, not found, not Git, or inside a repository (opened at the root
    only; no nested init is offered).
  - `RecentProjectsStore` keeps `recent.json` (10, newest first). Preferences live in `preferences.json`.
  - `LaunchOptions` takes a path plus the harness switches `--screenshot`, `--theme`, `--client-size`, `--data-dir`,
    `--report`, `--now`, `--hold-loading`, `--reduced-motion` and `--spend-cap`; bad input is `invalid_argument`.
  - `MotionCatalog` (guide §7, S10):
    - Appear is 180 ms decelerate with a 6 px rise.
    - The chip cross-fades over 120 ms.
    - The skeleton appears only after 300 ms.
    - Reduced motion is a 100 ms cross-fade and the nav indicator moves instantly. Motion is reduced when Windows has
      animations off or the switch is on.
  - `ShellText` holds every word, exactly as the frames show it.
  - `Theme/TokenThemeGenerator` builds `Themes/Tokens.xaml` from `tokens.json`:
    - Dark (`Default`), Light and HighContrast, the latter on system colours.
    - Derived `contentPane` and `onBrand`.
    - NavigationView and text overrides.
    - The two font families.
    - A missing or bad token fails with its name.
  - A test keeps the committed `Tokens.xaml` equal to the generator's output (`KODEMANCER_REGENERATE_THEME=1`
    rewrites it).
  **App (Windows).**
  - `ShellWindow`:
    - a 40 px title bar drawn by the app (mark, Kodemancer, project, branch, status chip with spend and bar; caption
      buttons in token colours);
    - NavigationView: 248 px pane; a 48 px rail below 1280 px (S9); the Board badge; the Needs-you card above
      Settings, which becomes a rail button with a badge;
    - the page host and the S3b overlay;
    - keys Ctrl+O/1/2/3/4/,/N, Alt+Left and Esc;
    - Mica Alt with a fallback to the token background (solid in screenshot mode);
    - the theme set on the root content;
    - the client size and a minimum of 1024 x 640;
    - the scene report (scene, requested/actual/system theme, backdrop, activation, animations, reduced motion,
      sizes, dpi, pane).
  - `Views/` holds StartView, CreateGitDialog, BoardView, SettingsView (the reduced-motion switch), PageHost and
    BrandMark (`mark.svg` as paths).
  - Composition motion comes from the catalog and is skipped in screenshot mode.
  - Seams: DispatcherQueue, the Windows App SDK folder picker, clipboard, Explorer, and a pinned clock for `--now`.
  - Fonts and notices: `docs/brand/FONTS.md`. `.gitignore` excludes no font, so both TTFs and their OFL texts are
    committed.
  **UI tests.** `Scenes` is the scene runner:
  - Fixture repos (M3-04 layers plus a new `invoicer-damaged` with a truncated `012.json`) are placed under `C:\dev`.
  - Each scene gets a private Git config and `APPDATA`, and a seeded recent list.
  - The app is shell-executed and killed with its tree in `Dispose`.
  - Each scene waits until the reported scene has settled, then captures with PrintWindow cropped to the client area to
    `screens/<screen>-<state>-<theme>-<size>.png`, plus the scene's JSON.
  - Assertions run after the capture: client size, not blank, actual theme, the screenshot backdrop, and a UIA name on
    every enabled focusable element.
  - 19 captures:
    - start first-run: dark and light at 1440 x 900, dark at 1024 x 640 and 1880 x 1000;
    - start recent and not-git: dark and light;
    - create-git: confirm, identity-missing, created → new project;
    - board: new-project dark/light, loading, state-damaged dark/light, live at 1440 x 900 and 1024 x 640 (rail),
      blocked light.
  **CI (`app` job).**
  - Build x64 (unfiltered output); arm64 is non-blocking.
  - Raise the display, then run the scenes with `--blame-hang-dump-type none` and results under `RUNNER_TEMP`.
  - Step and job timeouts; leftover app killed; reports and event log printed.
  - Artifact `kodemancer-screens-<sha>`.
  - The last, always-run step prints each PNG as base64 between `=====BEGIN-PNG <path> <bytes>=====` and
    `=====END-PNG=====`. Images are at most 1440 px wide and under 400 KB, with `=====PNG-COUNT n=====` before and
    after.
  - The `admin-terminal` job is unchanged.
  **Linux checks.** The full suite is green: Core 2820, Cli 146, Hosting 46, PowerShell 264, Testing 81, Shell 14,
  Presentation 175 (110 of them M3-05's: shell 82, XAML 9, theme generator 19). `AppXamlTests` checks the XAML the Linux build cannot compile:
  - well-formed files;
  - every Km resource defined;
  - every `ShellText`/`ShellCodes` member, `Ui` function, `ViewModel` path and handler present;
  - the S3b commands equal what runs;
  - each font's family equal to its `#Family`.
  The App and UI-test C# also compiled against the real Windows App SDK on Linux, with stubs for the XAML-generated
  parts; that cannot check XAML.
  **Size.** About 4,050 lines of product code (Presentation `Shell/` and `Theme/`, the app, the CI YAML, the generated
  `Tokens.xaml` included) and 1,900 of tests, against an estimate of 700.
  **Open for review: words and decisions no frame draws.**
  - Needs-you words for kinds other than approval and blocked.
  - The "Analyze project" step and the disabled-planning wording (the S1 frame says "Plan a feature in
    Conversation"; New feature and Ctrl+N still go to Conversation, where M3-14 shows the blocked state).
  - The Settings switch copy ("Reduce motion").
  - The folder-not-found card.
  - Frame 2's "Approve a command · 1 needs you" needs the in-process broker (M3-07/M3-10); on disk the live fixture
    has nothing waiting.
  - The spend cap comes from `--spend-cap` until M3-07 reads it from the run.
  - Caption buttons are Windows' 32 px standard height inside a 40 px bar.
  - Icons are Segoe Fluent Icons glyphs (the same design as Fluent System Icons).
  - 2560 px stays an owner check (M3-01).
- 2026-12-10: M3-06 written on `worktree-agent-a2408173399da8cee` (not yet run on Windows CI, not reviewed). The board
  is read-only and live: every reload from `BoardFeed` (debounced file watch) projects through `BoardMapping` and
  `QueueOrder` into display records, and the lane view model updates its cards in place by task id.
  **Presentation (Linux).**
  - `BoardText` holds every board word, taken from the main frames (`Board.png`, `BoardLight.png`) and the slices.
    The main path uses plain words only: "in line", "First try", "Stuck", "Waiting for you", "spending limit". It shows
    no spec or task ids, model names, tiers or tokens; `BoardPlainWordsTests` guards this on the three fixtures.
  - `BoardDisplay` is the pure projection: lane, cards, queue rows, ideas and the no-feature body.
    - Cards follow slice S8. A task in flight (Building, Testing, Reviewing) or with a badge is full; the rest are one
      line.
    - Badges: NEEDS_YOU is "Waiting for you" (warning), BLOCKED is "Stuck" (error), CHANGES_REQUESTED is
      "Changes requested" (info).
    - A stuck card shows "Turned down n times" when it has rejections; otherwise the try. Spend shows only when above
      zero.
  - `LaneViewModel` keeps one `CardViewModel` per task id across reloads and raises `Moved` for column changes within
    the same feature; a different feature starts fresh. `Digest` (`T03:Testing,...`) goes into the scene report.
  - `BoardHostViewModel` adds the lane, the in-line list, the ideas and the S6 no-feature state (scene word
    `board:no-feature`). An S7 error card keeps the lists and leaves the lane out. The M3-05 states (S4, S5, S7,
    loading) are unchanged.
  - The feature number is gone from the title-bar chip, the recent rows and the Needs-you card. The chip says
    "Building", "Waiting for you", "Stuck" or "Stopped"; the card says "A task is stuck · <feature name>". The header
    reads "invoicer · 1 being built · 2 in line · 1 needs you".
  - `MotionCatalog` adds three S10 moments:
    - a card changes column: slide, 240 ms, decelerate;
    - a card reaches Delivered: cross-fade, 240 ms, decelerate, with a 40 ms Confirm stagger;
    - progress and spend: cross-fade, 120 ms, linear.
    Reduced motion is the existing 100 ms cross-fade for all three.
  **App (Windows).**
  - `LanePanel` is one panel for all cards: seven equal columns and a dashed slot in each empty column. A card keeps its
    element when it changes column, so `Motion.Moves`' implicit Composition `Offset` animation (`this.FinalValue`) slides
    it. The implicit animation is switched on after the card's first layout, so a card never slides into its first place.
  - `LaneView` handles the moves. A moved card sits above its neighbours; under reduced motion it cross-fades in place.
    A card reaching Delivered runs `Confirm`, the success check fading in after the 40 ms stagger. Progress and spend
    cross-fade with tabular figures and never count. The Needs-you slot is reserved and empty (M3-10).
  - `CardView` is focusable, named "title · column · badge · try · spend", in compact and full sizes.
  - `BoardListsView` shows the in-line rows (position, title, detail, status, a disabled "Open") and the idea cards.
  - The Guided | Autonomous switch is drawn read-only.
  - `MotionGate` carries screenshot mode and reduced motion: nothing animates in screenshot mode.
  - The chip's spend uses tabular figures.
  **UI tests.**
  - The live scenes hold a real run lock from the test host (`SceneWorld.LiveRun`), so the board reads as running. The
    fixture lock names PID 4242, which the real probe reads as stopped.
  - New: `board-no-feature` dark and light, and `board-live-update-dark-1440x900`.
  - In the live-update scene, the scene renames a copy of the new `invoicer-live-proving` 012.json (T03 IN_REVIEW,
    PROVING) over the state file. It then waits, bounded, for the digest `T03:Testing`, checks through UIA that the card
    named "Stream large exports in pages of 1,000 · Testing…" is centred between the Testing and Reviewing headers, and
    captures. It uses no sleeps beyond the existing settle check.
  - Board live (1440 x 900 and the 1024 x 640 rail) and the light blocked board keep their M3-05 names. That makes
    22 captures.
  **Linux checks.**
  - `AppXamlTests` now also checks every `x:DataType` template's paths and `Ui` arguments, and `BoardText` members.
  - The App and UI-test C# compiled against the real Windows App SDK with stubs for the generated parts.
  - Full suite green: Core 2820, Cli 146, Hosting 64, PowerShell 264, Testing 83, Shell 14, Presentation 273.
  **Size.** About 1,230 product lines added (Presentation about 560, App about 670) and 830 test lines, against an
  estimate of 600. That is over the 30% rule: a decision for the orchestrator.
  **Deviations from the mockups (open for review).**
  - Cards keep the fixture's task titles ("CSV serializer"), not the frames' short ones ("CSV rows"). The lane names the
    feature by its spec title, not "CSV export".
  - In-line details omit "about $4 – $6 · limit $10.00": no estimate is on disk.
  - The approval and stuck panels (prose and buttons) are not drawn; their slot is reserved (M3-10). Frame 2's "Waiting
    for you: a command" needs the broker.
  - "Open" is drawn disabled and the mode switch read-only.
  - Confirm resolves the check's colour only, not the border's: S10 names both, but the main frame's Delivered cards
    keep the plain border with a success check.
  - The S6 no-feature panel has plain words and no actions, and no "Last delivered" line (nothing on disk names it).
  - The running chip says "Building" (main/Settings frame). A stopped run says "Not running right now" and the chip
    says "Stopped"; no frame draws either.
  - S7 error chips keep "012 can't be read" (M3-05's state).
  **Windows CI must confirm.**
  - The XAML compile of the four new views.
  - `Typography.NumeralAlignment` applies.
  - The lane at 1024 px, and `VariableSizedWrapGrid` as the ideas' items panel.
  - The UIA names of cards (`CardView` has its own automation peer, a Group). Rows have no name of their own since
    review round 1 (Narrator reads their texts). The disabled "Open" is not focusable, so the name check does not
    reach it.
  - That the live lock reads as running in the app.
  **Owner or manual check (CI cannot see it).** Every scene runs in screenshot mode, where nothing animates. So CI never
  runs the implicit `Offset` slide on a `LanePanel` arrange change, the Confirm fade, the progress and spend
  cross-fades, or reduced motion switched on mid-session.
- 2026-12-10: M3-06 review round 1 (CHANGES_REQUESTED), fixed on the same branch.
  - **F-01** (figures blinked on every reload). `LaneDisplay` holds a fresh card list, so each reload replaced
    `Display` and `LaneView` cross-faded the progress row and the spend every time a state file was saved, even when
    nothing shown had changed. Fix: `LaneViewModel.Compare(before, after)` names the groups whose shown figures really
    differ (`LaneFigures.Progress`: Progress, Running, RunningTone; `LaneFigures.Spend`: Spent, Limit, SpendFraction).
    `Apply` raises `FiguresChanged` once, after `Display` holds the new words, only for the same feature read again
    (never on a first read, another feature or a cleared lane, like `Moved`). `LaneView` fades only those groups.
    Tests: a fresh identical read reports nothing, a spend-only change reports only Spend, a card move with the same
    figures reports only the move, each field maps to its group.
  - **F-02** (live regions never announced; premium bar 5). `LiveSetting` and `Name` sat on StackPanels, which have no
    automation peer, and nothing raised `LiveRegionChanged`. Fix: the live regions are now the "Spent" TextBlock
    (`SpendLive`) and the progress TextBlock (`ProgressLive`); `LaneView` raises `LiveRegionChanged` on their peers on
    the same `FiguresChanged` condition, once per real change and whether or not motion is on. The spend name is plain
    words: "Spent $4.68 of the $15.00 spending limit" (was "Spent $4.68 / $15.00"); `LaneDisplay` now carries the limit
    (`Limit`, "$15.00") and draws `Cap` ("/ $15.00") from it.
  - Notes fixed: `Apply` no longer throws on a task id read twice (the first wins; `LaneView.Sync` is safe too, as the
    lane never holds a duplicate); the In line and idea rows lost their `AutomationProperties.Name` on a Border (no
    peer; Narrator reads the row's texts), and with it `QueueRow.AutomationName` and `IdeaRow.AutomationName`; the
    mode switch's name moved from its Border to the "Guided" text; the live-update scene checks the card's place inside
    a bounded poll (`AppSession.WaitUntil`, 30 s) instead of one look.
  - Linux checks: full suite green (Core 2820, Cli 146, Hosting 64, PowerShell 264, Testing 83, Shell 14,
    Presentation 285); the UI-test project builds on Linux (`EnableWindowsTargeting`); `LaneView` and `CardView` code-behind
    compiled against Windows App SDK 2.7.2 with stubs for the XAML-generated fields. XAML compile, the Narrator
    announcements and the fades stay Windows CI and owner checks.
- 2026-12-10: M3-24 engine part written (Core + Hosting + Presentation data, Linux; not yet reviewed). The UI part
  remains: the consent dialog, the Autonomous badge, the "Decided alone · N" chip and the Pause button, after M3-06.
  Supervised and Guided are unchanged; everything below applies only in Autonomous.
  - (0) Consent: `Hosting/Delivery/AutonomyConsent.cs` (`state/project.autonomy.json`: scope project or feature,
    who from the Git identity, when, spending limit). `DeliveryServices.Allowed` refuses Autonomous without it
    (`autonomy_consent_missing`), refuses a cap above the limit (`spend_limit_above_consent`), and otherwise makes
    the limit the spec cap. Plan self-approval waits without consent. The CLI has no way to record consent yet.
  - (1) Full auto is forced. `AutonomousApprovalBroker` denies the dangerous class through the existing classifier and
    folder boundary, records `CommandDenied`, and tells the agent to go another way. Opaque doubts (shells,
    interpreters, build tools) run unattended since review round 1 (F-04), unless a target is computed at run time
    (round 2, F-07).
  - (2) `ScopeWriteGate(acceptOutside)`: out-of-scope writes go on (never `.kodemancer/`). The reviewer is told the
    files, and approval records `ScopeAccepted` with them in the receipt.
  - (3) `ITaskRewriter`/`ModelTaskRewriter` (planner tier): after a Quality block, one rewrite (title, objective,
    added criteria, added scope, tier; the original criteria stay) and one more attempt. Then the feature is parked.
  - (4) `CarefulAnswer`: a question takes the first option, which the prompt and tool schema ask to be the most
    careful. Without options the agent changes the least. needs_scope goes ahead and the reviewer judges. Repeated
    asks stop at MaxInterruptions.
  - (5) Weakened checks become a rejection with a `WC-n` finding.
  - (6), (7) A Blocked or Needs-you end parks the feature (`SpecState.Parked`). `ProjectGate.HoldsSlot` and
    `QueueOrder.NextApproved` skip it, so the queue goes on; a parked feature can still be answered and restarted.
    The spec budget parks only that feature.
  - (8) `SpendLimitWarning` (`spend_limit_80`) is sent once per run.
  - (9) `ProjectPause` (`state/project.pause.json`) and `ProjectSession.Pause/Resume`. A run stops at a safe point
    and nothing starts while the project is paused (`project_paused`).
  - Every decision taken alone is recorded in `TaskState.DecidedAlone` and the receipt (kind, reason, time, redacted
    details). The board exposes it as `TaskCard.DecidedAlone`.
- 2026-12-10: M3-24 review round 1 (engine part): 3 reviewer findings and 3 from the orchestrator, all fixed in one
  commit on the task branch (box not ticked; the UI part remains).
  - F-01 (High) The planner's rewrite was never cleared, so after `revise_task` and a new approval the old rewrite still
    replaced the human's file. Fix: `TaskRewrite.FromHash` binds it to the approval it was made from. It applies only
    while the task's approval hash and the file's hash both match. A human reopen (`retry`, `retry_higher_tier`,
    `revise_task`) clears it, and so does approving a changed file (`ApprovalService.Refresh`). `continue` keeps it,
    because the same attempt resumes. A stale rewrite never takes the place of a new one.
  - F-02 (Medium) A Pause (`CancelRun`) dropped the commands denied in the cancelled session. Fix: the broker hands each
    denial to the runner as it happens (`ExecutorRequest.DecisionTaken`), and the runner saves it at once, so a kill
    keeps it too. The cancelled branch also saves the session's decisions. The end of the session writes the same list
    from the attempt's start, so nothing is counted twice.
  - F-03 (Low) The rewrite check now applies the task file's rules: the title is one line (the commit subject,
    DLV-063). Scope globs are relative, with no root, drive, UNC, `~` or `..`, no control character, and never
    `.kodemancer/` or `.git/` (`PlanCheck.CoversReserved`). A refused rewrite still parks with `rewrite_invalid`.
  - F-04 (orchestrator, owner decision) Opaque doubts now run in Autonomous: `DangerAssessment.OpaqueOnly` and
    `PolicyCommandGate.RunOpaqueDoubts`, on both the native and the PowerShell path, announced (LTP-085), with no
    decision recorded. A doubt with an LTP-082 fact still goes to the broker and is denied and recorded. That covers a
    path on the root, a path that cannot be placed inside, and a protected path, in the tokens or in a wrapper's
    expanded text (`sh -c 'cat /etc/passwd'`). The same holds for exclusions, out-of-root arguments, git and search
    whitelist misses, and protected writes. Full auto outside Autonomous is unchanged.
  - F-05 (orchestrator) The runner reads the pause file (`RunnerOptions.Paused`, wired by the composer for the app and
    the CLI). It checks before every executor or reviewer session (a task, an attempt, a test-cycle retry, the next session of an
    attempt, a review), never during an integration, and stops with
    `Stopped`/`project_paused`, which is not a park. CLI `deliver` exits 2 when paused, before or during the run. A
    coded refusal prints as `error: <code>: <detail>`. The exit-code table and the README say so.
  - F-06 (orchestrator) Autonomous with a model the catalog has no prices for is refused up front:
    `DeliveryService.Allowed(settings, binder, tasks)` returns `autonomy_needs_priced_model`. It covers the executor
    and reviewer of every tier the tasks can reach and the planner that rewrites. Before, each queued feature parked
    on `budget_unpriced`. The session test sandbox's deep tier moved to a priced model (`claude-opus-4-5`).
  - Deviation 11's missing test was added: `plan` in Autonomous without consent waits with `autonomy_consent_missing`.
    On the same fixture with consent, it approves itself. Optional item done: the rewriter's planner call counts for
    the live spend and the 80% warning.
- 2026-12-10: M3-24 review round 2 (engine part): F-07 (High) fixed in one commit on the task branch (box not ticked).
  - F-07 F-04's `OpaqueOnly` took shell code whose target is computed at run time as contained, because
    `PathFacts.Of("$HOME")` yields no fact, and nothing confines writes at run time (the Job Object limits processes,
    memory and time; `PosixCommandRunner` has no caps; the folder boundary is a static text check). So
    `bash -c 'rm -rf $HOME'`, `sh -c 'cd && rm -rf *'` or `cmd /c "rd /s /q %USERPROFILE%"` ran unattended. Fix:
    `DangerClassifier.ComputedTarget` (in `DangerClassifier.ComputedTargets.cs`). A shell, wrapper or interpreter
    doubt is opaque-only only when no token of the command or of what it expands to has dynamic text (`$`, `${}`,
    `$(...)`, backticks, `%VAR%`, `!VAR!`, `$env:`), no word starts with `~`, and every folder change (`cd`, `chdir`,
    `pushd`, `Set-Location`/`sl`, `Push-Location`, cmd's glued `cd..`) names a literal folder inside the project
    (not bare, `-`, `+N`, absolute, or with a `..` segment, since each climb starts where the previous change left;
    `popd` always counts). Wrapped code that cannot be read counts too. Words are read across a whole command, so
    `then cd` and code left in one token (`find -exec sh -c '...'`) are caught. A shell or interpreter started by a
    program the expansion does not walk (`npm exec -- bash -c '...'`, `pnpm exec sh -c '...'`) is expanded on its own;
    a computed target there is a doubt that is never opaque-only (in Full auto outside Autonomous it now goes to the
    judge or the human instead of running: the one change outside Autonomous, stricter, only for these commands).
    Hardening: inline interpreter code (`python -c`, `node -e`, `ruby -e`, `perl -e`, `php -r`) with `~`, `$`, `%`,
    `..`, an absolute path or a home or environment word (`expanduser`, `homedir`, `USERPROFILE`, `getenv`,
    `environ`...) is denied. Such commands now go to the broker in Autonomous (`CommandDenied` recorded) on the native
    and PowerShell paths. A plain program with a literal `$HOME` argument still runs, since no shell expands it. A
    `.cmd`/`.bat` target refuses `%` and `!` in its arguments (BatBadBut) before any mode applies. `wsl rm -rf ~` and
    `make -C ~/x` never ran: LTP-069 already denies a `~` argument, so they stay a policy denial or refusal, not a
    recorded decision. Comments that said opaque text is "left to the Job Object and the folder boundary" now say what
    each one does. Guided and Supervised are unchanged. Newly denied in Autonomous, by the rule as written: any `$` under
    an interpreter or build tool (`awk '{print $1}'`, `sed 's/a$/b/'`) and `sed -e` scripts with `..` or `/x`.
- 2026-12-10: M3-25 items 2-5 written on the task branch (box not ticked; item 1, the Claude 5 family prices, on hold
  until the owner provides a verified source).
- 2026-12-10: M3-25 review round 1: F-01 and F-02 fixed in one commit on the task branch (box not ticked; item 1
  still on hold).
  - F-01 `restart_refused_approved` and `spec_in_delivery` came back as `PlannerEnd.Failed` and `plan` exited 5,
    which the table reserves for provider failures. `PlanCommand.FailedExit` maps refusals made before any model
    call (those two, the two new restart codes, `invalid_id`, `spec_folder_exists`) to 2 and a planner `io_error` to
    1; other failures keep 5. The exit table and README list the `plan` codes. Open: `planner_unavailable` (the Deep
    tier cannot be bound, e.g. a missing key) still exits 5 while the table's row 2 says a missing key is 2; left for
    the orchestrator.
  - F-02 `plan S1 --restart` with no request discarded the planner state and the draft folder, then paid for a model
    call on an empty request; `--restart` with `--answer`/`--decide` also discarded and ignored the answers.
    `PlannerSession` now refuses both before anything is deleted: `restart_needs_request` and `restart_with_answer`
    (exit 2). Tests check that the state file and the draft folder survive and that no model turn ran.
  - Notes: N-2 README and the CLI hint say `--restart` discards the draft, including your edits; N-3 the
    `--test-keys` wording now says retries may apply within the 30 s limit (they do: same transport); N-1 recorded in
    the Decision Log.
- 2026-12-10: M3-25 item (1) done from models.dev (`https://models.dev/api.json`, fetched 2026-12-10), owner-approved
  source: the snapshot gains `claude-opus-5-5`, `claude-sonnet-5-5`, `claude-haiku-5-5`, `claude-opus-5` and
  `claude-sonnet-5` (lab anthropic, 1M context, 128k output), fields copied from the JSON entries; `_source` records
  the exception. The reader now honours models.dev `cost.tiers` of type `context` (`ContextTier` on `ModelPricing`):
  a call whose prompt exceeds the threshold is priced entirely at the tier rates (Haiku 5.5 above 100k tokens);
  other tier types are ignored, a malformed context tier makes the cost invalid. Tests: prices and limits per id,
  a known spend, the Haiku tier, `--max-usd` binding without `pricing_unknown`.
- 2026-12-10: M3-27 Core + Hosting + Cli parts written (box stays unticked: the app's Settings part, the
  "Show details" age and `SessionModels.DefaultCatalog` switching to the live catalog wait for M3-15).
  Hosting `CatalogService`/`CatalogStore` (`Kodemancer.Hosting.Catalog`): local copy `catalog.json` in the per-user data
  folder (`HostPaths.DataDirectory`: `%LOCALAPPDATA%\Kodemancer`, else XDG data or `~/.local/share/kodemancer`; folder,
  HTTP handler and clock injectable on `HostContext`), the fetched document plus a `_kodemancer` key
  (`fetchedAt`, `sourceUrl`) the tolerant loader skips; atomic save; a concurrent writer is not an error. Load order:
  copy, else snapshot. `EnsureFreshAsync` (older than 24 h or never fetched), `EnsureConfiguredAsync` (a tier's model
  missing under its connection's models.dev provider: one fetch per service; unknown provider skipped), `RefreshAsync`.
  Fetch: one GET of `https://models.dev/api.json`, User-Agent `Kodemancer` only, 20 MB cap counted while streaming,
  15 s timeout over headers and body, system proxy; codes `catalog_fetch_failed`, `catalog_fetch_timeout`,
  `catalog_fetch_http_<n>`, `catalog_too_large`, `catalog_invalid`, `catalog_empty` (valid JSON with no usable model,
  e.g. `{"error":...}`), `catalog_no_data_folder` (nothing fetched). A failure or bad document keeps the old copy.
  The live document has no `lab` (checked on the real api.json: 0 of ~10k entries), so an entry without one takes the
  snapshot's lab for the same provider and id; and 8 snapshot ids are no longer listed live (`claude-sonnet-4-5`,
  `deepseek-chat`, `deepseek-reasoner`, `qwen3-coder-plus`, OpenRouter `google/gemini-2.5-pro`, three Ollama names),
  so snapshot entries absent from the live document are kept as a fallback (`ModelCatalog.WithFallback`, `IsFallback`;
  their receipts say "embedded snapshot"). A model only in the live catalog has an unknown lab (fails closed; set
  `lab` on the connection). A model still missing from a copy under 1 h old is not fetched for again
  (`UnknownModelFloor`), since the CLI builds one service per command. Core: `CatalogProvenance` on `ModelCatalog` (data only);
  `PriceLog` (`.kodemancer/state/<spec>.prices.jsonl`): `deliver` records each bindable model's price source and catalog
  date, or no price found, and `RunnerReceipt` puts the records in force for the task's models from its first attempt to integration
  (an unpriced and a later priced record both) into the receipt's new `prices` field (persisted, so a resumed run builds the same receipt; empty in older receipts). `price_unknown`
  (`PriceNotes.NoPriceFound`): "No price found for <model> on <connection>; spend shows as $0" in `config check`, after
  `run`, in `report` (with a `Prices:` source line) and on stderr after `receipt`. The `pricing_unknown` and
  `autonomy_needs_priced_model` refusals are unchanged. CLI: `catalog refresh` (exit 5 when the fetch fails);
  `config check` prints `catalog: <source>, fetched <date> (<age>), <n> models`; run/deliver/plan/eval/models refresh a
  stale catalog first and warn on a failed fetch. Test hosts (`CliSandbox`, the eval host) use an offline
  `FakeCatalogHandler`. Follow-up: an OpenAI-compatible connection's own `/models` prices (OpenRouter) are not read;
  models.dev's `openrouter` provider covers it for now.
- 2026-12-10: M3-27 review round 1 (CHANGES_REQUESTED, F-01..F-03 plus notes 1-5) fixed; box stays unticked (the app
  part waits for M3-15). F-01 (High): `CatalogService.FetchAsync` codes every non-cancellation exception of the fetch as
  `catalog_fetch_failed` (the `InvalidDataException` of a corrupt gzip body under automatic decompression escaped to
  the CLI's catch-all, exit 1); caller cancellation is still thrown, also when it surfaces as an `IOException`. F-02
  (Medium): `package.yml` "Smoke - config check" runs offline: `LOCALAPPDATA` under `RUNNER_TEMP`, seeded with the
  embedded snapshot plus a `_kodemancer.fetchedAt` of now; the step fails if the copy's hash changes, a refresh is
  attempted or the seeded copy is not used (no other workflow step runs a catalog command: `--help` and the helper do
  not, `app.yml` runs the UI scenes, `ci.yml` the fake-handler suite). F-03 (Medium): `ModelCatalog.FallbackSource`
  keeps the snapshot's `_source` through `WithFallback`; `ModelCatalog.IsUnverified(model)` reads the entry's own
  source; `price_unverified` (`PriceNotes.UnverifiedFallback`) is said per model whose entry is a fallback from the
  unverified snapshot in `config check` (tiers and reviewer), after `run`, with `run --max-usd` (whose existing warning
  now tests the entry, not the catalog) and on stderr for `deliver`/`plan --max-usd` (per configured tier);
  TESTING-WINDOWS "Known limits" and README corrected. Note 1: a failed fetch is recorded in `catalog-attempt.json`
  (time and code); for `FailureBackoff` (1 h) the automatic refreshes do not fetch and report the recorded code with
  `BackedOff` (the CLI's warning says the wait and that `catalog refresh` tries now); `catalog refresh` always tries,
  a success clears the marker. Note 4: `catalog_suspicious`: a document with under half the local copy's own models, or
  under `MinModels` (20) while the copy had at least that many, never replaces it. Note 5: `catalog_save_failed` says
  the fresh catalog is in use but could not be saved (CLI and `catalog refresh`). Note 2: `CatalogStore.Compose` and
  its metadata reader parse with `ModelCatalog.DocumentOptions` (trailing commas), as `Parse` does. Note 3 is a
  follow-up, not done: `PriceLog.For` still keys by model id, because the attempt log, the reviewer model and
  `SpendSummary.PerModel` carry no connection (the reviewer's spend entry has an empty connection), so keying by
  connection + id needs the connection recorded in those first (two connections serving the same id would share
  their price records until then).
- 2026-12-10: M3-27 review round 2 (CHANGES_REQUESTED, F-04 plus notes 1-3) fixed; box stays unticked. F-04 (Medium):
  `deliver` and `plan` now always name each configured model kept from the unverified snapshot (`price_unverified` on
  stderr), not only with `--max-usd`: Autonomous caps spend at the consent's `SpendLimitUsd` without one, and the spend
  shows later in `report` either way (test: an Autonomous consent with a limit, no `--max-usd`, a fallback model). Note 1:
  `CatalogService.RecentFetchHint`: when a configured model is missing under a known provider and the copy is younger than
  the 1 h floor (so no fetch ran for it), `config check` (tiers, reviewer) and `run` add "catalog fetched <n> min ago;
  `kodemancer catalog refresh` to retry" under the `price_unknown` line. Note 2: `catalog refresh --accept-smaller`
  overrides `catalog_suspicious` (automatic refreshes never do); without it the error names the flag (exit 5). Note 3:
  `catalog-attempt.json` is written through `AtomicFile` (temp file and replace), as the copy is.

- 2026-12-10: M3-24 UI part A written (Presentation + App; not yet reviewed; box not ticked). Scope: the live
  Guided | Autonomous switch, the consent dialog (gap2/AutonomousConsent) and the "Decided alone · N" chip.
  - Switch: the snapshot carries the feature's own consent (`LaneView.Consent`, read by `LaneProjection` through
    `AutonomyConsents.For`, feature scope only; a project consent, none or an unreadable file reads Guided and is never a
    `SpecProblem`, so S7 does not hide the lane). `BoardHostViewModel.IsAutonomous` follows it; the feed already watches
    `state/`, so a recorded or withdrawn consent comes back on the next reload. The segments are two named buttons with
    UIA ItemStatus "Selected" (Narrator) and the help text "How this feature runs: …". Autonomous opens the dialog;
    Guided while Autonomous withdraws the feature's consent at once (no dialog), with a plain line and the code if the
    save fails (fail closed: Autonomous stays). M3-06 follow-up (b) is done.
  - Dialog (`AutonomyConsentViewModel`, `AutonomyText`, `AutonomyConsentDialog`): the frame's title, intro naming the
    feature, five rows with the frame's icons (XAML paths from the mockup's SVG), the spending limit field, the two lines
    and the footer. "To stop" names Pause "at the top of the window" (owner, gap3: Pause lives in the title bar). The
    limit is optional: prefilled with the run's cap when there is one, else empty, which records no limit. A typed limit
    takes "$15", "15.00", "$1,000.50" (a comma only as a strict thousands group, review F-01: "15,50" or "1,5" is an
    error, never 1550 or 15); anything else, at most $0, more than two decimals or not above the money already spent is a
    plain inline error (info tone) and the primary is off. "Turn on
    Autonomous" records the feature consent through `AutonomyConsents.Record` with who = Git's `user.name` read by M3-05's
    read-only queries (`GitRepositoryCreator.UserNameAsync`, shared now), when = the clock, the typed limit. Not through
    `AutonomyConsents.Accept`: it reads the identity through LibGit2Sharp and falls back to "Kodemancer", so it would
    record a name the user never set (and ignores the UI tests' `GIT_CONFIG_GLOBAL`). Without a Git name the primary stays
    off with M3-05's words and the two `git config` lines (never set by the app); Git not startable shows its code. A
    failed save keeps the dialog open with the code. The dialog closes unanswered when the lane shows another feature (or
    none), the page changes or the project closes.
  - Modal: the Board hosts its own layer (`BoardView.ConsentLayer`): the scrim above and below the lane's header band
    (`LaneView.HeaderBand`), a transparent shield so the lit switch cannot be clicked, `TabFocusNavigation="Cycle"`.
    `ShellViewModel.IsModalOpen` (S3b or the consent) gates the accelerators and the page focus; Esc cancels (window
    accelerator and the dialog's own KeyDown); Enter in the limit field is the primary, once a key was released inside the
    dialog (review N-4: a held Enter never accepts); focus starts in the limit field and returns to the switch. The
    dialog's name is on the control with its own peer (a named dialog window, review N-7). Scene words `board:autonomous-consent`, `board:consent-checking`,
    `board:consent-identity-missing`, `board:consent-git-unreadable`; the scene report gains `mode`
    (`guided`/`autonomous`).
  - Motion: S10 has no dialog row, so `DialogEnters` takes the storyboard's enter (fade, 6 px rise, 180 ms decelerate,
    as S3b) and `DialogLeaves` its exit (fade out, 120 ms accelerate, `Motion.Disappear`, then the layer collapses);
    reduced: 100 ms cross-fade; none in screenshot mode.
  - Chip: `CardDisplay.DecidedAlone` ("Decided alone · 2", info tone, the frame's sparkle) at the left of the card's top
    row, beside any badge; Narrator reads "Decided alone 2 times" in the card's name, after the column. A task with
    decisions is a full card in every column, a delivered one included (else a compact card would drop the chip).
  - Fixture layer `tests/fixtures/app/invoicer-decided-alone` (012 with its own consent; T03 delivered with one decision,
    T04 in review with two, $0.88), read by the real reader in a Linux test.
  - UI scenes: `autonomous-consent-dark-1440x900`, `autonomous-consent-light-1440x900` (live board, the dialog open,
    nothing recorded), `autonomous-accepted-dark-1440x900` (accepting writes `state/project.autonomy.json` with scope
    feature, 012, "Kodemancer Test", 15.00; the report's mode and the button's ItemStatus read Autonomous),
    `board-decided-alone-dark-1440x900`.
  - Deviations from the frame: the dialog is centred in the content pane under the lit band (the frame puts it left of
    centre to leave room for the inset, which is an annotation); the inset's "Reviewing" status on the card is not drawn
    (the card has no status line today); the receipt's "Decided alone" section is Review's (M3-12).
  - Choices the frame leaves open: the switch reads feature-scope consent only (a project consent alone reads Guided);
    a typed limit must be above the money already spent; the limit is optional (owner, see the Decision Log): the field
    starts with the run's cap when there is one, else empty ("No limit"), the helper says "Optional. Leave empty for no
    limit…", and Accept with an empty field records a consent without a limit; a card with decisions is Full in every
    column, Delivered included; the dialog records
    through `AutonomyConsents.Record` with the git CLI identity (the M3-05 check) because `Accept` reads LibGit2Sharp
    config and falls back to "Kodemancer"; one extra UI scene, `autonomous-accepted-dark-1440x900`, proves the write.
  - Not done here (part B and later): Pause, the Autonomous badge, the 80% warning, parked and paused states, project
    scope.
  - Consent drives the run: `ProjectSession` passes every run's settings (a chained feature included) through
    `AutonomyConsents.FollowConsent`. A run left Guided for a spec with its own feature consent runs Autonomous, capped by
    `AutonomyConsents.EffectiveCap` (the smaller of the run's cap and the consent's limit, either alone, or none);
    Supervised and an explicit Autonomous are kept; no consent or an unreadable file stays Guided. Review F-04: until
    M3-15 gives the switch project scope, the app's run path follows the feature's consent only (a project consent alone
    leaves the app's run Guided), so the switch never reads Guided while the run is Autonomous; M3-15 makes the switch
    reflect any covering consent. The CLI's explicit `--autonomy autonomous` still accepts a project consent.
  - Review F-02: the lane's limit, fraction and Narrator spend name use the same `EffectiveCap`, so the lane shows the
    limit the run will use (feature consent $20 and no run cap: $20; run cap $15 and consent $10: $10).
  - Review F-03, switching to Guided stops at the next safe point: an Autonomous run carries
    `RunnerOptions.AutonomyWithdrawn` (the consent it started under is no longer recorded, or the file cannot be read),
    read with the Pause check before each executor and reviewer session. It stops with `autonomy_withdrawn` (CLI exit 2),
    not parked, work kept; a session already running is not cut; the next run starts Guided. Turning Autonomous on
    during a Guided run applies from the next run: the current one stays Guided. Review F-05: the check compares the whole
    consent record (scope, feature, who, when, limit), so accepting again mid-run, with another limit or none, also stops
    the run with `autonomy_withdrawn`; the next run starts under the new consent and its cap.
  - No limit by default (owner): a consent may carry no limit, which is no cap; the engine's consent check and the
    priced-model check follow it (Decision Log, 2026-12-10, owner).
  - Linux checks: `scripts/test.sh` green, 3939 tests after review round 2 (Core 2960, Presentation 348, PowerShell 291, Cli 149,
    Testing 83, Hosting 94, Shell 14). The UI-test project builds on Linux; the changed App code-behind (`BoardView`, `LaneView`,
    `AutonomyConsentDialog`, `Motion`, `Ui`, `SceneReport`) compiled against Windows App SDK 2.7.2 with stubs for the
    XAML-generated fields. XAML compile, the scenes, Narrator and the motion stay Windows CI and owner checks.
- 2026-12-10: M3-24 UI part B written (Hosting + Presentation + App; not yet reviewed; box not ticked). Scope: the
  approved gap3 frames (AutonomousRunning, SpendingWarning, Paused, Parked, AutonomousRunningLight) and the owner's eight
  recommendations.
  - Pause (recommendations 1, 4, 5): one quiet button beside the title bar chip on every page (`PauseControl`: hidden,
    "Pause", "Pausing…" disabled, "Resume"; Narrator "Pause all work" / "Resume all work"; tooltip with Ctrl+Shift+P),
    shown whenever something runs or the project is paused, in any mode. It writes or removes Hosting's
    `state/project.pause.json` (`ProjectPause`, through `ShellServices.PauseWrite`), which every run (the CLI's
    included) reads at its next safe point (F-05). The app hosts no run yet (the shell owns no `ProjectSession`), so the
    file is the whole act and the state comes back from the snapshot (`ProjectSnapshot.Paused` and the run lock: Pausing
    while the lock is live, Resume once it is released). The button is the title bar's one passthrough region
    (`InputNonClientPointerSource.SetRegionRects`, recomputed on its size, the window size, DPI and visibility).
    Ctrl+Shift+P is free in the S11 keymap and acts even while a dialog is open. The Board shows "Everything is paused"
    with Resume as its one primary (the title bar's stays quiet); a failed save is a plain line with the code on the Board
    only. A pause is never a Needs-you item.
  - Paused states: chip "Paused" (grey dot, grey bar) / "Pausing…" (info dot); run line "Paused at a safe point · nothing
    is lost"; the paused task's card "Second try · work kept"; In line "Nothing starts while everything is paused. The
    order is kept."; header "invoicer · paused · 2 in line".
  - Running (recommendation 8): the chip starts with "✦ Autonomous" in the accent and a rule; the run line adds "Runs on
    its own; you are asked only if it cannot go on". The chip's Narrator name ("Autonomous, Building, $4.68 / $15.00")
    moved from the Border (no peer) to its state TextBlock, a polite live region raised only when the name changes.
  - 80% notice (recommendations 2, 3): in the lane's Needs-you slot, Board only; the chip's and the lane's bars turn amber
    from 80% of a set limit everywhere; no limit, no bar, no notice. Derived from the snapshot with the engine's rule
    (`AutonomyDisplay.Notice`: a feature consent, a limit, 80% to below 100%), plus `BoardHostViewModel.OnDelivery` for
    `SpendLimitWarning` once a hosted session is wired in. "Got it" and × close it for that limit (a raised limit warns
    again at its own 80%). "Raise the limit" opens a flyout (`RaiseLimitViewModel`): new limit prefilled at the limit
    plus $5, +$5 / +$10, "Raise to $X"; it saves the feature consent again with the same person, the date and the new
    limit, in one sentence and no second dialog ("The current run stops at its next safe point, and the next run uses the
    new limit."). A raise must be above the current limit; no covering consent is `autonomy_consent_missing`.
  - Parked (recommendations 5, 7): `ProjectGate.HoldsSlot` keeps a parked feature out of Active and the queue;
    `ProjectSnapshot.Parked` lists it, shown as "Stopped, waits for you" between the lane and In line. Budget: "Reached
    its $15.00 spending limit · 4 of 5 delivered · the work so far is kept" with "Raise the limit"; its flyout reads "Raise
    to $X and continue" and also answers the budget wait (`DeliveryService.Unblock … continue`, as the CLI), so the row
    reads "Limit raised · goes on next" and Needs you empties. `QueueOrder.NextApproved` now prefers an answered parked
    feature (no task waiting or blocked, no proposed fix), so it goes on next once the active one is done (one feature at
    a time). Stuck: "A task is still stuck after the AI rewrote it" with "See what's stuck"; administrator step: "Set up
    your computer"; other waits: "Waiting for you: …". Those two buttons are drawn disabled until M3-10's stuck panel
    and M3-11's setup exist (decided simply, as the queue rows' Open waits for M3-14). Header "1 stopped"; In line
    "A feature that stops on its own waits above; the others go on in this order."
  - Recommendation 6: `AutonomyConsents.FollowConsent` already runs the next feature Guided when the consent covers only
    the parked one; a Linux test pins it.
  - Fixture layers `invoicer-autonomous` (012's consent at $15.00), `invoicer-spend-80` ($12.04 spent),
    `invoicer-parked` (012 stopped at $15.02 waiting on T03's budget; 011 running at $0.42 of its $10.00 consent), read
    by the real reader in Linux tests.
  - UI scenes: `autonomous-running-dark-1440x900`, `autonomous-running-light-1440x900`, `spending-warning-dark-1440x900`,
    `paused-dark-1440x900` (Pause in the title bar writes the pause file, Pausing… while the run is live, then the chip
    reads Paused once the lock is released; after the capture Resume removes the file), `parked-dark-1440x900`. The scene
    report gains `pause`, `notice` and `parked`.
  - Deviations from the frames: the flyout's cost-to-finish estimate, the queue rows' estimates and the card's status
    word ("● Building", "Paused") are not drawn (nothing estimates cost or shows a card status yet); "Started by itself
    when <feature> stopped" is not drawn (nothing records why a run started); the spending-warning capture shows the notice
    without the flyout open (a popup may not be in a PrintWindow capture); the frame insets are annotations.
  - Linux checks: `scripts/test.sh` green, 3998 tests (Core 2979, Presentation 374, PowerShell 291, Cli 162, Hosting 95,
    Testing 83, Shell 14). The UI-test project builds on Linux; all App code-behind compiled against Windows App SDK
    2.7.2 with stubs for the XAML-generated fields. XAML compile, the scenes, the title bar hit testing, Narrator and
    the motion stay Windows CI and owner checks.
- 2026-12-10: M3-24 UI part B review fixes (F-01, F-02 and two notes; box not ticked).
  - F-01 (High): `QueueOrder.Answered` treated the final verification's budget stop (spec_budget, no task, every task DONE)
    as answered at once, so `NextApproved` chose it again after every park (an endless loop) and the row read "Limit raised
    · goes on next". Now an answer needs evidence: a spec_budget park counts as answered only when the limit its next run
    will use (`AutonomyConsents.EffectiveCap` of the run's own cap and the covering consent) is no longer reached by its
    spend (`SpendCaps.Reached`, the engine's rule; an unreadable spend log or consent file fails closed); any other park
    must have named a task that no longer waits; a park with no task is never inferred. `NextApproved` takes the run cap
    per feature (the session passes its own settings' `MaxUsd`), and the Board reader passes the same cap, so the row and
    the queue read one rule. Tests: QueueOrder (final-verification park skipped, preferred once raised, a binding run cap,
    a no-task park, fail closed), a session test that parks 022 at its final verification and ends after one run
    (red before the fix: the session never ended), and a Board test of that park: the row keeps "Raise the limit" (no
    task to continue), and once raised reads "Limit raised · goes on next".
  - F-02 (High): the flyout raised from the limit shown (the smaller of the run's cap and the consent's) and saved it as
    the consent's limit, which could lower the consent, add a limit it never had, or change nothing. Now `SpendView`
    carries the run's own cap (`RunCapUsd`), `AutonomyDisplay.RaiseFor` gives the consent's own limit and the run cap
    (`RaiseFigures`) only when the consent binds (its limit set and below the run cap or no run cap), and the flyout
    validates against them: above the consent's limit, at most the run cap ("The new limit can be at most $25.00, the
    limit set when Kodemancer was opened."), prefill never above it. `Raise` reads the feature's own consent again and
    refuses (`limit_not_raised`, "The limit was changed somewhere else, so nothing was saved. …") unless its recorded
    limit is set and below the new one. When the run cap binds, no raise is offered: the 80% notice hides "Raise the
    limit" and adds "This limit was set when Kodemancer was opened, so it cannot be raised here."; the stopped row keeps
    its button disabled and says "the limit was set when Kodemancer was opened" right after the limit. The autonomy scenes (running, spending
    warning, paused, parked) no longer launch with `--spend-cap 15`: each feature's consent is the limit, so the parked
    scene's raise really takes effect. Tests: run cap below the consent, a consent without a limit plus a run cap, a run
    cap equal to the consent (the old parked scene), a binding consent raised up to the run cap, a limit changed
    elsewhere, the prefill.
  - Notes: the stopped row's Narrator name uses `AutonomyText.ActionFor`; the header's "paused" is `BoardText.HeaderPaused`.
  - Side effects: the limit rule covers every spec_budget park, so a `continue` without a raise no longer reads "goes on
    next"; a raise needs the feature's own consent (a feature parked under a project consent only keeps a disabled
    "Raise the limit"); a budget stop under a cap the app does not know (a command-line run's own) with no consent limit
    reads as answered, since no limit known to the app is in force.
  - Linux checks: `scripts/test.sh` green, 4011 tests (Core 2979, Presentation 383, PowerShell 291, Cli 162, Hosting 99,
    Testing 83, Shell 14). The XAML change (the notice's Raise button visibility) and the four scenes launched without
    `--spend-cap` stay Windows CI checks.

- 2026-12-10: M3-14 Conversation and plan written (Core + Hosting + Presentation + App; not yet reviewed; box not
  ticked). Spec: `main/Main.png` (it supersedes frame 1), `gap2/PlannerStates.png`, `gap2/StatesA.png`,
  `gap2/NewFeature.png`.
  - Seam: `IPlanner` (`Presentation/Shell/Planner.cs`). `HostedPlanner` runs Hosting's `PlanService` and
    `ApprovalService` on background tasks. Keys come from Windows Credential Manager through `HostContext.System()`, and
    the catalog is the local copy only (never fetched). `ScriptedPlanner` (`--planner hold|busy`) serves the UI scenes;
    `NoPlanner` is the default when nothing is wired. Failures are coded results; IO errors are caught.
  - Core: `PlannerRequest.Change` and `PlannerState.Changes` ("Ask for changes"). A change to a written plan runs the
    planner again, with the changes listed in its snapshot, oldest first. The change is redacted and kept. A change
    while questions wait, or with nothing planned, is refused with `change_not_now`. Old state files load with no
    changes.
  - Hosting: `PlanRequest.TypedAnswers` (so a note reaches the planner) and `PlanRequest.Change`; `IdeaService.NextId`
    is now public.
  - Presentation:
    - `PlanReader` reads one feature's planning from disk: the planner's progress, the written plan with the M2-05
      checks, whether it is approved, the planning spend (spec-level calls from `spend.jsonl`), the feature's own
      consent, and a coded problem when a file cannot be read.
    - `ConversationDisplay` turns that into words; `ConversationText` holds every word.
    - `QuestionViewModel` and `OptionViewModel` keep a choice being made across reloads.
    - `ConversationViewModel` handles: the questions (Send answers is off until each one has a choice); the reply box
      (a change sent to the AI); Approve plan (the checks run again in `ApprovalService`; on success, the Board);
      Ask for changes (focus to the reply box); Stop; one action per state panel; Ask the AI to fix these; Open task
      files; Show details; Guided | Autonomous through M3-24's consent dialog. One call at a time, and a result lands
      only on the feature that asked.
    - `NewFeatureViewModel`: Start planning, and Save as idea (saved on one line).
    - The Board's Open and an idea's "Plan this" open Conversation on that feature.
    - With no feature chosen, Conversation follows the first In line item that is being planned or waits for approval.
  - App: `ConversationView` (two columns as in Main; the states of PlannerStates A to D and StatesA; the consent
    layer), the `NewFeaturePanel` flyout under the Board header's New feature, and Open and "Plan this" on the Board's
    rows.
  - Motion: planner messages Appear (`PlannerMessage`); answered options resolve with Confirm (`AnswerResolves`),
    40 ms apart; plan rows fill 40 ms apart (`PlanRowFills`, `MotionCatalog.Staggered`). Under reduced motion, one
    100 ms cross-fade with no stagger. No motion in screenshot mode. Live regions are raised only when the text changes.
  - Fixture layers: `invoicer-planning` (015 checked after two answered questions, one with a note, $0.93 planning)
    and `invoicer-planning-problems` (a cycle, a check with two commands, an unchecked goal).
  - UI scenes (1440x900):
    - `conversation-questions` and `conversation-plan`, dark and light;
    - `conversation-problems`, dark and light;
    - `conversation-thinking` and `conversation-service-busy` (scripted planner);
    - `conversation-empty`;
    - `new-feature-flyout`, dark and light;
    - `new-feature-idea-saved` (checks the idea file).
  - Deviations from the mockups:
    - No "Read 14 files..." activity line and no planner prose. The planner state keeps no message text, so the app
      writes "Two questions before I write the plan." and "The plan is on the right: N tasks." The thinking card has
      no step list.
    - No feature number. Tier, tests and files are behind Show details, as Main draws them.
    - The busy service (B) reads "The AI service did not finish" (the planner reports `planner_stopped`, not a busy
      service).
    - The title-bar chip and the Needs-you card wording are unchanged. That work belongs to the title bar and M3-10,
      and M3-24 part B is being integrated there in parallel.
    - "One check runs two commands" (`proof_shell_operator`) is an error, as the code has it (frame D draws it as a
      warning).
  - Scope item not delivered: the feature's estimate. Neither the planner state, the plan files nor `PlanService`
    carry a cost estimate, so the pane shows the spending limit ("No limit" by default), know-how and autonomy, and
    leaves out the Estimate tile and "about $6 to $9" rather than invent a number. It needs a planner-side estimate
    first.
  - Not done here: approving does not start delivery (ProjectSession is not wired into the shell yet); the user
    starts it as before.
  - Size: about 1,920 lines of C# plus 770 lines of XAML in `src`, over the 800 estimate. The cause is the four planner
    states and three page states, the flyout, and the change round-trip through Core and Hosting. The scope stayed
    the task's. That is over the 30% rule: a decision for the orchestrator. `ConversationView.xaml` is 677 lines, over
    the ~400-line guide; it is one page of two columns with its templates, and splitting it would scatter one screen.
  - Every Conversation and New feature scene launches with a scripted planner (`--planner hold` unless the scene
    asks for `busy`), so no scene can reach a real model; the data folder is the scene's own.
  - Linux checks: after merging main (M3-24 UI part B) the full suite is green, 4148 tests (Core 2988, Presentation 462, PowerShell 291, Cli 175, Hosting 135, Testing 83, Shell 14). The UI-test project builds on Linux. All of the App code-behind compiles against
    Windows App SDK 2.7.2, with generated stubs for the fields XAML creates. Windows CI and the owner still check the
    XAML compile, the scenes, Narrator and the motion.
  - Review round 1 (F-01 to F-04 and the notes), fixed:
    - F-01: one plan at a time without losing a request. While a planner call or an approval runs, Start planning is
      off with "Another plan is being worked on…" and the text stays. "Plan this" is off with its reason above the
      ideas, as it is without an AI service (note). The flyout takes the new feature's id first; if the folder cannot
      be read, it stays open with the text and the code ("Planning could not start."). `ConversationViewModel.IsBusy`
      now raises a change, and the shell follows it. A request that slips in anyway still lands on its feature, kept
      with "Planning stopped" and Continue planning.
    - F-02: approving has its own state (`IsApproving`, scene `approving`). Approve says "Checking the plan…" beside
      it, the reply box says it waits for the check, and there is no thinking card, spend line or Stop.
    - F-03: `HostedPlanner` turns an unexpected exception into `internal_error`, with the type and the redacted message
      (the CLI's catch-all shape). The view model does the same for any planner, and clears the call or the approval in
      `finally`. The page shows "Something went wrong in Kodemancer" with Try again, or "The plan was not approved"
      with its own sentence.
    - F-04: the approved pane and the How it runs notes say that approving saves the plan, and that building is not
      started yet. A test pins the wording (round 2 reworded it, F-05).
    - Notes: the state panel's action is a plain button while Approve plan is the primary. The task row's Narrator name
      and the code lines are built in `ConversationText`. Not done: showing the change just sent while the AI works.
      Once the planner saves it, the change would show twice.
  - Review round 2 (F-05 and two notes), fixed:
    - F-05: the How it runs notes name no command: "Approving saves the plan. Building it from the app comes in a
      later version." On an approved plan, Show details shows the full command, built in `ConversationText` from the
      spec id and the repo path: `kodemancer deliver 015 --repo 'C:\…\invoicer'`, quoted for PowerShell (single
      quotes, so `$` and backticks stay literal; a quote in the path is doubled). The text can be selected; there is
      no Copy button, because the Conversation has no clipboard seam. The eyebrow is unchanged.
    - While another feature's plan is worked on, Approve plan says "Another plan is being worked on. This waits until
      it is done." beside it. The state panel's action and "Ask the AI to fix these" are off, with the same line.
    - Linux checks: full suite green, 4168 tests (Presentation 482, the others as in round 1).
    - Round 1 Linux checks: full suite green, 4162 tests (Core 2988, Presentation 476, PowerShell 291, Cli 175, Hosting 135,
      Testing 83, Shell 14). The App code-behind compiles against Windows App SDK 2.7.2 with regenerated stubs. The
      XAML changes (the busy line, the reason above the ideas, the panel's plain button) are checked on Windows CI.
- 2026-12-10: M3-15 Settings written (Core + Hosting + Presentation + App; not yet reviewed; the M3-15 and M3-27 boxes
  are not ticked). Main (M3-14, 8d8b93f) merged into the branch with a merge commit; both sides kept.
  - One page in two columns as `main/Settings.png` draws it: AI services and About on the left; How features run,
    Spending limits, Advanced and Appearance on the right. Advanced opens "Which AI does what" (tiers table, reviewer
    rule) and Commands (allowlist editor) in place, with Back to Settings (Esc too).
  - AI services: one row per connection with protocol, address and key status ("Works", "Needs your key", "Key saved",
    "Didn't work"); Test, Replace key and Show details in the row's menu; the add flow per `gap2/SettingsConnection.png`
    (six service tiles, the key, Connect, the result). A key goes from the `PasswordBox` to Windows Credential Manager
    (`ConnectionKeys.Save`) and the box is cleared; it is never shown again, never logged or written to config or
    proofs, and never read from environment variables. A key save forgets the remembered test, so the row reads "Key
    saved" until it is tested again.
  - Catalog (M3-27 Settings part): picking a model it does not know looks it up in the live catalog at once, off the UI
    thread, with the result posted back; the source and age sit behind Show details; "No price found for <model> on
    <connection>; spend shows as $0" when it has no price. Tests and scenes never reach models.dev (an offline handler).
    Left open: `SessionModels.DefaultCatalog` (the app's run path) still reads the bundled snapshot, not the live catalog.
  - How features run: Guided or Autonomous for the whole project. Autonomous asks first with the consent dialog at
    project scope (`AutonomyText.ProjectTitle`, no limit field); Guided withdraws the project consent (a feature's own
    yes is kept). Supervised is a toggle that saves itself.
  - Spending limits: per task and per feature, empty by default ("No limit"), checked on each keystroke, saved on
    leaving the field or Enter; an invalid value shows inline and is not saved. Stored in
    `<config>/projects/<hash>.settings.json` beside the commands file. The feature limit caps every run (the smaller of
    it and the run's cap); the task limit feeds `RunnerOptions.TaskBudget`. A saved limit reloads the Board's feed.
  - Follow-ups from M3-24: (a) a feature parked under a project-only consent now says why "Raise the limit" is off
    (the limit is the project's, or it was set in Settings, or when the feature was opened); (b) `AutonomyDisplay.RaiseFor`
    needs `ceiling > spent` and shows the "set when opened" reason.
  - Appearance: Dark (default), Light, the same as Windows; Reduce motion. Applied at once and saved for the next start.
  - Motion: the Confirm tick (240 ms) beside a saved field, the key state cross-fade (120 ms), Appear for test results
    and the add form, all through `MotionGate` (reduced motion and screenshot runs). Narrator hears "Saved" once per
    save and a row's state once when it settles.
  - Scenes (Windows CI, 1440x900): settings-main (dark, light), settings-add-connected, settings-test-failed,
    settings-models (dark, light), settings-commands. `--settings-scene ok|refused|unreachable|credit` keeps keys in
    memory, the catalog offline and every Test canned.
  - Linux checks: full suite green, 4260 tests (Core 2991, Presentation 546, PowerShell 291, Cli 175, Hosting 160,
    Testing 83, Shell 14); the App code-behind compiles against Windows App SDK 2.7.2 with
    generated stubs; the UI test project compiles with Windows targeting. XAML compile, the scenes, Narrator, motion,
    the real Credential Manager and the runtime theme switch are checked on Windows CI only.
  - Windows CI round 1 (ci/M3-15 at 8a7a70b) and review round 1: three CI failures fixed (see Surprises), F-01 to F-04
    and review notes 1, 3 to 9 fixed, note 2 left open (Decision Log), F-05 moved to M3-28 by the orchestrator. Full
    suite green, 4269 tests (Core 2991, Presentation 553, PowerShell 291, Cli 176, Hosting 161, Testing 83, Shell 14).

- 2026-12-11: M3-29 written (Core; not yet reviewed, box stays unticked). `TaskWorktrees.Remove` skips the dirt check when
  the removal marker exists and deletes a half-pruned admin dir itself when the prune fails (a lock is still honoured);
  `GitRefs.PruneWorktree` treats a missing `commondir` like a missing `gitdir`; a Completed run drops the branch of each
  DONE task whose tip is its `ReviewedSha` (`TaskWorktrees.DropIntegratedBranch`, never a moved branch). New crash point
  `after_removal_marked` (`WorktreeCrashPoints`) joins the exit eval. Only Windows CI (NTFS delete order, random-kill seed
  20261210) confirms the original case.
- 2026-12-11: M3-29 review round 1 (F-01 to F-03 and notes fixed; box stays unticked). F-01: the marker no longer skips the
  dirt check; a worktree Git can open is always checked (DLV-025), only `not_a_repository` (half-pruned debris) passes on
  its marker, and a marked worktree found dirty loses its marker so `Undo` and the sweep never delete it. F-02: tests for
  `DropIntegratedBranch` and a runner test (an unregistered folder, so reconcile plans no cleanup) where the end-of-run
  pass drops the branch; a kept branch is reported as `branch_kept`. F-03: an internal prune seam on `Remove` tests the
  fallback; a `locked` file is reported as `git_locked` whatever libgit2 returns.
- 2026-12-11: M3-29 open item from round 1 fixed (data loss): a marked, whole worktree whose HEAD was switched off the
  task branch is unregistered, so `Remove` went to `Undo` with no dirt check. A folder Git can still open is now checked
  first (Dirty: kept, marker dropped, `worktree_dirty`); `not_a_repository` and Add's own debris (HEAD still on Add's
  stray branch, M2-14) are still dropped. `CreateOrAttach`'s `Undo` on a marker is unchanged (never reached for a DONE task).
- 2026-12-11: M3-28 written (Presentation + App; not yet reviewed; the M3-28 and M3-27 boxes stay unticked).
  - The shell hosts one `ProjectSession` per open project (`ProjectRuns`): created off the UI thread when the project opens,
    closed (awaited) before another opens. Opening the project, Approve plan, Resume, a raised limit, the Board's Try again
    and a command-line run that ended start what can run (`ProjectSession.StartNext`: the active feature, else the next
    approved one in queue order, nothing while paused). Round 1 changed this: opening and a command-line run that ended
    no longer start anything (see below). Guided or Autonomous follows the covering consent, through the same
    `DeliveryService.Prepare` as the CLI.
  - Live state (`RunView`): Starting, Building, Waiting for you (a command waits in the session's broker), Finishing the
    current step, Started from the command line, Couldn't start (plain line, code, Try again). The chip, the Pause, Needs you
    ("Run a command? · <feature>") and the lane read it over the snapshot; the file feed stays for CLI runs and is reloaded
    off the UI thread on each session change.
  - Pause and the M3-24 withdraw stop the hosted run at a safe point; Resume starts it again. Closing the window while a run
    is live opens the close dialog (gap1/CloseRunning): Keep working (default focus, Esc), Close when safe (primary), the
    refused-command line when a command waits, Show details, then "Finishing the current step…" and the window closes by
    itself. Opening another folder asks the same way; closing the project stops at a safe point, and the window waits for
    that stop (it opens on "Finishing the current step…"). A run that ends by itself while the dialog is open lets the close
    go through.
  - A CLI run in progress (the lock's holder is another process) reads "Started from the command line…" and the app starts
    nothing until it ends (M2-29).
  - Mockup wording restored: "You approve the plan, then it runs.", "Approved feature · waits for its turn on the Board"
    ("… being built on the Board" while it runs); the `kodemancer deliver` hint and its Show details command are gone.
  - One run cap source (`RunCaps`, M3-24 follow-up c): the lane and the session read the launch cap and the Settings limit;
    the consent's EffectiveCap applies in Prepare, as for the CLI.
  - Catalog: the session and the hosted planner read `AppCatalog.Prime` (the local copy, else the snapshot; never the bare
    `Last`), and a stale copy is refreshed in the background when the project opens and before each run the app starts.
  - Scenes: `--runs off|hold` (screenshot runs default to off; hold is the simulated model that holds every call, keys in
    memory, worktrees and catalog in the scene's data folder, commands refused). New: run-approved-building and
    run-command-line (dark, light, 1440x900). Existing scenes are unchanged.
  - Linux checks: full suite green after merging main, 4318 tests (Core 2992, Presentation 601, PowerShell 291, Cli 176,
    Hosting 161, Testing 83, Shell 14); the App code-behind compiles against Windows App SDK 2.7.2 with
    stubs generated from every XAML's names; the UI test project compiles with Windows targeting. The scene world of
    "approve leads to building" is proven on Linux (`SimulatedRunSceneTests`). XAML compile, the scenes, Narrator, motion
    and the close dialog in a real window are checked on Windows CI only.
  - Review round 1 (CHANGES_REQUESTED) and the owner's rule on note 1:
    - F-01: a project closed (or another folder opened, or the window closed) while its session was being created never
      runs: `ProjectRuns` bumps its generation on close, drops a late session and does nothing after `DisposeAsync`;
      `ShellViewModel.Dispose` bumps the open generation. Session creation is a seam (`ShellServices.Sessions`), so the
      test holds it and proves all three ways (it fails with the guard removed).
    - Note 1 (owner): opening a project and a command-line run that ended start nothing. A feature left part-way, or
      one approved earlier, shows one line above the lane with a primary Continue (`RunView.CanContinue`); Continue,
      Try again, a raised limit and Resume are the explicit starts. Approving a plan still starts it at once when no
      feature is active (`ProjectSession.StartApproved`); it never resumes another feature left part-way.
    - Note 3: Keep working that lands after the run ended by itself gives the project a fresh session (nothing starts).
    - Note 4: `--runs hold`, `--planner` and `--settings-scene` need `--screenshot` or `--data-dir`.
    - Note 5: while Pause (or a close) winds a hosted run down, the lane reads "Pausing…" (or "Finishing the current
      step…"), never "Working on".
    - Note 6: the active feature's plan eyebrow says what its lane says: being built, waits for you, or stopped part-way.
    - Note 7: the background catalog refresh catches and traces any failure (no unobserved task exception).
    - The close dialog's reopen line now says "Continue when you open the project again" (opening no longer resumes).
    - New scene: run-continue (dark, light): the stopped feature shows Continue, the click builds it with the held model.
    - One test change worth a look: `CloseWindow_WhileBuilding_AsksFirst_ThenClosesAtASafePoint` accepts "finishing" or
      "already closed" right after Close when safe (a test-only race: the cancelled call can reach its safe point within
      the drain).
    - Linux checks after merging main: full suite green, 4336 tests (Core 2992, Presentation 619, PowerShell 291, Cli 176,
      Hosting 161, Testing 83, Shell 14; Presentation green three runs in a row); the App code-behind compiles against
      the stubs and the UI test project compiles. The run-continue scene and the Continue line in a real window need a
      Windows CI run.

- 2026-12-11: M3-12 Review written (Core + Presentation + App; not yet reviewed; the M3-12 box is not ticked). Main
  (M3-28) merged into the branch with a merge commit; both sides kept.
  - The page per `main/Review` with the owner's "Simple first frames": crumb, title, the badge ("Tested and approved ·
    added to the feature by itself"), the verdict ("A second AI approved this on the second try") and the Proof panel
    first; models and labs, the tries with their result, the findings fixed and the notes, the Delivered line and Copy
    commit behind "Show details · tries, reviewer, commits"; commands, exit codes, durations, output tails and both
    commits behind "Show details · commands, output and commits". The diff is one click away ("Show the changes").
  - Facts (`ReviewReader`, off the UI thread): the task from the spec folder and state; delivered only when its
    integration commit is on `kodemancer/<spec>`; the receipt read from that commit's tree (never the folder); the diff
    is the integration commit against its parent, or before delivery the reviewed SHA against the feature's branch
    (three-dot). The receipt file is left out of the diff. Every IO and Git failure is a coded result.
  - Diff (`DiffBuilder`): files, hunks, unified rows and side-by-side pairs with both line numbers and +/- counts. Bounded:
    more than 5,000 changed lines in a file, a binary file or a settings-only change is a sentence; past 300 files the
    rest are counted; a line is cut at 2,000 characters. The App draws it with two `ItemsRepeater`s in their own
    scroller (only visible rows realized), JetBrains Mono, no syntax colours.
  - Supervised bar (task NEEDS_YOU with an acceptance wait): Accept and deliver, Retry with a note (gap1/BlockedRetry's
    note box), through Hosting's `unblock` (`accept`, `retry`) under the run lock; then M3-28's `Kick`, as after a
    raised limit. A failed answer keeps the bar and the note, plain words, the code behind Show details.
  - Open in editor: the selected file (else the first), only when the project folder holds the version shown, with
    the edit verb for files Windows would run (`EditorRule`); otherwise a sentence. Copy commit copies the full SHA.
  - States: empty, loading (skeleton after 300 ms), "This task could not be shown" (no mockup), and the changes'
    loading and error from gap2/StatesA. Scene words `review:*` (`review:counting` until the counts are read).
  - Board: a delivered or approved card is a button for Narrator (Invoke) and opens on click, Enter or Space.
    Unpinned, the page follows the acceptance wait, else the last delivered task, but never switches under a reader.
  - Motion through `MotionGate`: the card travels to the Review header (connected animation, 240 ms; skipped in
    screenshots and reduced motion), the Proof moment (hairline sweep and badge settle, 320 ms, announced once on the
    real change), the tries resolve with Confirm's 40 ms stagger, the diff cross-fades between views (120 ms), details
    and answers Appear.
  - Scenes (Windows CI, 1440x900): review-delivered and review-changes (dark, light), review-side-by-side,
    review-supervised (dark, light), review-note, review-empty. Fixtures `invoicer-review` (T03 delivered on its second
    try with a real receipt) and `invoicer-review-supervised` (T04 waiting for acceptance).
  - Size: about 2,460 source and 1,100 test lines against the 800 estimate: the page, the diff, the proof, the Supervised
    bar and four states each needed their own model, view and tests, plus the two fixtures.
  - Linux checks: full suite green, 4390 tests (Core 2992, Presentation 673, PowerShell 291, Cli 176, Hosting 161,
    Testing 83, Shell 14); the App code-behind compiles against Windows App SDK 2.7.2 with generated stubs; the UI test
    project compiles with Windows targeting. XAML compile, the scenes, Narrator, motion, the connected animation and
    the real Open in editor are checked on Windows CI only.
  - Test fixes outside M3-12: the navigation test expects `review:empty` (the page's own word now), and
    `OpenRow_ShowsThatFeaturesQuestionsInConversation` waits for the scene word (it raced: the update sets State before
    the questions).
  - Review round 1 (F-01 to F-05 and the notes; F-06, the Supervised bar, stays with the orchestrator):
    F-01 the page's live regions (the answer, Open in editor's note, Copied, "This task could not be shown", "The
    changes could not be shown" once the changes are open) are raised from the views through `LiveAnnouncer`, once per
    real change, after layout; the loading texts never change and lost `LiveSetting`. F-02 `EditorRule` is an allowlist
    of passive types (text, data, source no interpreter runs, images); everything else, no extension included, uses
    "edit"; the name is read as Windows reads it (trailing dots and spaces dropped, a stream never opened) from the
    validated full path that is opened. F-03 the integration commit's parent is read with the diff (a failure is "The
    changes could not be shown", `git_failed`, and Try again reads it again); an unreadable spend log leaves the cost
    out (never $0.00); `InProjectFolder` returns the full path, not-in-folder, or a coded error ("Could not check…",
    the code behind Show details), and containment checks root plus separator. F-04 an answer or Open in editor that
    comes back after the page showed another task is dropped (a counter only Show and Clear bump, plus the target);
    the reread after a saved answer starts inside the UI-thread action; Show and Clear reset Answering; tests with a
    queued dispatcher. The tries list says "Turned down" only for the first of two tries when a reviewer's finding was
    fixed, else "Replaced by the next try". F-05 Show and Clear reset the selected file. Layout as `main/Review`: the badge on the title
    line, the verdict a full-width band above the two columns (What changed, Proof). `ReviewViewModel` split
    (`ReviewViewModel.Diff.cs`).
- 2026-12-11: M3-10 written (Presentation + App; not yet reviewed; the M3-10 box stays unticked).
  - One list of what waits (`NeedsYouList`): the hosted run's live approvals first (oldest first), then the files' NEEDS_YOU
    and BLOCKED tasks by when they began, blocks (no time recorded) last; planner questions listed apart with Answer, never
    counted. It feeds the navigation card (up to three lines with the kind's icon, the count), the Board header's count, the
    panel under the lane (the lane feature's first item) and the Needs you page (rows, breadcrumb, panel; S6 empty state).
  - Command approval panel (gap1/ApprovalComposite, main frames): Allow, Don't allow, More choices (Allow for the rest of this
    try; Always allow, disabled with the broker's reason when not offered); a protected file or a once-only request offers
    Allow once and Don't allow only; a composite line lists its parts behind Show details; the wait reads "waiting 0:42" and
    never expires. Answering goes to `ProjectSession.Resolve` off the UI thread; the panel says what the broker applied.
  - Stuck panel (frame 5, gap1/BlockedRetry): the finding, Try again with a note (note card), Change the task (opens the
    task file), "Try again with a stronger AI" only when the runner offers it (never after Deep); tries, tiers, models and the finding's
    id behind Show details. M3-24's disabled "See what's stuck" now opens the page on that feature.
  - Escalations (gap1/Escalations A-D): budget (M3-24's raise in place, or the reason it cannot be raised here, and Not now),
    a change outside the plan, a question, weakened checks. Every button is one of the runner's options (`unblock`).
  - Motion through `MotionCatalog`: NeedsYouAppears (new `Reveal`: clip from the top, 6 px rise, 180 ms), NeedsYouResolves
    (240 ms), NeedsYouLeaves (120 ms accelerate), NeedsYouCount (badge cross-fade, 120 ms). Narrator: a new item is said
    once, assertively, from the window; the outcome line is polite; nothing on reloads or wait-time ticks.
  - `AutonomyText.CommandsBody` is the honest M3-26 wording ("Commands run as you on this computer. …"), pinned by a test.
  - Scenes: `--runs ask|ask-composite` (the simulated model asks for one command, then holds; nothing runs). New scenes
    (dark and light, 1440x900): needs-you-command, -composite, -page-command, -stuck, -stuck-note, -page, -empty, -budget,
    -scope, -question, -weakenedchecks. Fixture layers: invoicer-needs-scope, invoicer-question, invoicer-weakened.
  - Linux checks: full suite green, 4380 tests (Core 2992, Presentation 663, PowerShell 291, Cli 176, Hosting 161, Testing
    83, Shell 14). The ask scenes' world is proven on Linux (`NeedsYouSceneTests`: Allow and Don't allow resume the hosted
    run), and so are the scene words of every file-based scene. The App code-behind compiles against Windows App SDK
    2.7.2 with stubs; the UI test project compiles. XAML compile, the scenes, Narrator and motion need Windows CI.
  - `ConversationViewModel.cs` was not touched (its split stays open).
  - Review round 1 (main with M3-12 merged in first, both sides kept: the Review and Needs you pages, their motion moments,
    fixtures, text classes and scene words). F-01: a panel being answered is held (marked when the answer starts), and an
    answered or failed one lingers, in the page and under the lane, whatever order the broker's PermissionResolved and the
    answer's continuation arrive in; the page is not "empty" while a held panel shows. F-02: the outcome follows Applied and
    Persisted (some parts saved as always, the rest for this try or this time; an Always that saved nothing and ran once says
    so); before the answer, Always's note says only some parts are saved when a part cannot be. NotPending reads "This is no
    longer waiting". One list feeds the badge, the card, the Board header and the rows (`NeedsYouViewModel.Items`; it also
    reads the last good snapshot of a failed reload, as the Board does). A seam that throws never leaves a panel busy: plain
    words, the code behind Show details. A linger post after Dispose does nothing; a key whose item left a read is forgotten
    (announced again if it returns; a failed read forgets nothing); a live request is stamped once, when first seen. A
    proposed final fix offers its own options ("Run the final fix", "Finish with the failure reported", DLV-095). The stuck
    headline is "A task is stuck: the reviewer turned it down 3 times" on the panel too (gap1/NeedsYou's row; the crumb names
    the task). The panels' outcome, problem and "task file opened" lines are announced through M3-12's `LiveAnnouncer`.
- 2026-12-11 (M3-13, executor; box left for the orchestrator): Final verification and Delivery to main on
  `worktree-agent-ad38886b4fa33832f`, main (M3-10, M3-29) merged in. Core/Hosting: the final verification keeps its proofs
  and judged criteria (`FinalVerificationState.Proofs`/`Criteria`, `FinalCriterion`); the hand-off keeps the files in the
  way (`HandoffState.InTheWay`); `DeliveryService.CheckHandoff` tries the hand-off again (Check again); `PriceNotes.Unpriced`
  is the one rule for "No price found for <model> on <connection>; spend shows as $0" (CLI report, Board lane, delivery).
  Presentation `Finish/`: `FinishReader` (facts from state and Git), `FinalCheckDisplay` (rerun rows live from the
  proof events, goals with evidence, fix card, second failure), `DeliveryDisplay` (per-task SHAs and spend, "main advanced
  to", the fallback from the hand-off facts with the exact PowerShell command and folder, never a stash), `ReportDisplay`
  (M3-00b's report, saved as `.kodemancer/reports/<id>.md`), `FinishViewModel` (one VM for the three pages; scene words
  `final-check:*`, `delivery:*`, `report:*`). The Supervised inset hosts M3-10's own `DecisionPanelViewModel` (the same
  instance Needs you shows; same `unblock` options). `ShellViewModel.cs` split into `.Navigation.cs` and `.Planning.cs`
  (269 lines). Board: unpriced lines under the lane's spend, "See the final check" when every planned task is in, "Last
  delivered: …" with "Open the delivery" on "No feature is running". App: `FinalCheckView`, `DeliveryView`, `ReportView`,
  `ShellWindow.Finish.cs`, motion moments `RerunResolves` (Confirm stagger), `FinishAppear`, `DeliveryProof` (320 ms sweep,
  `Motion.Sweep` shared with the Proof panel). Scenes (`Scenes.Finish.cs`, dark and light): rerunning, all met, fix card,
  fix waiting (Supervised), second failure, delivered, fallback, report, unpriced on the Board. Fixture layers
  invoicer-final, -final-passed, -final-met, -final-fallback, -final-fix, -final-fix-waiting, -final-failed, invoicer-unpriced.
  Linux checks: full suite green, 4576 tests (Core 3014, Presentation 835, PowerShell 291, Cli 177, Hosting 162, Testing 83,
  Shell 14); every scene's path (the Board's word, the link pressed, the page's word, a held lock for the rerun) is proven
  in `ShellFinishTests`. The App C# compiled against Windows App SDK 2.7.2 with stubs for the XAML-generated fields, and
  the UI test project compiled (`EnableWindowsTargeting`). XAML compile, the scenes, motion, focus and Narrator need
  Windows CI. The shared `AppSession.Press` also invokes Hyperlink controls (HyperlinkButton's UIA type). Estimate exceeded (Core additions, the
  shell split and the M3-10 alignment).
- 2026-12-11 (M3-13 review round 1, executor-complex): engine: a FAILED or UNAVAILABLE final verdict completes the feature
  without the hand-off (`HeldHandoff`, codes `held_not_proven`/`held_not_checked`, `HandoffState.IsHeld`): the base branch
  is never moved, the work stays on `kodemancer/<spec>`, the safe fallback command (plain names, folder apart) is saved;
  `HandoffAgain` (Check again) never lands held work; a saved UNAVAILABLE verifies again on the next run; old states already
  delivered stay delivered. CLI `deliver`/`report` print "Your branch was not changed: …" (`DeliveryCommands.HeldLine`); help
  and exit-code table say so. `HandoffState.FilesApplied` (F-03). Display: `FinalJudgement` (unjudged goals read "Not checked",
  no n-of-n count, the failed test leads; F-01), count- and branch-aware words (`FinishText.Held.cs`), Delivery stage `Held`
  (no Check again, command behind details, "See the final check"), report Worth/events/headline truthful for held and left as
  is, rerun rows "not run" after a stop and a cancelled command not failed, Board's last-delivered line names the feature's
  own base branch. F-02: Narrator names moved to TextBlocks; the rerun step and Copy have their own polite live regions.
  F-04: Check again's reread starts on the UI thread. Copy catches the clipboard's COMException (coded
  `clipboard_unavailable`); Open folder checks the folder (`folder_missing`). Fixture `invoicer-final-rerun-failed`;
  `invoicer-final-failed` now held. Scenes: second failure (via `delivery:held`), held delivery, held rerun failure.
  Merged main (M3-09) into the branch: one no-price rule, `PriceNotes.Unpriced(records, spent)` (latest `prices.jsonl`
  record per connection and model among the pairs the spend log used, `SpendSummary.Bindings`; review round 2: any unpriced
  record, see below); `SpendOverlay.Unpriced`,
  the lane, the report and the final delivery tiles all read it (M3-13's own `LaneDisplay.Unpriced` and duplicate
  `UnpricedModel` dropped; the lane shows M3-09's `NoPrice` line with "See the final check" beside it).
  Last literal "main" words made branch-aware: the Putting step (`DeliveryPage.MovingStep`) and "Your copy of <branch>
  was updated too"; the empty state says "your branch" (no feature, so no branch to name).
- 2026-12-11 (M3-13 review round 2, executor-complex): F-05: the app's runs check the finished work (`RunCaps.Settings`
  `FinalVerification = true`); `FinalCheckStage.None` and `FinishFacts.NoFinalCheck` for a feature finished with no final
  check (no overall goals, or none ran): plain words, no Rerunning, no goals tile, no "See the final check" (lane:
  `LaneProjection` needs overall goals and a saved verdict once completed), report headline "without a final check", goals
  "not checked". Fixture `invoicer-final-none`. F-06: "Finish without the fix (your branch is not changed)". Held work:
  `WaitKind.Held` Needs-you item (reader lists held features until the base contains their tip or their branch is gone;
  panel: Open the report, See the final check); `NextQueued` goes on after a held hand-off. Check again on
  `held_not_checked` runs the feature again (`ProjectRuns.CheckFinalAgain`, `run_busy` when refused); texts say so; the CLI
  line names `--final-verification`; the engine detail says "until the final check runs again". `HeldHandoff`: a recorded
  base name Git refuses says so. No price: `PriceNotes.Unpriced` returns `UnpricedPair` (any unpriced record of a spent pair;
  `Partly` when a later run priced it), one sentence each for the CLI and the app.
  Follow-ups: the held item names the feature by its title (a completed feature is on no lane); while Check again's run is
  live the Final check shows the rerun and Check again is off; the clear rule is tested (brought in by hand, branch deleted).
  A held item cannot be dismissed from the app (owner to decide).
  Merged main (M3-11) in: `ShellPage.HostSetup` beside FinalCheck/Delivery/Report (its scene word and CanNavigate rule moved
  into `ShellViewModel.Navigation.cs` with the rest of navigation), both panels' page links in `DecisionPanelViewModel`,
  both `WaitFacts` additions, both motion moments.
- 2026-12-11: M3-11 written (Core one line, Hosting, Presentation, App; not yet reviewed; Win CI and the owner's UAC hand
  check open; the M3-11 box stays unticked).
  - `request_host_setup`'s description gains one line: the commands are written for Windows PowerShell 5.1, pasted and run
    there one at a time as administrator (409 characters in all, pinned under 520 by `HostSetupTests`).
  - Hosting `AdminTerminalBootstrap`: `PowerShellPath(systemRoot)` (`System32\WindowsPowerShell\v1.0\powershell.exe`, never
    `pwsh`), `Arguments()` (`-NoLogo -NoProfile -NoExit -EncodedCommand` + UTF-16LE Base64; it takes no input, so no command
    can travel), `Script()` (`& { Write-Host '<guidance>' }`). Linux tests: ASCII, guidance only, no `'`, `$`, backtick, `;`
    or newline in the guidance. The M3-01b spike project now references Hosting and proves this builder (its own copy removed).
  - App `Platform/AdminTerminal`: `ShellExecuteExW` with `runas`, the window as owner, `SEE_MASK_FLAG_NO_UI`; error 1223
    (`ERROR_CANCELLED`) is a quiet no-op, any other failure is `admin_terminal_failed` in plain words. No exception for control
    flow. Screenshot and simulated-run launches get `SceneAdminTerminal` (opens nothing, asks nothing).
  - Presentation: `WaitFacts` carries the stored `HostSetupRequest`, the last failed check's time and output (read from the
    `host_setup_verify_failed: …` record `HostSetupResume` appends) and the waiting try; a host-setup wait's age starts at the
    request, not at the last failed check. `HostSetupViewModel` (page), `SetupCommandRow` (one Copy per command: the stored
    text, unchanged), `HostSetupText`, `ShellViewModel.HostSetup.cs` (`ShellPage.HostSetup`, scene words `host-setup:waiting`,
    `checking`, `still-failing`, `done`, `cannot-check`, `gone`). Setup done runs Hosting's `setup-done` off the UI thread
    (`CheckSetup` seam): a pass marks every command Done, starts what can run and rereads; `host_setup_verify_failed` keeps
    it waiting and the reread brings the output; `host_setup_verify_withheld` leaves only the two ways out; a step answered
    elsewhere shows as gone. Ways out are the runner's own (Q12): "Change the task instead" opens the task file and the note
    card, "Try again with a note" sends `retry` with the note (both a new try).
  - Wiring: the host-setup Needs-you panel (page and under the lane) now says what is needed and offers "Set up your
    computer", which opens the page; M3-24's stopped row's "Set up your computer" is enabled and opens the same page (the
    test that pinned it disabled now pins it enabled).
  - Motion via the catalog: `HostSetupAppears` (the request card, Reveal 180 ms), `HostSetupStepResolves` (each command's
    Done, Confirm 240 ms, 40 ms apart, as the check passes), `HostSetupOutputAppears` (a still-failing check's output, Appear
    180 ms). Screenshot runs settle at once. Narrator: the check line, the outcome, the opened line and a problem are live
    regions raised once per real change.
  - Scenes (dark and light, 1440x900): host-setup-needs-you-row, host-setup-one-command, host-setup-several-commands,
    host-setup-still-failing. Fixture layers `invoicer-host-setup` (one command), `-several` (four, the gap1 frame's) and
    `-failing` (four, after a failed check at 14:31). No scene presses Copy, Setup done or the terminal button.
  - `docs/TESTING-WINDOWS.md` section 7: the owner's UAC hand check (No is a quiet no-op, Yes opens the guidance-only
    window, Ctrl+V pastes without running, right-click paste behaviour recorded, the app process never elevated).
- 2026-12-11: M3-09 written (Presentation + App, Linux; Win CI for the chip, the lane details and the scenes; not yet
  reviewed). `Watch/SpendTail`: incremental reader of `<spec>.spend.jsonl` (consumes only appended bytes; a last line
  without its newline is held, neither counted nor skipped; an unparsable line is counted in `SkippedLines`; a shorter
  file or a changed 1 KiB head starts over). `Watch/LiveSpendFeed`: follows the active feature; a hosted run's
  `SpendAppended` reads at once (`ShellViewModel.OnSpendEvent`), a change of the spend or price file reads after 100 ms
  quiet, capped at 500 ms from the first change (a steady stream cannot starve it); the event's amounts are never added,
  the file is the one source. `Board/SpendOverlay`: the live totals replace the snapshot lane's spend, tokens per model,
  cards' spend and the models with no price, before anything is drawn, so the chip, the lane, the cards, the 80% notice
  and the budget panel in Needs you (`BudgetPanelViewModel.Follow`) show the same numbers. No price: from the latest
  `prices.jsonl` record per model and connection (`Priced: false`; a price-file change alone redraws), said with M3-27's sentence on the lane (always) and as the chip's
  tooltip and Narrator name; a live read error stays visible behind Show details with its code; a started task's card shows its spend, $0.00 included. Announcements: `SpendBands` (below 80%, from 80%, at
  the limit); the lane's spend text and the chip announce only when the band (or the limit, the state word, the mode)
  changes, `LaneFigures.SpendAmount` only fades; the chip no longer replays its Appear on a spend tick. Shell changes in
  `ShellViewModel.Spend.cs`; `ShellViewModel.cs` 403 to 388 lines (`HeadBranch` moved to `ShellViewModel.Head.cs`). Scenes `cost-mid-run` (dark, light) and `cost-details`;
  fixture layer `invoicer-live-cost` ($4.68, the unpriced local qwen3-coder at $0, one line cut by a crash).
- 2026-12-11: M3-09 review round 1 (CHANGES_REQUESTED, F-01 High, F-02 Medium, plus small notes) fixed; not yet re-reviewed.
  F-01: a failed live read never replaces figures it does not have (`LiveSpend.Summary` is null until a good read); with no
  good read the full read's figures and models with no price are drawn and the error is a lane problem shown once (the overlay
  is laid over the lane as read, never over a lane already drawn, so a re-show neither stacks nor keeps it); a Board snapshot
  read after the tail's last good read wins over its totals, unless that read failed or could not read the spend log itself
  (it would carry older figures or $0); the feed re-reads 1 s after a failure. The tail reads through
  `SpendLog.ReadTail` (one open, `SharedFile.Retry`; a missing folder is zero spend). F-02: the budget panel in Needs you says
  M3-27's sentence under the amount (`BudgetPanelViewModel.NoPrice`, follows the lane); the chip shows a warning mark beside
  the amount (tooltip: the sentence; Narrator: the chip's name; the lane says it in full). Also: reads run on the thread pool,
  one at a time, outside the feed's lock (pokes fold into one more read), and the feed's watch starts off the UI thread; every
  snapshot pokes a read; no price is named per (connection, model) that actually spent (`SpendSummary.Bindings`); crossing
  80% is announced by one region (an Autonomous feature's notice, else a Guided feature's lane spend text; the chip never);
  the Decision Log's crash-cut wording is corrected.
- 2026-12-11: M3-23 implemented on its branch, not yet reviewed (box unticked). Core: `.kodemancer/project.md`
  (`ProjectProfile`, `ProfileFormat`), the read-only analysis session (`IntakeSession`: read/list/search plus
  `write_profile`, its only write), the estimate (`IntakeEstimate`), Git states (`GitHealth`), the other AI tools' notes
  (`AgentNotes`, read and listed, never changed) and the planner's profile brief with a stale flag (`IntakeMemory`,
  `ProfileDrift`). Hosting: `IntakeService` (offer, run, spend log) and `ProjectRebuild` (a clone's state rebuilt from its
  integration branches through the reconciler). Presentation: `IntakeViewModel` (offer, large repo, Git states, run, end,
  review, rebuilt) and `ProfileViewModel` (Looks right, the answer, the commands, Ask for changes). App: `IntakePanel` on
  the Board, `ProfilePage`; scenes `Scenes.Intake.cs` (dark and light, 1440x900). The App compiles and the scenes run only
  in Windows CI.
- 2026-12-11: M3-23 review round 1 (CHANGES_REQUESTED, box still unticked). F-01: one Core check for proposed commands
  (`ProposedCommands`, codes `command_*`) used by `write_profile` and by the summary page (on load and again at the save):
  a package or subcommand-driven tool with a wildcard subcommand (`npm *`, `git *`, `npm p*`), a code runner with a wildcard
  (`npm exec *`, `uv run *`), a delete or network program, a privilege program, or fixed words the classifier excludes
  (`npm publish *`) are refused; the page lists what it does not offer with the reason and code (a committed profile meets
  the same check); the notes and the current profile sit in the opening between lines carrying a per-run marker absent from
  that text. F-02: `AgentNotes.Scan` resolves each note through `PathSandbox` (a link out of the repository is skipped and
  named in the opening; a linked folder is never walked) and reads at most 8 KiB per file through a bounded stream, cut at a
  character boundary. F-03: an unpriced analysis writes `usd: unknown`, the summary says the cost is not known, the end line
  uses M3-27's "No price found" sentence, and an unexpected end says the spend is not known (with the least reported).
  F-04: opening another project resets the change conversation; a late result of the old request changes nothing. F-05: a
  COMPLETED spec with its branch is counted once; a branch whose tasks are all integrated and whose tip the checked-out branch
  holds is delivered and not rebuilt; any other is saved in progress and the card says "every task done, not delivered yet";
  the base branch is left unknown. Windows CI: the intake test compares the notes file byte for byte with its checkout
  (Git converts line ends there); `project.md` stays LF.
- 2026-12-11: M3-23 review round 2. F-06: a feature delivered elsewhere (every task integrated, its tip on the checked-out
  branch) is saved COMPLETED from Git (tasks DONE by the reconciler, approval "rebuilt from Git", base branch unknown, no
  branch made), so its DRAFT spec folder is neither queued for approval nor started. `ProposedCommands` also refuses deploy,
  infrastructure and cloud tools told to deploy, apply or delete (`firebase deploy`, `terraform apply`, `kubectl delete *`,
  `aws s3 rm …`; code `command_deploys`), exact or with a wildcard.
- 2026-12-11: M3-23 review round 3. F-07: a spec folder with no local state and no integration ref is checked against the
  checked-out branch: its `plan(<id>): ` commit and every task's `feat(<id>): <task> - ` commit reachable from HEAD (reverts
  honoured) save it COMPLETED as a delivered branch is; the plan without every task saves nothing and is a coded problem
  (`partly_integrated`); no plan commit on HEAD leaves a plain plan waiting for approval. Windows CI: the Needs-you scene test
  runs the shell on a manual clock, so the answered panel's 1.5 s linger cannot pass before the assertions read it.
- 2026-12-11: M3-17 written on its branch (not yet run on Windows; box left unticked). `package.yml` publishes `Kodemancer.App` (win-x64, unpackaged, self-contained, untrimmed) into `out\kodemancer\app\`, smoke-launches it with `tests/Kodemancer.App.UiTests/smoke-app.ps1` (Windows PowerShell UIA: window "Kodemancer", element "Board", close, exit 0; empty `--data-dir` under RUNNER_TEMP) and writes the zip size to the job summary; retention stays 14 days. `docs/TESTING-WINDOWS.md` gains the app, the user-PATH steps (with undo, for the `kodemancer deliver` commands, M3-14 follow-up a) and the owner's hand-check list (section 7 linked, not copied). To confirm on the first Windows run: the smoke passes on the runner, the zip size.
- 2026-12-11: M3-17 first Windows run green (`package` on `pkg/M3-17`): the smoke found the window and "Board", clean exit 0; zip 268.3 MB. Review round 1 (F-01): the package lacked `app\shell\` (only the Cli imported `ShellHelper.targets`), so the app could not run commands; `Kodemancer.App.csproj` now imports it (Platform removed from the helper's global properties) and `package.yml` checks `app\shell\Kodemancer.Shell.exe`, `Modules`, `hostfxr.dll` and `coreclr.dll`. Zip size to re-measure.
- 2026-12-11: M3-18 written (Presentation tests; box left unticked). `tests/Kodemancer.Presentation.Tests/Eval/`: the shell
  driven as the window drives it, with the keyed fake (`DeliveryScript`, T4 rejected once) plus a keyed planner, the real
  `HostedPlanner`, `ProjectSession`, `setup-done` and `unblock` on the sandbox's host (`SessionSandbox`). Covered: New feature,
  two questions answered (one with a note that reaches the planner), Approve plan starts the build at once; a 5-task feature
  (the CLI exit eval's plan, `evals/delivery/exit-5`) with one command answered in its panel under the lane ("Allow", which
  the broker applies once: "Allowed this time"), one rejection, one host-setup stop resumed with Setup done on its page; a
  second feature approved from Conversation while the first waits on the command starts by itself; the lane and the chip
  draw what `spend.jsonl` holds, to the cent, at the command and at the host-setup stop, and the Board's "Last delivered"
  spend equals the second feature's log; a run killed at a crash point (the 4th integration, or the first attempt of the
  second feature) and opened in a new window resumes on Continue, and the Board (lane, queue, Needs you, last delivered,
  task states, integration-branch files) equals the uninterrupted run's. About 10 s on Linux; the whole Presentation
  project passed 12 times in a row. The Windows leg (ci.yml runs the same tests on windows-latest) has not run yet.
- 2026-12-11: M3-34 written (Core + Presentation + App; box left unticked; Windows captures not run yet). Core:
  `ScopeGrants` (Executor) checks a scope request's paths once for every caller (the `allow_files` option, the CLI's
  `status` options, the panel's count): exact repository-relative paths only; a pattern, a folder, the root, a path outside
  the repository, and anything under `.git`, `.kodemancer` or another protected entry (`PathFacts.ProtectedEntry`) are
  refused with a code (`grant_outside_repository`, `grant_protected_path`, `grant_not_one_file`) and never offered.
  `Unblock` offers `allow_files` first on a scope wait when at least one path can be allowed; applying it resumes like
  `continue` and appends a `ScopeGrant` (paths, time) to `TaskState.ScopeGrants` in the same save (crash-safe like any
  answer). The grant lives on that task's state only, so retries and reworks keep it and no other task sees it. Enforcement
  is the existing `ScopeWriteGate`: the granted paths are matched whole (never through `Glob`), the app-folder deny stays
  first, and the written and real paths must both pass (a granted link to elsewhere is refused). The executor brief lists
  the granted files, the reviewer's claims say the person allowed them, and the receipt records them
  (`allowed_by_person`). Autonomous is unchanged (it never asks; granted files are simply not "outside the scope" there).
  Presentation/App: the scope panel reads "Allow these N files" ("Allow this file"), "Don't allow" (the old "Go on without
  them" with its note), and "Change the task" under More choices; outcomes "Allowed for this task. …" and "Not allowed. …";
  refused files are named in one plain sentence (codes stay behind Show details). The Review page marks a granted file
  "Allowed by you". Fixtures: `invoicer-needs-scope` carries the engine's request (`last_result.needs_scope`), so the
  needs-you-scope captures show the grant; `invoicer-review-supervised` adds `web/src/strings.ts` (outside T04's scope) to T04 with a grant, so the
  review-supervised capture shows the mark (its pinned reviewed SHA updated).
- 2026-12-11: M3-35 written (Core + Hosting + Presentation + App; box left unticked; Windows build and captures not run
  yet). T1, no estimates: `IntakeEstimate` keeps only the large-project rule (by file count, over 5,000 files) and the
  part list; the offer's time and cost tiles, the parts' costs, "Usually under 5 seconds" and "about to pass its limit"
  are gone; the offer shows "You can stop it at any time" and what is spent (with the person's own limit, when set); the
  intake has no limit by default (`IntakeSession.CapUsd` null: the agent loop's step bound is the only stop), and a budget
  wait says the feature "was stopped by its spending limit". T2, codes behind Show details: every snake_case code still on a main path (consent,
  budget, raise limit, conversation, lane, new feature, paused banner, profile, report, Settings' commands and limits,
  Start, Board's run problem and failed card, create Git) is inside a Show details expander; a damaged feature state reads
  "We couldn't read the progress of “title”" (file, parser error and code in details; never the feature number); models
  with no price read as one plain line ("One AI model has no price list, so its spend shows as $0"), the per-model lines
  in details; "spend log" became "spending record"; the last delivery says "added to your project"; the intake result is
  one confirmation (Looks right, with one sentence on the safe commands it includes; the list and checkbox fold away); the
  create-Git dialog states the need and folds the two commands. T3, plain words: "your project" instead of "main" in the
  autonomy consent, weakened checks, delivered/left-as-is headlines, the report's events and the hand-off reasons
  (the held words excepted; the branch name stays behind Show details); no "usual Git tool"; the push sentence only in the
  report; "Running from another window"; the close details, the review's "Tested and reviewed: the same version." and the
  fix card without scope/proof/task id. B18 needed nothing: the file name and "tracked by Git" were already behind
  Show details. T4: the command request already showed Allow / Don't allow with the rest under
  More choices (verified, unchanged); host setup states the need and folds the commands ("Show the 4 commands to run")
  and the failing check's output; Open administrator terminal and Copy stay. CLI: it keeps its codes and has no intake
  estimate to drop. Presentation's `AppExitEvalTests` failed once or twice under a loaded full run and passed in isolation
  three times (timing, not wording).

- 2026-12-11: M3-33 written (Core + Hosting + Presentation + App; box left unticked; Windows captures not run yet). Engine:
  `FixPlannerSession` (the `write_fix` tool) proposes a small fix for the held feature into `state/<spec>.fixplan.json`
  (draft, explanation, what it looked at, tasks, changes asked for, spend); the planner's spend goes to the feature's spend log
  (`fix_planner`). `DeliveryRunner.ApproveFix` takes the project slot first (refused with `another_feature_active` /
  `lock_held` while another feature is active, nothing changed), then the feature's run lock, and in idempotent steps:
  commits the fix's task files on the feature's branch (`fix(<spec>): ...`, compare-and-swap of its tip), writes them into
  its `tasks/`, and in one state save adds their task states with approval hashes, records the round (`SpecState.Fixes`),
  re-arms the final check (`FixPlanned`), drops the held hand-off and reopens the feature. The next run builds and reviews
  the fix tasks like any other, then the final check runs again on every goal; a passing one is delivered through the
  existing hand-off (base-branch rule unchanged), a failing one is held again and says why. Kill points between the steps
  resume to the same round. Hosting: `FixService.PlanAsync` / `Approve`. Presentation: `HoldFacts` (one source for the goal
  box: unmet criteria, else the `G1:` lines), `HoldDisplay` panels for Delivery, Final check and Needs you; the manual Git
  command, the "Run it in" row and the code line are gone from held pages; "On hold" badge, no success glyph, no Proven;
  `held_not_checked` offers Check again (primary) and "Use another AI service" (Settings), never Plan the fix. Needs you:
  "A goal was not met · <feature>" / "The final check did not run · <feature>". `FixViewModel` / `FixReader` / `FixDisplay`
  for the fix conversation (context card, explanation, Done when = unmet goals + "Everything that worked before still
  works", tasks that build on the finished work, spend tiles without an estimate, Guided | Autonomous with M3-24's consent);
  approving kicks the run. Title-bar chip "Planning a fix $spent / $limit" (spent only without a limit). App: `HoldPanelView`,
  `FixView` on the Conversation page while the fix is open, scenes `held-plan-fix-1..5` (all dark, 1 light too). The CLI
  is unchanged: the engine's command surface did not change.

- 2026-12-11 (M3-38, not ticked): the Git name and email form (gap3/GitName). The app's runs and Check again ask for the
  name and email before the hand-off (`RunnerOptions.IdentityMissing`, `identity_missing`): the base branch is not moved,
  Delivery shows "Putting … into your project" with "Saving the finished work on this computer — Waiting for your name and
  email", Needs you lists "Your name and email · this computer", and the form opens by itself. Save writes
  `git config --global` user.name and user.email through Hosting's `GitIdentityWriter` (process runner, one argument per
  value; the runner moved from Presentation to `Kodemancer.Hosting.Processes`), the hand-off is decided again at once and
  G3's "Saved." bar closes after 6 s or with Close. Cancel writes nothing; the work waits. The same form replaces the
  `git config` lines in the create-repository dialog (Save writes, then creates) and in the Autonomous dialog (Save only).
  The CLI printed no Git command and is unchanged (DLV-084's fallback). Linux tests: Core, Hosting, Presentation; Windows
  scenes added (form dark/light, email error, saved), not run here.
- 2026-12-11: M3-36 implemented on its worktree branch (not ticked). Core: work that weakens checks is rejected and redone
  in Guided as in Autonomous (`TaskRun.RejectWeakened`, WC finding); an old NeedsYou WeakenedChecks wait is reopened as a
  rejection on the next run, and "accept" is no longer offered for it. A task blocked on quality gets one automatic retry
  (`TaskState.AutoRetried`, saved before the retry, crash point `after_auto_retry_marked`) on the first higher tier whose
  model differs (`TierFloor`), with its open findings; Autonomous rewrites the task first (M3-24), Guided keeps the
  approved task. The retry honours the spending limit (a reached limit parks on Budget with the Blocked resume status); a
  person's retry clears the marker; Supervised keeps today's behaviour. The planner gets a second correction round in the
  same budget (`PlannerSession.Corrections = 2`). A final check that could not run tries once more in the same run
  (`final_verification_retried`), not after a cancel, a reached limit or a cause a retry cannot change; then M3-33's held
  "not checked" applies. A project that moved on is brought into `kodemancer/<spec>` before the final check
  (`BaseCatchUp`, `GitMerge`: a merge commit in the object database, first parent the feature, second the project;
  nothing pushed, the person's branch never touched until the passing check fast-forwards it): only when the final check
  runs and its verdict is none, passed or could-not-run; a passed verdict is re-armed to could-not-run before the ref
  moves (crash points `before_base_brought_in` / `after_base_brought_in`); never when the project's history was
  rewritten, the merge conflicts, or the project changed a file the feature changed (`base_same_file`, left for M3-39).
  Check again on `base_moved` / `not_fast_forward` decides the hand-off again, and if the project is still ahead and the
  feature has a final check, runs the feature again (as for `held_not_checked`). A delivered feature is never caught up. Hosting: a damaged
  feature state (not JSON, or JSON the store refuses; not a newer version, not an IO error) is copied aside and rebuilt
  from Git under its run lock (`ProjectRebuild.RepairDamaged`, on every project open, without the clone card): from the
  integration branch, else from HEAD's history; partly integrated on HEAD makes `kodemancer/<spec>` at HEAD so the rest
  runs; the rebuilt state replaces the damaged file in one atomic write (never deleted first); the base branch is kept only
  when the damaged bytes still name a branch that holds the approval point; with nothing in Git the file is left as it was. Damaged settings files (AI services, spending limits, command lists) are copied aside (`<file>.damaged-<time>`)
  and reset (`SettingsRepair`, on Settings open and project open); the existing damaged banners say so in plain words
  until the file is saved again. Presentation: the Stuck panel no longer offers the stronger-model try (the app already
  made it); no "Accept anyway"; CheckoutDirty, BaseUnknown, held and failed-hand-off words without Git terms; engine
  reasons (LTP ids, PATH) only behind Show details (test).

- 2026-12-11 (M3-40, not ticked): steady tests on Windows CI. Root causes read from the CI logs (jobs 149936506062,
  149949995418, 149962039869, 149967673028, 149986531294 and earlier saved runs): (1) CheckEvaluator: every failure was
  "command did not record its pids": Windows PowerShell's start-up (cmdlet module autoload) took up to 36 s on the loaded
  runner, past the 4 s limit and the 30 s pid wait; (2) ApprovalBroker LTP-076: the real 200 ms limit passed before the
  `Task.Run` resolution got a pool thread, so the waiter abandoned as owner and Resolve answered NotPending (correct
  product behaviour); (3) FrontMatter alias bomb: the 5 s deadline ran out on a `Task.Run` parse that passes in ms otherwise;
  a starved pool and a slow cold start (JIT, YamlDotNet load) were not told apart (the broker test ran normally in those
  runs), so the parse runs on its own thread with a 30 s bound, which covers both; (4) SystemProcessRunner: returned right after the kill, the dying process still held the
  folder; (5) the memory test (once, in m314: 2 min time-out with no output; in the same window sort.exe took 26 s against its
  30 s bound, normally under 1 s, and CheckEvaluator's PowerShell never recorded pids, so the runner stalled on process
  starts; its passing runs take up to 76 s against a 100 s bound) and the flat-colour capture (once) have no further
  evidence: the memory test only gains stage markers. Tests now wait on signals and move manual clocks; bounds are
  generous and fail loudly.

- 2026-12-11 (M3-39, not ticked): you and the AI changed the same file. Core: at hand-off, `SameFileFacts.Plan` compares
  the files the feature changed with the person's changes; a file only the person changed is left alone, ignored and
  app-owned files never count. (a) Uncommitted changes in the working folder: "mine" is the working file, "the AI's" the
  feature tip, the common ancestor the base tip. (b) Commits the person made on the base branch: "mine" is the base tip
  blob, the ancestor the merge base; asked only when the feature has a final check (else `base_moved` as before); the
  answer becomes a merge commit on `kodemancer/<spec>`. Both replace the files-in-the-way / uncommitted-changes stops and
  M3-36's `base_same_file`; structural clashes (a folder in the way) keep FilesInTheWay. The question is saved in
  `SpecState.SameFile` (hand-off code `same_file`) and asked in Guided and Autonomous alike, never resolved by the app.
  One choice for all files or one per file: Join both (a plain three-way merge first; the Normal-tier model only on a
  conflict, with the spending limit checked before the call (a reached limit waits on Budget), the
  `settings_limits_lost` refusal of the run respected, spend recorded, no estimate shown; a secret in either side means no join; a
  refused or unusable model answer asks again with `AskedAgain`), Keep mine, Keep the AI's. Join and Keep mine change
  what was proven, so the final check runs again before delivery and a goal no longer met goes to Plan the fix (M3-33);
  Keep the AI's in (a) delivers without a new check. Nothing is lost: before any working file changes, the version not
  kept (and in (a) the person's file) is copied to `.kodemancer/state/<spec>.backups/` (`<sha>.bin` exact bytes and
  `manifest.json`, app state, never tracked) and read back and verified first. Restore (Hosting `SameFileService`,
  under the run lock) first backs up the current file (`BeforeRestore`), then writes the exact bytes compare-before-write.
  Every step is saved before the next (stages Asked, Answered, Committing, Applied, Delivered, with per-file joined and backed-up marks); a kill at
  any step resumes, and a held or unproven feature never moves the base. Presentation: the Delivery page card (question,
  Recommended, See the differences with a line diff, per-file choices behind Show details, applying steps, Go on,
  delivered lede with Restore lines), the Needs-you row and panel (Join / Keep mine / Keep the AI's / See the
  differences open the Delivery page and answer there). App: `SameFileView`, Restore lines on `DeliveryView`, the
  Decision panel case; Windows scenes for frames 1 (dark/light) to 7, not run here. Linux tests: Core, Hosting,
  Presentation.

- 2026-12-11 (M3-39 review round 1 and ci/M3-39, not ticked): F-01 the answered, ignored and pattern-like paths (`a[b].txt`) are
  written literally, path by path (`GitCheckoutAdvance.Replace`: compare-before-write against the planned SHA-256, smudge filters,
  then the index entry set from the tip's blob or removed by path; DLV-087), never by a pathspec checkout; only `IsLiteral` names
  go through the safe checkout. F-02 ignored is decided by Git's ignore rules (`GitStatus.IsIgnored`); any other untracked file
  (inside a nested repository too) is the person's change and asked about; ignored files and staged copies replaced without asking
  are backed up shown, under the answer's id or `FileBackups.DeliveryKey(tip)`, and offered on the delivered page with Restore
  (app-owned `.kodemancer/` files stay hidden). F-03 a backup saved again follows the latest answer's Shown. F-04 the question
  keeps `RunIn` (the folder where the person's branch is checked out, a linked worktree too); drift checks, versions, the Delivery
  page's differences and each backup's `Folder` (Restore) use it. F-05 in (b) the answered paths are settled on both sides before
  Git merges the rest (modify/delete and binary clashes); only a conflict outside them stops. F-06 Join never sends a version over
  256 KB or not UTF-8 (`same_file_join_too_large`, `same_file_join_not_text`), checked before the secret check and the spending
  limit, and Join is no longer offered for that file (`JoinRefused`). An applied answer is used by the hand-off only while every
  answered file is the same blob at the feature's tip as where the answer put it (a later fix elsewhere keeps it; a newer AI version
  asks again) and the person's branch is where it was asked; a file changed just before the write is never written over and is
  asked about at once. A staged copy is backed up as `Staged` ("Your staged version of ..."). A backup names its folder only for a
  linked worktree, so Restore follows a moved project. Without a final check the words never say every goal is checked again.
  ci/M3-39, Windows: the fixture's seed checkout is written before `core.autocrlf` is turned off, so README.md is CRLF on a
  Windows runner and status lists it as changed; Plan asked about it. Reproduced on Linux (a CRLF README the person never edited)
  and fixed in the product: a working file equal to the person's own branch once CRLF is read as LF is not their change (backed
  up, then replaced). Diff and status paths are also compared `/`-separated now (LibGit2Sharp gives native separators); not shown
  to be the cause. ci/M3-39, Ubuntu, AppExitEval "Continue was offered in a run that was never killed" (lane `cmd:...`, waits
  empty, run Idle/NeedsYou, the first feature InProgress): the first feature had not finished, so no hand-off or same-file code
  ran; not reproduced in 10 local runs, not seen in earlier CI logs in this exact form. Hypothesis (unverified): the live command
  approval lapsed under load (the ApprovalBroker window M3-40 measured) and the run parked on the command after the driver had
  answered it. Nothing changed for it.
- 2026-12-11 (M3-39 after re-review and ci/M3-39b, not ticked): the line-endings-only rule skips binary files (a CR byte there
  is content, so it is asked about). AppExitEval "Continue … never killed": the Presentation project ran 5 times on main (ed6a009)
  and 5 times on this branch, one at a time, all green both ways. Root cause: a race in `ProjectSnapshotReader` that main has too.
  It read every state file first and the run locks after. A run that writes its last wait (T3's host setup) and then lets its
  lock go (`using (runLock)` in `RunLockedAsync`) between those two reads gave a lane Stopped with nothing waiting: Continue for
  one read, Needs you empty. Proven with a scratch 300 ms pause, never committed. In the old order the CI message came back word
  for word in 3 of 3 eval runs: board lane with no running line, Needs you empty, T3 NeedsYou(HostSetup) on disk. With the locks
  read first and the same pause, 3 of 3 runs were green. The reader now reads the locks before the states. A reader test with a
  probe that ends the run at the first lock read fails without the change and passes with it. The earlier hypothesis (a lapsed
  approval) is withdrawn. On failure the eval driver now also prints the board's active lane, its Needs-you items, each task's
  state and the run's last report. ci/M3-39b, Windows:
  - F04 compared the project folder with the seed text, but the fixture's checkout wrote CRLF. The test now compares the folder's
    own bytes before and after, and checks that Restore gives back the person's exact bytes. The product never writes there.
  - `ShellRunsTests.KeepWorking_AfterTheRunEndedByItself_…` timed out waiting for a fresh session, after the run had reached
    Closed. The reopen path is identical to main: `ProjectRuns`, `Session/`, the close dialog and the test. It failed in none
    of the 43 other failed CI runs checked and passed 10 of 10 local runs of `ShellRunsTests`. Cause unknown.
  - App `Scenes.Autonomous_Consent(light)`: the app's crash.txt shows `SceneReport.Write` was denied its `File.Move` while the
    harness read the report. The dark run of the same scene passed in 3 s in the same job, and `SceneReport`, the consent view
    model and the UI harness are identical to main. Harness file contention, not this branch.

- 2026-12-11 (M3-37, not ticked): Guided and Autonomous only. Core: `AutonomyMode.Supervised` and the acceptance park before
  integration are gone (also the `awaiting_acceptance` code, the "Supervised keeps its M2 behaviour" skip of the automatic
  retry, and the Supervised break before the mode confirms a final fix). `NeedsYouKind.Acceptance` and `AcceptedSha` stay so
  states written before still load: a run that finds an old acceptance wait accepts it itself and integrates it, as Guided
  would have (`TaskRun.Waiting`, the same place M3-36 redoes an old weakened-checks wait); the CLI's `accept` still answers
  one. Hosting: `ProjectSettings` has no Supervised; an old settings file with `"supervised": true` loads as it is (unknown
  keys are ignored, never taken for damage), runs Guided, keeps its limits, and loses the key on the next save; the damaged-file
  salvage no longer carries it. CLI: `--autonomy supervised` runs Guided with "warning: Supervised mode is no longer available;
  this runs Guided." (exit codes unchanged); usage and the error text name guided and autonomous only. Presentation + App: the
  Review page's Supervised bar, its note and answer (accept, send back), `ReviewAnswer` and its texts; the Final check's
  Supervised inset with M3-10's panel (`FixDecision`, `FinishDeps.FixPanel`, `NeedsYouViewModel.FinalFixPanel`) and its texts
  and icon; the Settings toggle, its note and tick; `review:supervised`, `review:note`, `review:answered` and
  `final-check:fix-waiting` words. A fix proposed and not confirmed yet (a run stopped in between, or an old Supervised
  state) now reads as the run's own fix card ("Kodemancer is fixing it by itself", "Starting · first try"); the next run
  confirms it by itself. Review picks the last delivered task (no acceptance wait comes first); an old acceptance wait reads
  as tested and approved. Fixtures: `invoicer-review-supervised` became `invoicer-review-approved` (T04 APPROVED, Guided,
  still with the file the person allowed, so M3-34's "Allowed by you" keeps a carrier); `invoicer-final-fix-waiting` became
  `invoicer-final-fix-proposed`. Tests: Core runs that stopped at the acceptance or at the proposal now seed the same state
  (`RunnerFixture.ToOldAcceptanceWait`, `UnconfirmFix`, an existing crash point), no hidden option; new tests read an old
  settings file, an old acceptance wait (Core, Review), an unconfirmed fix, and the CLI's old value. Scenes: Review_Supervised
  and Review_Note go, Review_Approved (dark, light; T04 opened from its card) and Review_AllowedByYou (its changes) replace
  them; Finish_FixWaiting goes (the fix card stays covered by Finish_FixCard). Mockups README marks the Supervised frames void.
  Left for M3-19: BLUEPRINT §4.1's Supervised row and the rulebook's final-fix line (03-delivery-flow-git) still name it.

- 2026-12-11 (M3-16, not ticked; not yet run on Windows): cross-screen motion, keyboard and accessibility pass.
  Motion audit (every `MotionMoment` against S10 and the Motion sentences of M3-10 to M3-15, which stand in for the M3-00b
  storyboard: gap2 holds no storyboard text): every moment is played by its owning screen and every reduced path is S10's
  (cards appear in place, Confirm and the Proof moment's badge cross-fade in 100 ms, the hairline sweep is dropped). Two
  gaps: the Board card's travel to the Review header ran on the connected-animation service's defaults (now the catalog's
  240 ms decelerate, `Motion.Travel`, basic configuration); S10's "Navigation selection" is NavigationView's own indicator
  (follows Windows' setting, not the app's switch; owner's). Keymap (S11, `docs/design/keymap.md`, `KeymapText` data): added
  F6/Shift+F6 regions (title bar Pause, navigation, page), the Board's arrows (XY focus), Home/End and a reading-order
  Tab over the cards (local TabIndex by column and place; cards were visited in insertion order), the access keys that
  still have their action (A Allow, D Don't allow, R For this try, W Always, N New feature, S Settings), Esc as Cancel in
  the Add AI service form and the note boxes (`EscapeKey`, read on PreviewKeyDown). Fixes: the lane's Show details sits
  under the spend figure (M3-09 follow-up d; the no-price line stays on the lane); the disabled button look (M3-14
  follow-up d) is the surface with muted text (6.3:1 dark, 7.4:1 light) instead of 42% opacity (2.7:1 and 1.9:1 for the
  primary), GrayText in high contrast; the Save key icons inherit the button's colour. `ContrastTests` check every token
  text colour on every fill for AA (all pass) and that Shell.xaml's disabled look uses the checked pair. UI tests: every
  scene is walked with real Tab presses once per screen and state (`Scenes.Walkthrough.cs`, hooked in `Run`, so new
  scenes are covered without a list), writing `<name>.tab.txt` (what Narrator reads per stop) and asserting names, no
  trap, focus never leaving the app; `a11y-passes.ps1` (non-blocking step) reruns one scene per screen under
  `KODEMANCER_PASS` = hc, text-150, text-200, motion-reduced, motion-full, each checked first against the app's report
  (new fields: `textScale`, `highContrast`, `liveMotion`); `--live-motion` keeps motion in screenshot mode and a motion
  capture must match the still one within 3% of pixels. Size: about 990 added lines (380 in `src/`, of which the
  Shell.xaml template split is about 100; the rest tests, CI and docs) against the 250 estimate (Decision Log).
  Motion call sites per screen (the audit's evidence; each reduced path read against S10 for the shell and Board moments,
  the other screens through the catalog's single reduced rule): shell (PageNavigation, FirstRunAppear, LoadingToContent,
  TitleBarChip, EmptyOrErrorState, NeedsYouCount); Board lane (CardChangesColumn, CardReachesDelivered, ProgressAndSpend,
  ReviewOpensFromCard) and dialogs (DialogEnters/Leaves); Needs you (NeedsYouAppears/Resolves/Leaves in Decision, Approval,
  Budget, Wait panels); Conversation (PlannerMessage, PlanRowFills, AnswerResolves); Review (ReviewAppear, AttemptResolves,
  DiffViewSwitch, ProofMoment); Final check and Delivery (FinishAppear, RerunResolves, DeliveryProof); Host setup
  (HostSetupAppears, HostSetupStepResolves, HostSetupOutputAppears); Settings (PageNavigation, SettingsAppear,
  KeyStateChanges, SettingSaved). Review round before handback: the subtle button's disabled look dims only its content
  (0.6), so styled text inside it dims too; the keymap class is `KeymapText` (text rule); a pass fails on fewer captures
  than scenes and on a high-contrast theme left on (hc runs last); a walk finding is asserted after the scene's own steps
  and checks; the walk accepts any window of the app in front (flyouts); `<name>.focus.png` shows the focus ring.
  First Windows CI (ci/M3-16 at 631b3a9): build and the other tests green; the walk failed 24 scenes on an unnamed Pane
  stop, the Needs-you card's ItemsControl (a Control, so a Tab stop by default; every ItemsControl now has IsTabStop
  False, checked by a XAML test), and create-git-confirm started behind the dialog (the dialog layer now takes any focus
  that would land behind it); the Ubuntu test host crashed on a BoardFeed raise after Dispose (both feeds now raise
  nothing once Dispose returned; the test dispatcher drops late posts). Review round 1 (F-01..F-05): access keys go
  through `AccessKeyGate` (nothing acts, no tips, while a dialog is open); `EscapeKey` leaves Esc to an open drop-down or
  popup and the note cards scope it to themselves; F6 does nothing in a flyout; the disabled brushes are generated into
  Tokens.xaml beside their colours; the opened spend details have a row of their own (a 1024 px scene checks the progress
  row); `Scenes.Keys.cs` presses real keys for the gate, Esc, F6 and the Board's Home/End and Tab-by-column;
  `KeymapTests` read the app's accelerators and access keys; `a11y-passes.ps1` uses the wide API, runs only in CI,
  restores each setting on its own (the scheme too) and stops only its own processes. None of the new UI checks has run
  yet: they need SendInput to reach the app on the runner.
  ci/M3-16b (dbe4830): the App build failed on CA1822 (the two access-key handlers did not touch the instance; they now
  pass `this`). `BoardLiveTests.FileChanges_InABurst_AreOneReload` failed on Windows: its helper replaced the state with a
  bare `File.Move`, outside the in-process lock our state reads take, while the shell read the state in the background; it
  now writes through `AtomicFile` as the CLI does. The app's own reads of project files (spec headers, Git's HEAD, the
  intake profile, Review's disk copy) used `File.ReadAll*`, which shares Read only; they now go through `SharedRead`
  (Read, Write and Delete shared), so an editor or the AI saving or deleting the file is never refused by the app.
  `ExitEvalKillTests` (seed 20261210) failed because its "killed" run finished before the kill time: the reference run
  (13.7 s, cold) is longer than the later warm runs, and kills fall within 60% of it. No file of that path changed in
  M3-16 (Core, Hosting and Cli untouched); left for the orchestrator as a timing flake of the eval.
  Gate on the merge of main (e1594c1) and ci/M3-39b: `ShellRunsTests.KeepWorking_AfterTheRunEndedByItself_...` hung on
  "a fresh session". The cause was the test UI thread, not the product. `ProjectRuns.OpenAsync` awaits the session's creation with
  `ConfigureAwait(true)`. The app resumes it on the UI thread (the generated Main installs the DispatcherQueue context), but
  the test's `QueuedDispatcher` installed no context. So the session was assigned on a pool thread that posted nothing, and
  the wait woke only if an unrelated post came later. With the Board's reload already drawn, it hung for the full minute.
  A 500 ms delay in session creation (temporary, not committed) made it fail every time. While draining, the
  `QueuedDispatcher` now installs a context that posts to its queue, as the app's UI thread does. With the same delay the
  test then passed in 1 s. `QueuedDispatcherTests` proves it without a delay and fails on the old dispatcher. Not the cause: the
  feed's raise lock and the dropped posts after Dispose (the reopen keeps the same feed and dispatcher; posts drop only at the
  test's end), nor the lock-first reader.
  ci/M3-16d: `ApprovalBrokerTests.RequestAsync_NoTimeoutByDefault_...`: the request was resolved, but its task did not end
  within 10 s on Windows. Ruled out:
  - a lost Resolve. The entry is registered under the lock before the first await, and the test now asserts `Resolved`.
  - the M3-40 Clock. It is not on the path with no timeout.
  - a lock or sync context on the continuation. It needs only a thread-pool turn.

  A temporary experiment (not committed), shaped like the test with the pool capped and busy, gave the exact failure:
  `Resolved`, then a timeout. The wait's timer won over the queued continuation. So the leading cause is thread-pool
  starvation in the shared Core test process, not proven for that run. A likely source on Windows only: `WindowsCommandRunner`
  reads anonymous pipes through `FileStream(isAsync: false)`, so every running command keeps two pool threads blocked for its
  whole life. .NET's own `Process` does the same. The Posix runner's pipes are truly async. On a timeout the test now prints
  the pool's thread count and queued work. Follow-up for the orchestrator: overlapped pipes for the Windows runner.
- 2026-12-11 (M3-19, not ticked): plan and docs sync, docs only (no code, tests, scripts or workflows touched).
  AGENTS.md: the map lists every project under `src/` and `tests/` (adds the app, the UI tests, the eval host and the
  admin-terminal spike), both solutions (`Kodemancer.slnx`, `Kodemancer.Windows.slnx`) and a table of the CI jobs (`ci`,
  `app` with `admin-terminal`, `package`, `prune-ci-branches`). BLUEPRINT: §4 and §4.1 lose Supervised and the
  Autonomous size or cost threshold; the final check holds an unproven feature (the base never moves, the app plans a fix);
  weakened checks are always redone; the same file is always asked; the spending limit is only when set. Rulebook
  DLV final-fix line, README `--autonomy supervised` wording and the mockups' NOTES (a superseded note at the top) synced.
  TESTING-WINDOWS: the `--max-usd` caveat now says the cap is only as exact as the price and is optional; section 10 gains
  hand checks for the Git name and email form, a held feature with Plan the fix, the same-file question with Restore,
  the keyboard, text size and reduced motion.

- 2026-12-11 (M3-22a, not ticked): setup and commands in Autonomous, from the owner's Node run. (1) Task front matter
  gains `setup` (commands that install dependencies in a fresh copy) and `setup_inputs` (the files they read); the plan
  check judges each setup entry like a proof entry and each input as a plain relative path; approving the task approves
  them (same file hash, LTP-074 a); Autonomous self-approval waits on a setup line the policy would not allow, like a proof
  (`setup_not_allowed`). The planner prompt describes both without naming a tool; the plan pane lists them first under
  "Tests the app runs" ("Prepares first: ..."). (2) The app runs setup itself through the proof runner (direct spawn, Job
  Object limits, timeouts, redaction) before the session and before the proof, again when an input's bytes change, and in
  the scratch checkouts of the integration and the final check (`TaskSetup`, `TaskRun.Setup.cs`). Skipped while no input
  exists (an empty repository whose first task writes the manifest). A failure is an Environmental block with the real
  output tail (`setup_failed`); a missing program before the session tells the agent to ask for a host setup (M3-11),
  before the proof it blocks (`setup_missing_program`). Files the setup writes before the proof that Git does not ignore (the
  lock file of the first install, in the owner's empty repository) are committed by the app like the session's leftovers
  (DLV-022), so the proof tests a commit; only a failed commit blocks (`setup_changed_files`).
  Setup lines are in the gate's proof-line grant, so `npm install` runs in the session even with `npm.ps1` beside the program.
  The brief gains "Setup" and "Commands" sections; in Autonomous it says other commands may be denied, a denial is final,
  and never to ask for a permission or policy change. (3) The careful answer never picks an option that asks to change
  permissions, the policy or the mode (`CarefulAnswer.OutOfReach`); with every option out of reach none is invented
  (`options_out_of_reach`). A question after a command denied in the same session stops the task with an Environmental
  block naming each command and why (`command_needed`), with no answer taken and no rewrite. Tests use the owner's exact
  Portuguese questions. (4) The rewrite brief gets "Environment facts": distinct denied commands and the last setup (or
  that none ran); the prompt says not to blame the code for them. (5) Command output is decoded per line: valid UTF-8 as
  UTF-8, otherwise the console's OEM code page on Windows (`ConsoleText`); tested with cp850 bytes of "não é reconhecido".
  (6) `Select-Object Name, Length`, `if (Test-Path x) { Get-Content x }` (reads only) are judged as reads; `Format-Table
  -AutoSize` and `Out-String -Width N` already were; a denied line now names only its denied parts and says the rest are
  allowed (the owner's `npm -v` line). Shell plan hash bumped to v2. Rulebook notes on LTP-067, LTP-070, LTP-074. The stuck
  panel's existing body says in plain words why for the four new codes (codes behind Show details). (7) End-to-end
  regression `OwnerNodeRunTests`: Autonomous, no manifest, `npm` plus `npm.ps1` on a fake PATH, real gate, real proof
  runner over a fake process runner, LLM simulation: the app installs then proves, `npm -v` denied and recorded, no
  question, one session, integrated. Not run here: Windows-only behaviour (the real `npm.cmd` spawn through cmd under the
  Job Object, `GetOEMCP`) needs a `ci/M3-22a` run.
- 2026-12-11: M3-22c on `worktree-agent-ab4161236fbdee4bd` (review pending). Reproduced on the owner's plan, kept as test data in
  `tests/fixtures/plans/owner-run-001`. (1) Scope warnings: the five lines were T01 citing `src/`, `tests/`, `dist/` and
  `node_modules/`, and T06 citing the route `/api/`. Three false-positive classes, not one: build output, a folder whose files
  the scope lists file by file (the `src/x` probe matched only globs), and a rooted route. The check moved to `ScopeCiteCheck`.
  It leaves out `IgnoredPaths`, a stack-neutral output list (`dist`, `build`, `out`, `bin`, `obj`, `node_modules`, `target`, `coverage`)
  plus the root `.gitignore`, read by all three callers that have the repository (planner, approval, app). It also skips
  rooted tokens and every path in a sentence naming `.gitignore` (RPL-031), and counts a folder as covered when the scope
  lists something inside it. `PlanIssue.Path` carries the path. Real scope gaps join RPL-030's first correction only: a
  warning never buys M3-36's retry and never blocks. The app merges lines per path: "Tasks 2 and 4 mention X, a file they
  are not allowed to change." (2) Stop block: the logs (questions, then Planned; `turns: 2`; corrections run only on errors)
  rule out both of the brief's guesses. Reproduced by reading the code: when a call ends, `Update()` runs on the snapshot a
  feed refresh read mid-call (phase Planning, no plan). "Reopened after a stop" then matched, and the panel showed until the
  read after the call. It is fixed with a `_rereading` guard and a test that fails without it; review: only a read started after the call ended
  clears the guard (a read sequence number), so a late mid-call read cannot bring the flash back (tested). The owner's block has no
  Continue planning button, but every `StoppedTitle` panel has one. So `Panel` was already null when the screen was taken,
  and the view kept drawing the card. The likely cause is that `Ui.ShowIf(ViewModel.Panel)` and the `Panel.Title`/`Panel.Body`
  paths did not update when `Panel` became null, while the two buttons' functions did run again because `PanelIsPrimary`
  changed. The likely sequence: the flash at the end of the first call (`StartNewAsync` never sets `_starting`), then the card
  stuck. The card now binds `Ui.Show(ViewModel.HasPanel)`. That is a binding change, not a layout change, and it needs the
  Windows CI (`app` job) to confirm. As a further guard, a Cancelled result never shows a panel beside a plan ready to approve
  (this changes `Thinking_ShowsTheCardAndStopEndsTheCallKeepingEverything`).
  Tests: `ScopeCiteCheckTests`, `PlannerScopeCorrectionTests` (scripted backend), `PlanHonestyTests`.
- 2026-12-12: M3-22d on `worktree-agent-a5c19a4c1b3ad8a4b` (review pending; Windows CI needed for the App and scenes). Per item:
  (1) Ready cards: `proof_name` is an optional task field (planner prompt, `write_fix`, `TaskDocument.ProofName`, at most 60
  plain characters, never a plan error); the card and the plan row say "Proof: <name>", else the first proof line. Every card
  but a plain delivered one is full: number pill, "After task N" (or the try) with the spend on the top row, the title wrapped
  to 3 lines with the full title as tooltip, the proof line. (2) "Decided alone · N" is a link under a thin rule that opens a
  Flyout (`DecidedAloneFlyout`: title, "Task N · title", ×, rows with icon, words, command tag and "reason · HH:mm", footer).
  `DecidedAloneDisplay.Rows` is the only source of the count; an Autonomous lane adds "Ran the setup" from the task's last
  passed setup, which the receipt now keeps (`Receipt.Setup`). (3) `StoppedLaneDisplay`: with no active feature, the first
  stopped feature still waiting (else the first) keeps its lane, read-only ("Stopped" badge, "Ran on its own", red outline,
  waiting cards at 62%, "See what's stuck" or "Raise the limit" as the one primary); its row is not drawn again; In line uses
  the gap4 caption; In line and Ideas share a row when both are empty (`ListsSideBySide`). (4) Title bar and Recent projects:
  "Stopped · needs you" (error chip, spend without a bar), "Stopped · goes on next" once answered. (5) Stuck panel:
  `StuckDisplay` picks one reason sentence from codes and facts only, then "What the AI said last", "What it asked, and the
  answer the app took", "Where it failed · <step>, on try N" with the real line (picked by shape: first line that is not an
  echo or shell decoration), "Open the log" (`.kodemancer/logs/<spec>/<task>`, says so when missing) and "Copy details"; the
  rewrite line and "Code: …" in Show details; `NeedsYouText.StuckBecause` is gone. (6) Each try records its effort and the
  catalog's display name (`AttemptRecord.Effort`, `ModelName`; `CatalogModel.Name` from models.dev `name`); "Try 2 · Deep ·
  Haiku 5.5 · high effort", the id when no name. (7) `ShellWindow.Pane`: below the expanded width the open pane gets the raised
  surface, a right border and a ThemeShadow; the menu button reads "Open navigation"/"Close navigation". (8) The plan shows
  "Prepare the project: <setup> · run by the app before each task's tests · approved with the plan" as the first Tasks row;
  `PreparesFirst` is gone; "Worth knowing" drops "before you approve" once approved. (9) `NoFeatureBody` reads "what Done
  means". (10) "Other: write your own answer" is the last choice of each planning question; its box opens focused and hides the
  note; the answer is `PlanAnswer.Written` (typed `Own`, no option), validated, stored redacted and given to the planner as
  "none of the options; the user's own answer: …". Fixtures: new layer `invoicer-stopped`; `invoicer-decided-alone`'s question
  details now use the engine's "chosen: "/"not taken: " prefixes. Scenes: `Scenes.Gap4.cs` (ready cards, the flyout open,
  stopped lane, stuck panel, own answer, the overlay at 1024). Tests: Core 3364, Presentation 1162, all cross-platform green.

- 2026-12-11 (M3-22b, not ticked): session logs that explain a stop. One JSONL file per task per delivery run under
  `.kodemancer/logs/<spec>/<task>/`, shared by the runner and the task's executor and reviewer sessions (`TaskLogs`), so it
  reads in the order things happened. Session side: every tool call is a `tool_call` line (tool, one-line argument summary,
  `ok`/`denied`/`failed` with the first line of the reason and, for a denied command, a stable `reason_code`
  (`policy_denied` for a rule of the policy, `approval_denied` for an approval refused, `dangerous_command` for Autonomous
  mode's own denial: new `CommandGateDecision.Code`, `ApprovalOutcome.Code`, `ToolOutput.DenialCode`), elapsed ms; for
  `run_command` also exit code, termination,
  duration and the output tail), from a new `LoopEvent.ToolCalled` raised by `ToolDispatcher` through the existing
  `OnEvent` hook; `run_command` now reports `CommandFacts` on its `ToolOutput`. Permission events of the session go to the
  same file (`LoggedPermissionSink`); `session_end` carries the code, detail, summary and question. Runner side: a new
  `ITaskLog` seam on `RunnerOptions` (no-op by default, guarded like the event listener) fed two ways: (a) a state diff at
  the same save that raises the Board events (`TaskLogDiff`, from `RunState.Observe`): `command_denied` with its reason code,
  `question` with who answered (`app` with `most_careful_option`/`options_out_of_reach`/`no_options`, `none` with
  `command_needed` or `waiting_for_person`, `person` with the note given through unblock), `task_rewritten` with the
  environment facts the rewrite saw, `setup_result`, `attempt_started`, `needs_you` and `blocked` with code, class, detail
  and options, `task_status`; (b) memory-only facts from a new partial `TaskRun.Log.cs`: each setup and proof line that ran
  (`command_run`: kind, line, exit code, timed out, duration, rerun, output tail) and how the run ended (`run_result`), and
  `setup_skipped` with `inputs_missing`/`inputs_unchanged`, a refused or failed rewrite (`rewrite_refused` with the facts
  it was given), and `run_end` (end, code, detail) for every task run, so a stop that changes no state (cancelled, paused,
  consent withdrawn, a failed save) still has its line. `TaskRun.cs` did not grow (two call sites swapped). Every text
  is redacted before it is cut (`LogTail`: last 40 lines / 8 KB, one-line summaries of 300 chars) and again by the file
  writer (LTP-077, DLV-048). `SessionLog` appends and closes per line (a killed run keeps its log, nothing stays open, a
  removed file is never recreated; a file held by a reader without write sharing is retried, then only that line is
  dropped, and two dropped in a row stop the log; a stop is reported once, as a trace warning when the caller gave no
  handler; a redaction that times out withholds the text) and is capped at 8 MiB: one `log_truncated` line, then only the lines that say how the task or session ended,
  within 256 KiB more. The CLI's `run --sessions` log is unchanged (its observer skips the new
  event, already logged by `ObservedTool`). Tests: `TaskLogRunTests` (the owner's sequence with the LLM simulation: setup
  skipped, question answered by the app, the setup run, a command that ran, a denied one, the failing proof, the block, in
  order, with a key in arguments and in command and proof output never in the log; command_needed; a rewrite made or
  refused with its environment facts; a person's answer; a writer that throws), `TaskLogsTests` (one file, order,
  redaction in the file, truncation, small lines after the marker, permission events, a removed file), `LogTailTests` (a
  key across the cut leaves no fragment), `ExitEvalTests` (the real CLI `deliver` wiring: one file for T2 with the sessions'
  and the runner's lines). Not covered here: integration and final-check proofs run through the integration service, not
  the task's logged proof runner, so their failures show only as the `blocked`/`run_end` lines; the final check's setup
  runs (`FinalVerification`) belong to no task and are not logged either (their failure is the final check's code); a Windows reader holding
  the file (the retry) needs a `ci/M3-22b` run. No CLI command reads these logs today.
- 2026-12-12: M3-22k on `worktree-agent-a96f732528d52917c` (review pending; the App's XAML is unchanged, only the know-how
  strings it binds changed, so a Windows CI run is still wanted for the plan pane). A skill's `SKILL.md` has front matter the
  app writes (`name`, `role: builder|reviewer`, `description`) and a body the planner writes (`write_plan` skills now take
  `name`, `role`, `description`, `content`; RPL-055: at most 2 KiB, the size the sessions get uncut, no header in the body). The planner writes proposals only
  in its spec folder; a proposal under the name of a project skill carries `replaces` (the hash of the project file it read).
  Approval (`SkillPlan.Resolve` + `Apply` in `ApprovalService.Commit`, Guided and Autonomous alike) binds every skill the tasks
  use: the approved bytes are committed with the spec and tasks, hashed in the state (`SpecState.SkillHashes`), copied into
  the spec folder (a reused project skill too) and, for a new or improved one, written to `.kodemancer/skills/<name>/SKILL.md`
  (not ignored, never committed by the app, like `project.md`), with the ledger `state/project.skills.json` of approved hashes.
  The runner reads the spec's copies (`SpecFolder.RunTasks`, links refused) with role and hash; a skill not matching the
  approval (changed, removed, never approved) parks the task as `external_edit` like an edited task file, and re-approval
  accepts it. The builder's brief gets only builder skills, the reviewer's facts only reviewer skills (labelled guidance, never
  criteria, RPL-055 and RPL-043), the final check the feature's reviewer skills (at most 4), a fix task (final-fix or planned
  fix) the feature's skills. The planner's snapshot lists the project's skills (name, role, one-line description, a mark when
  changed outside a plan; at most 20 lines and 2 KiB). Plan checks: `skill_missing`, `skill_changed_on_disk`,
  `skill_name_clash`, `skill_path_refused` (errors) and `skill_edited_outside_plan` (warning). The plan pane says each piece of
  know-how with its role and whether it is new or improved ("pdf-layout (for the builder, new)"). Tests: `SkillPlanTests`
  (two simulated planner runs: builder and reviewer skills proposed and promoted, a second plan sees them and improves one;
  edited project skill refused; id, case and link validation; bounded snapshot), `SkillRoleRunTests` (each session gets only
  its role's skills, the final check the reviewer's, a tampered skill parks before any session, a legacy spec still works),
  `SkillApprovalTests` (commit, hashes, promotion, tamper detected and re-approved, refusals), `WritePlanToolTests`.
- 2026-12-12: M3-22l on `worktree-agent-a7e8e1961ee866e67` (review pending; the XAML line needs a `ci/M3-22l` run). (1) In
  Autonomous the brief's Scope section reads "Scope (where this task's changes belong)" and adds `ExecutorBrief.OutsideScopeAutonomous`:
  a file outside the scope that the task needs may be written, kept minimal, with which files and why in warnings; the reviewer
  judges every such file and they integrate only if it approves; never ask for scope or write access; protected paths still need
  an approval (denied in this run) and the app's folder is always refused. An empty scope says "(none listed)". Guided is
  byte-identical. The static prompt and the `submit_result` description now say to use needs_scope only when the brief does not
  allow the path. `CarefulAnswer`'s two answers that pick no option (no options, options out of reach) end with
  `OutsideScopeGoesAhead`. (2) The "question:" prefix is the runner's storage format (`TaskRun.Park` writes "<code>: <detail>",
  read back by `StillWaiting`); `ProjectSnapshotReader.Facts` passed it through, while the fixtures stored the bare text, so no test
  saw it. `ProjectSnapshotReader.WaitDetail` strips the kind's own code for questions and scope requests only (budget and host
  setup keep theirs). The same prefix made a real scope request's reason read "paths: why"; fixed by the same line. Show details
  for a question no longer repeats it nor adds the bare "question" (`DecisionPanelViewModel.Details.cs`, moved out so the view
  model shrank to 381 lines). The XAML quote loses `FontStyle="Italic"` (gap1/Escalations C draws it muted, not italic).
  Tests: `ExecutorBriefTests` (Autonomous vs Guided wording), `OwnerScopeQuestionRunTests` (the owner's question: answered by the
  app in Autonomous with and without options, parked as "question: ..." in Guided), `QuestionPanelTextTests` (runner-format
  records through the real reader: the question once, no code word; the scope reason; `WaitDetail` per kind).

- 2026-12-12: M3-22h on `worktree-agent-aeb254af2ecee84f2` (review pending; the App code and the scenes are not compiled
  here and need Windows CI). Per item:
  - Core: `FinalCheckStarted(spec, at, attempt)` and `FinalCopyReady(spec)` from `FinalVerification` (copy ready = after the
    setup, before the proofs); `FinalVerificationState.StartedAt` saved with the verdict; `FeatureEnded(spec, ending)` derived
    in `StateEvents` from the durable state (a new hand-off: delivered, held or waits for you; else a final-check fix newly
    proposed: fix started). Codes only; the feature's title is joined in Presentation.
  - Board panel (gap5/BoardFinalCheck, Light, Met): `FinalPanelDisplay` (steps, proofs named as the cards name them, goals,
    "Running for m:ss" from the start event only, "Took m:ss" from the saved start), `RerunProgress` follows the new events,
    `FinishViewModel.BoardPanel` (1 s clock while it runs), `BoardHostViewModel.FinalPanel`/`FinalClock` (the panel object is
    kept while only the clock ticks), the running line "Final check running: <step>" / "Every goal is met · adding it to your
    project" with "Nothing needs you", the chip "Final check running" / "Adding to your project" and the header tail. Gap, held
    and not-run tones per NOTES (no frame). App: `FinalCheckPanel` spanning the six columns (`LanePanel.Span`, cards under it),
    `StepMarkView` (ProgressRing, a still ring with a dot under reduced motion), section "Final check", title and step said once.
  - Delivered cards: always full (`CardSize.Compact` removed); the number pill success-tinted with a check, "Task 1, delivered".
  - Endings: `EndingDisplay` (route, banner and notification words, the activation argument) and `EndingsViewModel` (the
    600 ms hold, idleness checked again when it ends, the banner until dismissed or opened, dismissed per feature and ending in
    memory, one notification per ending when not in front). App: `EndingBannerView` above every page (status, polite, Tab:
    action then Dismiss, Esc inside dismisses), `WindowActivityTracker` (activation, minimized, focused text box, open popups,
    pointer pressed, last key), `SystemNotices` (Windows App SDK `AppNotificationManager`, registered outside screenshot and
    scene runs only, the click marshalled to the UI thread, failures logged). Scene switch `--ending delivered|gap|held|waits[@board]`.
  - Tests: Core `FeatureEndedTests`, `DeliveryEventsTests` (new events, the start saved); Presentation `FinalPanelDisplayTests`,
    `BoardFinalPanelTests`, `EndingsTests`, `ShellEndingsTests` (the panel from the shell's own reads under a run lock, the
    clock from the event, the report opening after the hold, a notice's argument), `LaunchOptionsTests`, `BoardDisplayTests`.
    UI scenes (`Scenes.Endings.cs`): the running panel (dark, light), Met, the report opening by itself, the delivered banner
    (dark, light), the gap and held banners. Full cross-platform suite green.
  - Review (CHANGES_REQUESTED, F-01 to F-04) fixed on the same branch: no gap or hold banner on the Board (shown on the next
    page), notification clicks only for the project that sent them, the delivered lane and panel kept through the hold, and a
    notification for WaitsForYou. Tests: `EndingsTests` (the view model's Board rule, another project's argument, the hold's
    release order), `ShellEndingsTests` (a read during the hold keeps "Feature delivered").

- 2026-12-12: M3-22j on `worktree-agent-a06f6fb63fd121d16` (review pending; the App code and the scenes are not compiled
  here and need Windows CI). Per item:
  - Session start events: `SessionStarted(spec, task, role, attempt, at)` with tier, model, display name, effort and skill
    names, published by the runner for the builder (from the try's record) and the reviewer (`ITaskReviewer.ModelFor`,
    `ModelNameFor`, `EffortFor`, default null; the composer's reviewer resolves its binding). A per-session event, not
    `AttemptStarted`, so a resumed session says who it is too. The task log's `session_start` lines carry effort and skills for
    both roles.
  - Steps: `LoopEvent.ToolStarted` (before the tool runs; `ToolCalled` comes after it) reaches the runner through the requests'
    `OnLoop`; Core classifies the call (`SessionSteps.Classify`: read, search, read the changes, change, run the task's proof
    line N, run a command, hand over, ask for setup, other) and publishes `SessionStep` with codes only. The CLI and the
    session log ignore `ToolStarted`; the Board does not reload on session events.
  - Board: `LiveWork` (the sessions from the events, keyed by feature and task; Testing from `ProofEntryStarted`),
    `WorkingDisplay`/`WorkingBlock` (forms by measured width 200/140/110 px, the Narrator name always whole, the flyout's live
    box and rows), the words in `BoardText.Working.cs`, `CardViewModel.Working` (only on the running task, with no badge, while
    the lane works and the run lock is live), the flyout's 1 s clock only while one is open, "Open the log" (the task's log
    folder, or "No log was written for this task yet."). Without events (a reopen, a CLI run) only the state's facts show.
  - App: the card's live block (a button, `KmBrandSubtleBrush`, the new `KmLiveBorderBrush` in dark, light and high contrast,
    the success dot with its 22% halo), the live card border, `WorkingFlyout` ("Building now"), the dot's breathe (2.4 s, off
    for reduced motion, screenshots and a window not in front: `MotionGate.InFront`), the step cross-fade, the flyout appearing
    and the block leaving; under 140 px the top row keeps only the spend.
  - Scenes (`Scenes.Working.cs`): the builder dark and light, the flyout, the reviewer, Testing, 1024 and 480 px; scene switch
    `--working builder|reviewer|testing` (scene runs only). Existing scenes on the running 012 (`Running(world)`) now show T03's
    block without words from a run ("Working on the code") and one more tab stop: Scenes.cs, Gap4, Narrow, Keys, Runs,
    Autonomy, LiveCost; their Tab walks and captures change on Windows CI.
  - Tests: Core `SessionEventsRunTests`, `ToolStartedTests`; Presentation `WorkingDisplayTests`, `LiveWorkTests`,
    `BoardWorkingTests`, `LaunchOptionsTests`. Core 3436+14, Hosting 264, Cli 185 and Presentation 1297 green here.
- 2026-12-12: M3-22i on `worktree-agent-a519c1a6d3e30172f` (review pending; the App code is not compiled here and needs
  Windows CI). Per item:
  - The plan proposes: `write_plan` requires `try_it` (kind `run`, `library` or `none`, a one-line summary, and per kind the
    steps with exact commands, what to look at, an example request and the README section it came from; or where the part is,
    a line that uses it and its tests; or the area and why there is nothing to run). `TryItFields` checks it (closed fields
    per kind, one-line texts, sizes, relative paths); the app writes it into spec.md as "## How to try it" (summary plus a
    fenced JSON block), so it is approved and hashed with the plan. `SpecDocument.TryIt` reads it back (optional: old specs
    stay valid; a broken section is a warning). One planner prompt line asks for it, never guessing a command.
  - The final check confirms (`TryItCheck`, after the proofs pass, on the scratch copy of the finished work): a command stays
    only if the check ran it and it passed, or a guide shows it as code (the named source file, the root Markdown files); a
    step it cannot find is replaced by the single unused command with the same action (program and subcommand or script) in the named section, else dropped; an
    address or an example request needs the guides; the library's file must hold the symbol, and its usage line name it. The
    result is redacted and saved as `FinalVerificationState.TryIt`; each change is a `try_it_corrected` warning.
  - The plan pane shows "How to try it" (gap5 PlanTryIt, PlanTryItNothing): `PlanTryIt` (code in mono, "Nothing to run:" in
    strong), `PlanTryItView`, staggered with the plan's rows.
  - The report shows "Try it" (gap5 FinalReportTryIt a, b, c) right under the headline: `TryItDisplay.Section` (only a passed
    final check, the work on the branch, something confirmed), `TryItCard` (Copy per line, "Copied" for 2 s on that line only,
    a held clipboard said with its code, "Open README.md"/"Open cost.ts" the M3-12 way inside the project, "Open the project
    folder"), `TryItCardView`/`CopyLineView` (cross-fade of Copy/Copied, steps with their place in the list, a polite live
    region). The saved Markdown report has the same section.
  - Tests: Core `TryItFieldsTests`, `TryItCheckTests`, `FinalVerificationTryItTests`, the planner tests updated for the new
    required field; Presentation `TryItDisplayTests`, `TryItCardTests`, `FinishTryItTests` (the saved try-it read from the
    state file to the card; a reload with the same section keeps the card and its "Copied"), AppXamlTests for the two new
    views. Fixture layers `invoicer-try-it` (with a README), `-library`, `-none`; UI scenes `Finish_ReportTryIt` (run dark and
    light, library, none). Not done: scenes for the plan pane's PlanTryIt and PlanTryItNothing, and no screenshot has been
    compared with the mockups yet (Windows only).

## Decision Log
- 2026-12-12: M3-22j done. Who is working: `SessionStarted` (model, effort, skills) for builder and reviewer,
  `LoopEvent.ToolStarted` and `SessionSteps` codes turned into plain step words; the live card block (role, model, effort,
  step, a calm live dot that stops under reduced motion, in screenshots and out of front) with width forms down to role and
  model; the "Building now" flyout (who, know-how, model, try, spend, last steps, Open the log). Review F-01 (Testing claimed
  the proof ran before `ProofEntryStarted`) fixed; N1, N3 (a session of another try is ignored), N4, N5 done. Windows CI
  `ci/M3-22j` and `ci/M3-22jb` green. Follow-ups: flyout buttons expose haspopup/expanded (with Decided alone); a same-try
  CLI resume can still show the last hosted step; split ShellWindow.xaml.cs (421 lines).
- 2026-12-12 (orchestrator, owner's second run, finding 33, TO CONFIRM WITH THE OWNER): turning Autonomous on during a
  Guided run applies only from the next run today, so a question already parked stays waiting. Proposal, not built: switching
  to Autonomous mid-run applies at the run's next safe point, the Board shows "Autonomous from the next step", and a question
  parked by that run then gets the careful answer. Switching to Guided already stops at the next safe point (M3-24 F-03).
- 2026-12-12: M3-22i done. Try it: `write_plan` takes a required `try_it` (run, library or none), written into spec.md as
  "How to try it" and approved with the plan; the final check keeps a command only if it ran and passed there or a project
  guide (root Markdown or the named `.md`/`.txt` source, never `.kodemancer/`) shows it as code, corrects a step only to the
  same action, otherwise drops it; the report shows "Try it" with per-line Copy. Review F-01 (planner confirming its own
  commands through the spec), F-02 (unrelated correction), F-03 (setup counted when it never ran) and F-04 (Portuguese text)
  fixed. Windows CI `ci/M3-22i` and `ci/M3-22ib` green (one ShellRunsTests identity-pause timeout on Ubuntu, green on rerun:
  a follow-up flake). Follow-up from review: show the matched command without a planner-written trailing `# comment`.
- 2026-12-12: M3-22h done. Delivery ending, from the gap5 frames: the final-check panel on the Board (steps, proofs, goals,
  clock, "Trying once more"); Delivered cards always full; `FeatureEnded` endings with the 600 ms hold, the report opening by
  itself only when the person is idle, otherwise a banner, and a Windows notification when the window is not in front. Review
  F-01 (no gap/hold banner on the Board), F-02 (a notification only acts for the project that sent it), F-03 (the delivered
  lane stays through the hold) and F-04 (a waiting ending notifies too, words TO CONFIRM WITH THE OWNER) fixed; CA1001 fixed.
  Windows CI `ci/M3-22hb` green (one CheckEvaluatorTests temp-file lock on Windows, unrelated, green on rerun). Merged with
  M3-22f in ShellWindow.Chrome.cs, ShellWindow.xaml, LaneView.xaml(.cs) and AppXamlTests without conflicts; the combined
  App is checked by `ci/M3-22hc`.
- 2026-12-12: M3-22f done. Narrow windows down to 480 x 540, layout only, wide layout unchanged: `WrapRow`, `ShrinkRow`,
  `PaneSplit` and `BarRow` (a one-row bar that stacks its parts when they don't fit, or when a filling note would get less than
  its `FillMinWidth`). Review F1 (bars in Auto columns never wrapped) and F2 (a wrapping note squeezed to a sliver) fixed;
  new narrow scenes for the approval, budget and stuck panels. Windows CI `ci/M3-22ff` green.
- 2026-12-12: M3-22k done. Skills per role, kept in the project: builder and reviewer skills proposed with the plan, each
  session gets its role's, approved skills live in `.kodemancer/skills/` and later planners reuse or improve them with
  approval. Review F-01 (an improvement could replace a person's hand-edited project skill in Autonomous) fixed with the
  `skill_edited_outside_plan` wait; F-02 (TaskRun.cs size) fixed. Windows CI `ci/M3-22kb` green. The forks (a) to (k)
  stay TO CONFIRM WITH THE OWNER. Follow-up: the `skill_edited_outside_plan` sentence should also cover the improvement
  case ("approving approves or replaces that text").
- 2026-12-12: M3-22l done. In Autonomous the builder's brief says a needed file outside the scope may be written (kept minimal, reported, judged by the reviewer; protected paths and the app's folder still refused) and never to ask for scope; Guided is unchanged. The careful answer's no-option notes add that outside-scope writes go ahead. The question panel shows the question once, without the stored code prefix; details no longer repeat it. Windows CI ci/M3-22l green.
- 2026-12-12: M3-22f on `worktree-agent-a16d6d2611903f146` (review pending; the App and the scenes need Windows CI, `ci/M3-22f`).
  Layout only: no screen changes what it does or shows, and nothing changes at 1024 px and up. Window minimum 480 x 540
  (`Views/Narrow.cs`: 480 is half of a 1920 screen at 200% scale and still fits the title bar's name, Pause and window buttons;
  540 is a quarter of 1080 and holds the stacked Conversation page). New layout-only panels in the App: `WrapRow` (a row of
  buttons wraps to a new line), `ShrinkRow` (a heading's text trims or wraps instead of clipping), `PaneSplit` (two panes side
  by side, stacked when either goes under its minimum, star shares taking minimums as a Grid does; `IsStacked` drives the divider edge). Per screen: (1) Title bar: the
  project and branch trim first (ShrinkRow); the "Stopped · needs you"/feature chip hides below 600 px (`ChipShownFrom`), Pause
  stays. (2) Board: the lane's header columns and cards scroll sideways in one ScrollViewer below 888 px (7 columns of 120);
  below 720 px the lane header stacks (title, mode, spend, progress, spend details); the progress row, the no-feature columns,
  the new-project columns and the skeleton scroll or wrap the same way; queue and stopped rows trim the title (tooltip with the
  full title). (3) Plan/conversation and Fix: the side pane stacks under the conversation below 960 px, height split in half,
  divider on top; the Approve bar wraps. (4) Stuck/decision panel (Needs you): the list and the panel stack; Open the log / Copy
  details and every action row wrap. (5) Settings, Models, Add a service, Profile, Intake: the two columns stack; the tier table
  and the advanced service fields scroll sideways. (6) Dialogs: fixed widths became MaxWidth, the overlay host scrolls, the
  consent footer drops under the buttons below 540 px, the New feature flyout fits the window. (7) Review, Final check,
  Delivery (its three side cards share the side pane, as they shared the column), Report, Start/Recent projects: panes stack (Recent projects moves under the start card). (8) Sidebar overlay: as
  M3-22d draws it (the page is the window minus the 48 px rail). Tests: `Scenes.Narrow.cs` (Board, stopped Board with the chip
  at 600 and without at 480, stuck panel, plan, Settings, navigation overlay, Recent projects, consent dialog; at 600 and
  480, each checking its main controls stay inside the window); `AppXamlTests.Bindings_NarrowFunctionsExist`. Presentation
  tests 1163 green. Windows CI must confirm: the XAML compile and the x:Bind on `PaneSplit.IsStacked`, the scenes, the Tab walk,
  arrow keys inside the lane's sideways scroll, and high contrast and text scale at narrow widths (the passes run at 1440 only).
  CI run 1 (`ci/M3-22f`): XAML compiled, most scenes green; three narrow scenes failed. (a) Stuck panel and Recent projects:
  "Open the log" and "Open project…" read empty bounds because the scenes' checks ran after the Tab walk, which leaves the page
  scrolled; `Inside` now focuses each control through UI Automation (bringing it into view) and waits for real bounds. (b)
  Settings at 480 x 540: the Tab walk looped from "For each task" back to "Add an AI service". Hypothesis, for the next run to
  confirm: the services list is a virtualizing ItemsRepeater that a 540 px window scrolls far enough to recycle; it now keeps
  its rows realized (`VerticalCacheLength`), and a 480 x 900 Settings scene tells layout from scroll. Each narrow scene's
  state now carries its size, so the walk runs at both sizes (run 1 walked Board, stopped Board and Conversation only at 600).
  CI run 2 (`ci/M3-22fb`): 179 UI tests green; every walk at 480 x 540 completes, Settings included (the realized services
  rows confirmed). Four checks at 480 x 540 (Settings, Board, stopped Board, Recent projects) failed "never came into view":
  the screenshots show every control inside the window's width (no sideways overflow; client 480 px), but the walk leaves the
  page scrolled down and UI Automation focus does not scroll a WinUI page. `Inside` now scrolls the nearest vertically
  scrollable ancestor (UIA Scroll pattern: to the top, then down a step at a time) until the control reports bounds; layout
  unchanged and the 480 minimum stands.
  Review F1 (high): a WrapRow or ShrinkRow in a Grid's Auto column is measured with infinite width, so it never wrapped, and
  the trailing Show details ran out of the panel (approval, decision, budget, stuck note, identity footer, report header).
  New layout panel `BarRow`: one row laid out exactly as the Grid (Auto children at their width, the `Fills` child in the
  star column, the same gaps) while it fits; when it does not, each part on its own line at full width in the same order, so
  the buttons wrap. The six Grids are BarRows; the stuck note keeps its icon and words together. The three status badges in
  Auto columns (proof, review, service) are StackPanels again (a ShrinkRow there could never shrink); the proof's tries and
  cost line is a ShrinkRow whose cost part gives way. Scenes: `NeedsYou_CommandNarrow` (480 x 540: Allow, Don't allow, More
  choices, Show details inside the window); the stuck scene also checks Try again with a note, Change the task, Show details
  and Copy details. A sweep finds no WrapRow or ShrinkRow left under an Auto column, a horizontal StackPanel or a sideways
  scroll.
  Review F2 (medium): a wrapping note could be squeezed to a sliver before the bar stacked. `BarRow.FillMinWidth`: with a
  shown filling child, the bar stacks unless that child keeps this width. Budget's note after Not now 80 (whole words; about
  100 px is left at a 1024 px window, so the wide layout stays), the stuck note's hint, the identity footer and the report
  header 160; the trimming notes (approval, decision answer bar) 0. Scene `NeedsYou_BudgetNotNowNarrow` (480 x 540, the note
  at least 80 px wide). No unit test of the rule: it lives in the App, which builds only on Windows.
  CI run ci/M3-22fe: 183 of 185 UI tests green; the two new Needs you scenes looked for the expanded pane's "Needs you" card
  button, which the rail at 480 px does not have. They now invoke the rail's Needs you item (scenes only).

## Decision Log
- 2026-12-12 (executor, M3-22f): window minimum 480 x 540 (not the gap4 sketch's 408: below 480 the title bar can no longer
  show the name, Pause and the window buttons together). The chip hides below 600 px and Pause stays (the chip repeats what the
  Board shows; Pause is an action). Re-layout at a width change is instant, with no transition, so reduced motion has nothing to
  honour (a resize is not a motion moment). Lanes scroll sideways rather than drop columns (every column stays, in order, as in
  the wide Board). Each two-pane screen stacks when a pane would go under its minimum (thresholds are App constants beside the
  panes); the stacked conversation splits the height in half. Elements move, never duplicate, so Tab order and access keys stay.
  Trimmed queue and stopped titles show the full title as a tooltip (open point for review: new on those rows).
- 2026-12-12: fix after M3-22d (owner's second run): the plan's "Prepare the project" row puts the caption under the command, so a long setup command never squeezes it into a one-character column that pushed the task list out of view. Windows CI ci/M3-22d-fixb green.
- 2026-12-12 (executor, M3-22l): the app already answers an Autonomous question alone (M3-24 (4), `CarefulAnswer`), so a builder
  question can only park as "question: ..." when the run's mode was not Autonomous for that session. The likely path in the owner's
  run: `AutonomyConsents.FollowConsent` is read at every run start, so turning Autonomous on during a Guided run applies from the
  next run, and a task already parked on a question stays parked (the next run finds it NEEDS_YOU and waits). Not changed here; to
  confirm with the owner. Decision: the brief change is the fix; no question classifier was added to the app (free-text matching of
  "write access" would collide with `OutOfReach` on "permission", drop the agent's options and miss other languages). Instead the
  two careful answers that pick no option always add that an outside write goes ahead and the reviewer judges it (no detection).
  M3-22a's out-of-reach rules and `command_needed` are unchanged and still come first.
- 2026-12-12 (owner, from the second run): the gap5 mockups (`docs/design/mockups/gap5/`) are approved as drawn: the Board's final-check panel ("All tasks delivered · Final check running") with every Delivered card full; the delivered banner and Windows notification; the Final report opens by itself on the Board only when the person is idle, else the banner; "Try it" in the report (run / use in code / nothing to run), proposed by the planner in the plan ("How to try it", approved with it) and confirmed by the final check, which corrects or drops a step it cannot find in the project; and "who is working" on live cards (role, model, effort, current step; a flyout with skills, try, spend, last steps and the log; a step with no words reads "Working on the code"). Skills (owner): each role gets its own skill for the project's needs (a builder skill and a reviewer skill, related but with the reviewer's profile), proposed by the planner per role and approved with the plan; approved skills stay in the project (`.kodemancer/skills/`) and later planners see, reuse or propose improvements, with approval.
- 2026-12-12: M3-22g done. The planner weighs which open choices would materially change what gets built or be costly to reverse, from the repository's state and the request's goal; it asks only about those (one ask_questions call, limits unchanged), never what the repository or request settles, and nothing when none is open. No topic named.
- 2026-12-12 (owner): the planner's questions are decided dynamically from the project's context and the request's goal, never from a fixed list of topics (no "always ask X"). It asks about the choices left open that would materially change what gets built or be costly to reverse, never what the repository or the request already settles; minor choices go under Assumptions. Reported on an empty repository where a short request got a plan with no questions. Applies to M3-22g.
- 2026-12-12 (owner): mockups only when a screen changes what it does or shows; a responsive-only change (layout at other widths) needs none. Applies to M3-22f.
- 2026-12-12: M3-22d done. The gap4 mockups are built: Ready cards (number, wrapped title, order, "Proof: <name>" from the planner's `proof_name`), the "Decided alone" flyout, the stopped lane, the "Stopped · needs you" chip, the stuck panel (plain sentence, failure line, the AI's summary and question, the answer taken, Open the log / Copy details), tries with model name and effort, the overlay pane surface, "Prepare the project" in the plan, the copy fix, and "Other: write your own answer". Windows CI ci/M3-22d green. Narrow windows below 1024 px follow as M3-22f.
- 2026-12-12: M3-22b done. One JSONL log per task per delivery run (`.kodemancer/logs/<spec>/<task>/`), shared by the runner and the sessions: tool calls with outcome and reason code, command and proof lines with exit code, duration and a bounded output tail, setup runs and skips, the question and who answered, denials, rewrites with environment facts, blocks and run end. Redacted before cutting and again at write (LTP-077, DLV-048); 8 MiB cap with a truncation marker; a stopped log or dropped lines are traced and stop the log after two in a row. Owner to confirm: sizes, no rotation, no cleanup. Windows CI ci/M3-22b and ci/M3-22bb green.
- 2026-12-12 (executor, M3-22d forks): (a) `proof_name` is display only: a missing or bad name falls back to the first proof
  line, as briefed, so a plan without names (the owner's) shows a command on the card and the plan row; the planner prompt now
  asks for the name. (b) The stuck reason never reads the output (the owner's console is Portuguese). "The project's tools were
  never installed" is said only for `missing_program` with no setup run; the owner's real stop (`'tsc' is not recognized`
  under `tests_failed`) reads "Its tests did not pass." plus the tries and the rewrite, and the real line sits under it.
  (c) "A command was not allowed" says "The app refused it. The AI went on", not the mockup's "it deletes files": the
  engine's reason is prose, not a code. (d) "Ran the setup" counts as decided alone only in an Autonomous lane and only after
  it passed; it is in the receipt (`Receipt.Setup`) so the flyout's footer stays true. (e) The stopped lane shows only while no
  feature is active; with several stopped, the first still waiting keeps the lane in spec order. (f) The own answer is a typed
  field, not a sentinel option id; the CLI's `--answer q=option` is unchanged. (g) The model's display name is recorded per
  try from the catalog entry; the bundled snapshot has no names, so tries show the id until a live models.dev catalog is
  fetched, and models.dev names may read "Claude Haiku 5.5" rather than the mockup's "Haiku 5.5". (h) The overlay pane is
  styled in code-behind (the theme's pane brushes stay transparent for Mica). Known gap against the owner's 2026-12-11
  entry ("narrow windows are supported, below 1024 px"; the gap4 mockup draws 408 px): `ShellWindow.Chrome` still sets the
  presenter's `PreferredMinimumWidth` to 1024 unconditionally, so the window cannot go narrower, the chip is not hidden below
  600 px and the overlay scene runs at 1024 only. Lowering the minimum touches every screen's layout, out of this task's
  scope; it needs its own task (the minimum, the chip and a narrow scene together). (i) A stuck panel whose lead is a reviewer finding appends "It tried N
  times." so the tries count stays visible when the mockup's sentence comes from the finding.
- 2026-12-11: M3-22c done. No "Planning stopped" beside a ready plan (re-read guard with a read sequence number; the card binds `HasPanel`); scope warnings come from `ScopeCiteCheck`, name the path, merge per path, skip build output (`IgnoredPaths`, stack-neutral, plus the root .gitignore), folders listed file by file and routes; real gaps join the planner's first correction. Windows CI ci/M3-22c, ci/M3-22cb and ci/M3-22cc green.
- 2026-12-11: M3-22a done. Setup lines (`setup`, `setup_inputs`) come with each task and are approved with the plan; the app runs them before the session and the proof (and in integration, final check and fix tasks, which inherit the feature's setup), commits what they write within .gitignore; CarefulAnswer never picks out-of-reach options and a question after a denial blocks as `command_needed`; the rewrite sees environment facts; output decoded per line (UTF-8, else the OEM code page); pure-read PowerShell idioms allowed. Owner to confirm the TO CONFIRM items. Windows CI ci/M3-22a and ci/M3-22ab green.
- 2026-12-11: M3-22e done. The zip root holds README.txt and `Open Kodemancer.cmd` (starts `app\Kodemancer.App.exe`); the app stays in `app\`, the CLI moves to `cli\` with its shell helper; evals and docs stay at the root. Package run on pkg/M3-22e green.

- 2026-12-11 (owner, M3-22d): planning questions get a last option "Other: write your own answer"; picked, a text box opens under it (focused) and the text is the answer, no option forced; the optional note is hidden for that question. Owner: simple enough to build without a mockup, in the existing question-card style.

- 2026-12-11 (orchestrator brief vs gap4 NOTES, M3-22c): (a) NOTES keeps "Task 1 mentions dist/, a folder the build creates.",
  but the brief says never count generated or ignored output. The brief wins: such paths raise no line, so that variant is not
  shipped. A folder outside scope reads "a folder it is not allowed to change", the file line's wording with "folder". (b) The
  brief says "one line lists each task's files", but the mockup merges per path ("Tasks 2 and 4 mention src/server.ts, ..."). The
  approved mockup words win: one line per path, naming every task that mentions it. (c) A stopped change beside a ready plan
  shows no panel: the plan is still ready, so "Planning stopped before the plan was ready" would be false. The typed change
  stays saved (the planner state's changes) and visible in the conversation; it is applied with the next change, and approving
  now approves the plan without it. (d) Scope findings join RPL-030's one in-turn correction, which the rule already lists (the scope check). They
  never buy M3-36's second retry (RPL-031: false positives once cost paid turns). The fix planner's check keeps the generic
  output list only (`FixFeature` has no repository path). (e) A criterion or objective that names `.gitignore` is an exclusion
  sentence (RPL-031), and every path in it is skipped. A real scope gap written in that same sentence is neither warned about
  nor corrected; this is accepted to stay conservative.
- 2026-12-11 (owner, M3-22d): the gap4 mockups (`docs/design/mockups/gap4/`) are approved as drawn, including "Proof: <name>" on Ready cards and In line beside Ideas when both are empty. The stuck panel shows a plain sentence first and then the real failure line in a quiet block (main path, that panel only). Narrow windows are supported (below 1024 px): the expanded sidebar overlay gets its own background and shadow. Orchestrator calls on the designer's open points: a model's display name comes from the catalog (models.dev name), falling back to the id; the planner writes a short plain name for each task's proof.

- 2026-12-11 — **Done: M3-19** (plan and docs sync). AGENTS.md map (all projects, both solutions, CI jobs); BLUEPRINT, rulebook, README and TESTING-WINDOWS free of Supervised, estimates, a default spending limit and Accept anyway; TESTING-WINDOWS section 10 covers the Git name form, Plan the fix, the same-file question, the keyboard, text size and reduced motion; old mockup notes marked superseded. Gate at 6d0aceb. Follow-ups: the dead open_question/threshold reasons in PlanApproval; the Autonomous row of BLUEPRINT §4.1 omits proof_not_allowed and missing consent (pre-existing).

- 2026-12-11 — **Done: M3-16** (motion, keyboard and accessibility pass). Board cards Tab by column with arrows/Home/End; F6 region cycling; access keys A/D/R/W/N/S, all refused while a dialog is open (AccessKeyGate); focus held inside the dialog layer; Esc closes forms but never an open list or popup; disabled buttons with theme tokens (GrayText in high contrast); Tab walk on every scene (names, no traps) and real-keypress scenes; a11y passes (text 150/200%, reduced/full motion, high contrast) restoring Windows settings; SharedRead so the app never blocks a person's or the AI's save; feeds raise nothing after Dispose. Test harness: QueuedDispatcher now resumes awaits through its queue like the app's UI thread (root cause of the ShellRunsTests.KeepWorking hang). Gate at ee37f17; CI ci/M3-16e green. Follow-ups: Windows command runner reads pipes synchronously (two pool threads per command), the suspected cause of a one-off ApprovalBrokerTests timeout on Windows CI (diagnostics added); ExitEvalKillTests reference run measured cold; SceneReport.Write retry on a locked file.

- 2026-12-11 — **Done: M3-39** (same file changed by the person and the AI). Asked in every mode with Join both / Keep mine / Keep the AI's; every version not kept is backed up and shown with Restore (ignored and staged versions included); literal per-path writes (no pathspec checkout); linked worktrees honoured (RunIn); case (b) clashes settled by the answer; Join refused above 256 KB or for non-UTF-8 text; answer re-validated against the AI tip; CRLF-only differences on text files backed up and replaced. Also fixed the board reader race (locks before states) behind the AppExitEval flake. Gate at af1b07d; CI ci/M3-39c green. TO CONFIRM WITH THE OWNER: ignored files replaced without asking when backed up, shown and restorable. Follow-ups: CLI command to answer the question; SceneReport.Write retry on a locked file; ShellRunsTests.KeepWorking Windows timeout (unexplained, once).

- 2026-12-11 — **Board reads run locks before states (M3-39, ci/M3-39 eval race)**: a run saves its last state and only then
  releases its lock, so `ProjectSnapshotReader` checks the locks first. A lock seen released means the state read next is final.
  A lock seen held while the state is already final shows Running for one read, and the next reload corrects it, which is
  harmless. The other order showed Continue with nothing waiting.

- 2026-12-11 — **M3-39 review round 1 (orchestrator's TO CONFIRM)**: ignored files are replaced without asking, provided they are
  backed up, shown and restorable (F-02). Items 2-6 stay as logged. Follow-up: a CLI command to answer the same-file question
  (today the CLI only prints `same_file`). A base checked out nowhere: the person's backups have no folder and Restore writes in
  the project folder, as before.

- 2026-12-11 — **M3-39 decisions (executor, to confirm in review)**: (1) an ignored or app-owned file that differs is
  backed up and replaced without asking; (2) a base branch checked out nowhere has its ref moved without touching any
  folder; (3) a kill between the model's join answer and its save pays for the join twice; (4) the CLI only prints
  `same_file` (no CLI answer command yet); (5) cases (a) and (b) can be asked one after the other for the same feature;
  (6) structural clashes keep FilesInTheWay; (7) mockup deviations: per-file descriptions omitted (no source), frame 2's
  summary uses counts, words with no mockup added for Keep mine / Keep the AI's applying and delivered, asked-again,
  Go on and Restore failed; per-file choices use RadioButtons; Needs-you choices open the Delivery page and answer there.
- 2026-12-11 — **M3-37 Done** (gate at 7aeb10e, review approved after 2 rounds; ci/M3-37 and ci/M3-37b green on both OSes). Old states: an acceptance wait and a proposed-but-unconfirmed final fix read as stopped and Continue resolves them (TO CONFIRM WITH THE OWNER). Follow-ups: an external-edit park that resumes at APPROVED shows "Accept and deliver" (pre-existing; wording off for an edited file); BLUEPRINT §4.1 and the rulebook still mention Supervised (M3-19).

- 2026-12-11 (M3-37, review F-02, orchestrator, TO CONFIRM WITH THE OWNER; owner direction "the app resolves it itself"):
  two waits an earlier version or an interrupted run can leave no longer count as waiting for the person: a task Supervised
  parked for acceptance (tested and approved) and a final fix proposed but not confirmed. Needs you never lists them, the
  lane reads Stopped, and Continue starts the run that resolves them: the run integrates the accepted-by-nobody task (leaving
  `accepted_sha` empty, so Review shows the work as added by itself) and confirms the proposed fix as the mode's own. The
  words "your OK to deliver", "Run the proposed fix" and "Finish without the fix" went with their items; "Accept and deliver"
  stays for other waits the engine resumes at APPROVED. `NeedsYouKind.Acceptance` stays only so old states load (an unknown
  value would read as damaged). The CLI keeps `accept`, `confirm_final_fix` and `complete_with_failure`. Not chosen: keeping
  the Needs you items (the pages would contradict them) or turning such a wait into a question.
- 2026-12-11 (M3-37, review F-01): an old acceptance wait or an old weakened-checks wait whose task file was edited after
  approval is never integrated or redone as it is (DLV-005): the run parks it as an external edit (resuming at APPROVED,
  or at CHANGES_REQUESTED with the weakened finding for the redo), as it does for any other task.
- 2026-12-11 (M3-37, executor): a settings file that still says `"supervised": true` reads as Guided with no warning in the
  app (there is nothing left to act on) and no copy aside; the key goes on the next save. The CLI says it in one plain line
  because the person typed the old value. The earlier entries that keep Supervised (2026-12-10 "Supervised moves to advanced
  settings", the Simple first frames' "Supervised screens are drawn again under Advanced", M3-15's toggle and F-04, M3-12's
  F-06 bar, M3-13's inset) are void; so is M3-34's note that "Allowed by you" rides on `review-supervised`: the capture is now
  `review-allowed-by-you`, on the Guided `invoicer-review-approved` layer.

- 2026-12-11 — **M3-36 Done** (gate at 78c188c, review approved after 2 rounds; ci/M3-36b green on both OSes incl. the Intake_Large scene that hung once in ci/M3-36 — root cause not found, repairs on open now guarded and off the UI thread). Owner decisions taken by the orchestrator (TO CONFIRM WITH THE OWNER): a damaged spending-limits file keeps every limit that still reads; a limit that cannot be recovered stops every model call with a plain line until it is set again; a damaged command list keeps the patterns that still read and never turns Full auto on until the lists are changed. Follow-ups: clear the commands `reset_after_damage` marker only from the Settings editor, not from "Always allow" during a run; a stuck task's "Plan the fix / Leave it" panel needs engine support and a mockup; check the PolicyCommandGate rebuilt-settings notice shows only behind Show details; `Partly()` reads the machine's global Git config in StateRepairTests (same follow-up as M3-38); Check again on a skipped catch-up starts a run that ends at the same stop (M3-39 replaces the same-file case).

- 2026-12-11 — **M3-40 Done** (gate at eac2ffe, review approved first round; ci/M3-40 and ci/M3-40b both green on both OSes). Follow-ups: WindowsCommandRunner memory test only instrumented (stage markers) — read them on the next failure; CheckEvaluator's Process.Kill(entireProcessTree) can miss a child started during the kill (the app's runner uses a Job Object); the Scenes re-capture would hide a first frame blank for up to 15 s.

- 2026-12-11 — **M3-38 Done** (gate at 07d0f77 after merging M3-35 and M3-33; review approved after 4 rounds plus a merge check; ci/M3-38h green on both OSes). Follow-ups: hosted test runs still sign via LibGit2Sharp GitIdentity.Resolve, which reads the machine's global config (point its global search path at a temp folder for test assemblies); FinishDeps.HostedCheck still reads identity through the system git (give it the shell's runner before a shell-level Check again test is added); git-program vs LibGit2Sharp read mismatch in unusual setups (consider a warning when UsesFallback); one shared overlay slot for all dialogs; codes on the Delivery LeftAsIs card shown without Show details (M3-13/M3-35).

- 2026-12-11 (M3-36): the six questions, as built. Removed from the person: Accept anyway on weakened checks (in every
  mode; M3-37 then removed Supervised itself, so no mode keeps it); the stronger-model choice on a stuck task (the app tries it once alone); a plan
  with problems after one correction (one more round alone); a final check that could not run once; a project that moved
  on (brought in and checked again); a damaged feature state that Git can rebuild; damaged settings files. Still asked:
  (1) the plan; (2) something risky in Guided (unchanged); (3) could not finish: a task still stuck after the retry
  (the Stuck panel: try again with a note / change the task), a final check still not run (Check again), a goal not met
  (Plan the fix); (4) the same file changed by both sides (`base_same_file`, kept as today's base_moved hand-off until
  M3-39); (5) needs you outside the app (host setup, AI service refused; the Git name form is M3-38's); (6) the spending
  limit, only when one is set. Also still a stop: base_unknown (see below), files in the way, the project checked out
  elsewhere, uncommitted changes in the folder (M3-39 turns it into one question).
- 2026-12-11 (M3-36, review F-01..F-03, coordinator's decisions): (F-01) a damaged spending-limits file is copied aside and
  rebuilt from every limit that still reads (a positive number or null after its key); when a limit cannot be read back the
  rebuilt file marks each limit that could not be read back (`task_limit_lost`, `feature_limit_lost`), and every model
  call of the project (delivery, plan, Plan the fix, project reading) is refused with `settings_limits_lost` until each
  lost limit is saved in Settings: "Your spending limits file was damaged. Set your limits again in Settings to go on."
  (code behind Show details), and Settings shows its line. Saving that limit, "No limit" again included, clears its mark;
  a mode change or the other limit does not. (F-02) a damaged command-lists file is rebuilt with the allowed and denied patterns
  that still read and the marker `reset_after_damage`: while it is there the store reports a warning, so Full auto is off
  in every mode (Autonomous's override included) and a denied pattern stays denied; changing a list clears it. (F-03) a
  rebuilt feature's approval hashes are the approving commit's blobs, not the files on disk (repair and clone alike): the
  plan commit, or for a task added by Plan the fix the latest `fix(<spec>): ` commit holding it; a task file edited after
  approval waits for approval (DLV-005), and one no approval commit holds has no hash (waits too, fail closed). TO CONFIRM:
  a checkout that differs from the blob only in line endings (Git's conversion on another computer) keeps its own hash. A salvaged base branch never names a `kodemancer/` branch. The catch-up's line no longer promises to bring
  work in (it may be skipped). Windows CI hang in `Scenes.Intake_Large` (ci/M3-36 at b897637): for that project (no
  `.kodemancer` folder, small settings files) the repair on open returns at once and starts no process (LibGit2Sharp in
  process, files only, a process probe for the run lock); no deadlock was found in the code, and it was not reproduced on
  Linux. The scene's own waits are bounded (launch 60 s, scene word 30 s), so an app that stalled on open would fail an
  assert, not go silent: the 5 minutes of silence point at code in the test process (the in-process stage and commit of
  about 15,000 files, or a UI Automation walk while the app's UI thread is busy); the hang dump's stack decides. The
  repairs on open are now guarded (traced and skipped, never thrown into the open path) and run off the UI thread. Needs a
  new CI run (main's M3-40 steadiness fixes are now merged in).
  Also TO CONFIRM: (a) "Plan the fix / Try again with a note / Leave it" for a stuck task
  is not built: the engine has no task-level Plan the fix or Leave it, and the Stuck panel kept its two answers (try again
  with a note, change the task); a new panel needs a mockup. (b) Command lists rebuilt from the damaged file keep what reads;
  the AI asks before any other command until the person changes a list. (c) base_unknown ("Kodemancer does not know
  where to add it") still needs the person. A repaired feature state keeps the base branch its damaged bytes still name,
  only when that branch exists and holds the approval point: this reads the person's own damaged file, which M3-23's
  F-05 ("never guessed") did not consider. (d) The plan's automatic retry does not pick a stronger model: the planner already runs on the Deep tier. (e) In
  Guided the retry keeps the approved task (no rewrite) and records no "Decided alone" chip; Autonomous does both.
  (f) `RunnerOptions.AutoRetry` (on in every host) exists so the M2 block-mechanics tests keep their meaning. (g) The
  held and hand-off wording changed inside the approved panels without a new mockup. (h) A repaired feature state shows
  no card (the clone card would say "set up on another computer"); the feature simply shows again. The Board's
  "can't read" card stays for what is not repaired (a newer app's state, a file that cannot be read, a feature Git holds
  nothing of); its Windows scene `board/state-damaged` now opens the `invoicer-newer` layer (the truncated
  `invoicer-damaged` state is rebuilt on open), so its picture names a newer app's file.
- 2026-12-11 (M3-36): the catch-up merges, never rebases, so nothing of the person's is rewritten and the hand-off stays
  a fast-forward. It runs before the final check, not at the hand-off, so the check proves the work as it will land; with
  the final check off or no global criteria nothing would check the merge, so the hand-off stays as before.
  Check again on base_moved / not_fast_forward first decides the hand-off again (as before); only if the project is still
  ahead and the feature has a final check does it start the run that brings the work in. Known gap: where the catch-up is
  skipped (the same file changed on both sides, the project's history rewritten or its branch recreated), Check again
  keeps starting a run that ends at the same stop; no model is called (the earlier verdict stands), and M3-39's question
  replaces the same-file case. A delivered feature, or a project that already holds the feature, is never caught up again.

- 2026-12-11 — **M3-33 Done** (gate at 90231e9 after merging M3-35; review approved after 2 rounds plus a merge check; ci/M3-33c and ci/M3-33d green on both OSes, one known CheckEvaluator flake rerun). Follow-ups: no test for `fix_spend_unknown`; a hand-placed task file with no task state is now removed at the next fix approval without being named — name removed files in the round; `CodeOpen` not reset on a new message; `NeedsYouText.Held/HeldBody(branch)` still name the branch (unreachable today) — remove; frame-3 elapsed time and the "fix still failed" / Check again row have no mockup (TO CONFIRM WITH THE OWNER at the full test); CLI `HeldLine` still prints a Git command.

- 2026-12-11 — **M3-35 Done** (gate at 88fccda, review approved after 2 rounds; ci/M3-35b and ci/M3-35c green on both OSes). Follow-ups: B6 engine reason text still only behind Show details (M3-36); CheckoutDirty "commit" words (M3-36); layout changes without a new mockup (two intake tiles, no cost column, folded commands, codes under their sentence) TO CONFIRM WITH THE OWNER at the full test; no test for the intake Large flag without an AI service.

- 2026-12-10 (orchestrator, M3-06 size): about 1,230 product lines against the estimate of 600, over the 30% rule,
  accepted. The excess is four new WinUI views (lane, card, lists, lane panel) and the UI scenes, not scope creep.
- 2026-12-10 (owner): first run is guided without locking: the S1 checklist leads Connect a model,
  Open project, then Analyze project or the first plan; the analysis and planning need a tested
  connection and say so with a "Connect a model" action; opening a project and reading its Board
  never need one (M3-23, M3-00b).
- 2026-12-10 (owner, M3-00a): the eleven slice frames are approved with the designer's proposals
  (keymap, motion values, minimum window 1024 x 640 with an icon rail below 1280 px, the frames'
  "Waiting for you" card instead of a Needs you navigation item, Changes requested as an info
  badge). A folder without `.kodemancer` opens directly. A folder that is not a Git repository
  offers "Create Git repository here…" (frames S3, S3b): a confirmation that runs exactly
  `git init` and `git commit --allow-empty -m "Initial commit"`, nothing else; a missing Git
  identity is a coded error (`git_identity_missing`) with the `git config` lines to copy, never
  set by the app.
- 2026-12-10 (owner): existing codebases get a project intake (M3-23): a first analysis on first
  open that writes `.kodemancer/project.md` for review, reusing existing agent instructions, with
  the edge cases of an existing Kodemancer project, existing agent-instruction files, large repositories and odd
  Git states. A persistent project context is built before or alongside the first task, with
  the profile as a readable file in the user's repository (principle 3).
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
  Superseded: no reliable prefill exists on PSReadLine 2.0.0; the owner chose the Copy button (entry below).
- 2026-12-10 (planner): the mockups draw the diff without syntax colouring; the app keeps it that
  way (no language list, principle 8). Fixture data that names `npm` and Node.js is test data that
  matches the frames. The product never names a stack.
- 2026-12-10 (M3-01 decides, from runs 48534311403 and 48542431107): Windows App SDK 2.7.2 (2.x), unpackaged and
  self-contained, built by plain `dotnet build`/`publish` from `Kodemancer.Windows.slnx`. UI tests: FlaUI (UIA3),
  app shell-executed and killed in `finally`, step timeout. Screenshots: raise the runner's display to 1920 x 1080,
  size the window to a 1440 x 900 client area, capture with PrintWindow (`PW_RENDERFULLCONTENT`) cropped to the
  client rectangle, after motion settles, with a screenshot mode that draws the solid `background` token instead
  of Mica (PrintWindow proven half off screen; a window wider than the 1920 px desktop was clamped to 1940 px, so
  2560 px captures are M3-05's to solve or the owner's); not `RenderTargetBitmap` (it came back 1416 x 900) and not `winapp ui screenshot` (not needed). Mica is
  checked by `IsSupported()` in CI and by the owner on hardware.
- 2026-12-10 (owner, after M3-01b): owner chose the Copy button (option c); no prompt prefill. The host-setup
  screen keeps the exact commands visible in the app with Copy; "Open administrator terminal" opens an elevated
  Windows PowerShell 5.1 through UAC with a guidance-only bootstrap; nothing is typed or run by Kodemancer. Not
  chosen: (a) clipboard plus printed command (overwrites the clipboard unasked), (b) prefill only with PSReadLine
  2.2 or newer (stock Windows ships 2.0.0, so most users would not get it, and the prefill would need its own
  proof on that version). Supersedes the planner's prefill entry above and the M2 owner note "command typed but
  not run" (M2 plan, 2026-12-10 mockup review).
- 2026-12-10 (planner): minimum OS follows BLUEPRINT §3 (Windows 10 and 11, x64 and ARM64). Mica on
  Windows 11 only, with the solid fallback elsewhere. M3 CI builds x64 and arm64 and runs x64.
- 2026-12-10 (M3-08, review F-01): the queue order lives in `state/project.queue.json`, not
  `state/queue.json`. A spec id `queue` is valid, so its state file was the queue file (and `Queue` too on a
  case-insensitive file system): the gate skipped that spec when looking for the active feature, saving the
  order overwrote its state, and its state read as `queue_unreadable`. Spec ids cannot contain a dot, so a
  dotted name can never collide and needs no reserved name; same convention as `project.runlock`. Not chosen:
  reserving `queue` in the state listings only (the id stayed valid, so the collision remained).
- 2026-12-10 (owner, autonomy): in Autonomous mode three exceptions no longer stop the feature: a change
  outside the task's scope (accepted when the reviewer approves), a blocked task (the planner rewrites it
  once and it gets one more attempt) and an agent question (the most conservative option, recorded). Each
  is recorded in the receipt. Budget, weakened checks, dangerous commands and administrator steps still stop
  in every mode. Not chosen: keeping every escalation in every mode (the owner: autonomy is what developers
  value most in these tools). Task M3-24; BLUEPRINT 4.1 updated.
- 2026-12-10 (owner, autonomy, second answer): "Autonomous must be autonomous; the user accepted the warning when turning it on." So nothing waits for a person in Autonomous: a
  consent dialog on activation; Full auto commands inside the app's limits (only the irreversible outside
  the project is denied, and the agent goes on); weakened checks become an automatic rejection (the proof
  guarantee holds); the budget cap stops only that feature and the queue goes on; a feature with no way out
  alone (administrator step, still failing after the rewrite) is parked and the queue goes on. Supersedes
  the "still stop in every mode" part of the entry above. Task M3-24 rewritten.
- 2026-12-10 (owner, simplicity): "it must be easy to use; a junior developer or a business person may
  use it; no course needed." New BLUEPRINT principle 10 (Simple first): plain words and one primary action
  per screen, technical detail behind "Show details" (closed by default), advanced options in Settings.
  The M3-00b batch 1 frames are redrawn under this rule and go back to the owner before any task uses
  them (their earlier approval is superseded); batch 2 follows it from the start. Default mode stays
  Guided, with Autonomous one click away (the app suggests it after a first delivery); Supervised moves
  to advanced settings.
- 2026-12-10 (owner, Simple first frames): approved the 25 frames in `docs/design/mockups/main/`, `gap1/`
  and `gap2/` with the recommended proposals in their NOTES (the earlier batch 1 approval is superseded;
  frames 1-8 in `main/` take precedence over the approved PNGs). Owner answers: (1) plain vocabulary in the
  whole app: "in line" (queue), "try" (attempt), "stuck" (blocked), "spending limit" (cap), "AI service"
  (connection, provider, model), "the AI" (planner, agent, developer); "the reviewer" stays; engine terms
  only behind "Show details"; the first-run checklist says "Connect an AI service"; (2) Review shows a plain
  summary of what changed and the verdict first, the diff one click away; (3) Settings is one page (AI
  services, how features run, spending limits, Advanced at the end), not a sub-nav; (4) the Autonomous
  consent is the button only, no checkbox; (5) an approval never times out. Supervised screens (Review,
  FinalCheck) are drawn again under Advanced when their task starts.
- 2026-12-10 (M3-24 convention check): M3-24 follows common practice on consent, command limits, budget stop and parking, and is
  stricter on scope (reviewer gate), stuck tasks (one rewrite) and weakened checks. Added
  from the check: 80% warning, an Autonomous badge and a global Pause, the dangerous class enforced by the
  Job Object and folder boundary rather than text matching (corrected in review round 2, F-07: the Job Object
  does not confine writes; the gate's checks of the command text are the boundary). Not added: network off by default (agents need
  package registries; owner chose Full auto inside the app's limits); a per-feature try cap (attempt limits
  per task already exist, and the stuck rule bounds tries).
- 2026-12-10 (owner, CLI hand test on Windows 11): the owner ran the headless flow end to end with real
  Anthropic models (deep `claude-opus-5-5`, standard `claude-sonnet-5-5`, fast `claude-haiku-5-5`, one lab, so
  `requireDifferentLab` false): `run` on an empty repo stopped honestly; `plan 002` → `approve` → `deliver` →
  `report` completed 2 tasks, each with its proof passed and reviewed, and fast-forwarded `master`. This closes
  the pending CLI hand test and is the first real-model delivery (M2-21's run). Findings became M3-25.
- 2026-12-10 (M3-24 review round 1, owner decision "everything runs within the app's limits"): in Autonomous the
  doubt class runs instead of being denied: shells, interpreters, package runners, build tools (python, node, npx,
  make, sed, bash...) and dynamic text, inside the Job Object and the project-folder boundary. Denied and recorded
  stays only what is irreversible or reaches outside the project: LTP-080/081 exclusions (push, publish, global and
  host installs, privilege), LTP-082 (protected paths, the root, paths that cannot be placed inside), out-of-root
  arguments, git and search whitelist misses, and protected writes. The LTP-082 facts are also read in a wrapper's
  expanded text. Text that stays opaque (a script file's contents) is not confined at run time: the Job Object limits
  processes, memory and time, not where files are written, and the folder boundary is a static check of the command
  text; that code is the accepted residual risk of Full auto (corrected in review round 2, F-07, which also denies
  targets computed at run time). Running a doubt is announced (LTP-085) and not recorded as a decision taken alone: Full auto
  with a judge does the same, and recording every interpreter run would bury the denials on the card.
- 2026-12-10 (owner, M3-00b batch 1): approved the gap frames in `docs/design/mockups/gap1/` with their
  recommended proposals (NeedsYou, ApprovalComposite, Escalations, BlockedRetry, BlockedEditTask,
  HostSetupCopy, CloseRunning). Owner answers: (1) frame 6 has no "Copy all"; each command has its own Copy,
  one command at a time; (2) the budget escalation offers only a higher cap or "Not now" (the feature stays
  stopped, nothing more is spent); no "Stop the feature" action; (3) closing while a run is active always waits
  for the safe point; no "Close now". Recommendations accepted with the approval: Needs you stays the nav card
  (selected state, count badge, Ctrl+4 opens the page), planner questions are listed but not counted; the
  "Always" reason is an inline note, not a hover-only tooltip; Edit the task is a right sheet (640 px); Keep
  running is the default button of the close dialog. Correction to approved frame 2: `node` is an interpreter,
  so "Always" is not offered for its command (drawn disabled in NeedsYou), like the removed 10:00 line.

- 2026-12-10 (owner, M3-24 review round 2): nothing confines where a command writes at run time (the Job Object
  limits processes, memory and time; the folder boundary is a static text check), so interpreter code the gate
  cannot read could delete outside the project in Autonomous. Asked: build an OS sandbox before launch, only warn
  in the consent text, or deny unreadable scripts in Autonomous. Owner chose the sandbox before launch: M3-26.
- 2026-12-10 (owner, M3-24 UI part B mockups): approved the frames in `docs/design/mockups/gap3/`
  (AutonomousRunning, SpendingWarning, Paused, Parked, AutonomousRunningLight) with all eight recommendations in
  its NOTES.md: Pause sits in the title bar next to the status chip on every page (the consent line becomes
  "press Pause at the top of the window"); raising the limit in Autonomous saves the approval again with one
  sentence, no second dialog; the 80% notice shows on the Board only (amber chip bar elsewhere, no toast); Pause
  also shows in Guided whenever something runs (saved per project); a pause is not a Needs-you item; a parked
  feature is labelled "Stopped, waits for you"; a feature-only approval lets the next feature start in Guided;
  after the limit is raised the stopped feature waits for the active one ("Limit raised · goes on next").
- 2026-12-10 (M3-25, items 2-5): `plan` with a new request while questions are pending says so (`planning_pending`)
  and offers `--restart`, which discards the spec's planner state and draft (refused with `restart_refused_approved`
  on an approved spec); `plan` on a repository without commits stops with `repo_no_commits`; `key set` refuses an
  empty key (`key_empty`) and warns on an unexpected shape (`key_shape_unexpected`, Anthropic `sk-ant-`, OpenAI
  `sk-`); `config check --test-keys` sends one short request per connection (through the first tier bound to it)
  and reports OK / refused (401/403) / unreachable; `scope_cite` no longer flags tool names (`Node.js`, `socket.io`,
  capitalized `Name.js`) while bare files (`Program.cs`) and folder paths still count. Item (1), the Claude 5 family
  prices, is on hold until the owner provides a verified source; the box stays unticked.
- 2026-12-10 (M3-25 review round 1): "one request per connection" for `--test-keys` holds for a refused key (401/403
  is final in `RetryPolicy`), but the test goes through the normal transport, so a 429, 5xx or failed connection may
  be retried on the usual schedule (throttle 5 s, 15 s...; transient 2 s, 8 s...) until the 30 s limit (the 120 s
  request timeout never fires first). At the limit the last answer is reported, or `UNREACHABLE (timeout)` when a
  retry was in flight. Accepted and documented (README, TESTING-WINDOWS) rather than bypassing the retry executor.
- 2026-12-10 (M3-25 review round 1, N-1): the `scope_cite` skip for a capitalized `Name.js` also skips a bare
  component file such as `App.js` cited without a folder. Accepted: the check is a warning only, and a folder path
  (`src/App.js`) still counts.
- 2026-12-10 (M3-25 review round 1, F-01): `plan` refusals made before any model call exit 2 (usage), not 5, which
  the table keeps for provider failures; a planner `io_error` exits 1 (retryable, as for `deliver`). The table and
  README gained a `plan` line.
- 2026-12-10 (owner, live catalog): prices and models change often, so the embedded snapshot alone is wrong for
  users. The app reads models.dev at run time with a local copy refreshed once a day and fetched at once for a
  model it does not know; the snapshot is only the offline fallback. Before the test package: M3-27. The
  usual approach for models.dev clients is to fetch it at run time with a local cache.
- 2026-12-10 (owner, spending limit): Autonomous has no spending limit by default; the person sets one only if
  they want (optional field in the consent dialog). An unpriced model is refused in Autonomous only when a limit
  is set.
- 2026-12-10 (owner, spending limits everywhere): no spending limit is set by default anywhere in the product
  (CLI, app, every mode; per task and per feature). The limit is a feature the user turns on only if they want,
  as usual. Screens show the spend alone when no limit is set (no "/ limit", no bar); the mockups'
  "$15.00" limits are example values, not defaults. Planner estimates may still be shown as an estimate. REVOKED
  2026-12-11 (owner, M3-35): no estimate is ever shown, the planner's included; only what was spent.
- 2026-12-10 (M3-24 UI part B): the app's Pause writes and removes `state/project.pause.json` itself (Hosting's
  `ProjectPause`): the shell hosts no `ProjectSession` yet, and every run, the CLI's included, already reads that file
  at its next safe point, so one file is the one Pause for the project. The state shown comes back from the snapshot
  (pause file plus run lock). A hosted session (M3-07 in the shell) needs no other path.
- 2026-12-10 (M3-24 UI part B, recommendation 7): `QueueOrder.NextApproved` now prefers a parked feature whose wait is
  answered (no task waiting or blocked, no proposed final fix) over the first approved one, so "Limit raised · goes on
  next" is true: the stopped feature goes on as soon as the active one is done, one feature at a time. Raising a stopped
  feature's limit answers its budget wait with `unblock … continue`, as the CLI does.
- 2026-12-10 (M3-24 UI part B review F-01, supersedes the recommendation 7 line above on what "answered" means): a
  parked feature goes first only on evidence of a real answer, derived from files and the run's cap, with no new state
  written: a spec_budget park once the limit its next run will use is above its spend; any other park once the task it
  named no longer waits; never a park with no task otherwise. Chosen over an explicit "answered" mark because the limit is
  what lets the run go on (a mark set while the run cap still binds would loop again), and a new park always needs a new
  answer. The queue and the Board's row call the same `QueueOrder.Answered` with the same run cap.
- 2026-12-10 (M3-24 UI part B review F-02, simple first): a raise saves the feature's consent, so it is offered only when
  that consent's own limit binds, and it raises from that recorded limit up to the run's own cap. When the cap the app was
  opened with binds (`--spend-cap`, a launch setting the user cannot change in the app), no flyout opens: the notice
  hides "Raise the limit" and the stopped row keeps it disabled, each with one plain sentence why. The gap3 frames draw
  the raise only for a consent limit; a flyout that cannot save would be a dead end.
- 2026-12-10 (M3-24 UI part B, recommendation 5, decided simply): a stopped row's "See what's stuck" (M3-10's stuck
  panel) and "Set up your computer" (M3-11) are drawn disabled until those panels exist, as the queue rows' Open waits
  for M3-14; only "Raise the limit" acts now.
- 2026-12-10 (M3-14): `main/Main.png` supersedes frame 1. Tier, tests, files and Open task files sit behind "Show
  details"; the main path shows no feature number, task id, model or tier (principle 10, checked by a test).
- 2026-12-10 (M3-14): "Ask for changes" goes through the planner, not inline editing (owner Q4). A change is stored in
  the planner state and listed in the snapshot. `--restart` was not reused because it discards the answers.
- 2026-12-10 (M3-14): the plan shows the feature's consent limit, else "No limit" (owner: no limit by default). The
  plan model has no estimate, so the Estimate tile is left out rather than invented. (M3-35: the mockups' Estimate tiles
  are void; none is ever drawn.)
- 2026-12-10 (M3-14): without an AI service, Start planning is off with the reason beside it, and Save as idea still
  works (M3-05: nothing is locked). The planner's own questions are listed in Conversation and are not counted in
  Needs you (owner).
- 2026-12-10 (M3-14, review round 1, F-04): the app does not start delivery on approval yet (ProjectSession is not wired
  into the shell). The approved pane and the How it runs notes say so; the full `deliver` command sits behind Show
  details (round 2, F-05: a bare command in the notes would not run). When
  ProjectSession is wired, restore the mockup wording ("waits for its turn on the Board", "You approve the plan, then it
  runs.", "Once you approve the plan, it runs on its own.") and update the wording test in `ConversationBusyTests`.
- 2026-12-10 (M3-14, review round 1, F-03): an unexpected exception in a planner or approval call is
  `internal_error`, with the exception type and the redacted message as the detail. The CLI has no string code for its
  catch-all, only exit code 1 and "internal error: Type: message", so the app reuses that shape under a code of its own.
- 2026-12-10 (M3-14): Conversation reads everything back from disk on each reload. Only the call in flight and how the
  last call ended live in memory, so a CLI `plan` run in the same project shows up the same way.
- 2026-12-10 (M3-15): spending limits are optional and empty by default ("No limit"), anywhere (owner). No default cap
  existed before, so no default changed. They live in `<config>/projects/<hash>.settings.json`, beside the project's
  commands file, not in the repository: a limit is the person's choice, not the project's.
- 2026-12-10 (M3-15): Settings' feature limit is a run cap (the smaller of it and the launch cap), so the lane, the
  80% notice and "Raise the limit" use it as they use any cap; the task limit is `RunnerOptions.TaskBudget`.
- 2026-12-10 (M3-15): Supervised is stored with the limits and drawn as a toggle (the frame draws a chevron row that
  opens nothing more); deviation from `main/Settings.png`.
- 2026-12-10 (M3-15): project consent. A feature is covered by its own consent, else by the project's, unless the lane
  chose Guided for it (`guided_features`, `AutonomyConsents.ChooseGuided`); Settings' Guided withdraws only the project
  consent. The project-scope dialog has no limit field: the limits are Settings' own fields. This settles M3-24 review
  F-04: the switch reflects any covering consent.
- 2026-12-10 (M3-15, M3-24 follow-up a): a feature parked under a project consent with its own limit says "the limit is
  the project's"; when a run cap binds, the reason says where it was set (Settings, or when the feature was opened).
  Raising it from the lane is not offered there: the place it was set is the place to change it.
- 2026-12-10 (M3-15, M3-24 follow-up b): `AutonomyDisplay.RaiseFor` is null when the cap in force is at or below the
  spend; the row then shows the "set when opened" reason instead of an action that would change nothing.
- 2026-12-10 (M3-15): Test asks with a model a tier already uses on that connection (cheapest tier first), else the
  catalog's least expensive priced model of the provider; with neither, the form asks for one. "Works" is remembered in
  `connection-tests.json` in the app's data folder with a fingerprint of the connection, so it survives a restart and
  is dropped when the connection or its key changes.
- 2026-12-10 (M3-15, M3-27): the app asks the network for an unknown model at most once per (provider, model) per run,
  and not right after a fetch (`CatalogService.UnknownModelFloor`).
- 2026-12-10 (M3-15): Appearance is placed in the right column under Advanced (the frame does not draw it); "Where your
  keys live", a side card in `gap2/SettingsConnection.png`, is a caption under the add form so the form keeps the
  column's width. Service tiles pick on selection (click, arrow keys or UI Automation), as a radio group does.
- 2026-12-10 (M3-15): a tier with no service reads "Pick a service" rather than a default model: no model, stack or
  test-command list is hard-coded (principles 8, 9).
- 2026-12-10 (M3-15): `--settings-scene <answer>` for UI scenes only: keys in memory (never Credential Manager), the
  catalog offline in the scene's data folder, every Test answered with the word; no provider is called.

- 2026-12-10 (M3-15, review F-04): a covering consent comes before Supervised: the run follows the consent first
  (`FollowConsent`), so while the project runs Autonomous the Supervised toggle is off with the reason, and its line says
  it applies to features that run Guided.
- 2026-12-10 (M3-15, review note 1): the project's Settings file (limits, Supervised) applies to every delivery, the CLI's
  `deliver` and `run` included, through `DeliveryService.Prepare`; a damaged file refuses the run with
  `settings_unreadable` before any model is called (CLI test). One file per project, whoever starts the run.
- 2026-12-10 (M3-15, review note 10): Settings' Guided withdraws only the project's consent. The lanes' `guided_features`
  marks stay: they only matter under a project consent, and they keep a lane's choice if Autonomous is chosen again.
- 2026-12-10 (M3-15, review note 2, left open): with a damaged project Settings file the Board's lane shows no Settings
  limit while a run is refused with `settings_unreadable`. Showing the damaged state on the lane needs lane wording;
  left open for the Board's next task.
- 2026-12-10 (M3-15, found by the CLI test of note 1): `ProjectPolicy.FileFor` hashed the repository path as given, and
  Git's working directory ends with a separator while the app's project root does not, so the app's command lists and
  limits went to a file the runs never read. The key now drops trailing separators (test added). Policy and Settings
  files written by runs before this keep the old key and are no longer read; accepted before the first release.
- 2026-12-10 (M3-15, review notes 7 and 9): a tier's or the reviewer's save error shows plain words, with its code only
  under "Show details". The Commands editor refuses a wildcard in the program's name (`*`, `py* x`) when allowing:
  it would let the AI run any program.
- 2026-12-11 (owner, M3-26 dropped: no OS sandbox): Windows CI proved a write-restricted token
  breaks named pipes a confined program creates for itself (the .NET 11 runtime's redirected output, so `dotnet
  build`/`test` fail confined; Node likely too). The options were Low integrity only, a dedicated sandbox user
  (admin once), or no sandbox. The owner chose no sandbox: commands run as the user, unelevated, inside the Job
  Object limits, behind the gate, the approvals and the M3-24 F-07 text rules, which stay as they are (nothing
  relaxed). Commands run as the user with approval prompts; that is not a security boundary. The work was not kept (owner: no leftovers); it used a restricted token, Low labels,
  per-scope SIDs and a per-project tool cache. Follow-up for the next app task that
  touches the consent: the Autonomous consent text must not imply OS confinement ("Inside this project, within
  the app's limits" becomes plain: commands run as you on this computer; anything aimed outside the project or
  that cannot be undone is refused). BLUEPRINT's "later layer" line stays.
- 2026-12-11 (owner, M3-28): opening a project never starts spending by itself. A feature that was approved
  earlier (in the app or from the command line) waits on the Board with a "Continue" action; approving a plan
  inside the app still starts it at once when nothing else is building.

- 2026-12-11 (M3-28): how the queue starts. Approving a plan starts the feature at once when nothing else is building;
  otherwise it waits for its turn and starts when the current one is delivered. There is no Start or Build button.
  Evidence: main/Main ("You approve the plan, then it runs."), main/Board ("In line · One feature is built at a time; the
  next starts when the current one is delivered.", "Plan approved · starts next", no Start action), and M3-08's queue.
  Common practice: a plan, once accepted, goes on to build with no separate start step. Simple first:
  one session per project, one run at a time.
- 2026-12-11 (M3-28, superseded by the owner's rule above): opening a project resumes its active feature, else starts the
  next approved one, in the app. A command-line run in progress (the lock's holder PID is another process) is shown and
  the app starts nothing until it ends; then the app goes on.
- 2026-12-11 (M3-28): approvals stay M3-10's. A hosted run's command waits in the session's broker (never auto-denied)
  and reads "Waiting for you: a command" on the lane and chip and in Needs you, until M3-10 draws the panel. Closing with
  a command waiting refuses it, and the close dialog says so on its main path (gap1/CloseRunning notes).
- 2026-12-11 (M3-28): the close dialog the M3-07 view left for later is drawn here (gap1/CloseRunning, approved). It
  offers no Close now (owner). The inset's elapsed timer ("0:04") is not drawn: the steps carry the meaning.
- 2026-12-11 (M3-28): one run cap source (`RunCaps`): the lane takes the smaller of the launch cap and the Settings
  limit; the session passes the launch cap to `DeliveryService.Prepare`, which adds the Settings limit and the consent's
  EffectiveCap exactly as for the CLI.
- 2026-12-11 (M3-28): withdrawing Autonomous during a hosted run stops it at a safe point, and the feature starts again
  Guided at once (the same session).
- 2026-12-11 (M3-28): the close dialog is open and the run ends by itself: the close the person asked for goes through
  (nothing is cut; the session ends Closed). A project closed while its run was live keeps the window open on "Finishing
  the current step…" until that run has stopped.
- 2026-12-11 (M3-28, left open): Pause and Resume of a hosted run write the pause file on the UI thread, as M3-24's
  `PauseWrite` does for a command-line run (one small atomic write). Moving both off the UI thread changes M3-24's command
  and its tests; left for a follow-up.
- 2026-12-11 (M3-28, owner call; answered by the owner's rule above): opening a project resumes its active feature, or starts the next approved one, without a
  click, and that spends money. The mockups imply it (the Board's "starts next"), but nothing asks the owner. If a first
  click is wanted after opening, it is a small change in `ProjectRuns.OpenAsync`.
- 2026-12-11 (M3-28, following the owner's rule): a command-line run that ends does not chain into the app's queue; the
  Board shows Continue. Continue sits on one line above the lane (or above "No feature is running" when none is active),
  the spot the run's problem line already uses, with one primary action. The switch back to Guided still restarts the
  stopped run Guided at once: it is the person's click on that feature.
- 2026-12-11 (M3-28, not covered by the owner's message): a plan approved while another feature is left part-way does not
  resume that feature (nobody clicked it, and M2-29 lets only the active one run). The approved plan waits in line and
  the stopped feature keeps its Continue. With no active feature, Approve starts the queue as before (the queue goes on
  after it).
- 2026-12-11 (M3-28, review note 4): the scene switches (`--runs hold`, `--planner`, `--settings-scene`) are refused
  unless `--screenshot` or `--data-dir` is given, so they never run against a user's own data folder.
- 2026-12-11 (M3-28): `--runs off|hold` for the UI harness. A screenshot run without `--runs` hosts no run, so no scene
  can start a real one. `hold` keeps everything in the scene's data folder and never reads Credential Manager.
- 2026-12-11 (M3-12): the diff is closed on first view ("Show the changes"), as the owner chose in "Simple first
  frames"; `main/Review.png` still draws it open, so one scene captures it open for comparison.
- 2026-12-11 (M3-12): the engine does not save the reviewer's own summary, so the verdict is composed from facts: the
  number of tries, the turned-down try's finding quoted as the reviewer's words, the first note that did not block.
  The builder's summary is never shown as the reviewer's.
- 2026-12-11 (M3-12): models' labs come from the bundled catalog snapshot, and only when every entry with that id agrees.
- 2026-12-11 (M3-12): Open in editor opens a file only when the project folder holds the version shown. The
  integration branch has no worktree, so a just-delivered task's files say "This version is not in your project
  folder yet" until the feature is put on the user's branch. Files Windows would run (programs, scripts, shortcuts,
  installers) open with the edit verb, never "open". A new `IFileOpener` seam; `ILauncher` is unchanged. Convention:
  a changed file opens in the configured editor, never by running it.
- 2026-12-11 (M3-12): after Accept or Retry with a note the shell calls M3-28's `Kick`, as after a raised limit: an
  explicit click, so the rule "nothing spends by itself" holds.
- 2026-12-11 (M3-12 review round 1): the state keeps no outcome per try (`AttemptRecord` has none, `RejectedShas` is
  cleared on approval and reopen), so an earlier try reads "Replaced by the next try" (muted), and the verdict says
  "turned down" only when a finding the reviewer raised was fixed. A per-try outcome would need a Core state and
  receipt change; not done here.
- 2026-12-11 (M3-12 review round 1, deviations from the mockups): the page skeleton says "Opening this task" (StatesA
  draws "Loading what changed" there; that wording stays for the changes' own loading, so the two states differ, as
  Conversation's "Opening the conversation" does). The verdict band is a card like the two columns below it, not
  Review.png's hairline band; the badge is a pill on the title line as drawn.
- 2026-12-11 (M3-12 review round 1): Open in editor is an allowlist (passive types open, everything else uses "edit"),
  not a denylist of types that run: a denylist always misses one (`.pyz`, `.chm`, `.msixbundle`, a trailing dot).
  Markup that a browser runs (`.html`, `.htm`, `.svg`) and `.jsx` (ExtendScript) use "edit" too, a deviation from
  "markup is passive"; project and solution files as well (opening one can run build targets).
- 2026-12-11 (M3-12 review round 1): an answer saved after the page moved to another task in the same project still
  raises `AnswerSaved` (the shell's `Kick`): the answer is on disk, so the feature goes on; only its words on the page
  are dropped. A different project (Clear) raises nothing.
- 2026-12-11 (M3-12 review F-06, orchestrator overnight, TO CONFIRM WITH THE OWNER): the Supervised bar on Review
  (Accept and deliver, Retry with a note) shipped as built from the superseded frame 3 and gap1/BlockedRetry, without
  a redrawn Advanced frame (the 2026-12-10 decision says Supervised screens are drawn again when their task starts).
  The owner was asleep; per the overnight rule the recommended option was taken (ship as built, the screenshot
  `review-supervised` sent for approval). If the owner changes it, a follow-up task redraws and adjusts the bar.

- 2026-12-11 (M3-10): the approved gap1 frames govern the words ("Allow", "Don't allow", "More choices", Show details
  closed); the brief's four answers (once, run, always, deny) are all reachable. The run grant reads "Allow for the rest of
  this try": the broker's run grant ends with the executor session, so the frame's "rest of this feature" would overstate it.
- 2026-12-11 (M3-10): the frames' model-written sentences ("…that fills your test database", "about $2 to $4 more") have no
  source in the engine; panels say what kind of thing waits and show the command, question or finding itself. No "See the
  change" for a protected file (the request carries no diff).
- 2026-12-11 (M3-10): "Allow these 2 files" is "Go on without them" (continue with a note naming the files) plus "Change the
  task": the engine has no scope grant. Weakened checks: "Send back with this note" is retry, "Accept anyway" is accept
  (corrected: M3-36 removed "Accept anyway" in every mode, Supervised included, and M3-37 removed Supervised).
- 2026-12-11 (M3-10): "Change the task" opens the task file in its editor (checked again before it runs); the BlockedEditTask
  sheet is left for M3-11, which shares it. "Set up your computer" stays M3-11's (disabled).
- 2026-12-11 (M3-10): list order is paused work first, then the longest wait; a block has no wait time (none is recorded)
  and sorts last. An unanswered approval never expires (owner Q1).
- 2026-12-11 (M3-10): the budget panel reuses M3-24's raise; where a raise cannot take effect it shows the reason and Not now.
- 2026-12-11 (M3-10): the ask scenes approve 015 from the plan (as run-approved-building) instead of continuing 012: the
  frame-2 fixture's T03 has no base commit to resume from, so its run stops before the executor asks.
- 2026-12-11 (M3-10 review round 1): the scope escalation's primary stays "Go on without them" (orchestrator decision, to
  confirm with the owner). A proposed final fix gets its own two options in the panel rather than an empty bar (the item
  carries the fix task's id, which Hosting's `unblock` requires): "Run the proposed fix" and "Complete the feature now", the
  Supervised choices main/FinalCheck's NOTES list as dropped from the simple frame (owner to confirm). A failed answer
  holds its panel for the same linger as an outcome, then the panel leaves if its item no longer waits.
- 2026-12-11 (M3-10 integrated; TO CONFIRM WITH THE OWNER): (1) the scope escalation's primary "Go on without them"
  instead of the approved "Allow these 2 files" (the engine has no scope grant); (2) the final-fix words; the reviewer
  recommends "Complete the feature now with the failure reported", since `complete_with_failure` leaves a criterion unmet.
  Follow-ups: the generic and final-fix panels show the engine's `facts.Detail` as the body (plain, but not from the
  text classes); one shared linger timer keeps an earlier answered panel up until a later one's linger ends (cosmetic);
  `ShellViewModel.cs` is 403 lines, split it in the next task that touches it (M3-13).
- 2026-12-11 (M3-13): one flow for the final fix: the Final check's Supervised inset hosts M3-10's `DecisionPanelViewModel`
  through `NeedsYouViewModel.FinalFixPanel` (same options, same answer path); Guided/Autonomous show "Fix confirmed
  automatically". The Supervised inset comes from the superseded frame-7 drawing: TO CONFIRM WITH THE OWNER.
- 2026-12-11 (M3-13): the pages follow the pinned feature, else the active one, else the one delivered last. No navigation
  item is selected on them (a selected Review or Board item would not raise a selection when clicked again).
- 2026-12-11 (M3-13, mockup deviations): no elapsed timer in the rerun progress ("2 of 5", no "0:41": no clock is saved);
  rerun rows are per task; the second failure's text follows the facts (the feature completes, so main did move), not
  StatesB's "main not changed"; the report's "How it went" uses persisted facts ("One task needed another try", "the
  reviewer turned a try down") instead of "you helped with a note"; a delivered feature whose goals were not all met gets a
  quiet "See the final check" on the Delivery page (the way to the second failure's evidence; not in frame 8); "Try
  Autonomous" opens Settings, where the project's mode is chosen.
- 2026-12-11 (M3-13): the second failure's wording follows the engine: `FinalVerification.RunAsync` returns the Completed
  report for a FAILED verdict after the fix, and `DeliveryRunner` hands a Completed feature off (`Handoff`), so main does
  move; StatesB's "main not changed" would be untrue. TO CONFIRM WITH THE OWNER.
- 2026-12-11 (M3-13): the report is saved only on "Save as a file" (atomic, coded `report_not_saved` on failure).
- 2026-12-11 (M3-13, orchestrator overnight; follows the owner-approved StatesB; TO CONFIRM WITH THE OWNER): a failed or
  unavailable final check never moves the base branch. The feature completes (no loop: still at most one fix task, DLV-095,
  whose wording stays the rulebook's) but the hand-off is held (`held_not_proven`, `held_not_checked`), in Guided, Supervised
  and Autonomous alike (autonomy never lands unproven work; BLUEPRINT §4.1 "nothing unproven is integrated"). The final report
  says it plainly; the exact command to put it on the base branch by hand sits behind Show details (no new button: no mockup
  for one). This supersedes the two entries above that let main move after a second failure ("the second failure's text
  follows the facts" in the mockup deviations, and "the second failure's wording follows the engine"); StatesB's "Your main
  branch was not changed; the work is kept" is now true and used word for word. Consequences recorded: a saved UNAVAILABLE
  is checked again on the next `deliver` (it would otherwise hold the feature for good after a passing outage); a held
  hand-off is not delivered, so the app's session does not start the next queued feature on its own (as for any hand-off
  left as is; `NextQueued`; superseded by the review round 2 entry below: the queue goes on); the integration branch is kept (only task branches are dropped). BLUEPRINT §4 step 6 ("At
  COMPLETED the app fast-forwards") is left for the owner to reword.
- 2026-12-11 (M3-13 review round 1): M3-10's final-fix option "Complete the feature now" reads "Finish without the fix (main
  is not changed)" (`NeedsYouText.FinishWithFailure`); the engine's CLI label for `complete_with_failure` adds "the base
  branch is not changed". It completes and reports, never lands unproven work. Review round 2 (F-06): "Finish without the
  fix (your branch is not changed)", never a hard-coded "main".
- 2026-12-11 (M3-13 review round 2, orchestrator; F-05 option (a)): the app always runs the final check
  (`RunCaps.Settings`: `FinalVerification = true`; BLUEPRINT §4 step 5 and frame 7 assume it); the command line still asks
  for it with `--final-verification`. A feature that finished with no final check (no overall goals, so the engine skips it;
  or delivered before this change, or by the CLI without the flag) is said plainly ("No final check ran" / "No final check
  for this feature"): no Rerunning stage, no goals tile or "n of n", no "See the final check" link, its goals "not checked"
  in the report.
- 2026-12-11 (M3-13 review round 2, orchestrator; TO CONFIRM WITH THE OWNER): held work never stalls the app's queue
  silently. A held feature is a Needs-you item ("Your <branch> branch was not changed"; Open the report, See the final
  check; nothing to answer) and the session's queue goes on to the next approved feature (`NextQueued` treats held like
  delivered). The item clears when its work is on the base branch (brought in by hand, or delivered by Check again) or its
  branch `kodemancer/<id>` is deleted. Check again on `held_not_checked` runs the feature again through the app's run (the
  runner checks once more and hands off only if it passes; refused with `run_busy` while a run is live or the project is
  paused); a `held_not_proven` feature stays held. The CLI line names `--final-verification` (a plain rerun keeps it held).
- 2026-12-11 (M3-13 review round 2, orchestrator; TO CONFIRM WITH THE OWNER): no-price honesty. A (connection, model) pair
  that spent is named if any of its price records says no price was found, not only the latest; one priced later reads
  "No price was found for m on c for part of its runs; part of its spend may show as $0" (`UnpricedPair.Partly`). Records
  are per run, not per spend line, hence "may". One rule (`PriceNotes.Unpriced`) for the CLI report, the lane, the chip,
  Delivery and the report.
- 2026-12-11 (M3-09): tokens per model sit behind the lane's Show details (the brief, Simple first), not inline under the
  spend as frame 2 draws them; the screenshot review treats that as intended. The no-price sentence is always shown on the
  lane (as on Settings' Models page); the chip carries a warning mark beside the amount, with the sentence as its tooltip and in its Narrator name (review round 1; no room for the sentence itself). The live path tails the
  file instead of adding the event's amounts: one source, so no double count when the watch and the event both fire, and
  the command line's runs are live too. Narrator hears the spend only on crossing 80%, once, by one region (review round 1: an Autonomous feature's notice, else a Guided feature's lane spend text; the chip never), and on a changed limit; no market
  check was made for this (left to the orchestrator). A line without its newline is held by the live tail, while
  `SpendLog.Read` (the Board's full read) counts it as skipped. While the tail reads, its figures replace the full read's,
  so a crash-cut last line shows as skipped only after the next append (which ends the cut line with a newline, so the
  tail counts it as a bad line); it is never lost. (Corrected in review round 1: it used to say "after the next full read".)
- 2026-12-11 (M3-11): gap1/HostSetupCopy governs frame 6 (README). The engine stores one `HostSetupRequest` per wait: a
  `what`, bare command strings and one verify command. So the page draws numbered commands without per-command titles
  ("Install Node.js 22"), no per-command Done before the check and no "3 of 4 done" chip; the chip reads "Waiting for you",
  "Checking…", "Not done yet" or "Done", and a pass marks every command Done at once (one check proves the whole request).
  No tool schema change (decided simply, as M3-10 did with frame text that has no engine source).
- 2026-12-11 (M3-11): "the four steps" of the plan entry are frame 6's "What happens after Setup done" list, which gap1
  replaced with three "How to do it" steps. The page follows gap1; frame 6's facts (the environment is refreshed, the
  verify command, the same try resumes and nothing is counted) sit behind Show details and in the step texts, and the
  Confirm stagger runs on the commands' Done as the check passes.
- 2026-12-11 (M3-11): the plan says a still-failing check shows its output; gap1 puts the raw output behind Show details.
  The plan wins: the output is shown under "Checked again at 14:31: the change is still missing…", in mono, with Appear.
- 2026-12-11 (M3-11): several commands get one Copy each and no Copy all (owner, M3-00b), and the page warns to paste with
  Ctrl+V, not a right-click (M3-01b's multi-line paste risk). Copy puts the stored text unchanged; the stored request was
  redacted when saved (M2-15 F-03), so "exact" means the stored text. The terminal's guidance says "Copy one command … paste
  it here with Ctrl+V (not a right-click)".
- 2026-12-11 (M3-11): the BlockedEditTask sheet ("What you changed" from the task's sections, "Checked again: the task still
  fits the plan") is not built: both lines need engine work the app does not have (a diff of the task's sections against
  the approved copy, a plan check on demand). "Change the task instead" keeps M3-10's behaviour (opens the task file) and
  then opens the note card; "Try again with a note" applies the runner's `retry` (the changed file is checked before it
  runs, DLV-005). The sheet stays open for a later task.
- 2026-12-11 (M3-11): the page's navigation shows Board selected (gap1 frame); pressing Board there goes to the Board
  (selection does not change, so the window handles the item's invoke). The page has no shortcut of its own.
- 2026-12-11 (M3-11): Setup done uses `HostContext.System()` and Hosting's `SetupDoneService`, as the CLI does, under the
  feature's run lock; while the app's own run holds that lock the check does not run and the page says "The check did not
  run. Press Setup done again in a moment." (the code behind Show details). The UI scenes never press it.
- 2026-12-11 (M3-18): the exit eval drives the view models, not the real app, on both CI legs. Every screen of the scenario
  already has a FlaUI capture from fixture states (conversation questions and plan, approved-building, the command under the
  lane, the host-setup page states, live cost, Continue, final check, delivery). What is left for the real app to run the
  same scenario in one process, with a process kill and relaunch on the same data folder:
  (1) the keyed fake is out of the app's reach: it lives in `Kodemancer.Testing`, which the app does not reference. Owner
  decision: an app reference to Testing behind a build switch the package never sets, or the script moved next to
  `SimulatedRuns` (shipped, behind `--runs`, refused without `--screenshot`/`--data-dir` as today);
  (2) proofs cannot pass: `SimulatedRuns.NoCommands` fails every command, so a scene world needs a passing runner;
  (3) no planning: `ScriptedPlanner` only holds or fails, so a scene has no questions to answer and no plan to write;
  (4) answers would leave the scene: `ShellWindow` routes neither `CheckSetup` nor `AnswerWait`, `ContinueWait`,
  `ReviewAnswer`, `CheckHandoff` through the scene's host, so they run on `HostContext.System()`;
  (5) the FlaUI script itself (about 15 presses and waits on scene words) and the kill: `Process.Kill` with the approval
  pending, then a relaunch on the same `--data-dir` and Continue. None of it can be built or run off Windows.
- 2026-12-11 (M3-18): the kill is the M2-14 crash point (an exception inside the hosted run), then the window closed and a new
  one opened on the same data folder; the takeover of a dead process's lock stays covered by M2-14's process kills.
- 2026-12-11 (M3-18): the eval presses Setup done once the run has stopped, as the chip then says; while the app's run still
  holds the lock the check does not run (M3-11), which the eval does not exercise.
- 2026-12-11 (M3-18): right after the last run ends, a Board read taken just before it can still offer Continue for a moment
  (until the next read lands, 20 ms debounce in the tests); the eval waits for that read. What a click in that moment does
  was not checked; noted for the owner's hand check.
- 2026-12-11 (M3-23): Kodemancer initialises a project with one explicit analysis that writes a readable file, adds the estimate and the cap before the click (an open project never spends; estimate and
  cap removed by M3-35), keeps the
  existing instruction files unchanged and listed, and changes the profile only through the conversation (Q4), not by hand edits.
- 2026-12-11 (M3-23): the estimate is input = 120,000 tokens plus 100 per tracked file, output 12,000 tokens, at the Deep
  model's catalog price; minutes = 1 + files / 1,000. An unpriced model shows the price as unknown (M3-27). The cap is
  $2.00 (gap2/Intake), lowered to the project's limit per feature when that is smaller. A repository is large when the
  whole would cost more than the cap (unpriced: over 5,000 files); its parts are its top folders with 20 files or more,
  biggest first, up to eight, and "Everything" shows a range up to 1.6 times the estimate. SUPERSEDED by M3-35 (owner,
  2026-12-11): no estimate and no $2.00 cap; large is over 5,000 tracked files; the person's limit per feature is the
  analysis' only limit.
- 2026-12-11 (M3-23): Ask for changes is a chat panel on the summary page (a run of the same read-only analysis with the
  request and, for a part, its folder); the profile is never edited as text in the app.
- 2026-12-11 (M3-23): the notes line groups files by folder: "AGENTS.md, CLAUDE.md and 3 rule files in .cursor/rules";
  the line names the files found (a list of known instruction-file paths, as the plan entry lists them), never a tool.
- 2026-12-11 (M3-23): staleness reaches the planner only (the brief says so; the planner may suggest analysing again).
  No mockup shows it on screen, so the app draws nothing for it. `no_upstream` is coded and read, but never shown: a
  project without an upstream is normal and needs no step (the mockups show none).
- 2026-12-11 (M3-23): a rebuilt clone gets a local `kodemancer/<id>` branch at the remote-tracking tip when it has none;
  only local state is written, nothing runs. A part is a top folder (the analysis gets it as its focus); choosing a
  subfolder as the project is opening that folder.
- 2026-12-11 (M3-23): `write_profile` refuses broad commands back to the model (LTP-072): a program with `*`, `*` with a
  wrapper or interpreter, and privilege programs; the summary page offers only the commands the allowlist would accept,
  so Looks right never dead-ends.
- 2026-12-11 (M3-23): `project.md` is written to the checkout and not committed by the analysis; the offer is keyed on
  the profile and the intake state, so the Board shows the offer again only while neither exists, and the review card
  while the profile is unchecked (also when features exist).
- 2026-12-11 (M3-23): left open for the owner: once checked, the summary has no entry point (a later change through the
  conversation is reachable only by analysing again); Skip opens New feature, and once a feature exists the offer is gone (the project is no longer new); the "from the project
  analysis" label of added commands is not stored with the commands.
- 2026-12-11 (M3-23): `IntakePanel.xaml` is about 530 lines (every card of three mockups in one panel); kept whole like
  `ConversationView.xaml`, split later if it grows.
- 2026-12-11 (M3-23 round 1): a proposed command need not be one of the profile's own steps (an exact `git status` is a fair
  proposal and a committed profile controls its steps anyway); wildcards are bounded by the shared check instead. Exact
  commands pass unless they delete, reach the network, need administrator rights or hit an exclusion. Settings' own Add keeps
  its earlier rules (the person types those). Left for the owner: in Guided mode an allowlisted command is allowed before the
  dangerous-command classifier runs, so a wildcard after a fixed subcommand (`cargo build *`) can still carry options the
  classifier would question; a gate-level check of allowlisted commands is a separate change.
- 2026-12-11 (M3-23 round 1): with a wildcard, a package or subcommand-driven tool needs its subcommand written right after
  the program (`npm -w api *` and `yarn workspace api *` are refused: the wildcard would name the subcommand), and install
  verbs with a wildcard (`npm install *`, `pip install *`) are refused as running any code (install scripts). The opening is
  redacted piece by piece before the fence, so a redaction spanning a line end cannot remove a marker line.
- 2026-12-11 (M3-23, orchestrator, third review rejection): root cause — the clone rebuild was designed around integration
  branches, which Kodemancer never pushes, and the test fixtures modelled a clone that has them; each round fixed the layer the
  reviewer pointed at (no state saved; then delivered features with a branch) instead of the real clone. Fix: the checked-out
  history itself (plan commit and every task's integration commit reachable from HEAD) is the delivery evidence. The
  orchestrator went on overnight with the reviewer's recommendation: TO CONFIRM WITH THE OWNER.
- 2026-12-11 (M3-23 round 3): residual risk: a feature squash-merged into the base by hand has no reachable `feat(...)`
  commits and stays awaiting approval; Git cannot tell it from a plain plan.
- 2026-12-11 (M3-23 round 1): "delivered" for a rebuilt feature is read from the checked-out branch holding the integration
  tip (with every task integrated); that is evidence only and is never saved as the base branch.
- 2026-12-11 (M3-30): cause of the CI build race, confirmed from a binlog of `dotnet build Kodemancer.slnx -c Release`:
  the solution builds `Kodemancer.Shell` with `Configuration=Release; Platform=AnyCPU` (plus the solution's own
  properties), while the `ShellHelper.targets` reference (Cli, Cli.Tests, Shell.Tests, Testing.Tests) reached it with
  the same set minus `Platform`, because M3-17 added Platform to `GlobalPropertiesToRemove` and removal wins over the
  `SetPlatform=Platform=AnyCPU` the solution assigns. Two global-property sets = two project instances (24 and 34 in the
  log), and `CoreCompile` ran in both into the same `obj/Release/net10.0[/win-x64]`. Fix: never remove Platform (when it is
  pinned: next entry; an x64/ARM64 app still gets the AnyCPU helper, M3-17's goal); Shell stays in the
  solution, since a reference to a project outside the solution has Configuration and Platform removed
  (`ShouldUnsetParentConfigurationAndPlatform`). After the fix: one instance, one `CoreCompile`, in 3 `-m
  --no-incremental` builds; RuntimeIdentifier/SelfContained were never global in `ci` and stay removed.
- 2026-12-11 (M3-30, configuration and review round 1): MSBuild builds a project once per distinct set of global
  properties, and those flow on to its references, so the helper's reference must add nothing the importer's direct
  references do not have. An always-on `SetPlatform`/`SetConfiguration` (round 0) gave Shell `Platform=AnyCPU`
  (and `Configuration=Debug` without `-c`) in single-project builds, so Shell's PowerShell and Core became second
  instances beside the importer's own (`dotnet build tests/Kodemancer.Shell.Tests`: 2 sets each). Now: Platform pinned
  only when the importer's is not AnyCPU; Configuration put back only when `AssignProjectConfiguration` unset it (a
  solution that does not list the helper, `ShouldUnsetParentConfigurationAndPlatform`; removal beats `SetConfiguration`,
  and `ShouldUnsetParentConfigurationAndPlatform=false` would change every reference of the importer). Binlog evidence,
  one global-property set and one `CoreCompile` each for Shell, PowerShell and Core: `Kodemancer.slnx -c Release -m`;
  `tests/Kodemancer.Shell.Tests` with and without `-c Release`; a throwaway solution holding only the Cli (Shell
  Release/AnyCPU, its children follow the unset like the Cli's own, the copy step's GetTargetPath is the same instance
  and copies the Release helper). Still two sets, not a race: Cli with `-p:Platform=x64` builds PowerShell/Core at
  x64 (`obj/x64/`) and, through the AnyCPU helper, at AnyCPU (`obj/`), the cost of M3-17's AnyCPU helper. Still a race,
  pre-existing: `dotnet publish src/Kodemancer.Cli -r win-x64 -c Release --self-contained true -p:PublishReadyToRun=true`
  builds PowerShell and Core with and without `PublishReadyToRun=true` (the reference removes it) into one `obj/`; the
  same binlog shape with the targets before M3-17. Not fixed here (Shell needs PublishReadyToRun off at build time).
- 2026-12-11 (M3-31): causes confirmed from binlogs on Linux (SDK 10.0.115). (a) `dotnet publish src/Kodemancer.Cli -r
  win-x64 -c Release --self-contained true -p:PublishReadyToRun=true`: Core and PowerShell had 3 global-property sets;
  the one with `PublishReadyToRun=true` (from the Cli) and the one without it (through the helper, which removes it)
  overlapped in time (3.0-15.0 s and 3.5-11.1 s) on one `obj/Release/net10.0`. `_IsPublishing=true` is a global of
  `dotnet publish`, so a project property `PublishReadyToRun` conditioned on it and on a RID stays in the Cli. After: 2
  sets each; the second is `KmPublishShellHelper`'s publish (`PublishDir=...shell/`, `PublishReadyToRun=true`), which
  starts after the Cli's build finished (50.4 s vs 15.2 s) and ran no Csc: sequential, not a race. Same file list and
  sizes in the output (ReadyToRun kept; `project.assets.json` still lists the Crossgen2 pack after a clean restore).
  (b) A throwaway copy of `Kodemancer.Windows.slnx` with plain stand-ins for the app (x64/ARM64 Exe, same RID rule,
  Presentation reference, helper import) and the UI tests (Presentation, Testing): with `-c Release -p:Platform=x64`
  Presentation, Hosting, Core, PowerShell and Testing had no Configuration (built to `bin/Debug`) and the Release helper
  linked a Debug PowerShell and Core, through `ShouldUnsetParentConfigurationAndPlatform` (also in the UI tests, so
  `ShouldUnsetParentConfigurationAndPlatform=false` on the app alone would not cover them, and would push x64 into the
  libraries). Listing the closure: one set per project, `Configuration=Release; Platform=AnyCPU`, for x64 and ARM64
  with `-m`. `package.yml`'s app publish (`-p:Platform=x64`): libraries at x64 (`obj/x64/Release`) and the helper chain
  at AnyCPU (`obj/Release`), different folders; the helper's publish instances again start after the build.

- 2026-12-11 (owner answers, morning): (1) a final check that fails or cannot run never moves the base branch:
  confirmed, with the condition that the app explains why and directs the person (M3-33, "Plan the fix"); (2) M3-18
  closes on the view-model eval, the real-app run is M3-32; (3) the scope panel gets a real grant, "Allow these N
  files" (M3-34). Still to confirm: the final-fix words, the Supervised bar on Review and on the final check, the
  no-price "partly" rule, the report path, dismissing a held item, and what "Proven" means with no goals.
- 2026-12-11 (M3-34, TO CONFIRM WITH THE OWNER): the approved frame (gap1/Escalations B) has two buttons, "Allow these 2
  files" and "Don't allow"; the owner's decision keeps "Change the task". Built: the two drawn buttons, with "Don't allow"
  being M3-10's "Go on without them" (continue with a note naming the files), and "Change the task" behind "More choices"
  (the approval panel's pattern), so the panel shows the fewest choices the frame allows. When nothing asked for can be
  allowed, "Don't allow" is the one primary.
- 2026-12-11 (M3-34): a grant is exact paths from the engine's stored request (`last_result.needs_scope`), never from the
  answer's caller nor parsed from the wait's text; it is not added to the task's `scope` globs (those feed the final fix's
  scope union, the planner's rewrite check and the approval hash). A grant outlives "Change the task" and retries (the
  person allowed those files for that task); it ends with the task. Protected entries are refused rather than granted: a
  write there still goes to the person once, through the protected-file approval. The grant is exact files for one task, which is narrow by design.
  A partial grant names the refused paths in the task's note ("must stay unchanged"), so the AI does not ask for them
  again; the refusal codes are behind Show details on the panel and on `status` ("cannot be allowed: <path> (<code>)").
  `unblock --option allow_files` on a scope wait with nothing grantable fails with `grant_nothing_to_allow`.
- 2026-12-11 (M3-34 review round 1): F-01, a panel drawn for one scope request could grant a later one (the wait was
  answered elsewhere and the AI asked again before the app re-read). The engine stays the only source of paths, but the
  answer now carries what the person was shown: the panel sends its grantable paths and `Unblock.Apply` refuses with
  `grant_request_changed` (nothing granted; the app says "The AI asked for different files since…") when the saved request
  would grant anything else. A scope wait's key includes its request time, so a new request is a new panel. The CLI guard is
  optional: `status` prints "allow_files grants: a,b (add --paths a,b …)" and `unblock --option allow_files --paths a,b`
  refuses the same way; without `--paths` the CLI grants what is saved at that moment (the race stays for a CLI user who skips
  it). Hosting's `unblock` now returns the engine's code instead of `invalid` (the CLI prints the same "code: detail").
  Also: Unicode format characters and names Windows would change (trailing dots or spaces) are refused
  (`grant_unsafe_name`); the same file asked twice (case, `./`, `\`) is listed once, so the title's count is the button's;
  a brief with grants but no scope says so instead of an empty heading. Owner: "Change the task" behind More choices is fine.
- 2026-12-11 (M3-34, TO CONFIRM WITH THE OWNER): the review capture that shows "Allowed by you" is `review-supervised`
  (T04 gains `web/src/strings.ts`, outside its scope, allowed by the person; the Export diff stays the first file). M3-36/37
  remove Supervised, so the mark will need another carrier then (a delivered task whose receipt lists `allowed_by_person`).

- 2026-12-11 (owner, after the simplicity audit): show only what was spent, never an estimate; the app must
  abstract Git and the terminal away, with as few exceptions and human actions as possible. Decisions: Supervised
  leaves v1 and "Accept anyway" goes (M3-37); Git name and email through a form, written only after the click
  (M3-38); the same file changed by the person and the AI is resolved with Join both / Keep mine / Keep the AI's,
  nothing lost, final check again, asked in every mode including Autonomous (M3-39); the M3-33 mockups are approved without the Git command. This revokes
  the earlier allowance for planner estimates. The intake's $2.00 cap goes with the estimates (no limit by default).
- 2026-12-11 (M3-33, executor): fix tasks join the held feature itself, never a new feature: committed on its branch,
  added to its `tasks/` and state, the final check re-armed on all goals. The reopened feature holds the project slot like
  any active one, so Approve fix is refused (nothing changed) while another feature is active; the fix stays proposed.
- 2026-12-11 (M3-33, executor): the manual Git command is removed from held pages entirely, not moved behind details
  (owner: abstract Git away). "Your main code" stays the wording whatever the base branch is called.
- 2026-12-11 (M3-33, executor): deviations from the mockups: frame 3's "· 18 s" after "what it looked at" is dropped (no
  clock is saved for the planner's turn); frame 2 quotes the reviewer's words verbatim where the mockup paraphrased; frame 5's
  spend in the fixture differs from the mockup's figure. A planned fix that still did not meet the goal reads "The fix you
  approved did not solve it" (no mockup for that case).
- 2026-12-11 (M3-33, executor): the "Planning a fix" chip shows while the fix conversation is open on a held feature, not
  yet approved, and no feature is active (an active lane's chip wins). The fix panel never shows an estimate: only "Spent on
  this feature", the limit when one is set, and the extra know-how.
- 2026-12-11 (M3-33, executor, FOR THE REVIEWER): the M2-05 N-02 guard (`GitArchitectureTests.Sources_CreateFileCommitsOnlyInPlanApproval`:
  only plan approval builds commits through `GitFileCommit.Create`) now also allows `DeliveryRunner.Fix.cs`. Approving a
  fix is the same act as approving a plan (approved task files committed on the feature's branch, compare-and-swap of its
  tip, crash-safe), so it uses the same commit builder instead of a second way to write commits.
- 2026-12-11 (M3-33 review, CHANGES_REQUESTED, fixed): F-01 an approved round is spent once the feature is held again
  (the reader shows it as approved only while the feature is not held; `ApproveFix` returns the round only before the
  plan is marked or while the feature is being built, else `fix_not_planned`), so Plan the fix starts round N + 1.
  F-02 a task file with no task state is the leftover of an interrupted approval: `FixFeature` keeps it out of the ids,
  the dependencies and the brief, and the next approval removes it from `tasks/` and from the branch (the same commit
  builder, now able to remove paths, with the compare-and-swap of the tip; `GitFileCommit.Holds` makes the step
  idempotent). Leftovers are removed at approval, not when planning, so the planner stays read-only. F-03 Check again on a
  held page is announced in the held card (LiveAnnouncer). F-04 the fix conversation's code is behind Show details. Also:
  Approve fix names the draft shown (`FixDraft.Fingerprint`; a changed one is refused with `fix_draft_changed`); planning
  stopped by the limit says so; with a limit, an unreadable spend log refuses the planning (`fix_spend_unknown`) instead
  of allowing the whole limit; frame 2's "on its own" only when the mode confirmed the automatic fix.
- 2026-12-11 (M3-35): a large project is decided by file count alone (over 5,000 files); with no estimate, a token budget
  per part had no meaning. The intake runs with no spending limit unless the person set one; the agent loop's finite step
  bound per role is what ends a runaway analysis.
- 2026-12-11 (M3-35, corrected in review round 1): a budget wait parks either once spend reaches the cap
  (`SpendCaps.Reached`) or when `BudgetTracker.Check` refuses the next call while spend is still below it (e.g. $14.62 of
  $15.00). "About to pass" was a forecast and "reached" is untrue on the second path, so every surface says "stopped by its
  $15.00 spending limit" (Needs you, the panel, Autonomous' parked line, planning, the intake) and "Nothing more is spent
  until you decide."
- 2026-12-11 (M3-35, TO CONFIRM WITH THE OWNER): layout changes made without a new mockup: the intake offer has two tiles
  instead of three (stop at any time and what is spent; the notes); the part rows lost their cost column; the host-setup
  commands and the intake's command list are folded by default; codes moved into Show details expanders under their
  sentence (no longer beside it). Captures will change on the next Windows run.
- 2026-12-11 (M3-35): left for the parallel tasks: the held and "Plan the fix" words, including the held branch name and
  the `?? "main"` fallbacks of the held text (M3-33, audit B2, B10, B16b); the Git name and email flow (M3-38, B1);
  Supervised-only screens and the final-fix waiting card (M3-37, B16); the planner's own problems, "Change the task" by
  the task file and damaged settings (M3-36 and later, B15, B16c, B16d) and the hand-off cases that should be resolved
  by the engine (C6 to C8; only their words changed: "your project", no branch name, no "usual Git tool"). B7's AI-written sentence over a command (C1) needs
  the engine to produce it and is not part of this task. The engine's own reason text for a command (LTP ids, PATH) stays
  in Core, shared with the CLI, and is shown only behind Show details.
- 2026-12-11 (M3-35 review round 1): F2, the models with no price are named again behind details (Delivery's commits and
  branches, the report's details and its saved file, the budget panel's details, the chip's tooltip, the ended intake's
  details), the main path keeps the one plain line. F3, the commands sentence on the summary follows the folded box
  ("Looks right does not add the commands…" when unchecked). F4, "not delivered yet" and the review's editor note say
  "your project", without the push sentence. Left for M3-36 (C6, conflicts and hand-off): the CheckoutDirty words ("not
  committed yet", "Commit or set aside your changes") still name a Git step; M3-36 resolves that case in the engine.
  Also: a large project is known before an AI service is connected; an analysis that ends without the summary on a
  project with parts suggests one part at a time.

- 2026-12-11 (M3-38): (1) the wait sits in Core as an opt-in delegate (`RunnerOptions.IdentityMissing`, null for the CLI),
  so DLV-084 stays as is for the CLI. (2) The app reads "missing" with the git program (`git config --get`), the same tool the
  form writes with, so the check and the write agree (LibGit2Sharp does not follow `GIT_CONFIG_GLOBAL`, which the scenes and
  tests use); commits still take `GitIdentity.Resolve`. (3) Task commits made during the run before the wait carry the
  DLV-084 fallback author ("Kodemancer"), so "Signed as Ana Souza" holds for what is saved after the form, not for every
  earlier task commit: owner question, no history is rewritten. (4) Deviation from the mockups: a small "Add your name and
  email" link on the waiting step (G1 draws the way back only in Needs you); the save failure (no frame) is plain words with
  the code behind Show details (M3-35's rule; merge review F-07). (5) The app has no ContentDialog; the form is an overlay dialog like S3b and CloseRunning.
- 2026-12-11 (orchestrator, M3-38, answers (3) above): so that "Signed as …" is true for every commit, the app also asks
  before any work is saved: Approve (and Approve fix, Start), Continue, Try again, a raised limit and the other starts first
  read Git's name and email; when either is missing, the same form opens and nothing starts. Save writes them and the run
  starts by itself; Cancel starts nothing, the plan stays approved and the Board says "Nothing started. …". The mockup's
  delivery wait stays as the safety net (an identity removed mid-run). The CLI keeps DLV-084's fallback.
- 2026-12-11 (M3-38 review): Resume of a hosted run and "check again" also ask first. The save reads the old global
  `user.name` and puts it back (or unsets it) if the email write fails; if that fails too, the message no longer says
  nothing changed. Values go after `--` (`git config --global -- key value`), so `-n` or `--unset` are stored as typed;
  outer spaces are trimmed, inner ones kept. Name and email are capped at 256 characters.
- 2026-12-11 (M3-38 third review round): root cause: the identity check was added at several start points and at the
  hand-off without one injected seam, so each round found a path that bypassed it or the test isolation. Fix: one injected
  identity check (the shell's process runner) used by all starts and by the hand-off (`DeliverySettings.IdentityGit`).
  Follow-up: hosted test runs still sign via LibGit2Sharp `GitIdentity.Resolve`, which reads the machine's global config
  (read-only, pre-existing DLV-084); point LibGit2Sharp's global search path at a temp folder for the test assemblies in a
  separate task.

- 2026-12-11 (M3-40): flaky Windows tests are fixed at their cause, never skipped. Time limits that race a process
  start or pool scheduling run on an injected `TimeProvider` (`EvalRunner`/`CheckEvaluator` command limit, ApprovalBroker
  `Clock`, default system time, so the product behaves as before); the wait after a kill stays on real time. The
  CheckEvaluator Windows script uses .NET calls only (no cmdlet, so no module autoload). `SystemProcessRunner` now waits
  up to 5 s for a killed tree before it returns (a real gap: callers could reuse or delete a folder still held). Not
  changed without evidence: the memory test's limits (stage markers added, so the next failure says whether PowerShell
  started) and CheckEvaluator's kill (`Process.Kill(entireProcessTree)` can miss a child spawned during the kill; the
  app's own runner uses a Job Object; the eval harness does not, noted as a follow-up). The AppExitEval board mismatch
  seen in ci/M3-38d was already fixed by M3-38's `Done()` (waits for the Board drawn after the second delivery).

- 2026-12-11 (M3-16): scope and overrun. The task's estimate (250) did not count the UI-test walk, the passes script or the
  keymap data and doc; the pass came to about 990 added lines, 380 of them in `src/` (the rest tests, CI and docs). Not stopped for a decision:
  the parts are the task's own acceptance (premium bar 4 and 5), each small, and the brief asked for all of them.
- 2026-12-11 (M3-16): "three-size" in the task line is read as the brief says, three Windows text sizes (100% in the normal
  run, 150% and 200% in passes), not window sizes, which every scene already covers at 1024, 1440 and 1880 px (premium bar
  6). Reduced-motion captures need motion on: screenshot mode turned motion off entirely, so no capture ever went through
  the reduced path; `--live-motion` keeps the solid backdrop and lets the views animate. CI exercises reduced motion by
  default (animations off on the runner); `motion-full` turns Windows' client-area animations on for one pass
  (`SPI_SETCLIENTAREAANIMATION`). If the runner does not honour a setting, the pass fails on the report check, never on
  a false capture; the step is non-blocking until the first run shows which settings the runner takes.
- 2026-12-11 (M3-16): S11 items not bound, for the owner: Ctrl+C on a focused command, path or SHA (selectable text and the
  drawn Copy buttons cover it), Ctrl+Tab (the only tab pair, Settings Commands, is a radio group moved with the arrows),
  access keys O (Open plan: one Open per In line row) and U (Move up: dropped by the Simple first frames). S11's "Deny" and
  "For this run" keep their letters on "Don't allow" and "For this try". The lane's spend details: no frame draws them
  open; placed under the spend figure as the M3-09 screenshot review asked, no flyout (no frame draws one there).
- 2026-12-11 (M3-16): disabled buttons use their own colours, not an opacity over the whole button: WCAG exempts disabled
  controls, but the owner asked (M3-14 follow-up d), and Fluent's own disabled look is a neutral fill with readable text.
  Two button templates (filled and subtle) so a disabled subtle button gains no fill.
- 2026-12-11 (M3-16, review round 1): the disabled brushes could not simply point at KmSurfaceBrush, KmBorderBrush and
  KmTextMutedBrush as suggested: in high contrast those are Window and WindowText, so a disabled button would look enabled.
  They are generated into Tokens.xaml's theme dictionaries instead (the tokens in dark and light, GrayText on Window in high
  contrast), the same-dictionary pattern every brush there uses. The access-key gate is one static question set by the
  window (`ViewModel.IsModalOpen`), consulted by each access-keyed element's AccessKeyInvoked (a test checks none is
  missing) and by Alt's display mode; an access-key scope toggled per dialog would have hidden the dialogs' own keys too.

- 2026-12-11 (M3-22a, TO CONFIRM with the owner): setup is per task (`setup`, `setup_inputs` in the task file), not per
  project. Principle 8 forbids a stack list, so the app does not detect setup from manifests: the planner writes it from
  the repository's own files (and chooses a locked install when a lock file exists), and the app validates it (one command
  per entry, the proof checks; inputs plain relative paths outside `.kodemancer/` and `.git/`).
- 2026-12-11 (M3-22a, TO CONFIRM): the "already prepared" key lives in memory only, so a resumed run prepares once more
  (harmless, idempotent installs). A setup failure is a block (Environmental), never a test cycle or a rewrite. Files the
  setup writes before the proof are committed by the app (`chore(<spec>): <task> - files the setup wrote`), respecting
  `.gitignore`, the same rule as the session's leftovers commit: blocking instead would stop the owner's run at T01 (the
  first install writes the lock file). Risk: a dependency folder the project does not ignore would be committed; the brief
  asks the agent to keep it ignored, and the reviewer sees the commit.
- 2026-12-11 (M3-22a, TO CONFIRM): a missing setup program before the session is not a block: the session is told to call
  request_host_setup (the M3-11 flow). Before the proof it blocks. An unavailable final check after a setup failure is
  retried once, like any unavailable final check.
- 2026-12-11 (M3-22a, TO CONFIRM): `command_needed` stops on a question asked after any command denial in that session,
  even if the question is about something else; the reasoning is that the denial is the likely cause and no answer can
  lift it. The out-of-reach test is word-stem matching (English, Portuguese and Spanish stems, accent-folded), backed by
  the executor prompt telling the agent never to offer such options. Text matching can miss wording; it never widens access.
- 2026-12-11 (M3-22a, TO CONFIRM): the Autonomous brief says other commands "may be denied", not "are denied": the
  policy's own allowed list and Full auto still run commands that are not setup or proof lines.
- 2026-12-11 (M3-22a, review F-01): fix tasks (M3-33) carry `setup`/`setup_inputs` too. `write_fix` takes them as optional
  fields; when the fix planner gives none, the app writes the feature's own (the distinct union of its tasks', as the final
  check runs it) into the rendered task file, so approving the fix approves them under the same hash. The plan check judges
  them like any task's; fixes are always approved by the person, so there is no self-approval rule to extend. The fix pane
  shows them after the proof. A worktree status that cannot be read after the setup now blocks instead of passing silently.
- 2026-12-11 (M3-22a, conservative, left denied): `if` with `-not`, `-and` or any expression condition, nested statements,
  natives or writers inside; comma lists of anything but bare names, on natives or on path parameters; `Out-String`/
  `Format-*` were already reads. These stay unknown fragments or asks. Setup plan errors reuse the `proof_*` codes and
  sentences ("setup" in the detail) rather than new codes.
- 2026-12-11 (M3-22b): the runner's facts do not go through `IDeliveryEvents` (its contract is codes only, for the Board)
  but through a separate `ITaskLog` seam that may carry redacted text. Most entries come from a diff of the durable state
  at the save (like the Board events), so no file writes are spread through the runner; only what lives in memory (proof
  and setup lines with their output, a skipped setup) is written from a partial. One file per task per run, shared by the
  runner and the sessions, instead of one file per session: a person opening the folder reads one story in order. A
  later process (an unblock, the next run) starts its own file in the same folder.
- 2026-12-11 (M3-22b, TO CONFIRM): bounds are 40 lines / 8 KB per output tail, 300 chars per argument summary, 8 MiB per
  file plus 256 KiB kept for the stop lines after the `log_truncated` marker; no rotation and no deletion of old logs (the
  folder grows by one file per task per run). Denial reason codes are coarse on purpose (`policy_denied`,
  `approval_denied`, `dangerous_command`); the gate's own reasons stay free text with their rulebook ids, kept beside the
  code. Finer per-rule codes would need every gate reason coded (a larger change, not done here).
- 2026-12-12 (executor, M3-22k forks, TO CONFIRM WITH THE OWNER): (a) a spec binds the skill bytes approved for it: its
  sessions read the spec's own copy (`specs/<spec>/skills/`, committed with the plan), so a later plan improving the project
  skill never changes a feature already approved; the project folder is the shared library the next planner reads. (b) A role
  per skill in the front matter (the task's single `skills:` list is routed by role), so a skill file says whose it is on its
  own. (c) A plan that improves a project skill edited after the plan was written is refused (`skill_changed_on_disk`, plan
  again); a reused project skill written or changed outside a plan is a warning, and approving the plan approves its current
  text (recorded in `state/project.skills.json`, local: a clone without it shows every project skill as not approved here).
  (d) A re-approval binds the spec's copies as they are and never touches the project folder (an edited spec copy is not
  promoted). (e) Specs approved before M3-22k have no skill hashes: their spec-local skills keep working unchecked, as builder
  skills; a state rebuilt from Git takes the hashes from the plan commit's skill files, none for an older plan commit. (f) The
  final check gets the feature's reviewer skills (distinct, at most 4 in the facts); fix tasks (final-fix and planned fixes)
  get all the feature's skills, each session its role's. (g) The plan pane does not show a changed SKILL.md's text: it says
  "improved" beside the name; showing the text would need a design (no new screen in this task). (h) Autonomous does not
  approve alone a plan that reuses a skill changed outside a plan (`skill_edited_outside_plan` is a wait reason, like a proof
  not allowed), nor one that improves a project skill written or changed outside a plan (review F-01: the same warning, so the
  person's text is never replaced without them; the pane says "improved, changed outside a plan"); a plan that adds a skill,
  or improves one still as approved, self-approves as before. A reused project skill over 2 KiB is a `skill_too_large`
  warning (its sessions get it cut). (i) The final check leaves out a reviewer skill
  that is not the approved text and says so in a warning (the feature is not parked there). (j) A re-approval of a plan
  written before M3-22k that names a skill with no file leaves it out, as before, instead of refusing. (k) Not ported from
  RPL-055: the preserved user-notes section, and a recorded reason for an overwrite (the approval of the plan that shows
  "improved" stands for it); RPL-056 lessons are not part of this task.

- 2026-12-12 (M3-22h): the ending is derived in Core from the durable state (`StateEvents`, like the Board's other events), so
  a run's last write raises it once; the CLI raises it too (no listener). A hand-off made by Check again (Hosting, outside the
  hosted run's event seam) raises no ending in the app: no banner or notification for it (TO CONFIRM).
- 2026-12-12 (M3-22h): "Running for m:ss" counts from the `FinalCheckStarted` event only; after a reopen (no event seen) the
  panel shows no clock rather than a guess. "Took m:ss" needs the start saved with the verdict (`StartedAt`); a verdict saved
  before M3-22h has none and shows no time.
- 2026-12-12 (M3-22h, review): the Met panel ("Adding it to your project") shows only while a run holds the feature; a project
  reopened between the verdict and the hand-off shows the caption link instead. "every goal is met" (banner, notification)
  needs a final check that passed; otherwise the plain "added to your project".
- 2026-12-12 (M3-22h, review F-01): on the Board a gap or a hold is said by the lane's panel, so no banner there; the banner
  is kept back and shows on the next page the person opens.
- 2026-12-12 (M3-22h, review F-04, orchestrator; TO CONFIRM WITH THE OWNER): WaitsForYou gets a Windows notification too (one
  per ending when the window is not in front), with the banner's approved words: title "Feature finished", body "<feature> is
  finished and waits for you.", button "Open the delivery".
- 2026-12-12 (M3-22h, review F-02): a notification's click acts only for the project whose run sent it: the view model keeps
  the arguments it sent for the open project (cleared when another project opens); any other click only brings the window
  forward. No project key is put in the argument.
- 2026-12-12 (M3-22h, review F-03): during the 600 ms delivered hold the Board keeps the delivered feature's last lane and
  panel ("Feature delivered") whatever the reads say, and shows the state again once the report opened, the banner took over
  or the hold was cancelled (another project, a newer ending).
- 2026-12-12 (M3-22h, TO CONFIRM): dismissing a banner holds for the app's session (per feature and ending, in memory), not
  across restarts. The held reason counts goals ("two goals are still not met"); NOTES draws only the one-goal case.
- 2026-12-12 (M3-22h, TO CONFIRM): a gap keeps the panel over the six columns and the fix card stacks under it in Building
  (no frame for the stacking). When the report opens by itself, focus goes to its
  primary ("Back to the board"), as on any page entry; NOTES asks for the title, which is a heading and takes no focus.
- 2026-12-12 (M3-22h): a notification clicked after the app closed starts it on the Start screen (the notification's page
  needs the project the closed window had); the app unregisters its notifications when it closes.
- 2026-12-12 (M3-22i, TO CONFIRM WITH THE OWNER): the final check's confirmation is stack-agnostic (BLUEPRINT 8 and 9): a
  command counts only if the check ran it and it passed, or a guide shows it as code (the source file the planner named and
  the root Markdown files, read as text). No manifest, script table or Makefile is parsed, so a real command that only a
  manifest declares is dropped rather than trusted.
- 2026-12-12 (M3-22i, TO CONFIRM WITH THE OWNER): "corrects or drops": a step is corrected only when the named section has
  exactly one code line with the same action that no other step uses (the program and its first word, `run` folded in front
  of a script: `npm start` and `npm run start` match, `npm start` and `npm install` do not; review F-02); otherwise it is
  dropped. A run left without any step shows no "Try it"; a library needs its file and symbol or its proof.
- 2026-12-12 (M3-22i, review F-01): only the project's own files confirm: `source.file` must be a guide (`.md`, `.markdown`,
  `.txt`) outside `.kodemancer/`, and `where.path` must be outside `.kodemancer/` (coded `try_it_app_folder`,
  `try_it_not_a_guide`), so the plan's own spec, tasks and skills never confirm the planner's commands. The check skips that
  folder too. Guides also count indented code blocks; a doc's prompt (`$ `, `PS C:\app> `) and a trailing ` # comment` are
  not part of a command. Setup commands count as ran only when the final check's setup actually ran (review F-03).
- 2026-12-12 (M3-22i, TO CONFIRM WITH THE OWNER): the report shows "Try it" only for a passed final check whose work is on the
  branch, and only what the check confirmed; never the planner's unconfirmed text (no section for older plans either).
- 2026-12-12 (M3-22i): `try_it` is required by `write_plan` only; a spec without the section still parses, so plans approved
  before M3-22i keep working. A spec that writes its own "How to try it" is refused (the app writes it from `try_it`).
- 2026-12-12 (M3-22i, TO CONFIRM WITH THE OWNER): the address of "What to look at" is kept only if a guide's text contains it
  (an address is not something the check can run).
- 2026-12-12 (M3-22i, TO CONFIRM WITH THE OWNER): words: a step whose command the final check ran says "The same tests
  Kodemancer ran, all passing." (the frame's "6 groups" is a count the app does not have); Copy's names are generic ("Copy the
  address", not "the shop's address", since the app has no name for the product).

- 2026-12-12 (M3-22j): who is working comes from a per-session start event and a step event before each tool call, both codes
  only; the Board keeps the steps in memory (none on disk) and never guesses a step without an event.
- 2026-12-12 (M3-22j, TO CONFIRM WITH THE OWNER): the steps are generic plain words per kind of tool call ("Reading the code",
  "Changing the code", "Running the checkout test"), not the mockup's task-specific sentences ("Changed the checkout so the
  stock goes down"): those would need the model's own text or the call's arguments, which the Board never shows.
- 2026-12-12 (M3-22j, TO CONFIRM WITH THE OWNER): with no step event seen (after a reopen, or a run the command line holds) the
  block says "Working on the code", and the flyout has no "for N s" and no earlier steps; the reviewer then shows no model.
  Review F-01: Testing too says "Working on the code" until the proof's first line starts (Proving begins with the setup
  before the proof, which may reinstall packages); "Running the checkout test" only after its event.
- 2026-12-12 (M3-22j, TO CONFIRM WITH THE OWNER): the reviewer's skills show as Extra know-how (M3-22k gives reviewers skills;
  NOTES section 5 assumed none), and skill names show as written in the project.
- 2026-12-12 (M3-22j, TO CONFIRM WITH THE OWNER): Testing's Who row reads "Kodemancer itself · runs the task's proof on the work,
  with no AI"; its start time is the app's clock when the first proof line starts (the event carries no time).
- 2026-12-12 (M3-22j, TO CONFIRM WITH THE OWNER): the Try row's "started" is the try's start (the builder's), also while the
  reviewer or Testing works on it; an unpriced model's spend shows the recorded $0 with "this model has no price list, so its
  spend shows as $0" (M3-27), never an estimate.
- 2026-12-12 (M3-22j, TO CONFIRM WITH THE OWNER): Narrator reads the flyout's rows joined with " · " (as the other panels'
  rows); the live box is not announced on its own (LiveSetting off).

- 2026-12-12 (M3-22j): the frame shows two live blocks at once (task 4 building, task 3 reviewing); the runner works on one task
  at a time, so the Board shows one block, on the running task. Not done here: under 110 px (the "role only" form) never
  happens while the lane keeps its columns at least 120 px wide (M3-22f), and the Board's live sessions are forgotten only when
  the feature changes or a task is integrated. Review N3: a session of another try than the card's is never shown, so a CLI
  run that resumes with a new try shows only the state's facts; a CLI run resuming the same try in the same phase would still
  show the last hosted step.
## Surprises

- 2026-12-11 (M3-12 Windows CI, product bug): the random-kill eval (`ExitEvalKillTests`, seed 20261210) left
  `kodemancer-task/EXIT5/T3` after a run that ended 0, with the warning `not_a_repository` on T3's worktree. A kill in
  the middle of `TaskWorktrees.Remove`'s prune (NTFS deletes `commondir` before `gitdir`/`HEAD`) leaves a half-pruned
  admin dir; every later run plans the cleanup, fails at the dirt check or the prune, logs a warning and completes,
  so the branch, admin dir and folder stay for good. Cleanup failures are warnings only (`IntegrationService.Finish`,
  `ReconcileStep.Apply`). Fixed by M3-29.
- 2026-12-10 (M3-15, Windows CI): three failures Linux could not show. (1) The scene services' host follows the real OS,
  so on Windows it read the config from APPDATA while the test wrote it under HOME; the test now gives both. (2) The
  bundled catalog lists Ollama's models, so "On this PC" never asks for a test model; the scenes typed into a box that
  is not there. (3) The Models page crashed the app (0xc000027b in Microsoft.UI.Xaml.dll) once its rows were realized:
  the app's only editable ComboBox, with a two-way Text inside an ItemsRepeater row. It is now an AutoSuggestBox saved on
  Enter, a pick or leaving it, and rows ignore a null pushed back by a picker. The scenes now print crash.txt when the
  window dies before the capture.

- 2026-12-10 (M3-01): the CI research entry held on build (plain `dotnet build`, Windows App SDK 2.x) and on the
  1024 x 768 desktop, but the desktop can be raised to 1920 x 1080 per job with `ChangeDisplaySettings`, and
  synthetic keyboard and mouse input work in the hosted runner's session. Deviations kept in the spike: the UI test
  runs through a direct `dotnet test` with a per-run `TEMP` (`scripts/test.sh` gains its solution argument in
  M3-05), and the spike is its own `app.yml` workflow, not yet the `app` job of `ci.yml`.
- 2026-12-10 (M3-01): a UI-test app started as a child of the test host inherits its stdout/stderr pipes; when it
  survived a failed test, `dotnet test` printed "Test Run Failed" and then waited 43 minutes. The `Process` handed
  to FlaUI's `Application.Attach` also threw "No process is associated with this object" in the cleanup. Rule for
  M3 UI tests: shell-execute the app, keep our own `Process`, find the window by process id and title, kill the
  process tree in `finally`, and give the CI step a timeout.
- 2026-12-10 (M3-01): the runner has system animations off. Composition animations still run at full length, but
  XAML connected animations finish in about 45 ms; CI motion evidence comes from Composition timings and settled
  captures, not from watching XAML transitions.
- 2026-12-10 (M3-01): `RenderTargetBitmap` of a 1440 x 900 element returned 1416 x 900 (cause not found), and its
  size arguments scale rather than crop; window capture is the reference path instead.
- 2026-12-10 (M3-01): with `RequestedTheme="Dark"` only on a child (the stage), the backdrop came out light
  (#E8E8E8) under a dark pane. Run 3 measured why the root was light: the runner is in the light theme
  (`AppsUseLightTheme` 1, system background #FFFFFF) and the root's `ActualTheme` was Light. The window was active
  and foreground at capture, so inactivity does not explain the colour; whether #E8E8E8 is rendered Mica or a
  fallback is still not determined on CI.
- 2026-12-10 (M3-01): Windows clamps a window to about the desktop size: a 2576 px resize on the 1920 px desktop
  gave 1940 px, and the runner offers no display mode wider than 1920 px, so the Premium bar's 2560 px width is not
  reachable on CI by resizing alone.
- 2026-12-10 (M3-01b): the prompt cannot be filled reliably on stock Windows PowerShell 5.1 with PSReadLine
  2.0.0. (1) `PowerShell.OnIdle` is never raised while PSReadLine waits for a key: run 2, 14 of 14 launches, the
  subscriber was registered and its action never ran, while a timer object event ran inside
  `PSConsoleHostReadLine` and `GetBufferState` worked there. (2) An object event raised before ReadLine starts
  appears to stop event handling for the session: run 3, with a 200 ms timer armed at bootstrap end, 11 of 14
  launches never ran any event action (not even the separate 4 s probe timer that fired 14 of 14 times in run 2);
  the 3 launches whose first tick landed inside ReadLine inserted the exact text. Inferred from the pattern, not
  from PSReadLine's source. (3) After event processing PSReadLine 2.0.0 redraws the line when the cursor row has
  moved (it assumes the event printed output); the insert moved the cursor down the wrapped text, so the screen
  showed the text twice while the buffer held it once. (4) Run 4 started the timers from a one-shot wrapper of
  `PSConsoleHostReadLine` and put the cursor back at the buffer start: 12 of 14 buffers were right, but 2
  launches hung after "readline starting" with no tick, and the screen check found the text 0 times (that check
  read only up to the cursor row, which was then the prompt row, so it is weak evidence; the hangs alone fail the
  bar). Nothing ran in any launch. Conclusion: a workaround stack on undocumented PSReadLine 2.0.0 behaviour, not
  a product mechanism; the owner chose the Copy button. Console-input injection was never tried: a newline there
  is an Enter.
- 2026-12-10 (M3-01b, risk for M3-11, not yet tested): with the Copy flow the user pastes. In the classic console,
  Ctrl+V is PSReadLine's paste into the buffer, but a right-click paste sends keystrokes, so a newline is an Enter
  and a multi-line command would run line by line before the user reviews it; Windows Terminal (the Windows 11
  default) warns before a multi-line paste but then also sends the lines as input. The guidance says Ctrl+V; the
  owner hand check (step 4) records the real behaviour, and M3-11/M3-00b decide how several commands are copied.
- 2026-12-10 (M3-05): the Windows build failed twice with `BoardView.xaml(93,127): WMC0610`, an XBF syntax error
  `0xc00cee23` (XmlLite `WC_E_GREATERTHAN`, "expected '>'"). The first guess, a whitespace-only `<Run Text=" " />`,
  was removed and the error came back unchanged. By then line 93 of the source was shorter than 127 columns, so the
  position points into the intermediate XAML that the x:Bind pass writes under `obj/`. On a WMC0610 failure,
  `app.yml` now prints that file around the reported line. Run c showed the real cause, a compiler bug. A start tag
  can open at the end of a line after another element (`... /><Run`) and carry on to the next line. The compiler
  then inserts that tag's `x:ConnectionId` inside the previous element's `/>`, which gives
  `<Run ... / x:ConnectionId='31'><Run`. Rule: never split a start tag across lines when another element comes
  before it on the line. The Runs of a TextBlock go on one line, because whitespace between Runs on separate lines
  would change the text. `AppXamlTests` guards against such split tags and against whitespace-only attributes. The
  inline texts stay as named Runs set from code-behind, so that no further CI runs are spent: constants once,
  `ProjectName` and `Failure.Path` on PropertyChanged. x:Bind on a Run was never the cause.
- 2026-12-10 (M3-05): with the content extended into the title bar, `AppWindow.ResizeClient` still subtracts the
  caption. On CI, 900 was asked and the client area came out 931, always 31 px more. The app now measures
  `ClientSize` after `ResizeClient` and corrects the outer size by the difference. It does this again on the first
  activation, because the frame can change when the window is first shown.
- 2026-12-10 (M3-07, not yet tested): `ReconcileStep.Lock` leaves the locks in place on purpose when clearing a dead
  run's Git locks fails, counting on the process exiting (the locks are then stale for the next run). It has already set
  `runLock.Companion = projectLock` before that failing return, so both the spec lock and `project.runlock` leak
  (`RunLock` has no finalizer). In the app the process does not exit: until the app restarts, every spec of the project
  is refused (`lock_held` or `another_feature_active`), from the app and from the CLI, not only later runs of that spec.
  Rare (a takeover whose stale-lock clearing fails) and pre-existing Core behaviour, but the in-process host changes the
  assumption; a later task decides how to release both locks in-process (e.g. the failing path disposes the run lock,
  which releases its companion, or the session drops them on close).
- 2026-12-10 (M3-07): the session's tests ran on Linux only; they do real Git, worktree and file-handle work (the problem
  log is read with shared access, as Windows refuses a plain read of a file being written), so a `ci/M3-07` run is worth
  having before the merge.
- 2026-12-10 (M3-24 review round 1): the Autonomous rewrite fires on any Quality block, not only after the third
  rejection. That includes the same failure twice, stalled reviews, sessions that keep ending without a result, and an
  agent that keeps asking. Accepted: in every one of these cases the task is stuck in the sense of (3), and the
  rewrite is still once per run and leaves the original criteria in place.
- 2026-12-10 (M3-24 review round 2, F-07): no OS-level write confinement exists. The Job Object limits processes,
  memory and time (kill-on-close, process cap, memory cap); `PosixCommandRunner` has no caps; the folder boundary is
  a static check of the command text. Code the gate cannot read (a script file, interpreter logic) can write anywhere
  the user can. Follow-up pending owner decision (e.g. a restricted token or AppContainer, BLUEPRINT's later layer).
- 2026-12-10 (owner, M3-24 UI part A): no spending limit by default; optional per feature. The consent's
  `spend_limit_usd` may be null: a consent without a limit means no cap (the run's explicit cap, if any, still applies),
  not "stop at once"; a cap above the consent's limit is refused only when the consent has one; and
  `autonomy_needs_priced_model` applies only when a limit or an explicit cap is in force (without any cap an unpriced
  model may run Autonomous, its spend shown as unknown). The dialog's field is optional and validated only when typed.
- 2026-12-10 (M3-24 UI part A review, N-3): the consent file alone now switches the app's runs to Autonomous, and a
  script the command gate cannot read (a script file, interpreter logic) could write `.kodemancer/state/project.autonomy.json`.
  Accepted residual risk until M3-26 confines writes; M3-26 should make `.kodemancer/state` read-only to commands.
- 2026-12-10 (follow-up, Windows CI timing): several time-limited tests time out on the shared Windows
  runner under load: `FrontMatterTests.Parse_AliasBombAsKey_IsInvalidYamlPromptly` (twice),
  `ApprovalBrokerTests.RequestAsync_NoTimeoutByDefault_WaitsForTheHuman_PracticeQ3`, a Regex timeout in
  `ShellGateCorpusTests`, `ShellGateShadowTests…LTP070`. Each passed on rerun; they are not tied to the tasks
  that saw them. To do before M3-18: make the limits CPU-independent (bounded work counts, or generous limits
  that still catch a hang) instead of wall-clock budgets.
- 2026-12-10 (M3-06 review, follow-ups):
  - (a) M3-05's live regions in `BoardView`, `StartView` and `CreateGitDialog` sit on StackPanels (no automation
    peer) and nothing raises `LiveRegionChanged`, so they never announce. Same fix as M3-06's F-02; a separate task.
  - (b) The Guided | Autonomous switch always shows Guided until M3-24 draws the real mode.
  - (c) The S7 damaged-state text shows the spec id ("012 can't be read"), against the plain-vocabulary rule. An
    owner vocabulary question for later.
  - (d) The implicit `Offset` animation slides a card on any offset change, so cards also slide on window resize or
    re-layout, not only on a column change. Owner hand check.
- 2026-12-10 (M3-24 UI part B review, follow-ups):
  - (a) A feature parked under a project-only consent shows a disabled "Raise the limit" with no reason. Add a short
    reason in M3-15 (the limit belongs to the project's yes).
  - (b) `AutonomyDisplay.RaiseFor` does not check the run cap against the spend: with own limit < run cap <= spent the
    flyout opens with no valid value. Add `ceiling > spent` and show the "set when opened" reason.
  - (c) The Board passes the launch `--spend-cap` to `QueueOrder.Answered`, the session passes `Settings(id).MaxUsd`.
    They agree today; feed both from one source when M3-07 hosts the session in the shell.
  - (d) `ShellStatus.BoardHeader` still holds "1 being built", "no feature yet" and "no active feature" outside
    `BoardText` (pre-existing).
- 2026-12-10 (M3-14 review, follow-ups):
  - (a) No Copy button for the interim `kodemancer deliver` command (no clipboard seam in Conversation); the command
    assumes `kodemancer` is on PATH, so M3-17's `docs/TESTING-WINDOWS.md` must say how to put it there.
  - (b) `CanAct` also disables "Open the folder" in the Unreadable state while another call runs; opening a folder
    never needs to wait.
  - (c) A request that slipped past the busy check lives only in memory until Continue planning is pressed.
  - (d) The disabled "Send answers" primary has low text contrast (M3-16 accessibility pass).
  - (e) `ConversationView.xaml` (~680 lines) could split the plan pane into its own control.
- 2026-12-11 (M3-15 review, follow-ups):
  - (a) The Board reads a damaged project settings file as "no limit" while a run is refused with
    `settings_unreadable` (review note 2); the lane needs a damaged-state line.
  - (b) `ProjectPolicy.FileFor` still hashes paths that differ only by separator style, 8.3 or symlink names
    differently; normalise with `Path.GetFullPath` and one separator. Release notes: "always" decisions saved
    before the trailing-separator fix are not read any more (fail-safe: the AI asks again).
  - (c) The tier model box saves on `LostFocus`; check on Windows that a mouse pick of a suggestion does not first
    save the half-typed text.
  - (d) `ConnectionTestLog` uses one process-wide lock; two app windows on the same file can still lose a result.

- 2026-12-11 (M3-28): two races found only by running the whole Presentation project several times. (1) The run's view
  read the session's live status when an event was drawn, so a fast run could skip "Building" (Starting went straight to
  nothing). The view now follows the statuses in the order the UI thread receives them (by version). (2) A test that waited
  for a task completed through a posted action could miss it: the task finishes just after the drain, and nothing more is
  posted. `QueuedDispatcher.DrainUntil(Task)` waits for the task or the next post. The new test classes dispose
  asynchronously instead of blocking a thread on the run's end.

- 2026-12-11 (M3-18): an answered Needs-you panel could stay under the lane for good. Its outcome lingers 1.5 s, then one timer
  rebuilds the list; if that rebuild still found the outcome lingering by the clock, nothing re-armed it, and with nothing
  else posted (the run stopped at a host setup) the next item never showed. Seen once in the eval (the answered command panel
  stayed while the host setup waited); the likely cause is a system timer counting whole milliseconds and firing a hair early,
  not measured. Fixed narrowly: each rebuild re-arms the timer for what is left of any linger
  (`NeedsYouViewModel.LingerAgain`); `Answer_LingerTimerFiresEarly_TheLaneStillMovesOnToTheNextItem` fires the timer 1 ms early.

## Outcomes

(filled at the end of the milestone)
