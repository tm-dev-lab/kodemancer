# Gap frames, batch 5: how a feature ends (owner decisions, 2026-12-12)

**Status: approved by the owner as drawn (2026-12-12).** The answers to the questions are recorded at the end ("Owner answers"). Section 5 (who is working) was added after that approval and was approved on its own (2026-12-12; answers 9 and 10 at the end).

These frames answer the owner's "delivery ending" decisions:

1. the final check is obvious and calm on the Board, and a delivered card is always the full card;
2. when the check ends, the Final report opens by itself on the Board, and other pages show a banner (plus a Windows notification when minimized);
3. the Final report gets a "Try it" section;
4. the plan proposes "How to try it", and it is approved with the plan.

The project is "Robot dog shop" and the feature is "Online shop for robot dog parts", with 6 tasks, run Autonomous with no spending limit, as in gap4. Variants (b) and (c) of the report, and the "nothing to run" plan, use two smaller features of the same project: "Shipping cost by zone" (a part with no screen) and "Split the checkout code into smaller parts" (an internal change).

**How they were made.** They reuse the gap4 kit (gap3 `kit.py`, `board.py`, gap4 `g4.py`), with the same tokens, components and title bar. The light frames use the BoardLight token map.

**Render scale.** Every PNG is rendered with Playwright and Chromium at deviceScaleFactor 2, as this brief asked: the CSS frame is 1440 wide and the PNG is 2880 wide. Earlier batches were rendered at 1. Compare a 2x PNG with a 1x Windows capture at half size.

**Taller frames.** Some pages scroll in the app (the Board's page and the report's ScrollViewer). Those frames are drawn taller so the whole state shows, as slice S8 (1440 x 1000) did. At 1440 x 900 the fold sits at CSS y = 900.

**Checks.** The renderer checks clipping, overflow, codes outside Show details, and the number of primaries. All 13 frames pass (and the 4 frames of section 5, apart from the title clamp at the narrow widths, which is on purpose). The storyboard's three iframes are clipped on purpose: they show the top 900 px of their frames. Clipping and overlap were also checked by eye.

| PNG | CSS size | Frame | Status |
| --- | --- | --- | --- |
| `BoardFinalCheck.png` | 1440 x 1100 | Every task delivered; the final check runs (proofs at 4 of 6) | Approved |
| `BoardFinalCheckLight.png` | 1440 x 1100 | The same, light theme | Approved |
| `BoardFinalCheckMet.png` | 1440 x 1100 | The check passed: "Every goal is met · Adding it to your project" | Approved |
| `DeliveredTransition.png` | 1440 x 900 sheet | Storyboard: the Board, then the Final report opens by itself, with the rules | Approved |
| `DeliveredBanner.png` | 1440 x 900 | Conversation (the next feature being planned) with the "Feature delivered" banner | Approved |
| `DeliveredBannerSettingsLight.png` | 1440 x 900 | Settings, light, with the same banner | Approved |
| `DeliveredBannerFailed.png` | 1440 x 900 | Conversation with the "Final check found a gap" banner (the fix runs by itself) | Approved |
| `DeliveredToasts.png` | 1440 x 900 sheet | The three Windows notifications and the three banners, with the rules | Approved |
| `FinalReportTryIt-a-run.png` | 1440 x 1260 | Final report, "Try it" for something to run (numbered steps, what to look at, where it came from) | Approved |
| `FinalReportTryIt-b-library.png` | 1440 x 1100 | Final report, "Try it" for a part to use in code | Approved |
| `FinalReportTryIt-c-nothing.png` | 1440 x 1000 | Final report, "Try it": nothing to run, with the proof command | Approved |
| `PlanTryIt.png` | 1440 x 960 | Proposed plan with "How to try it", approved with the plan | Approved |
| `PlanTryItNothing.png` | 1440 x 900 | Proposed plan: "Nothing to run", and why | Approved |
| `BoardWhoIsWorking.png` | 1440 x 900 | Board, dark: a Building card and a Reviewing card show who is working | Awaiting owner approval |
| `BoardWhoIsWorkingFlyout.png` | 1440 x 900 | The same, with the Building card's "Building now" flyout open | Awaiting owner approval |
| `BoardWhoIsWorkingLight.png` | 1440 x 900 | The same Board, light theme | Awaiting owner approval |
| `WhoIsWorkingNarrow.png` | 1440 x 900 sheet | The live block at 230, 150, 122 and 100 px, the reviewer, and the width rules | Awaiting owner approval |

---

## 1. BoardFinalCheck (dark, light) and BoardFinalCheckMet

**When:** every planned task is Delivered and the final check runs. Today this is `LaneDisplay.AtFinalCheck` true, the stage `FinalCheckStage.Rerunning`, and the lane's line "Working on the feature" with a small "See the final check" link.

