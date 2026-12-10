# Gap frames, batch 3 (M3-24 UI part B), drawn under Simple first

These frames show the states of Autonomous mode that are not drawn yet: running, the 80% notice, paused, and a feature that stopped on its own. They use the approved kit (`gap2src/kit.py`), the approved Board (`main/Board.png`, `BoardLight.png`), the consent dialog (`gap2/AutonomousConsent.png`) and the words M3-06 ships (`BoardText.cs`, `ShellText.cs`, `ShellStatus.cs`). The project is "invoicer", and the active feature is "Export invoices as CSV". The glossary is the one in `gap2/NOTES.md` (in line, try, stuck, spending limit, the AI).

Every frame follows BLUEPRINT principle 10:
- Plain words.
- At most one primary action per view.
- No ids, feature numbers, model names or tokens on the main path.

The renderer (`gap3src/render.js`, the batch 2 one with gap3 paths) checks codes, ids, SHAs, model names and the number of primaries. All 5 frames pass. Feature numbers and `nowrap` clipping were checked by eye. The one clipped line, the Needs you nav card in Parked, now wraps.

Sources: `board.py` holds the shared pieces, copied from `main1bsrc/m2.py` and `m5.py`; `a_running.py`, `b_warning.py`, `c_paused.py` and `d_parked.py` hold one frame each. Run `python3 <file>`, then `NODE_PATH=/opt/node-tools/node_modules node render.js <Name>`.

## Shared decision: the global Pause lives in the title bar, next to the status chip
- **Where.** A quiet "Pause" button sits beside the title bar chip. It is never accent. It is the same control on every page: Conversation, Board, Review, Settings and Needs you.
- **Why not beside "New feature".**
  - M3-24 (9) asks for "one always-reachable Pause for everything", and the board header exists only on the Board page.
  - The chip already speaks for the whole project ("Building $4.68 / $15.00"), so the control that stops the whole project belongs next to it.
  - "New feature" adds work, and Pause stops all of it. Two opposite project actions side by side in the page header would compete.
- **Cost.** WinUI 3 needs the button registered as an interactive title bar region (`InputNonClientPointerSource.SetRegionRects`, Passthrough), the same way a search box in a title bar is done. A shortcut is proposed too: Ctrl+Shift+P, in the tooltip.
- **Conflict with approved copy.** The consent dialog says "press Pause on the board". **Question:** change that line to "press Pause at the top of the window"? **Recommendation:** yes, it is a one-line change in the consent dialog.
- **The control's three states,** drawn in Paused's inset:
  - "Pause" while work runs;
  - "Pausing…", disabled, while the current step finishes;
  - "Resume" once paused.

  It is hidden when nothing runs and nothing is paused.

## AutonomousRunning (frame A)
- **The Autonomous mark, in two places.**
  - The title bar chip starts with "✦ Autonomous" in accent, before the shipped state word and spend ("● Building $4.68 / $15.00"). This is the project-level badge of M3-24 (9).
  - On the lane, the Guided | Autonomous switch shows Autonomous selected, which is the lane badge. A separate badge would repeat the switch.
- **The run line** reads "Working on: Stream large exports in pages of 1,000 · Runs on its own; you are asked only if it cannot go on". The first part is the shipped `BoardText.WorkingOn`; the second is new. It says once, in words, what Autonomous means.
- **The "Decided alone · 2" chip** sits on the Reviewing card, as approved in AutonomousConsent. The card drops its status word, because the column already says Reviewing. Clicking the chip opens the task receipt's "Decided alone" section, drawn in the consent inset.
- **No primary action.** Nothing is for the user to do, and the Needs you card reads "Nothing waits for you".
- **Light theme.** AutonomousRunningLight is frame A with the BoardLight token map. A grep confirmed that no dark hex value is left.

