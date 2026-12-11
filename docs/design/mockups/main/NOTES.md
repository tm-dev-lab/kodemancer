# Frames 1-8 redrawn under Simple first (main1b)

> Superseded in part (2026-12-11, M3-35..M3-37): Supervised mode, estimates, the intake's $2.00 limit and "Accept anyway" are gone. See "Every frame, estimates" and "Supervised mode" in `docs/design/mockups/README.md`. The text below is the history of the frames as drawn.

These are the approved frames 1-8, with the same layout, brand and motion intent. Only what BLUEPRINT principle 10 demands was changed:
- Plain words.
- One primary action.
- Task ids, feature numbers, model names, tiers and token counts are off the main path, behind "Show details".

The vocabulary is the proposed glossary from `gap2/NOTES.md`, still undecided by the owner, and is easy to swap:

| Term | Used here |
| --- | --- |
| queue | in line |
| attempt | try |
| blocked | stuck |
| cap | spending limit |
| connection, provider, model | AI service |
| planner, agent | the AI |

Every lane header has the Guided | Autonomous switch. Frame 6 (HostSetup) is skipped; `gap1b/HostSetupCopy` replaces it.

## 1 · Conversation and plan (Main)
- **Removed from the main path:**
  - the planner tier and model badge;
  - the git command and paths in the activity line ("Read 14 files about invoices and exports");
  - the token count ("Planning has cost $0.93 so far").
- **Plan panel:**
  - The heading has no feature number.
  - Goals are numbered 1-3, not G1-G3. Goal 1 is rewritten from the HTTP route into what the user gets.
  - Tasks are numbered 1-5 with "After task 2". Tier badges and proof commands moved behind "Show details · tests, AI models and files per task".
  - "Feature cap" became "Spending limit", and "Skills" became "Extra know-how".
- **The mode select** (Guided, Supervised, Autonomous) became the Guided | Autonomous switch. Supervised moved to Settings › Advanced.
- **The footer** keeps "Approve plan" as the one primary, with "Ask for changes". "Open task files" was dropped; it lives in details.
- **Task titles in plain words.** Two task titles were made plain: "Turn each invoice into a CSV row" and "Let the server send the export". Task titles are written by the planner, so this needs a prompt rule: **titles in plain words**. Question for the owner: should the plan show plain titles, with the technical title in details?

## 2 · Board (dark)
- **The lane header** has no feature number. "Guided" became the Guided | Autonomous switch. The model and token line ("claude-opus-4-5 450k …") is gone; it belongs in the final report's details. The run line reads "Waiting for you: a command". Before, it named the task id, attempt, tier and model.
- **Cards** have no task ids. "Attempt 2 · Standard" became "Second try".
- **The approval panel** is the batch-1b pattern, in plain words: "The AI wants to run a command that fills your test database…". One primary, "Allow" (this time only), then "Don't allow" and "More choices", which holds the run grant and Always. Show details is closed.
- **The approved frame said "no answer in 10:00 means deny".** The gap frames say nothing expires, so the timeout was removed here. **Owner: please confirm there is no approval timeout.**
- **"In line" (was Queue).** Rows have no feature numbers, mode or estimate jargon. Each has a single "Open"; "Move up" was dropped, as in batch 2. The title bar chip reads "Waiting for you", not "012 live".

## 3 · Review
- **Header.** The breadcrumb reads "Export invoices as CSV › Task 3 of 5". The badge reads "Tested and approved · added to the feature by itself" (was "Reviewed by agent · Delivered automatically"). "Copy commit" moved to details.
- **Verdict.** The reviewer model and builder model line, and the two attempt cards (tier, model, commit, finding ids and severities), became one plain verdict: "A second AI approved this on the second try". It quotes the reviewer, says why the first try was turned down, and gives the non-blocking note. The rest is behind Show details.
- **The diff stays visible.** It is a deliberate exception to "diffs behind details", because looking at the change is what this page is for. The "against 9b71d3a" base SHA moved to details, and the heading became "What changed". Question: should Review open on the plain summary, with the diff one click away, for non-developers?
- **Proof panel.**
  - "DONE WHEN" became "What was proven", with plain evidence ("a test measured 61 MB at most") and no G2 id.
  - The commands, their output and the tested/reviewed commit pair collapsed into two plain checks: "Kodemancer ran the tests itself", and "the code that was tested is exactly the code that was reviewed". All of it is in details.
  - The footer reads "2 tries · $1.71"; tiers and tokens are gone.
- **Supervised bar removed.** The "Only in Supervised mode" variant bar is gone from this frame. Supervised lives in Advanced; its bar would be drawn with the advanced settings.

## 4 · Settings
The page was rebuilt with the same two-column cards. These changes go beyond wording, because the rule moves advanced choices out of the main path:
- **"Providers and keys" became "AI services".**
  - Each service is named for people (Anthropic, OpenAI, Google, Ollama on this PC) and says what it is used for ("Claude · planning and reviews") and whether it works.
  - Protocol names and hosts moved behind each row's "…" menu (Test, Replace key, Advanced address and protocol).
  - The DeepSeek key entry is the one action on the card: "Save key", with "Kept only in Windows…".