### The lane
- **Header:** unchanged: "Active feature", the title, the mode switch, "Spent $1.86".
- **Running line:**
  - the bar at 100%, "6 of 6 delivered";
  - a spinner and "Final check running: the full proofs";
  - "Nothing needs you".
  - This replaces `BoardText.WorkingOnFeature` while `AtFinalCheck`.
  - The tail after the colon names the current step: "a clean copy", "the full proofs" or "each goal".
- **The final check panel** fills the six empty columns (Ideas to Reviewing) in the lane's grid. Delivered keeps its column on the right. The lane grows with its tallest column, as approved in gap4. Nothing else is empty space.
  - **Title** (h3, live polite): "All tasks delivered · Final check running".
  - **Lede:** "Kodemancer checks the whole feature once more on a clean copy, before it goes into your project. Nothing needs you; you can keep working."
  - **Top right:**
    - the link "See the final check" opens the Final check page (shipped `BoardText.SeeFinalCheck`, now with an arrow, moved here);
    - under it, "Running for 2:14": elapsed time, never an estimate.
  - **Left column, "What it is doing"**, an ordered list of three steps. Each has an icon (done ✓, running spinner, waiting ring), a title and one muted line:
    1. "Preparing a clean copy". Running: "Making a copy of the finished work, apart from your folder". Done: "Ready · the finished work, apart from your folder".
    2. "Running the full proofs". Line: "4 of 6 · the tests of every task, together". Under it, a two-column grid of the proofs by name ("The build check", "The catalog test", …), each with its own ✓, spinner or ring. Done: "6 of 6 passed".
    3. "Checking each goal". Waiting: "After the proofs · a second AI checks the 3 goals". Running: "A second AI is checking what you asked for" (shipped `FinishText.ReviewerChecks`). Done: "3 of 3 met".
  - **Right column, "What you asked for":** the goals as written in the plan.
    - Each goal has a ring and "Checked after the proofs".
    - When the verdict arrives, each goal becomes ✓ with "A second AI checked it on the finished work." or its evidence line.
  - **Footer:** an info icon and "Then it is added to your project and the final report opens."
  - **Accent:** a 2 px accent edge on top. After a pass, a success edge and the seal (Met frame).
- **Met state** (BoardFinalCheckMet):
  - title: "Every goal is met · Adding it to your project";
  - lede: "The final check passed. Kodemancer is putting the finished work into your project now.";
  - footer: "The final report opens in a moment.";
  - top right: "Took 3:41";
  - running line: "Every goal is met · adding it to your project".
  - If the delivery stops (a name and email are missing, or the same file changed), the existing gap3 paths take over. Nothing new is drawn for them.
- **When the check does not pass, or does not run** (no new frame; shipped paths, the panel only says so):
  - *A goal is not met (first time):* the fix task appears in Building as a full card, as today. The panel stays and turns info-toned (refresh icon): title "Final check found a gap · Kodemancer is fixing it by itself", goal rows show ✕ with the shipped "Not met: …" line. The link reads "See the final check". The footer reads "Then every goal is checked again." The running line is the shipped "Working on: Add the missing currency column".
  - *The fix is delivered:* seven Delivered cards (the fix is the seventh, full card), the panel goes back to "All tasks delivered · Final check running", from step 1.
  - *Still not met (held):* the lane ends as today (gap3/H1, H4). The panel's title is "Feature on hold · one goal is still not met", warning-toned, with the shipped "See the final check" link. It never says "delivered". Nothing opens by itself.
  - *Could not run (M3-36 tries once more):* the step that failed shows "Trying once more". If it fails again, the shipped "The final check could not run" (`FinishText.CheckNotRun`) becomes the title, warning-toned.
  - *No goals, so no final check (`NoFinalCheck`):* no panel. The lane goes straight to delivery, and the report opens by itself the same way.
- **Title bar chip:**
  - while running: the Autonomous mark, a spinner, then "Final check running $1.86";
  - Met: a green dot and "Adding to your project $1.86".
  - Pause stays: it pauses at a safe point as today.
  - Header sub: "Robot dog shop · final check running".
- **Not drawn, but covered by these words:**
  - Guided: the same, without the Autonomous mark.
  - A check that could not run and tries once more (M3-36): step 1 or 2 shows "Trying once more" in place of its line. No new frame.

### Delivered cards (owner decision: always full)
- Every Delivered card is the full card, with or without "Decided alone":
  - the number;
  - the try and its cost ("First try $0.21", "Second try $0.42");
  - the whole title, up to 3 lines;
  - "Proof: the build check";
  - the "Decided alone · N" row when there is one.
