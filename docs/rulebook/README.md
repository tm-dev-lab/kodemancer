# Rulebook

Rules distilled from Nants, the previous product (Rust, about 140 specs of history). Each rule
states a requirement, the failure that taught it, where it lived in Nants (`nants-ai/...`, for
reference only; no code is ported) and the scenarios that prove it. Kodemancer code and tests
cite rules by id (for example `PRV-012`).

| Chapter | Ids | Read it when you touch |
| --- | --- | --- |
| [01 Providers](01-providers.md) | PRV-001 to PRV-073 | model adapters, streaming, retries, errors, caching, usage |
| [02 Loop, tools, permissions](02-loop-tools-permissions.md) | LTP-001 to LTP-085 | agent loop, repeat detection, context and compaction, file tools, command execution, approvals |
| [03 Delivery flow and Git](03-delivery-flow-git.md) | DLV-001 to DLV-095 | task states, worktrees, test and review gates, integration, recovery, receipts |
| [04 Roles, prompts, lessons](04-roles-prompts-lessons.md) | RPL-001 to RPL-065 | planner, executor and reviewer behavior, artifacts, prompt content |

The chapter tails list what was deliberately dropped and the open questions to settle before the
matching milestone. The numbers in the rules (timeouts, limits, thresholds) are Nants defaults,
not provider facts; re-check them against the eval set.
