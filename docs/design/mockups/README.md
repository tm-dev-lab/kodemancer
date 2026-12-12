# Mockup reference images

These PNGs are the reference images for screenshot review (M3 plan, premium bar item 9). For each screen
task, the Windows CI captures are placed next to the matching PNG here, and the reviewer judges the pair.

Source: the Design artifact "Kodemancer v1 app mockups",
https://claude.ai/artifact/G8PbADUo3hgJDmhy8Hpk5o. Each PNG is the frame's own HTML from that artifact,
rendered locally with Playwright and Chromium at deviceScaleFactor 1.

## Approved frames (owner approved, 1440 x 900)

| PNG | Source frame (artifact file) |
| --- | --- |
| `1-conversation-plan.png` | 1 · Conversation and plan (`project/Main.dc.html`) |
| `2-board-dark.png` | 2 · Board (`project/Board.dc.html`) |
| `3-review.png` | 3 · Review: diff and proof (`project/Review.dc.html`) |
| `4-settings.png` | 4 · Settings (`project/Settings.dc.html`) |
| `5-board-light-blocked.png` | 5 · Board, light theme (`project/BoardLight.dc.html`) |
| `6-host-setup.png` | 6 · Host setup request (`project/HostSetup.dc.html`) |
| `7-final-verification.png` | 7 · Final verification (`project/FinalCheck.dc.html`) |
| `8-delivery.png` | 8 · Delivery to main (`project/Handoff.dc.html`) |

Changes decided after approval. Each PNG still shows the frame as approved, so these points take precedence
over it:

- **Frame 6 (host setup):** the owner chose the Copy flow after M3-01b. The command stays visible in the app
  with a Copy button. "Open administrator terminal" opens Windows PowerShell 5.1 as administrator with
  guidance only; nothing is typed at the prompt. The frame's "command typed but not run" wording is
  superseded. The new frame comes with M3-00b and gates M3-11. Until then, `6-host-setup.png` is the
  reference for layout only.
- **Frame 2 (Board):** under owner answer Q1, "no answer in 10:00 means deny" is removed. An unanswered
  approval shows only how long it has waited (M3-10).
- **Every frame, estimates (owner, 2026-12-11; M3-35):** no estimate is ever shown, only what was spent. Void
  wherever a frame draws one: the plan's Estimate tile and "about $6 to $9" (frame 1), the queue rows' estimates
  and the cost-to-finish in the limit flyout (frame 2, slice frames), the intake offer's "About 1 minute",
  "About $0.60" and "never more than $2.00" and the large project's part costs (gap2/Intake, IntakeEdges), and
  "Usually under 5 seconds" (Delivery). The intake has no limit of its own; a large project is one over 5,000
  files.
- **Supervised mode (owner, 2026-12-11; M3-37):** Supervised left v1; only Guided and Autonomous remain, and a project
  set to Supervised runs Guided. Void, the PNGs kept for history: frame 3's Supervised bar ("Accept and deliver",
  "Retry with a note") and its note box (gap1/BlockedRetry's note as drawn on Review), frame 7's "Only in Supervised
  mode" inset with the fix-task choices, the Supervised row under Settings › Advanced (gap2 AI services and Settings
  frames, `main/Settings.png`), the Supervised option of the old mode select (frame 2), and the "Accept anyway" choice of
  gap1/Escalations' weakened-test panel (M3-36). The main/NOTES.md items about redrawing Supervised screens in Advanced
  are void too.

## Slice frames (M3-00a)

These frames are in the same artifact, under the title "Slice mockups (M3-00a)". Each one has a note on the
canvas.

- **Approved by the owner on 2026-12-10:** every slice frame except S3 and S3b. The approval includes the
  proposals drawn in them: the keymap, the motion values, a 1024 x 640 minimum with an icon rail below
  1280 px, the "Needs you" card in the navigation (not a navigation item), and the info badge for Changes
  requested. A folder without `.kodemancer` opens directly, with no confirmation.
- **Pending owner approval:** S3 and S3b. They were redrawn after the owner decided, on 2026-12-10, that the
  app offers to create the Git repository: `git init` and an empty "Initial commit", after a confirmation.
  If Git has no user name or email, the app shows a coded error with a Copy button per command, and it never
  sets them itself.

