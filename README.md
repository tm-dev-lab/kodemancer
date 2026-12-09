# Kodemancer

**The coding agent that proves what it delivered.** A [TM Dev Lab](https://tmdevlab.com) solution.

Kodemancer is a native Windows app that runs coding agents with any model provider, and
integrates only work that is proven: tests run by the app, approval by an independent reviewer
(ideally from another AI lab), and a receipt for every task.

Status: early development (milestone M1, headless core). See [BLUEPRINT.md](BLUEPRINT.md).

Site: kodemancer.tmdevlab.com (soon).

## Build

Requires the .NET 10 SDK.

```bash
dotnet build Kodemancer.slnx
scripts/test.sh
```

Copyright TM Dev Lab. License to be decided; all rights reserved until then.