## SpendingWarning (frame B)
- **The notice.** An InfoBar-style notice sits inside the lane, under the cards, with a warn edge and a coin icon. It is never red and never blocks. It reads "Export invoices as CSV has used 80% of its $15.00 spending limit". One sentence says what happens next: "It keeps going. If it reaches $15.00, it stops at a safe point, keeps its work and waits for you, and the next feature in line starts."
- **The spend bars.** Both the title bar chip's bar and the lane's bar turn amber from 80%. That is the warning when the notice is closed or another page is open.
- **The actions.** "Raise the limit" is a secondary button that opens a flyout. "Got it" and × close the notice. The engine sends `spend_limit_80` once per run, so the notice does not come back in the same run.
- **The flyout** (drawn open). It reuses the Escalations A pattern: a "New limit" field with +$5 and +$10, the spend so far and a rough cost to finish, and one primary, "Raise to $20.00".
- **Consent.** The flyout says "Your yes to Autonomous is saved again with the new limit and the date". The engine refuses a cap above the agreed limit (`spend_limit_above_consent`), so raising the limit in Autonomous has to renew the consent.
  - **Question:** is renewing the consent silently, with this one sentence, enough, or should raising the limit reopen the consent dialog?
  - **Recommendation:** the sentence. Raising a limit by hand is already an explicit act, and the dialog would add friction for no new information.
- **Placement.** The plan says "the card warns at 80%". The feature's "card" on the Board is its lane, so the notice sits in the lane and not on a task card.
  - **Question:** should the notice also appear on other pages, for example as a toast?
  - **Recommendation:** no. The amber chip bar is visible on every page, and that is enough for a notice that stops nothing.

## Paused (frame C)
- **The banner.** A banner at the top of the Board, with an info edge, reads "Everything is paused" and explains it plainly: "Kodemancer stopped at a safe point. Work in progress is kept, and nothing new starts until you resume. A run started from the command line also stops at its next safe point." It has the frame's one primary, "Resume".
- **The title bar.** The chip reads "Paused", with a grey dot and a grey bar, and the title bar control becomes a quiet "Resume". Only the banner's Resume is accent. The title bar control is the same toggle, kept quiet so the view has one primary.
- **The lane.** The mode switch still shows Autonomous; pausing does not change the mode. The run line reads "Paused at a safe point · nothing is lost". The task that was being built shows "Paused" with a grey dot and "Second try · work kept". Resuming continues the same try, without counting a new one, as CloseRunning already promises.
- **In line** reads "Nothing starts while everything is paused. The order is kept." The header reads "invoicer · paused · 2 in line".
- **Inset:** the three states of the title bar control.
- **Pause in Guided.** Pause is project-wide and saved in `state/project.pause.json`, so it is not limited to Autonomous.
  - **Question:** should the Pause control show in Guided too?
  - **Recommendation:** yes, whenever something runs, with the same banner. One rule is simpler than a mode-dependent one, and Guided runs commands too.
- **Pause and Needs you.** **Question:** does a pause add an item to Needs you? **Recommendation:** no. Pausing is the user's own act. The banner and the chip say it, and Needs you stays for what the AI waits on.

## Parked (frame D)
The feature reached its spending limit in Autonomous. It stopped on its own, and the next feature in line, "Rate-limit login attempts", started by itself.
- **The word.** Parked features are shown as "Stopped, waits for you", a section between the active lane and "In line". "Parked" is engine vocabulary. The shipped chip word "Stopped" (no live run, nothing waiting) was not reused alone, because this feature does wait for something.
  - **Question:** is "Stopped, waits for you" the right label?
  - **Recommendation:** yes. It builds on the approved consent line "That feature waits in Needs you; the next one in line starts". The alternative is "Set aside".
