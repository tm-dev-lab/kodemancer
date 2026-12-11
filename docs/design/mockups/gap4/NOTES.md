# Gap frames, batch 4 (M3-22d), drawn under Simple first

These frames answer the owner's first real run (2026-12-11), where the run stopped at 0 of 6. They show the Ready cards, what the app decided alone, a feature that stopped on its own, the stuck panel, the project's setup in the plan and the narrow-window navigation. The project is "Robot dog shop" and the feature is "Online shop for robot dog parts", with 6 tasks.

**Two runs.** BoardReadyCards, DecidedAlone and SetupInPlan show a run after M3-22a: the plan's setup (`npm ci`) runs, and the build goes on. BoardStopped and StuckPanel show the owner's real run: the tools were never installed, and task 1 stopped after its rewrite. That run's stuck card has its own count, "Decided alone · 2": the denied install and the question it answered.

They reuse the approved kit (gap3 `kit.py` and `board.py`, which come from `main/` and `gap1/` to `gap3/`), with the same tokens and components. Every PNG is 1440 x 900, rendered with Playwright and Chromium at deviceScaleFactor 1 from the HTML in `src/`.

The renderer checks clipping, overflow, codes (snake_case, model ids, SHAs, task ids) outside Show details, and the number of primaries. All 7 frames pass. Clipping and overlap were also checked by eye.

| PNG | Frame | Status |
| --- | --- | --- |
| `BoardReadyCards.png` | Task 1 building, tasks 2 to 6 in Ready as rich cards | Awaiting owner approval |
| `BoardReadyCardsLight.png` | The same, light theme | Awaiting owner approval |
| `DecidedAlone.png` | The "Decided alone" chip opened: what the app decided without asking | Awaiting owner approval |
| `BoardStopped.png` | A feature that stopped on its own keeps its lane, read-only | Awaiting owner approval |
| `StuckPanel.png` | Needs you: the stuck task in plain words, with the real failure line | Awaiting owner approval |
| `SetupInPlan.png` | Conversation: the approved plan with "Prepare the project" and merged "Worth knowing" lines | Awaiting owner approval |
| `SidebarOverlay.png` | A narrow window: the icon rail, and the navigation pane open over the page | Awaiting owner approval |

## BoardReadyCards (dark and light)
- **Ready cards.** Each card has four parts:
  - the task number in a small round pill, with "After task N" on the right of the same row;
  - the full title, wrapped to up to 3 lines. Task 3 uses all 3 lines. A longer title is cut at the end of line 3, and its tooltip shows the whole title. It is never cut to one line.
  - one muted line: "Proof: the cart test".
- **"Proof:" instead of "Proved by:".** A Ready column is about 150 px wide. "Proved by: the checkout test" needs two lines there, and two-line proofs make the five cards too tall for the frame. "Proof:" keeps the line to one row. A longer proof name wraps to a second line instead of being cut.
- **Vertical space.** The lane grows with its tallest column, so the five Ready cards use the height that was empty before.
  - When "In line" and "Ideas" are both empty, they sit side by side under the lane, which saves one row.
  - When either has items, they stack as they do today.
- **The Building card** follows the same pattern as the Ready cards: number, title, proof.
  - The try and the spend move to the top row ("First try $0.02").
  - "Decided alone · 1" sits on its own row under a thin rule, as a link: underlined, with a button role and `aria-haspopup="dialog"`. On the top row it did not fit beside the number at this width.
