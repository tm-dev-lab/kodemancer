# Gap frames, batch 2 (M3-00b), drawn under Simple first

> Superseded in part (2026-12-11, M3-35..M3-37): Supervised mode, estimates, the intake's $2.00 limit and "Accept anyway" are gone. See "Every frame, estimates" and "Supervised mode" in `docs/design/mockups/README.md`. The text below is the history of the frames as drawn.

Every frame follows BLUEPRINT principle 10:
- Plain words.
- One primary action.
- Technical detail behind "Show details", closed by default.

The renderer (`gap2src/render.js`) flags two things outside "Show details": codes, ids, SHAs and model names, and more than one primary action. All frames pass. The check cannot see:
- feature numbers ("012");
- tier names;
- text marked as chrome or as a spec annotation;
- `nowrap` clipping.

Those were checked by eye.

## One owner decision: plain vocabulary (applies to both batches and to frames 1-8)
| Was | Now |
| --- | --- |
| queue | in line |
| attempt | try ("This counts as a new try") |
| blocked | stuck |
| cap | spending limit |
| connection, provider, model | AI service |
| planner, agent, developer | the AI (the reviewer stays "the reviewer") |
| escalation | Needs you, as before |

Board column names and "Needs you" are unchanged. If approved, frames 1-8 and the first-run checklist ("Connect a model" becomes "Connect an AI service") follow it.

## Mode switch (both batches)
- Every lane header now has a two-part switch, Guided | Autonomous, so Autonomous is one click away. Supervised is not on it; it lives in Settings › Advanced.
- AutonomousConsent leaves the lane header lit above the dimmed board, so the switch that opened the dialog stays visible.

## FinalReport (M3-13)
- The headline says what happened in one sentence. Four plain tiles: tasks, goals, money, time. "What you asked for" pairs each goal with how it was checked, in words. Everything else is behind "Show details":
  - receipts per task
  - commits and SHAs
  - attempts
  - models
  - the report file path
- One primary, "Back to the board". "Save as a file" is a quiet secondary. It writes the Markdown report; the path `.kodemancer/reports/<id>.md` is a proposal not in the code.
- The quiet "Let the next feature run on its own?" card is where the app suggests Autonomous after a first delivery (per the 2026-12-10 decision). It is a link, never the primary. Question: show it only after the first delivery, or after every one until it is used or dismissed?
- "How it went" keeps four human events and no ids. The reviewer's LOW observation shows as one plain sentence under "Worth knowing".

## NewFeature + Ideas (M3-14)
- The flyout asks one question in plain words ("What should it do, and why?") and has one primary, "Start planning". "Save as idea" is the quiet way out. The planner tier and model badge was removed; which model plans is a Settings choice.
- Open question: flyout or dialog. The frame keeps the flyout under the button, which leaves the board visible.
- Open question: where "Start planning" lands. The proposal is that it opens Conversation on the new feature.
- Queue rows show names, not numbers, and each has a single "Open". "Move up" was dropped from the rows to keep fewer options. Proposal: reorder by dragging, or from the opened plan. Question: is reordering needed in v1 at all?
- Ideas say what they are ("Saved for later. Not planned and not in line until you choose Plan this."). Plan this starts the planner on the idea as a draft, shown as the third queue row ("Reading your code to plan it").
- The lane header is the approved frame-1 chrome. Its feature number ("012") and the card ids still need the same Simple first pass in frames 1-8; this frame already drops the model and token line and the card ids.

## PlannerStates (M3-14)
The four states are:
- **A, Thinking.** A plain activity list ("Read the PDF and template files") and the money spent so far. One way out, Stop.
- **B, AI service busy.** The headline says what happened ("The AI service is busy right now"). One primary, "Try again", and a quiet "Use another AI service" link that opens Settings; it replaces "Change the Deep model…". B is the one quadrant with "Show details" open, so the owner can see what is inside:
  - the code (`planner_unavailable`)
  - the HTTP status (`429 rate_limited`)
  - the connection
  - the protocol
  - the model

  The same panel, with different words, serves `invalid_api_key` ("Your Anthropic key was refused"), `timeout` and `quota_exceeded` ("Your Anthropic account is out of credit").