- **The delivered mark.** The number pill turns success-tinted with a small ✓ inside ("✓ 1"), so the try and the cost still fit one row at a column width of about 150 px. A separate ✓ icon did not fit beside "Second try $0.42".
- **Narrator name:** "Task 1, delivered".
- **Code change:** in `BoardDisplay.Card`, drop the `CardSize.Compact` return for a delivered card without a badge or decisions. Everything else in that card is already computed.

### Motion (MotionCatalog values, all already approved)
- **A step or a proof resolves:** `FinalCheckRowResolves` (Confirm, 240 ms cross-fade, 40 ms stagger). The goals resolve the same way when the verdict comes.
- **The panel appears** when the last card reaches Delivered: Appear (fade, 6 px rise, 180 ms decelerate), after the card's own Confirm.
- **Title, chip and running line:** cross-fade, 120 ms linear. No counting up of "4 of 6".
- **Spinner:** the WinUI ProgressRing. Under reduced motion it is replaced by a static ring with a dot. The step's line still says "in progress" in words.
- **Reduced motion:** every move becomes the 100 ms cross-fade. Nothing slides.

### Accessibility
- The panel is a `section` named "Final check".
- The steps are a list. Each item is named "<step>, done | in progress | waiting", and the proofs likewise.
- **What Narrator announces** (polite, via `LiveAnnouncer`):
  - the title change;
  - each step change, as "Running the full proofs";
  - not each proof, which would be too chatty.
- **Tab order:** cards (as today, S11 keys), then "See the final check". Nothing else in the panel takes focus. There is no primary in this view: nothing is asked.

### Data needed
| Part | Source today | New |
| --- | --- | --- |
| "All tasks delivered", stage running | `AtFinalCheck`, `FinalCheckStage.Rerunning` | — |
| Step 1 "Preparing a clean copy" | the scratch worktree (`FinalVerification`, `TaskWorktrees` scratch `final-verify`) | **an event** when the copy is ready (e.g. `FinalCopyReady`), so the step can resolve. Without it, step 1 resolves when the first proof starts. |
| Step 2 proofs, n of m, names | the rerun rows of the Final check page (`FinalCheckDisplay` rerun, `ProofRun`), proof names from gap4's `ProofName` / first proof line | — (one row per task's proof, with the same name as the card) |
| Step 3 and the goals | the review pass (`ReviewVerdictGiven`, null task id) and `FinalCriterion` per goal | Goals resolve when the verdict is saved, all at once. There is no per-goal progress today, and none is drawn ("a second AI checks the 3 goals"). |
| "Running for 2:14", "Took 3:41" | the run's start time of the final verification | a saved start time for the check (an event time is enough) |
| Chip word | `ShellStatus` | `ShellText.FinalCheckRunning`, `ShellText.AddingToProject` while `AtFinalCheck` |

---

## 2. DeliveredTransition, DeliveredBanner, DeliveredBannerSettingsLight, DeliveredBannerFailed, DeliveredToasts

### On the Board: the Final report opens by itself (DeliveredTransition)
- **Timeline:**
  1. **Goal 3 of 3:** the last goal ticks (Confirm, 240 ms). The panel title cross-fades to "Every goal is met · Adding it to your project".
  2. **Delivered:** the title cross-fades to "Feature delivered". Narrator hears it once: "Online shop for robot dog parts is delivered." The report announces itself when it opens: focus lands on its title, which Narrator reads. If the auto-open is held back, the banner is what announces it.
  3. **+600 ms:** the Final report page enters (page entrance, fade and 6 px rise, 180 ms decelerate). Focus goes to the report's title. "Back to the board" stays the one primary.
- **Reduced motion:** the 600 ms hold stays (it is reading time, not motion). The page then cross-fades in 100 ms with no rise.
- **When it opens by itself:** only when the Board is the page in front and the person is not in the middle of something:
  - no text box focused;
  - no flyout open (Decided alone, spend details);
  - no drag;
  - no key pressed in the last 2 seconds.
  Otherwise the Board shows the banner (below) and nothing steals focus. See question 1.
- **On a failure** nothing opens by itself. On the Board the panel says what happened (see "When the check does not pass") and links to the Final check page (main/FinalCheck) or the Delivery on hold (gap3/H1). Other pages show the gap or hold banner.

### Other pages: the banner
- **Where:** at the top of the page, above its header, full width of the content: Conversation, Settings, Review, Needs you.
  - It has a 3 px edge in its tone, like `PausedBanner`'s info edge, with the same radius and surface.
  - One line: the icon, **the title**, a dot, the feature and one fact, the action (secondary), then × "Dismiss".
