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

## Slice frames (M3-00a, pending owner approval)

These frames are in the same artifact, under the title "Slice mockups (M3-00a)". The owner has not approved
them yet, and each one has a note on the canvas with its open questions.

| PNG | Size | Source frame (artifact file) |
| --- | --- | --- |
| `slice/1-first-run.png` | 1440 x 900 | S1 · First run, no project (`project/SliceFirstRun.dc.html`) |
| `slice/2-open-project-picker.png` | 1440 x 900 | S2 · Open project: recent projects, folder picker (`project/SliceOpenProject.dc.html`) |
| `slice/3-open-project-not-git.png` | 1440 x 900 | S3 · Open project: not a Git repository (`project/SliceNotGit.dc.html`) |
| `slice/4-board-new-project-dark.png` | 1440 x 900 | S4 · Board: folder without `.kodemancer`, no feature (`project/SliceBoardNewProject.dc.html`) |
| `slice/5-board-loading.png` | 1440 x 900 | S5 · Board and shell loading (`project/SliceBoardLoading.dc.html`) |
| `slice/6-board-no-feature-light.png` | 1440 x 900 | S6 · Board: no active feature, light (`project/SliceBoardNoFeatureLight.dc.html`) |
| `slice/7-board-error-invalid-state.png` | 1440 x 900 | S7 · Board error: state file damaged (`project/SliceBoardError.dc.html`) |
| `slice/8-task-cards.png` | 1440 x 1000 | S8 · Task cards in every column and badge (`project/SliceTaskCards.dc.html`) |
| `slice/9-compact-minimum.png` | 1024 x 640 | S9 · Minimum window and compact layout, at real size (`project/SliceCompact.dc.html`) |
| `slice/10-motion-storyboard.png` | 1440 x 900 | S10 · Shell and Board motion storyboard (`project/SliceMotion.dc.html`) |
| `slice/11-keymap.png` | 1440 x 900 | S11 · Keymap (`project/SliceKeymap.dc.html`) |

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
- The app icon and the Kodemancer marks are the files in `docs/brand/identity/`, the same bytes the artifact
  uploaded. The TM Dev Lab lockup in frame 4 is the repo's `logo/lockup-tmdevlab-dark.svg`. The artifact
  holds a sanitised copy of that file that looks the same.