- **C, Plan unreadable (`plan_invalid`).** The problem list moved behind details. One primary, "Ask the AI to fix it", which sends the exact problems back. "Open the raw plan" lives in details.
- **D, Plan has problems (`plan_has_errors`).** Each check is one plain sentence:
  - `dependency_cycle`: "Two tasks wait for each other".
  - `criterion_uncovered`: "Nothing checks that light stays the default".
  - `proof_shell_operator` (a warning): "it will run them one by one".

  Approve stays disabled with the reason beside it. One primary, "Ask the AI to fix these". The task files are reachable from details.
- Open question: does a provider error retry by itself before showing B? The frame assumes the provider layer's own retries already ran ("three times in a minute") and nothing more is automatic.

## SettingsConnection (M3-15)
- Settings gets a short sub-nav:
  - AI services
  - Spending limit
  - Mode
  - Advanced

  Advanced holds the model per kind of work (the tiers), the command list (allowlist) and Supervised mode, per the 2026-12-10 decision. Question: are these four groups the right top level?
- "Add an AI service" is two steps: pick the service from six tiles, then paste the key. The form calls one "Test" automatically after the key is saved. It ends in one plain result with one primary, "Done".
- Name, address (endpoint) and protocol sit behind "Advanced · name, address and protocol", closed. A tile pre-fills them (OpenRouter selects Chat Completions and `https://openrouter.ai/api/v1`), and "Other" opens the section. Proposal: the tile list and pre-fills are new; the M3-15 entry only names the four protocols.
- Proposal: running the Test automatically once the key is saved is new behaviour; M3-15 has an explicit Test.
- Existing services read as "Anthropic · used for planning and reviews". The tier binding is said in words, and its settings live in Advanced.

## SettingsStates (M3-15)
- **A, a test failed.** Each failure is one sentence and one action:
  - `invalid_api_key`: "refused the key".
  - `invalid_base_url`: "could not reach that address".
  - `quota_exceeded`: "out of credit".

  The code and the raw HTTP answer sit behind Show details.
- **B, a key was not stored.**
  - `credman_failed`: "Windows did not save the key".
  - `credman_missing`: "The Anthropic key is missing", which says what waits.
  - `credman_unsupported`: "This Windows session cannot keep keys". There is no fallback to files, as in the code.

  "Change the Deep model…" was dropped; one action per result.
- **C, no AI service yet.** One sentence and "Add an AI service". It says projects can still be opened, matching the first-run decision that nothing is locked.
- **D, Advanced › Commands (the allowlist).** Batch 2 first drew it beside the connection form. It moved here because it is an advanced setting. The "from the project analysis" source label is described in IntakeResult but not drawn in this list.
  - The tabs are "Runs without asking" and "Never allowed".
  - Sources are in words: added by you, you chose Always, built in, from the project analysis.
  - The `node *` refusal reads "This would let the AI run any program". Proposal: this validation, refusing a bare `*` after an interpreter, is not in the code. Today CommandPolicy would accept it, while Always never saves interpreters.

## Intake (M3-23)
- The offer reads "Let Kodemancer get to know ledgerly first". It gives time and money in round words: about 3 minutes, about $1, never more than $2.00. It says the code is not changed. One primary, "Analyze project", and the quiet link "Skip, plan a feature". The model, file count, steps and the `.kodemancer/project.md` path are behind Show details.
- Proposals not in the code: the estimate, the hard limit of $2.00, and "about 3 minutes". Question: should the analysis limit be its own setting, or a fixed share of the project budget?
- The first-run checklist stays: AI service, then project, then analyze or plan. The no-service inset shows Analyze disabled with the reason, and one primary, "Connect an AI service". Nothing is locked; per the decision, the inset reads "You can look around without one".
- The progress inset replaces the offer while it runs. It shows five plain steps, the time, and the money against the limit. Stop keeps what was read.

## IntakeResult (M3-23)
- The header asks "Here is what Kodemancer learned. Does it look right?" One primary, "Looks right", and "Ask for changes", which opens the chat.
- Open question: what "Looks right" commits. The proposal is that it marks the profile reviewed and applies the chosen answer and the command checkbox. Nothing is committed to Git; the profile file is already written.
- The profile is written for a person:
  - what it is
  - how to build and test, each command labelled
  - habits it follows
  - notes from other AI tools

  The raw `project.md`, its sources and the read list are behind details.