- **Words:**
  - Delivered: **"Feature delivered"** · "Online shop for robot dog parts · every goal is met" · [Open the final report].
  - First failure (the fix runs by itself; shipped M3-13 path): **"Final check found a gap"** · "Online shop for robot dog parts · Kodemancer is fixing it by itself" · [See the final check]. The info tone uses the refresh icon, the same as "Kodemancer is fixing it by itself" on main/FinalCheck. The title is the shipped `FinishText.FinalCheckFoundGap`.
  - Second failure, held (gap3 H1/H4): **"Feature on hold"** · "Online shop for robot dog parts · one goal is still not met" · [Open the delivery]. The warning tone uses the hold icon. Delivery on hold keeps "Plan the fix" as its one primary. The item stays in Needs you as today.
  - None of them says "delivered" unless it was.
- **Actions:**
  - The action is never a primary: the page under the banner keeps its own primary (e.g. "Send answers").
  - Dismiss hides the banner for this feature, for good.
  - Opening the target also dismisses it.
  - Changing pages keeps it until it is dismissed or opened. Only the latest ending shows; a newer one replaces it.
- **Title chip** after delivery shows whatever is true now:
  - "Planning $0.01" while the next feature is planned;
  - "No active feature" when nothing runs;
  - "Building $1.94" while the gap's fix runs.
- **Motion:**
  - the banner enters with Appear (fade, 6 px rise, 180 ms decelerate);
  - it leaves with S10's exit (fade out, 120 ms accelerate, no movement), and the page closes the gap with the 240 ms layout slide;
  - reduced motion: 100 ms cross-fades.
- **Accessibility:**
  - the banner is `role=status`, `LiveSetting=Polite`, announced once;
  - it does not take focus;
  - the Tab order reaches it first on the page: action, then Dismiss;
  - Esc dismisses it while focus is inside it;
  - Dismiss is named "Dismiss", with the tooltip "Dismiss (Esc)".

### Windows notification (DeliveredToasts)
- **When:** one notification per feature ending, only when the window is minimized or not in front. When the window is in front, the banner (or, on the Board, the report itself) is enough.
- **Where it stays:** in the notification center; it never repeats. Windows' Do not disturb and per-app settings are respected.
- **Words:**
  - Delivered: title "Feature delivered". Body: "Online shop for robot dog parts is in your project. Every goal is met." Button: "Open the final report".
  - Gap: "Final check found a gap". Body: "Online shop for robot dog parts: one goal was not met. Kodemancer is fixing it by itself." Button: "See the final check".
  - Hold: "Feature on hold". Body: "Online shop for robot dog parts: one goal is still not met. It was not added to your project." Button: "Open the delivery".
- **Clicking** the notification or its button brings the window back and opens the target page.
- No codes, commands or amounts.
- The toast's look is Windows' own, drawn here only to fix the words.

### Data needed
- An "ending" event per feature, with the outcome (delivered, fix started, held), the feature title and the spec id. It comes from the existing statuses: `FinalVerificationStatus` plus the delivery's result.
- A per-feature "banner dismissed" flag. It belongs to the app, not the project (UI state).
- The window's state (minimized, in front) for the notification. An App notification (Windows App SDK `AppNotificationManager`) with an activation argument that names the page and the spec id.

---

## 3. FinalReportTryIt (a, b, c)

**Matches today's report** (`ReportView`, `FinishText`), not the older gap2 PNG:
- the headline "{feature} is done and in your project";
- the lede `ReportBodyProven`;
- four tiles: "6 of 6 tasks finished", "3 of 3 goals met", "$1.86 spent" (no limit: plain "spent"), "1 h 14 min from plan to delivery";
- What you asked for, How it went, Worth knowing, "Show details · each task, its tests, commits and the AI models used";
- "Save as a file" (subtle) and "Back to the board" (the one primary).

No navigation item is selected on finish pages, as shipped. "How it went" uses only the events `ReportDisplay` builds today: "You approved the plan", "One task needed another try", "The final check found a gap" (only when it did), and "Delivered · added to your project". A passed check has no event of its own. The "Let the next feature run on its own?" card is not drawn, because this feature already ran Autonomous.

### Where "Try it" goes
It goes right under the headline card, above What you asked for, so it is the first thing after "it is done". It is a card with a play icon and the heading **"Try it"**, then a muted caption that says where it came from:
- (a) "how to run it, from the project's README · checked on the finished work";
- (b) "a part to use in your code · checked on the finished work";
- (c) "checked on the finished work".

### (a) Something to run
- **Numbered steps** in a three-part grid: the number, the step title (170 px), then the command in mono with a Copy button. Notes sit under the command:
  1. "Install what it needs": `npm ci`
  2. "Start the shop": `npm start`. Note: "It keeps running until you close the terminal or press Ctrl+C."
  3. "Run its tests": `npm test`. Note: "The same tests Kodemancer ran: 6 groups, all passing."
