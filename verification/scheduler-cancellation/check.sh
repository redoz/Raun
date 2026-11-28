#!/usr/bin/env bash
# Model-checks each module here with TLC, one rule at a time, and says which hold.
# SchedulerCancellation.tla: why a running step stopped. ScenarioTeardown.tla: the loop and teardown around it.
# Exits 0 when every rule holds, 1 when a rule breaks and prints its path, and 2 when TLC is missing or errored.
# With a module name as the argument, checks only that module.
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
cp "$here"/*.tla "$work/"

status=0
for module in ${1:-SchedulerCancellation ScenarioTeardown}; do
  cfg="$(tr -d '\r' < "$here/$module.cfg")"
  spec="$(sed -n 's/^SPECIFICATION //p' <<< "$cfg")"
  deadlock="$(sed -n 's/^CHECK_DEADLOCK //p' <<< "$cfg")"
  for rule in $(sed -n 's/^INVARIANT //p' <<< "$cfg"); do
    run="$module-$rule"
    printf 'SPECIFICATION %s\nINVARIANT %s\nCHECK_DEADLOCK %s\n' "$spec" "$rule" "${deadlock:-FALSE}" > "$work/$run.cfg"
    (cd "$work" && java -XX:+UseParallelGC -cp "$(native "$jar")" tlc2.TLC -workers 1 \
        -metadir "$(native "$work/meta-$run")" -config "$run.cfg" "$module.tla") > "$work/$run.out" 2>&1 || true
    out="$(tr -d '\r' < "$work/$run.out")"
    if grep -q "No error has been found" <<< "$out"; then
      echo "HOLDS  $module $rule ($(grep -o '[0-9]* distinct states found' <<< "$out" | tail -1))"
    elif grep -qE "Invariant $rule is violated|Deadlock reached" <<< "$out"; then
      echo "BREAKS $module $rule$(grep -q 'Deadlock reached' <<< "$out" && echo ' (deadlock)'), shortest path:"
      grep -E '^State [0-9]+:' <<< "$out" | sed -e 's/ line .*//' -e 's/^/  /'
      [ "$status" -eq 2 ] || status=1
    else
      echo "ERROR  $module $rule: TLC did not finish. Its output ends:"
      tail -20 <<< "$out" | sed 's/^/  /'
      status=2
    fi
  done
done
exit "$status"
