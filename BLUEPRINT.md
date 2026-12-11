# Kodemancer: Blueprint

> Kodemancer by TM Dev Lab. **The coding agent that proves what it delivered.**
> Native Windows. Any model. Status: approved direction, 2026-12-09.

This is the master spec. It says what Kodemancer is, what it is not, and the rules that
do not bend. Detailed behavior lives in `docs/rulebook/`; execution plans live in `docs/plans/`.

## 1. Product thesis

Coding agents are a commodity: every tool runs a model in a loop with file and shell tools,
and every desktop app now runs several agents in parallel worktrees. What is still missing is
**proof**. Kodemancer guarantees, in code, that nothing reaches your project without:

1. tests run by the app itself, with the output recorded;
2. approval by an independent reviewer, preferably a model from a different provider;
3. a **receipt** per task: acceptance criteria, test command and output, review verdict,
   integrated commit, and cost.

Audience: developers and tech leads who want to delegate work to agents and stay in control.
Not a "describe your app and we build it" tool for non-developers.

### Four pillars

| Pillar | What it means |
| --- | --- |
| Delivery with proof | Gates enforced by code: tests run by the app, independent review, reviewed SHA equals integrated SHA, receipt per task. |
| Cross-provider review | Builder and reviewer can be models from different labs. Only a provider-agnostic tool can offer this. |
| Windows without prerequisites | One installer. No Docker, no WSL, no Git install. Native WinUI 3 app. |
| Cost under control | Bring your own key or local models. An optional budget cap per task and per spec: none by default, used only when the user sets one (market practice). Real spend in every receipt. |
| Project view, end to end | The project home is a board driven by the real state machine: Ideas, Spec, Ready, Building, Testing, Review, Integrated. Cards move only when the code gates allow it, so the board is proof, not opinion. One lane per spec with progress, spend and what waits on the user. |
| Premium craft | Visual design, UI and UX are a differentiator, not a finish. The app must look and feel clearly above every coding tool on the market. |

## 2. Non-negotiable principles

1. **Determinism in code, not in prompts.** State machine, gates, attempt limits, tool
   permissions and the reviewer's read-only access are enforced by the runtime. A rule that
   matters becomes code or a test, never a paragraph in a prompt.
2. **Every harness component encodes an assumption about the model.** A component enters only
   if the eval set shows it changes outcomes, and is re-evaluated (and removed if dead weight)
   whenever models change.
3. **State lives in the user's repository**, in readable files (Markdown + front matter, JSON),
   and Git is the source of truth: a task is DONE only when its integration commit exists.
4. **Provider-agnostic by construction.** No feature may depend on one vendor's API.
5. **Small on purpose.** A design value, not a number: no feature, layer or abstraction without a
   reason. The product is not limited by a line count.
6. **English only** in the product, code and docs. No localization layer.
7. **Design before build.** Every visual or UX change (screens, flows, logo, icons, motion) is
   first sketched as a high-fidelity mockup and approved by the product owner. Implementation
   follows the approved mockup faithfully; deviations go back for approval.
8. **No technology coupling.** Kodemancer never hard-codes a language, runtime or toolchain
   (Python, npm, Java...). The project's stack, its test command and any installs come from the
   project and the models, approved (or, for admin installs, performed) by the human: the agent may find that the project needs a
   tool and ask to run its install command, but no list of supported stacks exists anywhere in
   the product. A stack nobody anticipated works the same way. Safety lists may recognize
   commands to ask before running them; an unknown command simply asks too.
9. **No fixed test command.** How a piece of work is proven is decided by the models per task
   and documented in the project (the task file, and the project's own docs when it is a
   lasting convention). Kodemancer runs exactly what is documented and records it; it never
   stores or imposes a test command per project.
10. **Simple first.** The app is for a junior developer or a business person as much as for an
    expert, and needs no course. Every screen says in plain words what happened and offers one
    primary action; technical detail (command parts, attempts and tiers, diffs, ids, codes) sits
    behind "Show details", closed by default. Fewer options beat more options; an advanced choice
    lives in Settings, not on the main path. (Owner, 2026-12-10.)

## 3. Decisions

