---
id: "015"
title: Monthly statement for each customer
status: DRAFT
---

## Context
Customers ask support for a summary of their month; accountants want one document per customer.

## Approach
Collect a month of invoices and payments, lay them out as a PDF, email it on the 1st, and add a download button.

## Assumptions
- The existing invoice store is the source of truth.

## Global Acceptance Criteria
1. Every customer gets one PDF statement per month listing each invoice and payment.
2. A statement for 5,000 invoices is built in under 10 seconds.
3. The customer page has a Statement button that downloads the latest statement.