- **No spending limit** (the owner's run). The chip shows "Building $0.02" with no cap and no bar, and the lane shows "Spent $0.02".
- **Light theme** uses the BoardLight token map. A grep confirmed that no dark hex value is left.

## DecidedAlone
- **The control.** Clicking the chip opens a flyout under it, the WinUI Flyout pattern: a beak, a raised surface and a shadow. The chip shows a focus ring while the flyout is open. × or Esc closes it.
- **Contents.**
  - Title "Decided alone", with "Task 1 · Set up the Node.js project with TypeScript" under it.
  - One row per decision: an icon, the decision in plain words, and one muted line with the reason and the time.
  - The chip count equals the number of rows, here 3. This frame is later in the run than BoardReadyCards, which shows 1.
- **The rows drawn:**
  - "Ran the setup: npm ci". Sub-line: "The project's setup from the plan, before the tests".
  - "A command was not allowed: Remove-Item dist -Recurse". Sub-line: "The app refused it: it deletes files. The AI went on".
  - "Answered the AI's question with the most careful option: keep TypeScript's strict checks on". Sub-line: "The other option was "turn the strict checks off"".
- **Commands on the main path.** The command is shown as the AI ran it, in a small mono tag. The owner's brief asks for it, and the row is useless without it. See question 1.
- **Footer:** "Nothing here needs you. Each one is also kept in the task's receipt."
- **No primary.** Nothing here asks for an answer.

## BoardStopped
- **The lane stays.** A feature that stopped on its own keeps its lane while no other feature runs, so the Board no longer shows "No feature is running".
  - When another feature is running, the stopped one stays the "Stopped, waits for you" row (gap3/Parked), as today.
  - The lane and that row are never both drawn, so there is only one "See what's stuck".
- **Stopped style.**
  - A red-tinted lane border.
  - A "Stopped" badge (bad colours) where "Active feature" was.
  - The mode switch becomes a static muted "Ran on its own". The lane is read-only, so a switch would suggest an action that does not apply.
- **Run line:** "0 of 6 delivered · Stopped on its own: task 1 is still stuck after the AI rewrote it · the work so far is kept". It uses the shipped "the work so far is kept" and "A task is still stuck after the AI rewrote it", put in a sentence.
- **The view's one primary** is "See what's stuck", at the right of the run line. It opens Needs you on the item (shipped behaviour).
- **Cards.**
  - Task 1 sits in Building with the approved Stuck look: red border, "Stuck" badge, the shipped "Fourth try", and the "Decided alone · 2" link.
  - Tasks 2 to 6 are the new Ready cards, dimmed to 62% to show that they wait. Nothing can be dragged.
- **Title bar chip:** a red dot, then "Stopped · needs you $0.41", in place of "No active feature". There is no Pause control, because nothing runs.
- **Header and navigation.**
  - Header: "Robot dog shop · 1 stopped · 1 needs you".
  - The Needs you card reads "A task is stuck · Online shop".
- **In line caption.** The shipped "The next feature in line started" would be false here, because nothing else is in line. The caption reads "A feature that stops on its own keeps its place above; approved plans go on in order."

## StuckPanel
- **Layout.** The shipped panel (title, Try again with a note as the primary, Change the task, "Everything so far is kept.") stays as it is. Under it, three plain sections:
  1. **"What the AI said last"**: the AI's last summary as a quote.
  2. **"What it asked, and the answer the app took"**: the question, then "The app answered: stop and wait, the most careful option."
  3. **"Where it failed · the tests, on try 4"**: the real failure line, in mono with a red edge: "'tsc' is not recognized as the name of a cmdlet, function, script file, or operable program." Then "Open the log" and "Copy details", both secondary, and "The log has every command and its output."
- **One plain sentence under the title** says why it stopped: "Its tests could not run, because the project's tools were never installed. It tried 4 times and the AI rewrote the task once."
- **Show details (drawn open).**
  - The tries, one line each, drawn as the string: "Try 2 · Deep · Haiku 5.5 · high effort".
  - "The AI rewrote the task once, after try 2."
  - The code ("Code: tests_failed"). Codes appear only here.
  - The run's "(entry 1)" and "executor_interrupted" lines are gone from view.
- **The note box is closed**, so the view keeps one primary. Opening it shows the approved gap1/BlockedRetry box.
- **What Copy details copies:** the task, the reason, the AI's last summary, the question and answer, the failure line and the tries, all as plain text.

## SetupInPlan
- **The approved state** (screenshot 10): eyebrow "Approved feature · being built on the Board". There is no "Planning stopped before the plan was ready" card; M3-22c removes it beside an approvable plan. "Open the board" is the only action, a secondary.
- **"Prepare the project"** is the first row of Tasks, on a raised background with a package icon:
  - "npm ci · run by the app before each task's tests";
  - "approved with the plan" on the right.
  It has no number, because it is not a task. Its command is approved with the plan (M3-22a).
- **Each task row** adds its proof after the order: "After task 2 · Proof: the cart test". It is the same word as on the Board card.
- **"Worth knowing".** The heading drops "before you approve" once the plan is approved. Each line names the file and merges duplicates:
  - "Task 1 mentions dist/, a folder the build creates."
  - "Tasks 2 and 4 mention src/server.ts, a file they are not allowed to change."

  When nothing is wrong, the whole section is not drawn: no heading and no "all clear" line.
- **Question 2** asks where the data is kept, with the owner's note "Use Node.js with TypeScript", so no other technology is named.
- **No estimate** (M3-35): only "Spending limit: No limit" and "Extra know-how: None needed".

## SidebarOverlay
- **Two narrow windows at real size**, each 408 px wide: a 48 px icon rail and a 360 px page (Settings, as in the owner's screenshot).
  - **Closed:** the icon rail. Needs you is the clock icon with its count badge, as in the approved compact frame (slice S9).
  - **Open:** the pane, 260 px, lies over the page.
- **The open pane:**
  - its own solid surface: the raised token, the same one as the Decided alone flyout (in the app, the in-app acrylic brush with its solid fallback);
  - a border on the right and a shadow;
  - the page does not show through.
  A click outside, Esc, or the menu button closes it.
- **The title bar** at this width shows the app name and the project. The status chip is left out; see question 4.

## Copy fix (item 7)
- `ShellText.NoFeatureBody` reads "…then proposes the feature: what Done when means, the tasks in order and the proof of each." The words "Done when" were meant as the section's name, not as a phrase.
- New text: "Describe what you want in Conversation. The AI asks a few questions, then proposes the feature: what Done means, the tasks in order and the proof of each."
- No frame draws it, because the line shows only under "No feature is running".

## Words
New strings:

| String | Class |
| --- | --- |
| "Proof: {name}" (card and plan task row) | `BoardText` (card), `ConversationText` (plan row) |
| "After task N" on a Ready card | `BoardText` (the same words as the shipped plan row) |
| "Decided alone" (flyout title), "Task N · {title}" | `AutonomyText` |
| "Ran the setup: {command}", "The project's setup from the plan, before the tests" | `AutonomyText` |
| "A command was not allowed: {command}", "The app refused it: it deletes files. The AI went on" | `AutonomyText` |
| "Answered the AI's question with the most careful option: {answer}", "The other option was "{option}"" | `AutonomyText` |
| "Nothing here needs you. Each one is also kept in the task's receipt." | `AutonomyText` |
| "Stopped" (lane badge), "Ran on its own" | `BoardText` |
| "Stopped on its own: task N is still stuck after the AI rewrote it" | `AutonomyText` |
| "A feature that stops on its own keeps its place above; approved plans go on in order." | `BoardText` (`InLine` with a stopped lane) |
| "Stopped · needs you" (title bar chip) | `ShellText` |
| "Its tests could not run, because the project's tools were never installed. It tried N times and the AI rewrote the task once." (one reason sentence per stop cause) | `NeedsYouText` |
| "What the AI said last", "What it asked, and the answer the app took", "The app answered: {answer}, the most careful option." | `NeedsYouText` |
| "Where it failed · {step}, on try N", "the tests" | `NeedsYouText` |
| "Open the log", "Copy details", "The log has every command and its output." | `NeedsYouText` |
| "The AI rewrote the task once, after try N." | `NeedsYouText` |
| "Prepare the project", "run by the app before each task's tests", "approved with the plan" | `ConversationText` |
| "Worth knowing" (approved plan heading) | `ConversationText` |
| "Task N mentions {path}, a folder the build creates." | `ConversationText` (`ScopeCite` variant) |
| "Tasks N and M mention {path}, a file they are not allowed to change." | `ConversationText` (merged `ScopeCite`) |
| "Close navigation", "Open navigation" (menu button names, Narrator) | `ShellText` |
| "Decided alone once: show what was decided", "Decided alone N times: show what was decided" (the chip's Narrator name, built from `DecidedAloneName`) | `AutonomyText` |

Shipped strings that change:
- `NeedsYouText.TryLine` gains the effort, and the model's display name replaces the model id. It changes from "Try 2 · Deep · claude-haiku-5-5" to "Try 2 · Deep · Haiku 5.5 · high effort". The effort word comes from `ModelsText.EffortName`.
- `ConversationText` `PlanCodes.ScopeCite` changes from "It mentions a file it is not allowed to change." (one line per hit, no file named) to the named and merged lines above.
- `ShellText.NoActiveFeature` is no longer shown while a feature is stopped. The chip says "Stopped · needs you" instead.
- `ShellText.NoFeatureBody` gets the copy fix above.

## Questions for the owner
1. **Commands and the failure line on the main path.** This brief puts commands ("npm install", "npm ci", "Remove-Item dist -Recurse") and the real failure line on the main path. gap3 kept terminal text out entirely. Should commands stay visible here? **Recommendation:** yes, only in these three places (the Decided alone rows, the "Prepare the project" row and the stuck panel's failure line), because without them the line says nothing. Everywhere else stays as gap3.
2. **Model names.** "Haiku 5.5" needs a display name per model. The app knows only the model id today. Should the model's display name come from the provider's model list, with the id as the fallback? **Recommendation:** yes. The id stays behind Show details if no name is known.
3. **Proof names.** "the cart test" has no source yet. The plan carries commands, not names. Should the planner write a short plain name for each task's proof? **Recommendation:** yes, as a field of the task file, checked like the other plan fields.
4. **Very narrow windows.** The approved minimum window is 1024 x 640, but the owner's screenshot shows a window about 350 px wide. Should the minimum be enforced, or should narrow windows work as drawn here? **Recommendation:** keep the 1024 x 640 minimum, and still give the overlay pane its own background, since the same pane opens at 1024 px. If narrow windows stay allowed, the title bar chip hides below 600 px.
5. **In line and Ideas side by side.** When both are empty, they share one row under the lane, which changes the approved Board. Should they? **Recommendation:** yes, only when both are empty. With items, they stack as approved.
6. **"Proof:" or "Proved by:".** Is "Proof:" acceptable on the cards? **Recommendation:** yes. It fits one line in a Ready column. "Proved by:" needs wider columns.