- **The row.** It has an amber edge, a coin icon and the feature by its name. The reason is in one line: "Reached its $15.00 spending limit · 4 of 5 delivered · the work so far is kept". The view's one primary is "Raise the limit". It opens the approved Escalations A panel ("Raise to $20.00 and continue"), which restarts the feature when the active one is delivered or right away. See the question below.
- **The active lane** is the new feature, with the run line "Started by itself when Export invoices as CSV stopped". The chip shows its own spend ($0.42 / $10.00). The header reads "invoicer · 1 being built · 1 stopped · 1 in line · 1 needs you".
- **In line** reads "A feature that stops on its own waits above; the others go on in this order."
- **The Needs you nav card** reads "Spending limit reached · CSV export", the shipped `NeedsYouKind.Budget` word, with count 1 and the coin icon. The line now wraps instead of clipping.
- **Inset: the other way a feature stops on its own**, a task still stuck after its rewrite.
  - The row has the red stuck icon and edge, matching the approved "Stuck" (BoardLight, frame 5). The reason reads "A task is still stuck after the AI rewrote it · 3 of 5 delivered". The one primary is "See what's stuck", which opens the BlockedRetry panel with the rewrite's result.
  - The nav line is the shipped "A task is stuck · CSV export".
  - An administrator step uses the same row with "Set up your computer" (gap1 HostSetupCopy).
- **The next feature's mode.** The frame assumes consent at project scope ("Let features in invoicer run on their own?"), so the next feature also runs in Autonomous. With consent for one feature only, the next feature would start in Guided.
  - **Question:** when consent covers only the parked feature, should the next feature start in Guided automatically, or wait?
  - **Recommendation:** start it in Guided. The queue goes on as M3-24 (6) says, and Guided asks before anything risky.
- **When a raised limit restarts the feature.** **Question:** after "Raise the limit", does the parked feature resume right away, which pauses the one that started, or does it wait until the active one is delivered? **Recommendation:** wait. One feature at a time is the shipped rule, and the row then reads "Limit raised · goes on next", like the shipped `AlreadyStarted` ("Already started · goes on next").

## Words: new strings and shipped strings that change
New strings:
- `Autonomous` as a chip prefix (shipped `BoardText.Autonomous`, new use).
- "Pause", "Pausing…", "Resume", "Pause all work", "Resume all work", "Paused", "Everything is paused", and the paused banner sentence.
- "Runs on its own; you are asked only if it cannot go on".
- "Paused at a safe point · nothing is lost", "work kept".
- The 80% notice title and sentence, "Raise the limit", "Got it", the flyout lines, and "Raise to $X".
- "Stopped, waits for you", with its sentence; "Reached its $X spending limit"; "A task is still stuck after the AI rewrote it"; "See what's stuck"; "Started by itself when <feature> stopped".

Shipped strings that would change:
- `BoardText.InLineRunning` gets two variants: paused ("Nothing starts while everything is paused. The order is kept.") and with a stopped feature ("A feature that stops on its own waits above; the others go on in this order."). The shipped sentence stays for the normal case.
- `BoardText.ModeName` ("How this feature runs: Guided") becomes mode-dependent: "…: Autonomous".
- `BoardHeader` (`ShellStatus.cs`) gains "paused" and "N stopped".
- The chip state word gains "Paused" and "Pausing…".
- The consent dialog line "press Pause on the board" becomes "at the top of the window", if approved.

## Open questions, in short
1. Pause in the title bar rather than the board header: approve it, and change the consent line? Recommended: yes.
2. Should raising the limit in Autonomous renew the consent with one sentence, or reopen the dialog? Recommended: the sentence.
3. Should the 80% notice appear only on the Board, with the amber chip bar elsewhere? Recommended: yes.
4. Should Pause also show in Guided? Recommended: yes, whenever something runs.
5. Should a pause stay out of Needs you? Recommended: yes.
6. Is "Stopped, waits for you" the right label for a parked feature? Recommended: yes.
7. With consent for one feature only, should the next feature start in Guided? Recommended: yes.
8. Should a feature whose limit was raised wait for the active one to be delivered? Recommended: yes, it waits.
