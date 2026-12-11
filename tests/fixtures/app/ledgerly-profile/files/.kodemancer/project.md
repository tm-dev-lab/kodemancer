---
profile: 1
analyzed_commit: 0000000000000000000000000000000000000000
analyzed_at: 2026-12-10T14:01:00Z
files: 22
reviewed: false
seconds: 190
usd: 0.84
---
# About this project

Written by Kodemancer's project analysis from this repository's own files. The planner reads it for every feature. Change it by asking in the app.

## What it is
A web app for small businesses to send invoices and track payments. A server part (the API) and a browser part share the same data types. Data is kept in a PostgreSQL database.

## Layout
api/ holds the server and its tests; web/ holds the browser part.

## How it builds and proves itself
- Install: yarn install --frozen-lockfile
- Run the tests: yarn test
- Check style: yarn lint
- Database tests: yarn workspace api test:db

The database tests need Docker running on this PC.

## Conventions
Uses yarn, never npm. Server errors follow one shared format. The browser part is written as small React function components.

## Proposed commands
- yarn install --frozen-lockfile
- yarn test
- yarn lint
- git status

## Notes from other AI tools
Read as they are, never changed:
- AGENTS.md: overview and tests
- CLAUDE.md: code style
- .cursor/rules/api.mdc: error format
- .cursor/rules/style.mdc: components
- .cursor/rules/tests.mdc: database tests

## Open question
Your notes say the project uses yarn, but there is also a file that npm creates. Which one should the AI use?

- yarn, as the notes say (recommended)
- npm