| PNG | Size | Source frame (artifact file) | Status |
| --- | --- | --- | --- |
| `slice/1-first-run.png` | 1440 x 900 | S1 · First run, no project (`project/SliceFirstRun.dc.html`) | Approved |
| `slice/2-open-project-picker.png` | 1440 x 900 | S2 · Open project: recent projects, folder picker (`project/SliceOpenProject.dc.html`) | Approved |
| `slice/3-open-project-not-git.png` | 1440 x 900 | S3 · Open project: not a Git repository, with Create Git repository here… (`project/SliceNotGit.dc.html`) | Pending |
| `slice/3b-create-git-confirm.png` | 1440 x 900 | S3b · Create a Git repository: confirmation, plus an inset for a missing Git identity (`project/SliceCreateGit.dc.html`) | Pending |
| `slice/4-board-new-project-dark.png` | 1440 x 900 | S4 · Board: folder without `.kodemancer`, no feature (`project/SliceBoardNewProject.dc.html`) | Approved |
| `slice/5-board-loading.png` | 1440 x 900 | S5 · Board and shell loading (`project/SliceBoardLoading.dc.html`) | Approved |
| `slice/6-board-no-feature-light.png` | 1440 x 900 | S6 · Board: no active feature, light (`project/SliceBoardNoFeatureLight.dc.html`) | Approved |
| `slice/7-board-error-invalid-state.png` | 1440 x 900 | S7 · Board error: state file damaged (`project/SliceBoardError.dc.html`) | Approved |
| `slice/8-task-cards.png` | 1440 x 1000 | S8 · Task cards in every column and badge (`project/SliceTaskCards.dc.html`) | Approved |
| `slice/9-compact-minimum.png` | 1024 x 640 | S9 · Minimum window and compact layout, at real size (`project/SliceCompact.dc.html`) | Approved |
| `slice/10-motion-storyboard.png` | 1440 x 900 | S10 · Shell and Board motion storyboard (`project/SliceMotion.dc.html`) | Approved |
| `slice/11-keymap.png` | 1440 x 900 | S11 · Keymap (`project/SliceKeymap.dc.html`) | Approved |

S10 still shows "OPEN" badges on the values it proposed. The owner approved those values, so the badges no
longer mean the values are open.

S8, S10 and S11 are spec sheets, not app screens. Screenshots are not compared against them.

## How the PNGs were rendered, and the limits

- Fonts: Inter, JetBrains Mono and Space Grotesk come from Google Fonts, the same families the artifact
  loads. Segoe UI Variable is not on the Linux render machine, so the chrome text falls back to Inter. This is
  also what the artifact shows in any browser outside Windows. On Windows 11, the app and the artifact use
  Segoe UI Variable, so text widths and letter shapes differ slightly from these PNGs. Compare layout,
  spacing, colour and words, not glyph shapes.
- Mica is not drawn. Window backgrounds use the solid `background` token, which is also what the
  screenshot mode of the app draws (M3-01).
- The PNGs come from each frame's static HTML, rendered by a small local shim, not by the canvas's own
  runtime. All frames are static markup, with no bindings or scripts. In the real viewer, S1 and S5 were
  checked and look the same.
- S3b's inset (the missing Git identity) is a second state, drawn beside the dialog inside a dashed box,
  as frames 3 and 7 draw their Supervised variants (void since M3-37). It is not part of the dialog's screenshot.
- The app icon and the Kodemancer marks are the files in `docs/brand/identity/`, the same bytes the artifact
  uploaded. The TM Dev Lab lockup in frame 4 is the repo's `logo/lockup-tmdevlab-dark.svg`. The artifact
  holds a sanitised copy of that file that looks the same.

## Simple first frames (M3-00b, owner approved 2026-12-10)

Drawn under BLUEPRINT principle 10 (plain words, one primary action, technical detail behind "Show details").
Each folder holds the PNGs (1440 x 900, Playwright and Chromium at deviceScaleFactor 1), the HTML in `src/`
and the designer's `NOTES.md`; the owner approved them with the recommended proposals. Owner answers and
corrections are in the M3 plan's Decision Log (2026-12-10, "Simple first frames").

- `main/`: frames 1-8 redrawn (Main, Board, Review, Settings, BoardLight, FinalCheck, Handoff). They take
  precedence over the approved `1-` to `8-` PNGs above, which stay for history. Frame 6 is `gap1/HostSetupCopy.png`.
  Review: the owner chose the summary first with the diff one click away; `main/Review.png` still shows the
  diff open and is corrected when M3-12 starts.
- `gap1/`: Needs you, composite approval, escalations, stuck task (retry with a note, change the task), host
  setup with the Copy flow (no Copy all), close while running.
- `gap2/`: Autonomous consent (button only, no checkbox), final report, new feature and ideas, planner states,
  AI services (Settings) and their states, project intake, its result and edge states, empty/loading/error
  variants of frames 1, 3, 4, 6, 7 and 8.

## Held: plan the fix (owner decision 2026-12-11), approved by the owner on 2026-12-11

When the final check fails or cannot run, main does not move and the feature is on hold. These frames show
the plain-words reason and the next step. They are in the artifact under the title "Held: plan the fix (owner,
2026-12-11)", with a note under each frame. The PNGs are in `gap3/` and the canvas HTML is in `gap3/src/`
(1440 x 900, Playwright and Chromium at deviceScaleFactor 1). They follow the Simple-first frames
(`main/`, `gap1/`, `gap2/`) and the owner's direction of the same day:
- no estimates, only money already spent;
- no git command, terminal text or code anywhere, not even behind Show details;
- as few choices as possible.

