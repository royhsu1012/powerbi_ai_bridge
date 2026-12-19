#!/bin/sh
# Phase 0 acceptance: the conditions at the end of docs/plan/phase-0-kickoff.md that a program can verify.
# "git guard check" runs this file, locally and in CI.
#
#   accept.sh         judge what is due at the current step
#   accept.sh --all   judge everything as if the phase were finished
#
# Every condition names the step from which it must hold. STEP is the step this branch has finished.
# A condition that is not due yet still runs and prints its result ("later"), but does not fail the check.
# The commit of each step raises STEP and never lowers it; at step 8 everything is due.
# The owner agreed to this on 2026-12-17 (docs/decisions/plan-change-requests.md).
#
# Output is ASCII on purpose, like guard.sh.

STEP=8
LAST_STEP=8

set -u

ROOT=$(git rev-parse --show-toplevel 2>/dev/null) || { echo "accept: not inside a git repository" >&2; exit 1; }
cd "$ROOT" || exit 1

case "${1:-}" in
  "")    ;;
  --all) STEP=$LAST_STEP ;;
  *)     echo "usage: accept.sh [--all]" >&2; exit 2 ;;
esac

# From phase0-baseline.md. Later steps add checks, so the number may only grow.
BASELINE_CLIENT_CHECKS=138

HOST_PROJECT=pbibridge_csharp/pbibridge_csharp.csproj
TEST_PROJECT=tests/Core.Tests/Core.Tests.csproj
CORE_PROJECT=src/Core/Core.csproj
VERDICTS=tests/Core.Tests/verdicts.txt
PROBLEM_LOG=docs/decisions/problem-log.md

CONFIG=GuardCheck
[ -n "${GITHUB_ACTIONS:-}" ] && CONFIG=Release
export DOTNET_CLI_UI_LANGUAGE=en DOTNET_NOLOGO=1

FAILED=0
WHY=""
SCRATCH=$(mktemp -d 2>/dev/null) || { echo "accept: cannot create a temporary folder" >&2; exit 1; }
trap 'rm -rf "$SCRATCH"' EXIT

# item <due-step> <description> <function>
# The function returns 0 = holds, 1 = does not hold, 2 = cannot be judged on this computer. WHY holds the reason.
item() {
  WHY=""
  "$3"; _result=$?
  if   [ "$_result" = 0 ];     then printf 'accept: ok     [step %s] %s\n' "$1" "$2"
  elif [ "$_result" = 2 ];     then printf 'accept: skip   [step %s] %s (%s)\n' "$1" "$2" "$WHY"
  elif [ "$STEP" -ge "$1" ];   then printf 'accept: FAIL   [step %s] %s (%s)\n' "$1" "$2" "$WHY" >&2; FAILED=1
  else                              printf 'accept: later  [step %s] %s (%s)\n' "$1" "$2" "$WHY"
  fi
}

# The input is closed: PowerShell does not exit while its input is open (problem log, P-003).
run() { "$@" < /dev/null > "$SCRATCH/out.txt" 2>&1; }

show_output() { tail -n 40 "$SCRATCH/out.txt" >&2; }

run_ps() {
  for _ps in powershell.exe powershell pwsh; do
    command -v "$_ps" >/dev/null 2>&1 && { run "$_ps" -NoProfile -ExecutionPolicy Bypass -File "$@"; return $?; }
  done
  echo "PowerShell is not on PATH" > "$SCRATCH/out.txt"
  return 1
}

# The solution once it exists; before that the test project, which references the host project.
dotnet_target() {
  for _t in PbiBridge.sln "$TEST_PROJECT" "$HOST_PROJECT"; do
    [ -f "$_t" ] && { echo "$_t"; return 0; }
  done
}

# ---- conditions ----------------------------------------------------------------------------

builds() {
  run dotnet build "$(dotnet_target)" -c "$CONFIG" --nologo -v q && return 0
  show_output; WHY="dotnet build failed"; return 1
}

# Same rule as guard.sh: locally only after the owner has cleared dotnet test with the antivirus. CI always runs them.
tests_pass() {
  [ -f "$TEST_PROJECT" ] || { WHY="there is no $TEST_PROJECT"; return 1; }
  if [ -z "${GITHUB_ACTIONS:-}" ] && [ "$(git config --bool pbi.localTests 2>/dev/null || true)" != true ]; then
    WHY="runs in CI; locally after: git config pbi.localTests true"; return 2
  fi
  run dotnet test "$(dotnet_target)" -c "$CONFIG" --nologo -v q && return 0
  show_output; WHY="dotnet test failed"; return 1
}

