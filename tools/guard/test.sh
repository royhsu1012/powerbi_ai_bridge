#!/bin/sh
# Self-test of the guard. It breaks every rule on purpose, inside a throwaway repository,
# and checks that each violation is caught. Run it with: git guard test
#
# Nothing here touches the real working tree: the throwaway repository lives inside .git/.

set -u
set -f

REAL_ROOT=$(git rev-parse --show-toplevel) || exit 1
GITDIR=$(cd "$REAL_ROOT" && git rev-parse --absolute-git-dir) || exit 1
GITDIR=$(cd "$GITDIR" && pwd) || exit 1   # git prints C:/... on Windows, and that colon splits PATH; pwd prints /c/...
unset GIT_DIR GIT_WORK_TREE GIT_INDEX_FILE GIT_PREFIX 2>/dev/null || true
# CI exports the pull request's label and base branch. Every case below sets its own, so drop the caller's:
# otherwise "refused without the label" runs with the label and proves nothing (P-043).
unset PBI_GUARD_LABELS PBI_GUARD_BASE 2>/dev/null || true
exec < /dev/null   # PowerShell does not exit while its input is open; an agent shell leaves it open

WORK="$GITDIR/pbi-guard-selftest"
BOX="$WORK/repo"
STUBS="$WORK/stubs"
LOG="$WORK/log.txt"
PASS=0
FAIL=0
SKIP=0

ok()   { PASS=$((PASS + 1)); printf 'PASS  %s\n' "$1"; }
bad()  { FAIL=$((FAIL + 1)); printf 'FAIL  %s\n' "$1"; [ -f "$LOG" ] && sed 's/^/        /' "$LOG"; }
skip() { SKIP=$((SKIP + 1)); printf 'SKIP  %s\n' "$1"; }

expect_ok()   { _n=$1; shift; if "$@" > "$LOG" 2>&1; then ok "$_n"; else bad "$_n"; fi; }
expect_fail() { _n=$1; shift; if "$@" > "$LOG" 2>&1; then bad "$_n"; else ok "$_n"; fi; }
expect_log()  { if grep -F -q -- "$2" "$LOG"; then ok "$1"; else bad "$1"; fi; }

g() { git -C "$BOX" "$@"; }
guard() { ( cd "$BOX" && PATH="$STUBS:$PATH" sh tools/guard/guard.sh "$@" ); }
commit() { ( cd "$BOX" && PATH="$STUBS:$PATH" git commit -q -m "$1" ); }
setup_commit() { commit "$1" > /dev/null 2>&1 || { echo "selftest: setup commit failed: $1" >&2; exit 1; }; }

# A fresh throwaway repository with the guard installed and one commit on main.
new_box() {
  rm -rf "$WORK"
  mkdir -p "$BOX/tools/guard" "$BOX/.githooks" "$BOX/pbibridge_csharp" "$BOX/docs/plan" "$BOX/docs/decisions" "$STUBS"
  cp "$REAL_ROOT/tools/guard/guard.sh" "$REAL_ROOT/tools/guard/policy.txt" "$REAL_ROOT/tools/guard/test.sh" "$BOX/tools/guard/"
  cp "$REAL_ROOT/.githooks/pre-commit" "$BOX/.githooks/"
  printf '<Project Sdk="Microsoft.NET.Sdk">\n  <ItemGroup>\n    <PackageReference Include="A" Version="1" />\n  </ItemGroup>\n</Project>\n' > "$BOX/pbibridge_csharp/pbibridge_csharp.csproj"
  echo "plan" > "$BOX/docs/plan/productization-plan.md"
  echo "readme" > "$BOX/README.md"
  # Stand-ins for dotnet and PowerShell: they succeed unless a "fail" marker file exists.
  # They also record the input and the TMP variable they were given.
  for _tool in dotnet powershell.exe; do
    cat > "$STUBS/$_tool" <<EOF
#!/bin/sh
cat > "$STUBS/$_tool.stdin"
printf '%s' "\${TMP:-}" > "$STUBS/$_tool.tmp"
[ -f "$STUBS/$_tool.fail" ] && { echo "$_tool: simulated failure"; exit 1; }
exit 0
EOF
    chmod +x "$STUBS/$_tool"
  done
  git init -q "$BOX"
  g symbolic-ref HEAD refs/heads/main
  g config user.name "guard selftest"
  g config user.email "guard@example.invalid"
  g config core.autocrlf false
  g config commit.gpgsign false
  g config core.hooksPath .githooks
  g add -A
  g commit -q --no-verify -m "base"
}

