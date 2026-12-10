---
id: "011"
title: Rate-limit login attempts
status: DRAFT
---

## Context
Brute-force attempts reach the login endpoint unthrottled.

## Approach
Count failures per account and address, lock out for a while, and tell the user.

## Assumptions
- The existing invoice store is the source of truth.

## Global Acceptance Criteria
1. Ten failed logins within a minute lock the account for 15 minutes.