- The yarn and package-lock.json conflict became one question with two answers; yarn is preselected, as the notes say. Question: should the profile be blocked until it is answered, or saved with the default?
- The proposed command list collapsed to "Let the AI run 4 safe commands without asking?" with one checkbox, checked, and the list behind "Show the commands". This writes to the allowlist with the source "from the project analysis". That is a proposal; M3-23 only says the analysis proposes commands.

## IntakeEdges (M3-23)
- **A, already a Kodemancer project.** Opened without an analysis offer. The state is rebuilt from Git and said in words: "1 feature delivered, 1 half done". The task that was in progress elsewhere starts again here, because its branch is not in this clone. Nothing runs until the user says so.
- **B, a large repository or monorepo.** Pick one part, each with a rough cost. "Everything" is marked "over your limit". The primary names the choice ("Analyze Billing API"). "Raise the limit" was dropped from this panel; it is a Settings choice. `large_repo` and the threshold are proposals.
- **C, odd Git state.** One panel per case, in plain words, with "Check again". Kodemancer never fixes Git for you. The other cases appear as a spec annotation under the panel:
  - `no_commits`
  - `detached_head`
  - `dirty_tree`: the analysis still runs.
  - `no_upstream`: never shown, since Kodemancer never pushes.

  All five codes are proposals; only the behaviour of refusing to touch Git is grounded.
- **D, other tools' notes.** They are listed with what each holds, and are "read as they are, never changed, moved or copied". The yarn conflict is handed to the profile's question in IntakeResult.

## StatesA and StatesB (frames 1, 3, 4, 6, 7, 8)
- Each frame has an empty, a loading and an error cell. Empty states say what will appear and offer at most one action; the final check and delivery have none, because nothing is for the user to do.
- Loading keeps the loaded screen's shape: skeletons for lists, plain-step progress for setup, final check and delivery. A one-line status replaces a lone spinner.
- Each error is one plain sentence, says what is kept safe, and has one action plus Show details. The codes behind details are:
  - `plan_missing`
  - `git_failed`
  - `settings_unreadable`
  - `admin_terminal_failed`
  - `final_check_failed`
  - `integration_branch_differs`

  `plan_missing` exists in the code. `git_failed`, `settings_unreadable`, `admin_terminal_failed`, `final_check_failed` and `integration_branch_differs` are proposed names; check them against the delivery code.
- The damaged-settings case (frame 4) keeps a safe fallback: the AI asks before every command until the file is fixed. Question: is that the behaviour you want, or should the project refuse to run at all?

## AutonomousConsent (M3-24)
- The dialog opens when the lane's mode switch moves to Autonomous. The switch shows only Guided and Autonomous; Supervised lives in Settings › Advanced.
- The dialog reads "Let this feature run on its own?" and covers four things in plain words:
  - **What it will decide on its own.** Five rows: run the commands it needs (inside the project and the app's limits, with the irreversible outside the project refused); change files beyond a task's plan when the reviewer approves; rewrite a stuck task once; answer its own questions with the most careful option; refuse work that weakens your tests.
  - **What it may cost.** An editable spending limit for this feature, with the money spent so far, and "the next feature in line still starts".
  - **When it still needs you.** An administrator step, or a task still failing after its rewrite.
  - **How to stop.** Pause, or switch back to Guided.

  The tone is info and neutral, never red.
- **Explicit accept.** It is one primary button, "Turn on Autonomous", with Cancel, and "Your answer is saved with the date". There is no extra checkbox: two accepts would be friction without more consent. Open question: does the owner want a checkbox ("I understand…") as well?
- **Scope.** The frame shows the feature version. For the project version, from Settings › Mode, the title becomes "Let features in invoicer run on their own?" and the same rows apply. Question: should the project version also ask for a default limit per feature?
- **Inset: decision on the card.** A task card carries an info chip, "Decided alone · 2". The task receipt has a "Decided alone" section with one plain line per decision, its reason and its time:
  - "Accepted 2 files outside the plan · The reviewer approved the change"
  - "Answered its own question: hide the button for read-only users · The more careful of 2 options"

  Show details, open here, lists the files and the option not taken.