# The last line of the script holds two numbers: passed / failed. The words around them arrive in the console's
# code page, so only the digits are read.
client_tests_match_baseline() {
  run_ps tools/Test-BridgeClient.ps1; _exit=$?
  _counts=$(tr -d '\r' < "$SCRATCH/out.txt" |
    LC_ALL=C sed -n 's|^[^0-9/]*\([0-9][0-9]*\)[^0-9/]*/[^0-9/]*\([0-9][0-9]*\)[^0-9/]*$|\1 \2|p' | tail -n 1)
  _passed=${_counts% *}; _failures=${_counts#* }
  if [ -z "$_counts" ]; then show_output; WHY="no result line was found"; return 1; fi
  if [ "$_exit" != 0 ] || [ "$_failures" != 0 ]; then show_output; WHY="$_failures checks failed"; return 1; fi
  [ "$_passed" -ge "$BASELINE_CLIENT_CHECKS" ] && return 0
  WHY="only $_passed checks ran, the baseline has $BASELINE_CLIENT_CHECKS"; return 1
}

# The launcher must rebuild after any source file changed, not only Program.cs.
launcher_scope_is_checked() {
  grep -q '^ *Check "啟動檔 \.bat：比對範圍涵蓋所有 \.cs 與 \.csproj"' tools/Test-BridgeClient.ps1 && return 0
  WHY="tools/Test-BridgeClient.ps1 does not check it yet"; return 1
}

bundle_self_test() {
  run_ps tools/Build-ShareBundle.ps1 -SelfTest && return 0
  show_output; WHY="the self-test failed"; return 1
}

# Core references nothing at all, which rules out TOM, ADOMD, ASP.NET and Windows Forms.
# The unit test on the compiled assembly (step 4) covers what a project file cannot show.
core_has_no_references() {
  [ -f "$CORE_PROJECT" ] || { WHY="there is no $CORE_PROJECT"; return 1; }
  if grep -E '<(Package|Project|Framework)?Reference[ >]|<UseWindowsForms>|<UseWPF>|Microsoft\.NET\.Sdk\.' "$CORE_PROJECT" > "$SCRATCH/out.txt"; then
    show_output; WHY="$CORE_PROJECT references something"; return 1
  fi
  return 0
}

program_is_short() {
  _lines=$(wc -l < pbibridge_csharp/Program.cs | tr -d ' ')
  [ "$_lines" -lt 300 ] && return 0
  WHY="Program.cs has $_lines lines, the limit is 299"; return 1
}

# Compares with the table as it was first committed (step 2). Later steps may add cases, never change or drop one.
verdicts_unchanged() {
  [ -s "$VERDICTS" ] || { WHY="there is no $VERDICTS"; return 1; }
  if tr -d '\r' < "$VERDICTS" | grep -v -E "^[^	]+	(blocked|allowed)$" > "$SCRATCH/out.txt"; then
    show_output; WHY="lines that are not <case-id><TAB>blocked|allowed"; return 1
  fi
  _first=$(git log --diff-filter=A --format=%H -- "$VERDICTS" | tail -n 1)
  [ -n "$_first" ] || return 0      # not committed yet
  tr -d '\r' < "$VERDICTS" > "$SCRATCH/now.txt"
  git show "$_first:$VERDICTS" | tr -d '\r' | grep -v -F -x -f "$SCRATCH/now.txt" > "$SCRATCH/out.txt" || return 0
  show_output; WHY="these cases changed or disappeared since $_first"; return 1
}

# One function defined in the model, one defined by the query itself with DEFINE FUNCTION.
udf_cases_blocked() {
  for _case in udf-in-model udf-in-query; do
    [ -f "$VERDICTS" ] && tr -d '\r' < "$VERDICTS" | grep -F -x -q "$_case	blocked" && continue
    WHY="$_case is not listed as blocked in $VERDICTS"; return 1
  done
  return 0
}

problem_log_is_covered() {
  tr -d '\r' < "$PROBLEM_LOG" | awk '/^```/ { fence = !fence; next } !fence' > "$SCRATCH/log.txt"
  _entries=$(grep -c '^## P-' "$SCRATCH/log.txt")
  sed -n 's/^- 檢查：[ `]*\([^ `]*\).*$/\1/p' "$SCRATCH/log.txt" > "$SCRATCH/paths.txt"
  _paths=$(wc -l < "$SCRATCH/paths.txt" | tr -d ' ')
  [ "$_entries" = "$_paths" ] || { WHY="$_entries entries but $_paths check lines"; return 1; }
  while IFS= read -r _path; do
    [ -e "$_path" ] || { WHY="this check does not exist: $_path"; return 1; }
  done < "$SCRATCH/paths.txt"
  return 0
}

# ---- judge ---------------------------------------------------------------------------------

echo "accept: phase 0, judged at step $STEP of $LAST_STEP"
item 1 "dotnet build has no errors"                              builds
item 2 "dotnet test passes"                                      tests_pass
item 1 "Test-BridgeClient.ps1 matches the baseline"              client_tests_match_baseline
item 3 "Test-BridgeClient.ps1 checks what the launcher compares" launcher_scope_is_checked
item 1 "Build-ShareBundle.ps1 -SelfTest passes"                  bundle_self_test
item 4 "src/Core has no references"                              core_has_no_references
item 6 "Program.cs is under 300 lines"                           program_is_short
item 2 "verdicts from step 2 are unchanged"                      verdicts_unchanged
item 7 "restricted columns inside DAX functions are blocked"     udf_cases_blocked
item 1 "every problem in the log names an existing check"        problem_log_is_covered

[ "$FAILED" = 0 ] || { echo "accept: some conditions that are due do not hold" >&2; exit 1; }
echo "accept: everything that is due holds"