# If the stand-ins are not found, the tests below would run the real tools (or none) and prove nothing.
stand_in_is_used() {
  touch "$STUBS/dotnet.fail"
  _out=$(PATH="$STUBS:$PATH" dotnet --version 2>&1)
  rm -f "$STUBS/dotnet.fail"
  case "$_out" in *"simulated failure"*) return 0 ;; esac
  printf '%s\n' "$_out"
  return 1
}

branch() { g checkout -q -b "$1" main; }

# ---------------------------------------------------------------------------------------------
echo "== commit time =="
new_box
expect_ok "the stand-in tools are found before the real ones" stand_in_is_used
echo "x" >> "$BOX/README.md"; g add -A
expect_fail "a commit on main is refused" commit "on main"

branch work1
expect_ok "a commit on a branch passes when the build passes" commit "on branch"

echo "y" >> "$BOX/README.md"; g add -A
touch "$STUBS/dotnet.fail"
expect_fail "a commit is refused when the build fails" commit "broken build"
rm -f "$STUBS/dotnet.fail"

mkdir -p "$BOX/.claude"; echo "{}" > "$BOX/.claude/settings.json"; g add -A
expect_ok "a commit that touches a managed file passes locally" commit "managed"
expect_log "and the commit prints a note that the pull request needs the label" "consent-approved"

# ---------------------------------------------------------------------------------------------
echo "== merge time: managed files =="
new_box
branch free
echo "x" >> "$BOX/README.md"; g add -A; setup_commit "free change"
expect_ok "a change outside the managed zones needs no label" env PBI_GUARD_BASE=main sh -c "cd '$BOX' && sh tools/guard/guard.sh ci"

new_box
branch hooks
echo "# changed" >> "$BOX/.githooks/pre-commit"; g add -A; setup_commit "touch hook"
expect_fail "a change to a guard file is refused without the label" env PBI_GUARD_BASE=main sh -c "cd '$BOX' && sh tools/guard/guard.sh ci"
expect_ok "the same change passes with the label" env PBI_GUARD_BASE=main PBI_GUARD_LABELS="bug,consent-approved" sh -c "cd '$BOX' && sh tools/guard/guard.sh ci"

new_box
branch plan
echo "edited" >> "$BOX/docs/plan/productization-plan.md"; g add -A; setup_commit "touch plan"
expect_fail "a change to the exported plan is refused without the label" env PBI_GUARD_BASE=main sh -c "cd '$BOX' && sh tools/guard/guard.sh ci"

new_box
branch relax
grep -v 'productization-plan' "$BOX/tools/guard/policy.txt" > "$BOX/tools/guard/policy.new"; mv "$BOX/tools/guard/policy.new" "$BOX/tools/guard/policy.txt"
echo "edited" >> "$BOX/docs/plan/productization-plan.md"; g add -A; setup_commit "relax the policy and use it"
expect_fail "a pull request cannot relax the rules that judge it" env PBI_GUARD_BASE=main sh -c "cd '$BOX' && sh tools/guard/guard.sh ci"
expect_log "the base branch rule still catches the file" "docs/plan/productization-plan.md"

new_box
branch rename
g mv .githooks/pre-commit .githooks/pre-commit.off; setup_commit "rename a guard file"
expect_fail "renaming a guard file away is refused without the label" env PBI_GUARD_BASE=main sh -c "cd '$BOX' && sh tools/guard/guard.sh ci"

new_box
branch pkg
sed 's|  </ItemGroup>|    <PackageReference Include="B" Version="2" />\n  </ItemGroup>|' "$BOX/pbibridge_csharp/pbibridge_csharp.csproj" > "$BOX/p.new"; mv "$BOX/p.new" "$BOX/pbibridge_csharp/pbibridge_csharp.csproj"
g add -A; setup_commit "add a package"
expect_fail "adding a package reference is refused without the label" env PBI_GUARD_BASE=main sh -c "cd '$BOX' && sh tools/guard/guard.sh ci"

