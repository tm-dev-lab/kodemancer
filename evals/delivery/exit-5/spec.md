---
id: EXIT5
title: Exit eval, five tasks
status: DRAFT
---

## Context
M2-14 exit eval fixture: a scripted fake writes one file per task; the proof tool checks the files.

## Approach
One file per task, in dependency order.

## Assumptions
- `{tool:check}` resolves to the eval's proof tool on this machine.

## Global Acceptance Criteria
1. Every task file exists with final content.
