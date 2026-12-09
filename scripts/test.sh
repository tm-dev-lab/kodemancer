#!/usr/bin/env bash
# The only way to run tests. Each run gets its own TMPDIR, removed at the end, pass or fail
# (lesson from the previous product: test leftovers filled /tmp with 178 GB).
# Usage: scripts/test.sh [extra dotnet test args, e.g. --filter "FullyQualifiedName~Providers"]
set -uo pipefail
root="$(git rev-parse --show-toplevel)"
run_tmp="$(mktemp -d "${TMPDIR:-/tmp}/kodemancer-test.XXXXXX")"
trap 'rm -rf "$run_tmp"' EXIT
export VSTEST_ARTIFACTS_DIRECTORY="$run_tmp/artifacts" TMPDIR="$run_tmp" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
mkdir -p "$run_tmp/artifacts"
cd "$root"
dotnet test Kodemancer.slnx --nologo --verbosity quiet "$@"
