# Gap frames, batch 1 redrawn under Simple first (M3-00b)

> Superseded in part (2026-12-11, M3-35..M3-37): Supervised mode, estimates, the intake's $2.00 limit and "Accept anyway" are gone. See "Every frame, estimates" and "Supervised mode" in `docs/design/mockups/README.md`. The text below is the history of the frames as drawn.

These frames replace the batch 1 frames in `docs/design/mockups/gap1/`, whose approval the 2026-12-10 decision superseded. The owner's batch 1 answers still hold:
- frame 6 has no "Copy all";
- the budget escalation offers only a higher limit or "Not now";
- closing always waits for the safe point.

Every frame follows BLUEPRINT principle 10:
- Plain words.
- One primary action.
- Technical detail behind "Show details", closed by default. An opened inset appears only where the hidden content matters for review.

The renderer (`gap1bsrc/render.js`, the same as batch 2's) flags codes, ids, SHAs, model names and more than one primary action. All 7 frames pass. It cannot see feature numbers, tier names, chrome or `nowrap` clipping; those were checked by eye.

The plain vocabulary and the Guided | Autonomous switch in the lane header are the same as in batch 2; see the glossary in `gap2/NOTES.md`.

## NeedsYou
- Each item is one plain sentence of what the AI wants ("The AI wants to run a command that fills your test database"), then the feature, the wait time, and whether work is paused there. The following moved behind Show details in the item view:
  - task ids
  - finding ids
  - severities
  - tiers
  - models
  - attempts

  The kind filters were dropped (fewer options); the list is short and ordered.
- The selected item shows the sentence, why it is needed, and the command itself (with Copy), followed by one primary, "Allow" (this time only), then "Don't allow". The run and Always grants moved into "More choices"; ApprovalComposite shows that menu open.
- The nav card lines are plain too: "Run a command?", "Change files?", "A task is stuck". Ctrl+4 and the count badge stay as approved.
- Planner questions are listed below with "Answer", and are not counted (as approved).

## ApprovalComposite
- The panel under the lane leads with what the command does to the user's things: "empties your test database, then fills it with 80,000 sample invoices". It gives the reason in one sentence and shows the full line with Copy. One primary, "Allow" (this time only), then "Don't allow" and "More choices".
- **Show details** holds the parts table. Each part is its own command, with what it does, why it asks, and why Always is not offered. The inset shows it open. Tier, model, attempt and wait time also go there.
- **More choices** holds "Allow for the rest of this feature" (today's "For this run") and "Always allow in this project". Always is disabled, with the reason in words: "it runs scripts, which can change into anything". This is still `ApprovalBroker.LineAlways`: Always shows if any part can be saved, never for interpreters.
  - Question: is "the rest of this feature" an honest name for the run grant, or does a run end sooner, at a restart for example?
- **Protected file.** It reads "The AI wants to change your build pipeline settings", with "Allow once", "Don't allow" and "See the change". There is no run or Always grant, as approved. The tool name (`write_file`) and the path go to details.

## Escalations
Each panel is one plain sentence, a reason, the one thing to decide, one primary, and a closed Show details. Details holds the task id, the attempt, the tier, the model, the per-task spend and the diff.
- **A, budget.** "This feature is about to pass its $15.00 spending limit". It shows the money spent so far, a new-limit field with +$5 and +$10, and the primary "Raise to $20.00 and continue". The only other action is "Not now" (the owner's answer): the feature stays stopped and nothing more is spent.
- **B, scope.** "The AI wants to change 2 files that were not in the plan". Each file says what the change does. The actions are "Allow these 2 files" and "Don't allow". "Edit the task scope…" was dropped from the panel; it stays reachable through the task.
- **C, question.** "The AI has a question", with the question quoted, an answer box and "Send answer". "Edit the task instead" was dropped (fewer options).
- **D, weakened test.** "The AI turned off one of your existing tests", naming the test, followed by "What should it do instead?", "Send back with this note" and "Accept anyway". The diff and the reviewer's flag are behind details. In Autonomous this case is an automatic rejection (M3-24), so the panel only appears in Guided and Supervised.

## BlockedRetry
- **The panel.** It reads "A task is stuck: the reviewer turned down the Export button 3 times". The reviewer's main finding follows in one plain sentence, tied to the goal it misses.
- **Two ways out.** "Try again with a note" (selected here, with the note open and the primary "Try again") and "Change the task". `Unblock.cs` also offers `retry_higher_tier`, `continue` and `accept`:
  - Retry one tier up stays automatic or hidden here (the last try already used the highest tier).
  - `continue` and `accept` are not on the main path.
  - Question: should those three live in Show details as "Other options", or only in the CLI?
- **Show details** holds the three tries (tier, model, cost), the finding id and severity, and the file and line. The board card says "Turned down 3 times", not "3 of 3 rejected".
- **The queue line** reads "The next feature waits until this one is delivered", with no feature numbers.

## BlockedEditTask
- **The sheet** reads "Change the task: open it in your editor, change what it should do, and save". The task appears by its name; the `.kodemancer/specs/.../T04.md` path goes into details.
- **"What you changed"** is three plain lines, read from the task file's sections: goal, files, tests. The raw diff is behind "Show the change". Proposal: deriving these lines from the structured task sections, not from a model, is new.
- **The plan checks** collapse to one line, "Checked again: the task still fits the plan", while they pass. A failing check would list its plain sentence, as in PlannerStates D.
- **The footer.** One primary, "Approve and try again", with "This counts as a new try". The reviewer's reason and an optional note go with it.

## HostSetupCopy
- **The page.** It is titled "Set up your computer" and shows "3 of 4 done". One primary, "Setup done". "Edit the task" moved to a quiet "Can't change this computer? Change the task instead".
- **The commands stay visible.** Copying them is the task. Each has its own Copy, one at a time, with no "Copy all" (the owner's answer). The status reads Done or "Not done yet". The failed check explains itself in one line: "this setting is still missing". The raw verify output and "where it came from" (`npm ci` failed with `gyp ERR!`, Node 18) are behind Show details.
- **"How to do it".** Three numbered steps:
  1. Open a terminal as administrator.
  2. Run the commands one at a time.
  3. Press Setup done.

  The right-click paste warning stays in one plain line. The mock terminal and the attempt and spend table were removed.
- **The nav card** line is "Set up your computer".

## CloseRunning
- **The dialog.** It reads "Kodemancer is still working. Close it anyway?" One sentence says what happens: finish the current step, save everything, close, nothing lost. Two plain lines follow:
  - work so far is kept;
  - open the project again to continue, and it does not count as a new try.
- **The buttons.** "Close when safe" is the primary, and "Keep working" holds the default focus. There is no "Close now", per the owner's answer.
- **Show details** holds the mechanics, as grounded in the reconciler:
  - an integration already started is never cut halfway;
  - unfinished changes are saved as a work-in-progress commit;
  - the same attempt goes on in a new session;
  - a command waiting for approval at close is denied.
- **A waiting approval must surface.** If a command is waiting for approval when the user closes, the denial must not stay hidden in details. The dialog adds one line on the main path: "A command waiting for your answer will be refused." It is not drawn here, because nothing waits in this frame.
- **The progress inset** reads "Finishing the current step…", with three plain steps: nothing new is started, waiting for the AI to finish its current step, save everything. The project-lock wording moved out of the main path.

## Shared, for frames 1-8 and the slices
- The approved frames 1-8 still show task ids (T01…), feature numbers (012), model names and token counts in the lane header and cards. These redrawn frames already drop the ids from cards and the model and token line from the lane. The feature number in the lane header and the title bar chip ("012 live") was kept as approved chrome. Recommendation: give frames 1-8 the same Simple first pass before any task uses them. The feature number would show only in details or on hover.