- **Two small boxes:**
  - "What to look at": "Open the shop in your browser, then browse the parts, fill a cart and check out.", then `http://localhost:3000` with Copy.
  - "An example request": "The catalog as data, with each part and its price.", then `curl http://localhost:3000/api/parts` with Copy.
- **Where it came from:** "From `README.md` › Running the shop", with the link "Open README.md". It opens the file in the default app; it never runs it.
- **The never-runs line (every variant):** "Kodemancer never runs these from here. Paste them in a terminal opened in the project folder." Beside it, the link "Open the project folder" (File Explorer).

### (b) A part to use in code
- **"Where it is":** `src/shipping/cost.ts` · "one function, `shippingCost`, that the checkout can call."
- **"How to use it":** `shippingCost(cart, "EU")   // 12.40, or 0 for orders over 150` with Copy.
- **"Run its tests":** `npm test -- shipping` with Copy.
- **Source:** "From the delivered files: the function and its tests", with the link "Open cost.ts".
- **Worth knowing:** "Checkout does not use it yet. Ask for that as a new feature when you want it."

### (c) Nothing to run
- A proof seal, then **"Nothing to run: an internal change in the order code"**. Under it: "The shop works as before. The checkout code was split into smaller parts so the next features are easier to add. Its tests prove nothing changed for customers."
- **"The proof, if you want to see it pass":** `npm test -- orders` with Copy.

### Rules
- **Commands are copyable only.** The app never runs them from this page. No "Run" button and no terminal is opened.
- **Copy feedback:** the button's label cross-fades to "Copied" for 2 s (shipped `FinishText.Copied`), and Narrator hears "Copied".
- **Copy's Narrator name** says what it copies: "Copy the command to start the shop", "Copy the shop's address".
- **Only commands present in the project are shown.** Each one must be found in a project file (a `package.json` script, a README code block, a Makefile target, …) at the delivered commit. The final check confirms this (below). A command it cannot find is dropped, never invented.
- **Commands on the main path:** "Try it" joins gap4's short list of places where commands show on the main path (Decided alone rows, "Prepare the project", the stuck panel's failure line). Codes and SHAs stay behind Show details.

### Motion and accessibility
- **Motion:** the section enters with the page; there is no motion of its own. With reduced motion, Copied is a plain 100 ms cross-fade.
- **Headings:** "Try it" is a level 2 heading. The steps are an ordered list.
- **Commands:** each command is selectable text (`IsTextSelectionEnabled`), so it can also be selected and copied by hand.
- **Tab order:** Copy 1, Copy 2, Copy 3, Copy address, Copy request, Open README.md, Open the project folder.

### Data needed (Core, Presentation)
- **A new spec field from the planner, `try_it`.**
  - `kind`: `run`, `library` or `none`.
  - `steps`: label and command.
  - `look_at`: text, plus an address or request.
  - `where`: a path and a symbol.
  - `why_nothing`: one sentence.
  - `proof_command`.
  - `source`: a file and a section.
  - It is checked like the other plan fields: a missing or empty `try_it` is a plan problem the AI is asked to fix.
- **The final check confirms or corrects it** against the delivered files, in the same review pass as the goals, with no new AI call:
  - Each command must exist in the project at the integration tip: a script name in the manifest, a code block in the README section named in `source`, or a target in the build file.
  - The `where` path must exist.
  - A step the check cannot confirm is dropped.
  - A better one found in the README section is used instead, and the caption still says "from the project's README".
  - The result is saved with the verdict (e.g. `FinalVerificationState.TryIt`), so the report draws the same on every reopen and in "Save as a file".
- **Presentation:** `FinishText.TryIt`, the captions, the step titles as written by the planner (plain words), and `ReportDisplay.TryIt` (kind, steps, look-at, source, never-runs line).

---

## 4. PlanTryIt and PlanTryItNothing

- **The proposed plan** (eyebrow "Proposed feature · waiting for your approval", Approve plan as the primary, Ask for changes) as shipped, with gap4's "Prepare the project" row and the "Proof:" lines.
  - The new section **"How to try it"** sits after "Show details · tests, AI models and files per task" and before the tiles.
  - It is on the raised surface, like "Prepare the project", with "approved with the plan" on the right (shipped `ConversationText.ApprovedWithPlan`).
- **Runnable:**
  - Text: "Start the shop with `npm start`, then open `localhost:3000` in a browser: browse the parts, fill a cart and check out."
  - Under it: "The final check confirms it on the finished work; the final report shows the exact steps."
- **Nothing to run:**
  - Text: "**Nothing to run:** the shop works as before; only the order code is split into parts. Its tests prove it: `npm test -- orders`."
  - Under it: "The final check confirms it on the finished work."