new_box
branch csproj
sed 's|<Project Sdk="Microsoft.NET.Sdk">|<Project Sdk="Microsoft.NET.Sdk">\n  <PropertyGroup><Nullable>enable</Nullable></PropertyGroup>|' "$BOX/pbibridge_csharp/pbibridge_csharp.csproj" > "$BOX/p.new"; mv "$BOX/p.new" "$BOX/pbibridge_csharp/pbibridge_csharp.csproj"
g add -A; setup_commit "other project change"
expect_ok "a project change that adds no package needs no label" env PBI_GUARD_BASE=main sh -c "cd '$BOX' && sh tools/guard/guard.sh ci"

# ---------------------------------------------------------------------------------------------
echo "== merge time: protection may only get stricter =="
verdict_box() {
  new_box
  mkdir -p "$BOX/tests/Core.Tests"
  printf 'case-a\tblocked\ncase-b\tblocked\ncase-c\tallowed\n' > "$BOX/tests/Core.Tests/verdicts.txt"
  g add -A; g commit -q --no-verify -m "verdicts"
  branch "$1"
}
run_ci() { env PBI_GUARD_BASE=main PBI_GUARD_LABELS="${1:-}" sh -c "cd '$BOX' && sh tools/guard/guard.sh ci"; }

verdict_box stricter
printf 'case-a\tblocked\ncase-b\tblocked\ncase-c\tblocked\ncase-d\tallowed\n' > "$BOX/tests/Core.Tests/verdicts.txt"; g add -A; setup_commit "stricter"
expect_ok "stricter verdicts and new cases pass" run_ci

verdict_box looser
printf 'case-a\tallowed\ncase-b\tblocked\ncase-c\tallowed\n' > "$BOX/tests/Core.Tests/verdicts.txt"; g add -A; setup_commit "looser"
expect_fail "a blocked case that becomes allowed is refused" run_ci
expect_log "and the case is named" "case-a"

verdict_box removed
printf 'case-a\tblocked\ncase-c\tallowed\n' > "$BOX/tests/Core.Tests/verdicts.txt"; g add -A; setup_commit "removed"
expect_fail "removing a blocked case is refused" run_ci

verdict_box approved
printf 'case-a\tallowed\ncase-b\tblocked\ncase-c\tallowed\n' > "$BOX/tests/Core.Tests/verdicts.txt"
printf -- '- case-a: approved by the owner\n' > "$BOX/docs/decisions/loosening-approvals.md"; g add -A; setup_commit "approved loosening"
expect_fail "an approval written into the approvals file still needs the label" run_ci
expect_ok "with the approval and the label it passes" run_ci consent-approved

# ---------------------------------------------------------------------------------------------
echo "== checks =="
new_box
branch log
expect_ok "check passes on a clean repository" guard check

# PowerShell does not exit while its input is open, so a check started by an agent would hang forever.
check_with_open_input() { echo marker | guard check && [ ! -s "$STUBS/dotnet.stdin" ]; }
expect_ok "the tools that check runs are not connected to its input" check_with_open_input

# TMP belongs to Windows: git and dotnet put their temporary files there.
check_keeps_tmp() { ( TMP=/tmp; export TMP; guard check ) && [ "$(cat "$STUBS/dotnet.tmp")" = /tmp ]; }
expect_ok "check does not change the TMP variable of the tools it runs" check_keeps_tmp

printf '# log\n\n## P-001 launcher did not rebuild\n- cause: x\n' > "$BOX/docs/decisions/problem-log.md"
expect_fail "a problem without a check is refused" guard check

printf '# log\n\n## P-001 launcher did not rebuild\n- Check: tools/guard/missing.ps1\n' > "$BOX/docs/decisions/problem-log.md"
expect_fail "a problem whose check does not exist is refused" guard check

printf '# log\n\n## P-001 launcher did not rebuild\n- \346\252\242\346\237\245\357\274\232`tools/guard/guard.sh`\n\n## P-002 other\n- Check: README.md (new item)\n' > "$BOX/docs/decisions/problem-log.md"
expect_ok "problems that name existing checks pass" guard check

printf '# log\n\nFormat:\n\n```\n## P-000 example inside a code block\n- cause: x\n```\n' > "$BOX/docs/decisions/problem-log.md"
expect_ok "an example inside a code block is not an entry" guard check

touch "$BOX/tools/Test-BridgeClient.ps1"; touch "$STUBS/powershell.exe.fail"
expect_fail "check fails when an offline script test fails" guard check
rm -f "$STUBS/powershell.exe.fail"

printf 'exit 1\n' > "$BOX/tools/guard/accept.sh"
expect_fail "check fails when the phase acceptance script fails" guard check
rm -f "$BOX/tools/guard/accept.sh"