| Topic | Decision |
| --- | --- |
| Platform | Windows 10/11 x64 and ARM64 first. macOS/Linux later, not in v1. |
| Language | C# on .NET 10 LTS. |
| UI | WinUI 3 (Windows App SDK), Fluent with Mica. **Zero web**: no WebView. Diff, Markdown and terminal views are native controls. |
| Distribution | MSIX (Store and/or signed sideload). Auto-update. |
| Git | Embedded via LibGit2Sharp. Users install nothing. |
| Command execution | Directly on the host through Kodemancer's own PowerShell 7.6 (Microsoft.PowerShell.SDK, shipped in a `shell` helper next to the app; never Windows PowerShell 5.1, never an installed `pwsh`). The agent's `run_command` is a PowerShell 7 line: the gate parses it into a plan and checks every part; the helper re-parses it, refuses a plan-hash mismatch, and runs it in a locked session (no profile, built-in modules only, UTF-8), one helper per command. Always without elevation, contained by Job Objects (memory, process count, kill the whole tree, helper and native children, on timeout). Proof commands keep direct spawn, one command per entry. Restricted-token / AppContainer sandbox is a later layer. |
| Providers | Four wire protocols: Anthropic Messages, OpenAI Responses, OpenAI-compatible Chat Completions (covers Ollama, LM Studio, DeepSeek, GLM, Kimi, OpenRouter...), Gemini. Official .NET SDKs where they help; protocol modules own the quirks. Embedded models.dev catalog snapshot. |
| Agents | Three fixed functions: **planner**, **executor**, **reviewer**. Specialists (UI, 3D, audio...) are **Agent Skills**, not agents. |
| Specialists | Proposed by the triage interview, written as `skills/<name>/SKILL.md` (Agent Skills format) plus a short `AGENTS.md`, approved together with the spec. Portable to other tools. |
| Model binding | Models bind to **tiers**, not to agents: **Deep**, **Standard**, **Fast**, each = connection + model + effort. The reviewer points to a tier and may require a different provider family than the executor. |
| Media | Optional slots: **image**, **speech**, **music/sound effects**. Exposed as typed tools. Used only if the slot is configured or the task's model natively supports that modality; otherwise the agent writes a placeholder asset, the receipt lists it as pending, and the user is told. Never fake an illustration with hand-written SVG. |
| Project board | The project opens on a Kanban board, one lane per spec, columns from **Ideas** to **Integrated**. Columns are task states; nobody drags a card past a gate. Not a project-management tool: no sprints, assignees, estimates or external trackers in v1. Clicking a card opens the task view with its live receipt. |
| Codebase | Fresh rewrite. The previous product (Nants, Rust) is reference only; its hard-won knowledge is distilled in `docs/rulebook/`. |

## 4. How a project flows

1. **Triage.** The planner interviews the user (few, sharp questions) and inspects the repo.
   It proposes: a short spec and the skills the project needs. There is no fixed test command
   per project (principle 9).
2. **Spec.** Intent, acceptance criteria (verifiable), tasks with `depends_on`, file scope,
   tier (`simple` / `normal` / `complex`), the skills each task loads, and each task's **proof**:
   the commands that show its criteria hold, chosen by the models and written in the task file.
3. **Approval.** Depends on the autonomy mode (section 4.1): in Guided (the default) the
   user approves the plan; in Autonomous the plan proceeds unless the planner has an open
   question.