- **Length:** one or two lines at most. The planner writes it short. The report expands it into steps from the project's own files.
- **"Worth knowing"** is not drawn here because nothing is wrong (gap4 rule: the section disappears when empty). The runnable frame is 960 tall because the pane scrolls with six tasks.
- **After approval** the section stays, read-only, in the approved pane. It changes only through the task files, like the rest of the plan.
- **Motion:** the section Appears with the other plan rows (180 ms, 6 px rise, 40 ms after the row above).
- **Accessibility:** level 3 heading "How to try it". Narrator reads the sentence, then "approved with the plan".
- **Data:** the same `try_it` field. The pane shows a short summary of it: the planner's own one-line `summary`, part of the field.

---

## 5. Who is working: BoardWhoIsWorking (dark, light), BoardWhoIsWorkingFlyout, WhoIsWorkingNarrow

Owner request: a card being worked on shows who is acting right now, so the person feels things happening. The card stays the full card of section 1 (number pill, try and spend, title clamped to 3 lines, proof, Decided alone row); a **live block** sits between the proof and the Decided alone row. The card's border is the live border (`#1E4A50` dark, its light-map value in light).

### The live block (one button)
- A calm live dot (`OK` green, 8 px, with a 22% halo), then up to three lines. At the default column width (150 px, 1440 window):
  - `Building` (semibold) — the column word for the builder; `Reviewing` for the reviewer;
  - `Haiku 5.5 · high` — the model display name and the effort word (`ModelsText.EffortName`: low, medium, high; "default" is not shown);
  - `Running the orders check…` — the current step in plain words, one line, cut with an ellipsis.
