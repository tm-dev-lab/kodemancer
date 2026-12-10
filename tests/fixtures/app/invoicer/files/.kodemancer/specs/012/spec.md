---
id: "012"
title: Export invoices as CSV
status: DRAFT
---

## Context
Accountants need every invoice of an account as one CSV file.

## Approach
A serializer, an export endpoint that streams in pages, a button on the invoice list and a README section.

## Assumptions
- The existing invoice store is the source of truth.

## Global Acceptance Criteria
1. GET /invoices/export returns every invoice of the account as CSV.
2. 80,000 invoices export in under 150 MB of memory.
3. The invoice list's Export button downloads the file from the endpoint.
