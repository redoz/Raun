#!/usr/bin/env bash
# Model-checks ScenarioAdmission.tla with TLC: every rule in ScenarioAdmission.cfg in one run.
# Exits 0 when every rule holds, 1 when a rule breaks and prints its path, and 2 when TLC is missing or errored.
# With --question, instead asks whether a scenario can start before an earlier one the gate refused,
# and prints the shortest path to that (it can, by design).
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
jar="${TLA2TOOLS:-$HOME/.cache/tlaplus/tla2tools-1.7.4.jar}"
if [ ! -f "$jar" ]; then
  echo "No TLC at $jar." >&2
  echo "Get tla2tools.jar v1.7.4, sha256 936a262061c914694dfd669a543be24573c45d5aa0ff20a8b96b23d01e050e88," >&2
  echo "from https://github.com/tlaplus/tlaplus/releases/tag/v1.7.4 and put it there, or set TLA2TOOLS." >&2
  exit 2
fi

native() { if command -v cygpath > /dev/null; then cygpath -w "$1"; else printf '%s' "$1"; fi; }

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
cp "$here/ScenarioAdmission.tla" "$work/"
tr -d '\r' < "$here/ScenarioAdmission.cfg" > "$work/run.cfg"
if [ "${1:-}" = "--question" ]; then
  { sed -n '/^CONSTANTS/,/^SPECIFICATION/p' "$work/run.cfg"; echo "INVARIANT NoOneOvertakes"; } > "$work/q.cfg"
  mv "$work/q.cfg" "$work/run.cfg"
fi

(cd "$work" && java -XX:+UseParallelGC -cp "$(native "$jar")" tlc2.TLC -workers auto \
    -metadir "$(native "$work/meta")" -config run.cfg ScenarioAdmission.tla) > "$work/out" 2>&1 || true
out="$(tr -d '\r' < "$work/out")"

path() {
  grep -E '^State [0-9]+:|Back to state|Stuttering|^/\\ (uses|capacity|maxPar|pending|running|held) = ' <<< "$out" \
    | sed -e 's/ line .*//' -e 's/^State/\nState/' -e 's/^/  /'
}

if grep -q "No error has been found" <<< "$out"; then
  for rule in $(sed -n 's/^\(INVARIANT\|PROPERTY\) //p' "$work/run.cfg"); do echo "HOLDS  $rule"; done
  grep -o '[0-9]* distinct states found' <<< "$out" | tail -1
  exit 0
fi
rule="$(grep -oE 'Invariant [A-Za-z]+ is violated|Temporal properties were violated' <<< "$out" | head -1 || true)"
if [ -n "$rule" ]; then
  echo "BREAKS $rule. Shortest path:"
  path
  exit 1
fi
echo "ERROR  TLC did not finish. Its output ends:"
tail -20 <<< "$out" | sed 's/^/  /'
exit 2