- Wide columns (200 px and wider): `Building · Haiku 5.5`, then `high effort · TypeScript` (muted: effort and Extra know-how), then the step.
- 140 to 199 px: the three lines above. 110 to 139 px: `Building` / `Haiku 5.5` only (the owner's "agent + model" fallback). Under 110 px: the role only. The form follows the card's measured width, not the window.
- Under 140 px the top row keeps only the spend (the try moves to the tooltip and the flyout), and Decided alone shrinks to its mark and count (`✦ 1`, Narrator name unchanged).
- Tooltip: `Building · Haiku 5.5`. Narrator name, always complete: "Building with Haiku 5.5, high effort. Running the orders check. Show who is working". `aria-haspopup=dialog`, `aria-expanded` follows the flyout.
- The reviewer reads `Reviewing` / `Opus 5.5 · high` / `Reading the cart changes…`. A reviewer has no Extra know-how line.
- **Testing** has no model: the app runs the proofs itself. Its block reads `Testing · run by Kodemancer` and the step (`Running the cart test`); the flyout's Who is "Kodemancer itself", with no model, effort or know-how rows.
- **Planning** is not a card: the planner shows in Conversation, and its model is in the plan's Show details.
- A card not being worked on has no live block (Ready, Delivered, held cards). When the session ends, the block leaves with the 120 ms cross-fade and the card returns to the plain border.

### The flyout: "Building now" (Decided alone style, 440 px)
- Title `Building now` (or `Reviewing now`, `Testing now`), sub `Task 4 · Checkout with an order number and lower stock`, close button.
- Live box: `Running the orders check · for 6 s`, then the last three earlier steps with their time (mono): `10:44 Changed the checkout so the stock goes down`, `10:43 Read how the cart keeps its items`, `10:41 Started from the task and its proof`.
- Rows:
  - `Who` — `The builder`, sub "writes the code and its tests, then hands them to the reviewer" (the reviewer: `The reviewer`, "reads the changes and the proof, then approves or turns the try down");
  - `Extra know-how` — `TypeScript` (row hidden when there is none);
  - `Model` — `Haiku 5.5`, sub `high effort · Standard kind of work` (tier words `ModelsText.TierName`: Deep, Standard, Fast);
  - `Try` — `First try`, sub `started 10:41 · 3 min 12 s so far`;
  - `Spent so far` — `$0.31` (mono), sub `on this task`.
- Footer: `Updates as it works. Nothing here needs you.` and the link `Open the log` (the task's session log, existing).
- It anchors under the live block with a beak, like Decided alone; Esc or the close button closes it and focus returns to the block. Only one flyout at a time.
- Updates: the step line and the "for 6 s" / "so far" counters update in place, at most once a second; the list of earlier steps keeps three.

### Motion
- Live dot: a slow halo breathe (opacity 22% to 8% and back, 2.4 s, ease-in-out). Reduced motion: no breathe, the dot is still.
- New step: the step line cross-fades (120 ms linear); no slide, no count-up. Reduced motion: the 100 ms cross-fade.
- Flyout: the MotionCatalog Appear (180 ms, 6 px rise); reduced motion: 100 ms cross-fade.
- The block never pulses its border or background, and nothing moves when the window is not in front.

### Accessibility
- The step changes are not announced (too chatty). The flyout's live box is `LiveSetting=Off`; the Narrator reads the current step when the block or the flyout gets focus.
- The dot is never the only signal: the role word says it. Contrast of the block's text on `ACCBG` meets 4.5:1 in both themes; the light theme uses the light token map.
- Tab order inside the card: the card, the live block, Decided alone. Enter or Space opens the flyout.

### Data needed (Core, Hosting, Presentation)
| What | Source today | Gap |
| --- | --- | --- |
| Which task is live and its phase | `TaskPhaseChanged` through `ProjectSession.DeliveryRaised` | none |
| Role | the task phase (Building = the builder, `AgentRole.Developer`; Reviewing = the reviewer, `AgentRole.Reviewer`; Testing = the app) | display words in Presentation (`BoardText`) |
| Try number, tier, model id | `AttemptStarted(Number, Tier, Model)` | the reviewer's session needs the same (model, start) |
| Model display name | the models catalog (`ModelsText`), the id as fallback | none |
| Effort | the model binding the runner used (`ModelBinder`) | add it to `AttemptStarted` or a session-started event |
| Extra know-how | the skills the session loaded | add their display names to the same event |
| Start time and elapsed | the event time; elapsed from `TimeProvider` | none |
| Current step and earlier steps | `LoopEvent.ToolCalled` (tool, outcome), also written to the task's `SessionLog` | a Presentation mapping from tool calls to plain words ("Running the orders check" from the proof name, "Reading …", "Changed …"); unknown tools read "Working on the code" |
| Spent so far | the task's spend, as on the card | none |

**Nothing secret is shown.** The block and the flyout show only role words, display names, effort and tier words, times, spend and plain step words. They never show keys, service addresses or credentials, prompts, model output, tool arguments, file contents or raw command output. Codes and ids stay behind Show details or in the log, which already redacts secrets.

**Concurrency.** The Board frames show a Building and a Reviewing card live at the same time to draw both forms. If the runner works on one task at a time, only one card is live; the frames are the spec for each form, not a promise of parallel work.

**Model names** (Haiku 5.5, Opus 5.5) are catalog examples; the card shows whatever display name the catalog gives the bound model.

## Words

New strings:

| String | Class |
| --- | --- |
| "All tasks delivered · Final check running" | `BoardText` |
| "Kodemancer checks the whole feature once more on a clean copy, before it goes into your project. Nothing needs you; you can keep working." | `BoardText` |
| "What it is doing", "What you asked for" (panel headings; the second is shipped `FinishText.WhatYouAskedFor`) | `BoardText` |
| "Preparing a clean copy", "Making a copy of the finished work, apart from your folder", "Ready · the finished work, apart from your folder", "Ready" | `BoardText` |
| "Running the full proofs", "{n} of {m} · the tests of every task, together", "{m} of {m} passed" | `BoardText` |
| "Checking each goal", "After the proofs · a second AI checks the {n} goals", "{n} of {n} met" | `BoardText` |
| "Checked after the proofs", "A second AI checked it on the finished work." | `BoardText` |
| "Then it is added to your project and the final report opens.", "The final report opens in a moment." | `BoardText` |
| "Running for {m:ss}", "Took {m:ss}" | `BoardText` |
| "Final check running: {step}" ("a clean copy", "the full proofs", "each goal"), "Nothing needs you" | `BoardText` (running line) |
| "Every goal is met · Adding it to your project", "The final check passed. Kodemancer is putting the finished work into your project now.", "Every goal is met · adding it to your project" | `BoardText` |
| "Final check running", "Adding to your project" (chip) | `ShellText` |
| "{Robot dog shop} · final check running", "· adding to your project" (Board header) | `BoardText` |
| "Task {n}, delivered" (Narrator, delivered card) | `BoardText` |
| "Feature delivered", "every goal is met", "Open the final report" | `FinishText` (banner) |
| "Final check found a gap" (shipped), "Kodemancer is fixing it by itself" (shipped `FixingByItself`, in sentence case), "See the final check" (shipped) | `FinishText` |
| "Feature on hold", "one goal is still not met", "Open the delivery" (shipped `OpenTheDelivery`) | `FinishText` |
| "Final check found a gap · Kodemancer is fixing it by itself", "Then every goal is checked again.", "Feature on hold · one goal is still not met", "Trying once more" (lane panel failure states) | `BoardText` |
| "Dismiss", "Dismiss (Esc)" | `ShellText` |
| "{feature} is delivered." (Narrator) | `FinishText` |
| Notification bodies: "{feature} is in your project. Every goal is met.", "{feature}: one goal was not met. Kodemancer is fixing it by itself.", "{feature}: one goal is still not met. It was not added to your project." | `FinishText` |
| "Try it", "how to run it, from the project's README · checked on the finished work", "a part to use in your code · checked on the finished work", "checked on the finished work" | `FinishText` |
| "What to look at", "An example request", "From {file} › {section}", "Open {file}", "From the delivered files: the function and its tests" | `FinishText` |
| "Where it is", "How to use it", "Run its tests" | `FinishText` |
| "Nothing to run: an internal change in {area}", "The proof, if you want to see it pass" | `FinishText` |
| "Kodemancer never runs these from here. Paste them in a terminal opened in the project folder.", "Open the project folder" | `FinishText` |
| "Copy the command to {step}", "Copy the shop's address" (Narrator names, built from the step) | `FinishText` |
| "How to try it", "Nothing to run:", "The final check confirms it on the finished work; the final report shows the exact steps.", "The final check confirms it on the finished work." | `ConversationText` |

The step titles, the "What to look at" sentence, the usage line and the "why nothing" sentence are the planner's own words, checked by the final check. They are not app strings.

Shipped strings that change:
- `BoardText.WorkingOnFeature` is no longer shown while `AtFinalCheck`; the running line above replaces it.
- `BoardText.SeeFinalCheck` moves from the lane's caption row into the panel, as a link with an arrow.
- `BoardDisplay.Card`: a Delivered card is never `CardSize.Compact`.

## Questions for the owner
1. **The report opening by itself.** Should it open only when nothing is in progress on the Board (no focus in a text box, no flyout, no key in the last 2 seconds), and show the banner otherwise? **Recommendation:** yes. Taking the page away mid-action is worse than one click.
2. **Delivered but not in the project yet.** When the check passes but delivery waits (name and email, the same file changed, main moved), the existing Delivery paths apply. Should the banner then say "Feature finished · waits for you · Open the delivery" instead of "Feature delivered"? **Recommendation:** yes. Never say delivered before it is in the project.
3. **Render scale.** These PNGs are at deviceScaleFactor 2, as this brief asked; earlier batches are at 1. Should the screenshot reviews compare at half size, or should these be re-rendered at 1? **Recommendation:** keep 2x for the design record, and compare at half size.
4. **Checking "Try it" commands.** May the final check drop or replace a planner's step when it cannot find the command in the project files, or must it only flag it? **Recommendation:** drop or replace, saved with the verdict, so "Try it" never shows a command the project does not have.
5. **Example request.** `curl` is in Windows 10 and later, but the person may prefer the browser. Should the example request show only when the project's README has one? **Recommendation:** yes. Only commands present in the project, the same rule as the steps.
6. **Windows notifications.** Is one notification per ending, only when minimized or not in front, the right amount? **Recommendation:** yes, with no setting of its own in v1. Windows' own per-app switch turns it off.
7. **"Nothing was pushed to GitHub or any other server."** The report's lede keeps this shipped sentence (`ReportBodyProven`), which names a product. Keep it, or say "to any server"? **Recommendation:** keep it. It is the shipped, approved string, and it names the one place people expect a push to go.
8. **The panel over empty columns.** It sits where Ideas to Reviewing are empty, and the column headers stay visible above it. Is that acceptable, or should the columns collapse? **Recommendation:** keep the headers, so the Board's shape never changes.

## Owner answers (2026-12-12)
1. Yes: the Final report opens by itself only when the Board is idle; otherwise the banner.
2. Recommendation taken: "Feature finished · waits for you · Open the delivery" until it is in the project.
3. Recommendation taken: keep 2x; compare at half size.
4. Yes: the final check corrects or drops a step it cannot find, saved with the verdict.
5. Recommendation taken: the example request shows only when the project has one.
6. Recommendation taken: one notification per ending, only when not in front, no setting of its own in v1.
7. Recommendation taken: keep the shipped sentence.
8. Recommendation taken: keep the column headers above the panel.

## Questions for the owner (section 5)
9. **Effort on the card.** The default card shows `Haiku 5.5 · high`. Keep the effort on the card, or only in the flyout? **Recommendation:** keep it; it is one short word and the owner listed it.
10. **Step words.** The step comes from tool calls mapped to plain words. For a tool with no mapping, show "Working on the code", or hide the step line? **Recommendation:** "Working on the code", so the card never looks stalled.

## Owner answers (section 5, 2026-12-12)
The card shows role, model, effort and the current step with a calm live dot; the flyout, in the Decided alone style, shows role,
skills, model, effort, try, elapsed time, last steps, spend and a link to the log; narrow cards show role and model. Spend only
from recorded figures, never an estimate or an invented price.
9. Recommendation taken: keep the effort on the card.
10. Recommendation taken: "Working on the code" for a step with no plain words.
