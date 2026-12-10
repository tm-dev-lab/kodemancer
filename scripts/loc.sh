#!/usr/bin/env bash
# Size report: lines of C# per project. Informational only.
# Usage: scripts/loc.sh [--tests]
#   raw  = all lines in *.cs (excluding obj/ and bin/)
#   code = non-blank, non-comment lines (// and /* */ lines; /// doc comments count as comments)
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
with_tests=0
for arg in "$@"; do
  case "$arg" in
    --tests) with_tests=1 ;;
    *) echo "usage: scripts/loc.sh [--tests]" >&2; exit 2 ;;
  esac
done

count_file() {
  awk '
    { raw++ }
    {
      line = $0
      sub(/^[ \t\r]+/, "", line); sub(/[ \t\r]+$/, "", line)
      if (inblock) { if (index(line, "*/") > 0) inblock = 0; next }
      if (line == "") next
      if (substr(line, 1, 2) == "//") next
      if (substr(line, 1, 2) == "/*") {
        rest = substr(line, 3)
        if (index(rest, "*/") == 0) inblock = 1
        next
      }
      code++
    }
    END { printf "%d %d\n", raw + 0, code + 0 }
  ' "$1"
}

report() {
  local dir="$1" title="$2" t_raw=0 t_code=0
  echo "== $title =="
  printf '%-40s %10s %10s\n' "Project" "Raw" "Code"
  if [ -d "$root/$dir" ]; then
    while IFS= read -r csproj; do
      local pdir name raw=0 code=0 r c
      pdir="$(dirname "$csproj")"
      name="$(basename "$pdir")"
      while IFS= read -r -d '' f; do
        read -r r c < <(count_file "$f")
        raw=$((raw + r)); code=$((code + c))
      done < <(find "$pdir" \( -name obj -o -name bin \) -prune -o -name '*.cs' -type f -print0 | sort -z)
      printf '%-40s %10d %10d\n' "$name" "$raw" "$code"
      t_raw=$((t_raw + raw)); t_code=$((t_code + code))
    done < <(find "$root/$dir" -mindepth 2 -maxdepth 2 -name '*.csproj' -type f | sort)
  fi
  printf '%-40s %10d %10d\n' "TOTAL" "$t_raw" "$t_code"
}

report src "src"
if [ "$with_tests" -eq 1 ]; then
  echo
  report tests "tests"
fi