- **"Models by tier" (tier, connection, model, effort table, reviewer fallback and the different-lab toggle)** is now one row under Advanced, "Which AI does what". It is not drawn on this page. The table itself is unchanged and lives there.
- **"Autonomy" became "How features run".** It offers Guided (Default) and Autonomous only, with descriptions updated to M3-24. The old Autonomous text ("Only questions, or plans over 8 tasks or $10") was out of date. Supervised moved to Advanced.
- **The command mode select and "Edit list (12)"** became the Advanced row "Commands the AI may run without asking · 12 commands". The editor is drawn in batch 2's SettingsStates D. The line "Blocked tasks, budget caps … always wait for you" was dropped, because in Autonomous they no longer all wait.
- **Budget became "Spending limits"**, per task and per feature, with plain hints.
- **About.** The logo lockup and tagline are kept.
- **Question:** the batch-2 SettingsConnection frame uses a sub-nav (AI services, Spending limit, Mode, Advanced), while this frame keeps the approved single page of cards. Which structure should the app use? I recommend the single page, since it is short now; the Advanced rows open their own pages.

## 5 · BoardLight (light theme, stuck task)
- It was rebuilt as the Board in its stuck state. It uses the same lane, the "In line" list and Ideas as frame 2, converted to the approved light palette from the original frame.
- **The lane.** The red lane has no feature number. Its header has the Guided | Autonomous switch. The stuck card reads "Stuck" and "Turned down 3 times", without T04, F-04 or HIGH.
- **The stuck panel** says it in one plain sentence: "A task is stuck: the reviewer turned down the Export button 3 times", plus the reason.
  - It has one primary, "Try again with a note", and one secondary, "Change the task".
  - The line "Everything so far is kept." sits beside them.
  - The tier strip, the two retry variants and the finding id moved behind Show details.
- The title bar chip reads "Stuck" (was "012 blocked"). Needs you reads "A task is stuck · CSV export".

## 6 · HostSetup
Skipped: gap1b/HostSetupCopy replaces it.

## 7 · FinalCheck (was "Final verification")
- **The proofs table** (task ids, commands, exit codes, times) is now one line: "The tests of all 5 tasks passed again on the finished work". The table and the reviewer model are behind Show details.
- **"Feature Done when, judged by the reviewer"** became "What you asked for, checked again on the finished work". The goals are in plain words, without G1–G3. The missing goal says "the file has 11 columns. The currency column is missing", without file:line.
- **The fix panel** became "Kodemancer is fixing it by itself … You don't need to do anything". The fix card shows the plain task "Add the missing currency column" and "Building · first try". Gone from the main path:
  - the task id (T06);
  - the tier ("Standard");
  - the scope globs;
  - the "confirmed automatically" recording text.

  The rule "If the check fails again, the feature finishes and the report says what is missing" stays.
- **The Supervised-only choices** ("Run the proposed fix task…" / "Complete the feature now…") were removed, as in Review. They belong to Supervised mode, which lives in Advanced.
- The only action is the secondary "Watch it on the board": nothing here needs the owner.

## 8 · Handoff (was "Delivery to main")
- **The headline** is "Export invoices as CSV is on your main branch", with the "Proven" badge (was "Feature 012 delivered", plus SHAs and a fast-forward line). "Nothing was pushed" now reads "Nothing was pushed to GitHub or any other server", the FinalReport wording.
- **The tiles** read 6 of 6 tasks finished, 3 of 3 goals met, $10.12 spent with the $15.00 limit, and Nothing left to do. The task list uses the plain titles from Main, with costs. The T ids and commit SHAs moved to "Show details · commits and branches".
- **One primary per state:** "Open the report" (primary) and "Open the board" (secondary).
- **"If main cannot be moved"** is still drawn as a second state, in a dashed cell.
  - It says "Your main branch was left as it was" and why, in plain words.
  - It adds "The delivered work is safe on its own branch. Nothing in your project folder was changed."
  - The action is "Move the two files out … then check again", with "Check again" as primary and "Open folder".
  - The two file names stay visible, because the user must move them. The PowerShell command, the branch name and the folder path are behind "Show details · a command to do it yourself".

## Needs the owner
1. **The vocabulary table** (in line, try, stuck, spending limit, AI service, the AI). It is used everywhere and easy to swap.
2. **Plain task titles** ("Turn each invoice into a CSV row") need a planner prompt rule; today they come out technical. The Board mini cards use short forms of the same titles ("CSV rows", "Server export", "Paged export"), so the planner would also need a short title, or the cards truncate the long one.
3. **No approval timeout:** confirm (Board).
4. **Review:** keep the diff visible, or open on the summary with the diff one click away?
5. **Settings:** single page (recommended) or the batch-2 sub-nav.
6. **Supervised mode screens:** they were removed from Review and FinalCheck. When Supervised is designed in Advanced, its bars and its fix-task choice must be redrawn there.
7. **The BoardLight icon:** the light frame uses the same app-icon-small.png as the original. Check that it reads well on white.