| PNG | Frame | Status |
| --- | --- | --- |
| `gap3/HeldPlanFix-1-dark.png` | H1 · Delivery, on hold, one goal not met: Plan the fix (primary), Open the report | Approved |
| `gap3/HeldPlanFix-1-light.png` | H1 in the light theme | Approved |
| `gap3/HeldPlanFix-2-dark.png` | H2 · Final check, still not met: the same two actions | Approved |
| `gap3/HeldPlanFix-3-dark.png` | H3 · Conversation opened from Plan the fix: the context card, the AI's explanation, the proposed fix with Approve fix | Approved |
| `gap3/HeldPlanFix-4-dark.png` | H4 · Needs you: a feature on hold, with Plan the fix | Approved |
| `gap3/HeldPlanFix-5-dark.png` | H5 · Delivery, on hold, the check could not run: Check again (primary), no Plan the fix | Approved |

They supersede the manual command in the held Delivery panel. With the command gone, the "Run it in" row
that showed no folder goes too. They also correct the held title icon: an amber hold mark, not the green
success seal.

## Simplicity (owner, 2026-12-11), approved by the owner on 2026-12-11

Frames for M3-38 (name and email) and M3-39 (you and the AI changed the same file). They are in the artifact
under the title "Simplicity (owner, 2026-12-11)", with a note under each frame. The PNGs are in `gap3/` and the
canvas HTML is in `gap3/src/` (1440 x 900, Playwright and Chromium at deviceScaleFactor 1). The owner's rules
apply:
- no estimates;
- no Git or terminal text and no codes;
- plain words and the fewest choices, with one primary action per view.

| PNG | Frame | Status |
| --- | --- | --- |
| `gap3/GitName-1-dark.png` | G1 · Name and email form, shown once per computer before the first delivery that needs them | Awaiting owner approval |
| `gap3/GitName-1-light.png` | G1 in the light theme | Awaiting owner approval |
| `gap3/GitName-2-dark.png` | G2 · The email is not valid | Awaiting owner approval |
| `gap3/GitName-3-dark.png` | G3 · Saved: a short confirmation, and the delivery goes on | Awaiting owner approval |
| `gap3/SameFile-1-dark.png` | F1 · Same file changed: the question on Delivery (Join both, Keep mine, Keep the AI's) | Awaiting owner approval |
| `gap3/SameFile-1-light.png` | F1 in the light theme | Awaiting owner approval |
| `gap3/SameFile-2-dark.png` | F2 · See the differences, open: your change and the AI's change, side by side | Awaiting owner approval |
| `gap3/SameFile-3-dark.png` | F3 · Three files: one choice for all | Awaiting owner approval |
| `gap3/SameFile-4-dark.png` | F4 · Three files: a choice for each file, behind Show details | Awaiting owner approval |
| `gap3/SameFile-5-dark.png` | F5 · Joining both, then checking every goal again | Awaiting owner approval |
| `gap3/SameFile-6-dark.png` | F6 · Delivered, with "Your version of README.md is saved in a backup — Restore" | Awaiting owner approval |
| `gap3/SameFile-7-dark.png` | F7 · Autonomous: the feature waits in Needs you; the title bar says it is waiting for you | Awaiting owner approval |

## Gap frames, batch 4 (M3-22d, owner approved 2026-12-11)

Frames in `gap4/` (sources in `gap4/src/`, notes and new strings in `gap4/NOTES.md`): `BoardReadyCards` and `BoardReadyCardsLight`, `DecidedAlone`, `BoardStopped`, `StuckPanel`, `SetupInPlan`, `SidebarOverlay`.

## Gap frames, batch 5: how a feature ends (owner decisions 2026-12-12), approved; who is working, awaiting owner approval

Frames in `gap5/` (sources in `gap5/src/`, notes, strings and data needs in `gap5/NOTES.md`): the final check on the Board with
full Delivered cards (`BoardFinalCheck`, light, `BoardFinalCheckMet`), the Final report opening by itself (`DeliveredTransition`),
the ending banners and Windows notifications (`DeliveredBanner`, `DeliveredBannerSettingsLight`, `DeliveredBannerFailed`,
`DeliveredToasts`), "Try it" in the Final report (`FinalReportTryIt-a-run`, `-b-library`, `-c-nothing`) and "How to try it" in the
plan (`PlanTryIt`, `PlanTryItNothing`); approved as drawn. Added after: who is working on a live card and its flyout
(`BoardWhoIsWorking`, `BoardWhoIsWorkingFlyout`, `BoardWhoIsWorkingLight`, `WhoIsWorkingNarrow`), awaiting approval. Rendered at deviceScaleFactor 2; some frames are taller than 900 because the page scrolls.