4. **Execution**, task by task in dependency order:
   1. create a worktree for the task;
   2. the executor works on the task's tier model, with the task's skills;
   3. the app runs the task's proof commands, as written in the task file, and records the
      output (the model's claim is never evidence);
   4. tests fail: back to the executor with the output;
   5. tests pass: the reviewer (read-only, fresh context) judges the diff against the criteria
      using the app's proof output as evidence (it runs no commands of its own), and whether
      the proof really covers them (a proof that proves nothing is a finding);
   6. rejected: findings go back to the executor. The first rejection stays on the planned tier;
      from the second rejection the next attempt moves one tier up. A reopen
      by the human returns to the planned tier; "retry one tier up" raises it;
   7. third rejection, or the same failure twice: the task is **BLOCKED** and waits for the user;
   8. approved: squash into the spec's integration branch `kodemancer/<spec>`, write the receipt,
      DONE comes from the commit.
5. **Final verification** (behind a flag). The reviewer checks the spec's global criteria against
   the integrated base. Both modes confirm the fix themselves. A feature the check does not prove is held:
   the base branch never moves, the app says why in plain words and offers to plan a fix, and a proven
   fix is delivered.
6. **Landing.** At COMPLETED the app fast-forwards the user's base branch to `kodemancer/<spec>`
   when that is safe, including a checked-out base whose working tree is clean and unmoved; in any
   doubt it leaves the base alone and prints the command.
7. **Report.** A final report lists receipts, total cost and pending items.
8. **Acceptance.** Optional review of the delivered feature. Delivery to the base branch never
   waits for a human click: the code gates are the proof.

Only one feature (spec) is delivered at a time per project. The others wait in a queue, and a
blocked feature does not let another one start. Approvals and blocks appear inline under the
feature's lane, plus a "Needs you" count in the navigation.

Model switches happen only between tasks, never inside one: prompt caches and signed reasoning
do not transfer between models.

### 4.1 Autonomy and escalation

Humans act on exceptions, not on routine transitions. The gates in code (tests run by the app,
independent review, approved SHA equals delivered SHA) are what make delivery safe.

| Mode | The user approves | Set per |
| --- | --- | --- |
| **Guided** (default) | the plan only | project, overridable per feature |
| Autonomous | nothing, unless the planner has an open question | project, overridable per feature |

There is no Supervised mode (removed from v1, 2026-12-11): a project saved as Supervised loads as Guided. The app
shows no estimates anywhere, only what was actually spent; there is no spending limit unless the user sets one.
Git's name and email come from an in-app form, asked once per computer and written only after the person clicks Save.

**Escalations** stop the flow and land in "Needs you" in every mode:
- a task rejected three times, or failing twice for the same reason (BLOCKED);
- the spending limit of the task or feature would be exceeded (only when the user set one);
- a change outside the task's allowed scope;
- the person and the AI changed the same file: the app always asks (Join both / Keep mine / Keep the AI's; files Git ignores and the app's own files are backed up, shown with Restore, and replaced); the version not kept goes to a backup with Restore;
- a blocking question from the planner;
- a command outside the allowed list (see below), or one classified as dangerous;
- a step that needs administrator rights: the agent never runs it; it becomes a host-setup
  request (what, why, exact commands, where the need came from, a verify command) that the user
  performs in their own admin terminal; the app then refreshes the environment, runs the verify
  command and resumes the task. Only that task waits; it is not a denial or a failed attempt.

Work that removes or weakens existing tests or checks is always rejected and redone; it never reaches Needs you.

In **Autonomous** mode nothing waits for a person (owner, 2026-12-10). Turning it on shows a consent
dialog the user accepts. Commands run in Full auto inside the Job Object limits; only the irreversible
outside the project is denied, and the agent goes another way. The Job Object limits processes, memory
and time, not where files are written; the project-folder boundary is a static check of the command
text, so a target computed at run time (`$HOME`, `~`, a bare `cd`) is denied, and code the gate cannot
read (a script's contents) is the accepted residual risk of Full auto. A change outside the scope is accepted
when the reviewer approves; a BLOCKED task is rewritten once by the planner and retried; an agent
question gets the most conservative option; weakened checks become an automatic rejection, so nothing
unproven is integrated. The spending limit (if set) stops only that feature. A feature with no way out alone (an
administrator step, which the app never runs, or a task still failing after the rewrite) is parked in
Needs you, and the queue goes on with the next feature. Every such decision is in the task's receipt.

**Command permissions** (what agents run on the machine), per project:
- Ask: every command beyond reading files asks first.
- **Allowlist** (default): commands on the project's list run alone; others ask. Triage proposes
  the list (build, package managers, read-only git). A task's proof commands run without asking
  for the executor and reviewer of that task.
- Full auto: everything runs inside the Job Object limits; only dangerous commands escalate.

### UI vocabulary

The screen speaks project language; files and code keep the engine's terms.

| On screen | Engine term | Meaning shown to the user |
| --- | --- | --- |
| Feature | spec | Something you want delivered, with clear "done when" conditions. |
| Task | task | One piece of work an AI agent builds. |
| Proof | receipt | Tests run by the app, a second AI's approval and the commit, kept for every task. |
| Done when | acceptance criteria | The conditions that make the feature or task finished. |

Board columns: **Ideas, Planning, Ready, Building, Testing, Reviewing, Delivered.**

### Task states

`TODO → IN_PROGRESS → IN_REVIEW → APPROVED → INTEGRATING → DONE`, plus `CHANGES_REQUESTED`
and `BLOCKED`. Only DONE is completion, and DONE is derived from Git.

## 5. Tiers

| Tier | Default use |
| --- | --- |
| Deep | Triage, spec, plan, tasks tagged complex, escalations. |
| Standard | Normal task execution. |
| Fast | Exploration, summaries, mechanical tasks. |
| Review | Points to one of the above; optional "different provider family" requirement. |

## 6. Receipt (per task)

Acceptance criteria covered · test command · exit code and output excerpt · reviewer model and
verdict · findings resolved · integrated commit SHA · tokens and cost per tier · pending items
(for example media placeholders) · timestamps.

## 7. Scope

### v1 includes

Provider layer (4 protocols) · agent loop with step/budget limits, compaction and loop
detection · file tools, apply-patch/str-replace edit, search, PowerShell · Job Object
containment · allow/ask/deny permission rules · embedded Git with per-task worktrees and squash ·
triage, spec, gates, receipts, idempotent resume · tiers and media slots · WinUI 3 app with four
screens: Conversation/Plan, Board, Review (diff + receipt), Settings.

### v1 excludes

Docker, embedded browser, running or previewing the user's app, LAN/phone access, WSL,
subscription OAuth logins, knowledge base/RAG, any web UI, localization, multiple projects
running at once, macOS/Linux builds.

### Later

MCP, arena on failure (same task on two models, keep the one that passes the gates), restricted
token or AppContainer sandbox, parallel tasks, push/PR automation, video and 3D media slots,
exportable audit trail, macOS/Linux.

## 8. Milestones

| Milestone | Exit criterion |
| --- | --- |
| M0 Decision | This blueprint, the rulebook and an eval set of 20-30 real tasks. |
| M1 Core, headless | Providers, loop, tools, execution, CLI. Passes the eval set with two providers. |
| M2 Delivery with proof | Spec, tasks, worktrees, gates, receipts, resume. Delivers a 5-task spec unattended and survives a killed process mid-run. |
| M3 App | WinUI 3 app with the four screens, approvals and live cost. |
| M4 Beta | Signed installer, auto-update, 5-10 test users. |

## 9. Guardrails against scope drift

- A harness component needs a measured gain on the eval set before it ships.
- Behavior fixes become code or tests, not prompt paragraphs. Prompts have size budgets.
- New infrastructure only on a real user's request.