echo "== agent registrations =="
new_box
branch agents
expect_ok "an agent registration is generated on request" guard agent codex
if grep -F -q -- "tools/guard/hook.ps1 -Agent codex" "$BOX/.codex/hooks.json" 2>/dev/null; then ok "the generated file calls the guard hook"; else : > "$LOG"; bad "the generated file calls the guard hook"; fi
expect_ok "generating it again changes nothing" guard agent codex
mkdir -p "$BOX/.gemini"; echo '{"theme":"dark"}' > "$BOX/.gemini/settings.json"
expect_fail "an existing settings file is never overwritten" guard agent gemini
if grep -F -q -- '"theme":"dark"' "$BOX/.gemini/settings.json"; then ok "and its content is left alone"; else : > "$LOG"; bad "and its content is left alone"; fi
expect_fail "an unknown agent name is refused" guard agent nobody

rm -rf "$WORK"

# ---------------------------------------------------------------------------------------------
echo "== agent hook =="
cd "$REAL_ROOT" || exit 1
LOG="$GITDIR/pbi-guard-selftest.log"
PS=""
for _c in powershell.exe powershell pwsh; do
  if command -v "$_c" >/dev/null 2>&1; then PS=$_c; break; fi
done
if [ -z "$PS" ]; then
  if [ -n "${GITHUB_ACTIONS:-}" ]; then : > "$LOG"; bad "PowerShell is required in CI to test the agent hook"
  else skip "agent hook tests (PowerShell is not installed here)"; fi
else
  expect_ok "hook.ps1 passes its own cases" "$PS" -NoProfile -ExecutionPolicy Bypass -File tools/guard/hook.ps1 -SelfTest
  printf '%s' '{"tool_name":"Bash","tool_input":{"command":"git status"}}' > "$GITDIR/pbi-guard-in.json"
  expect_ok "end to end: a harmless command is allowed (exit 0)" sh -c "'$PS' -NoProfile -ExecutionPolicy Bypass -File tools/guard/hook.ps1 -Agent claude < '$GITDIR/pbi-guard-in.json'"
  printf '%s' '{"tool_name":"Bash","tool_input":{"command":"taskkill /IM notepad.exe"}}' > "$GITDIR/pbi-guard-in.json"
  "$PS" -NoProfile -ExecutionPolicy Bypass -File tools/guard/hook.ps1 -Agent claude < "$GITDIR/pbi-guard-in.json" > "$LOG" 2>&1
  if [ $? -eq 2 ]; then ok "end to end: a forbidden command is blocked (exit 2)"; else bad "end to end: a forbidden command is blocked (exit 2)"; fi
  rm -f "$GITDIR/pbi-guard-in.json"
fi

# Registrations that exist in this repository must point at the guard hook.
for _pair in "claude:.claude/settings.json" "codex:.codex/hooks.json" "gemini:.gemini/settings.json" "cursor:.cursor/hooks.json"; do
  _name=${_pair%%:*}; _path=${_pair#*:}
  [ -f "$_path" ] || continue
  : > "$LOG"
  if grep -F -q -- "hook.ps1" "$_path" && grep -F -q -- "-Agent $_name" "$_path"; then ok "$_path calls the guard hook"; else bad "$_path calls the guard hook"; fi
done

LEGACY=".claude/hooks/guard-data-access.ps1"
if [ -f "$LEGACY" ]; then
  : > "$LOG"
  _missing=0
  tr -d '\r' < "$LEGACY" | sed -n "s/^[[:space:]]*Pattern = '\(.*\)'[[:space:]]*$/\1/p" > "$GITDIR/pbi-guard-patterns.txt"
  while IFS= read -r _pat; do
    [ -n "$_pat" ] || continue
    grep -F -q -- "$_pat" tools/guard/policy.txt || { _missing=1; printf 'not in policy.txt: %s\n' "$_pat" >> "$LOG"; }
  done < "$GITDIR/pbi-guard-patterns.txt"
  rm -f "$GITDIR/pbi-guard-patterns.txt"
  if [ "$_missing" = 0 ]; then ok "every data-access rule of the Claude hook is also in policy.txt"; else bad "every data-access rule of the Claude hook is also in policy.txt"; fi
else
  skip "data-access rule comparison ($LEGACY not found)"
fi
rm -f "$LOG"

echo
echo "result: $PASS passed, $FAIL failed, $SKIP skipped"
[ "$FAIL" = 0 ]
