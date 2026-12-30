#!/bin/sh
# Builds and runs the test suites, several at a time: tools/test.sh [name...], e.g. "tools/test.sh Paks Manager". Without
# names all of them except Online, which needs the internet. A suite that fails is run once more on its own, because a few
# tests have a time limit that a busy computer misses; that is reported, not hidden. TEST_ARGS is passed on to the suites, e.g.
# "-class RonMods.Paks.Tests.PakPriorityTests". A suite in which no test ran has not passed: a name in TEST_ARGS that no longer
# exists, or tests that were all skipped. Works on macOS, Linux and Windows (Git Bash).
cd "$(dirname "$0")/.." || exit 1
export PATH="$HOME/.dotnet:$PATH" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 MSBUILDDISABLENODEREUSE=1 NO_COLOR=1
work="${RONMODS_BUILD:-${TMPDIR:-/tmp}/ronmods-build}/test"
logs="$work/logs"
rm -rf "$logs"; mkdir -p "$logs"
names="$*"
[ -n "$names" ] || names=$(ls -d tests/RonMods.*.Tests | sed 's/.*RonMods\.//;s/\.Tests$//' | grep -v '^Online$')

for n in $names; do
  # One after the other: they share the projects below src.
  dotnet build "tests/RonMods.$n.Tests" --artifacts-path "$work/out" -v q > "$logs/$n.build.log" 2>&1 || { grep -E "error" "$logs/$n.build.log" | sort -u | head -20; echo "BUILD FAILED: $n"; exit 1; }
done

run() {
  from=$(date +%s)
  dotnet run --no-build --project "tests/RonMods.$1.Tests" --artifacts-path "$work/out" -- -longRunning 60 $TEST_ARGS > "$logs/$1.log" 2>&1; echo $? > "$logs/$1.exit"
  echo "  $1 ran for $(($(date +%s) - from)) s"
}
said() { grep -aoE "Total: [0-9]+, Errors: [0-9]+, Failed: [0-9]+, Skipped: [0-9]+" "$logs/$1.log" | tail -1; }
# How many tests ran. 0 when that is not in the log; without any test the line has nothing but "Total: 0".
ran() { said "$1" | tr -d ',' | awk '{ n = $2 - $8 } END { print n + 0 }'; }
running=0
for n in $names; do
  run "$n" &
  running=$((running + 1))
  if [ $running -ge "${JOBS:-4}" ]; then wait; running=0; fi
done
wait

bad=""
for n in $names; do
  note=""
  if [ "$(cat "$logs/$n.exit")" != 0 ]; then
    cp "$logs/$n.log" "$logs/$n.first.log"; run "$n"
    if [ "$(cat "$logs/$n.exit")" = 0 ]; then note=" (failed among others, passed alone: $(grep -a "\[FAIL\]" "$logs/$n.first.log" | sed 's/^ *//' | head -3 | tr '\n' ' '))"
    else bad="$bad $n"; grep -a "\[FAIL\]" -A 14 "$logs/$n.log" | head -80; fi
  fi
  if [ "$(cat "$logs/$n.exit")" = 0 ] && [ "$(ran "$n")" -le 0 ]; then note="$note NO TEST RAN${TEST_ARGS:+ with TEST_ARGS=$TEST_ARGS}"; bad="$bad $n"; fi
  echo "$n: $(said "$n")$note"
done
[ -z "$bad" ] || { echo "FAILED:$bad"; exit 1; }
echo "all passed"
