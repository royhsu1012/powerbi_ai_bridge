#!/bin/sh
# PBI AI Bridge guard - the agent-neutral part.
# It runs inside git and CI, so it applies whichever coding agent (or person) made the change.
#
#   guard.sh setup       one-time setup on this computer
#   guard.sh agent NAME  write the hook registration for an agent that does not read .claude/settings.json
#   guard.sh precommit   called by .githooks/pre-commit
#   guard.sh check       build + offline tests + problem log + phase acceptance
#   guard.sh ci          rules that compare against the base branch (pull requests)
#   guard.sh test        self-test of the guard itself
#
# Output is ASCII on purpose: Windows consoles garble UTF-8 printed by git hooks.

set -u
set -f   # no filename expansion: policy globs must stay as written

ROOT=$(git rev-parse --show-toplevel 2>/dev/null) || { echo "guard: not inside a git repository" >&2; exit 1; }
cd "$ROOT" || exit 1

GUARD_DIR="tools/guard"
POLICY="$GUARD_DIR/policy.txt"
VERDICTS="tests/Core.Tests/verdicts.txt"
PROBLEM_LOG="docs/decisions/problem-log.md"
APPROVALS="docs/decisions/loosening-approvals.md"
LABEL="consent-approved"
FAILED=0
SCRATCH=""                             # not "TMP": that is a Windows variable which git and dotnet rely on

CONFIG=GuardCheck                      # local builds use their own output folder, so a running service never locks them
[ -n "${GITHUB_ACTIONS:-}" ] && CONFIG=Release
export DOTNET_CLI_UI_LANGUAGE=en DOTNET_NOLOGO=1

say()  { printf '%s\n' "$*"; }
fail() { printf 'guard: FAIL  %s\n' "$*" >&2; FAILED=1; }

mktmp() {
  SCRATCH=$(mktemp -d 2>/dev/null) || { echo "guard: cannot create a temporary folder" >&2; exit 1; }
  trap 'rm -rf "$SCRATCH"' EXIT
}

finish() {
  if [ "$FAILED" = 0 ]; then say "guard: all checks passed"; exit 0; fi
  say "guard: some checks failed (see above)" >&2
  exit 1
}

need_policy() {
  [ -f "$POLICY" ] || { echo "guard: $POLICY is missing" >&2; exit 1; }
}

# rules <kind> <policy-file>: print what follows "<kind> " on each rule line
rules() {
  tr -d '\r' < "$2" | sed -n "s/^$1[[:space:]][[:space:]]*//p"
}

# is_managed <path> <policy-file>: true when the path is in a forbid or consent zone
is_managed() {
  for _g in $(rules forbid "$2" | awk '{print $1}') $(rules consent "$2" | awk '{print $1}'); do
    case "$1" in $_g) return 0 ;; esac
  done
  return 1
}

# managed <policy-file> <git-diff-args...>: print the managed files among the files changed in that diff
managed() {
  _pol=$1; shift
  git -c core.quotePath=false diff --name-only --no-renames "$@" | tr -d '\r' | while IFS= read -r _f; do
    [ -n "$_f" ] || continue
    if is_managed "$_f" "$_pol"; then printf '%s\n' "$_f"; continue; fi
    rules consent-added "$_pol" | while read -r _glob _regex; do
      [ -n "$_glob" ] && [ -n "$_regex" ] || continue
      case "$_f" in
        $_glob)
          if git diff -U0 "$@" -- "$_f" | grep -E '^\+[^+]' | grep -E -q -- "$_regex"; then printf '%s\n' "$_f"; fi ;;
      esac
    done
  done | sort -u
}

# run_quiet <label> <command...>: print the output only when the command fails.
# The input is closed: PowerShell does not exit while its input is open, so an agent shell would hang here.
run_quiet() {
  _label=$1; shift
  if "$@" < /dev/null > "$SCRATCH/out.txt" 2>&1; then say "guard: ok    $_label"; return 0; fi
  tail -n 40 "$SCRATCH/out.txt" >&2
  fail "$_label"
  return 1
}

build_target() {
  if [ -f PbiBridge.sln ]; then echo PbiBridge.sln
  elif [ -f pbibridge_csharp/pbibridge_csharp.csproj ]; then echo pbibridge_csharp/pbibridge_csharp.csproj
  fi
}

do_build() {
  _target=$(build_target)
  if [ -z "$_target" ]; then say "guard: skip  build (no project found)"; return 0; fi
  command -v dotnet >/dev/null 2>&1 || { fail "the dotnet SDK is not on PATH"; return 1; }
  run_quiet "build ($_target, $CONFIG)" dotnet build "$_target" -c "$CONFIG" --nologo -v q
}

# Tests always run in CI. Locally they run only after the owner has opted in,
# because running freshly built test assemblies has to be cleared with the antivirus first.
do_tests() {
  [ -f PbiBridge.sln ] || return 0
  if [ -z "${GITHUB_ACTIONS:-}" ] && [ "$(git config --bool pbi.localTests 2>/dev/null || true)" != true ]; then
    say "guard: skip  dotnet test (runs in CI; the owner can enable it here with: git config pbi.localTests true)"
    return 0
  fi
  run_quiet "dotnet test ($CONFIG)" dotnet test PbiBridge.sln -c "$CONFIG" --nologo -v q
}

ps_exe() {
  for _c in powershell.exe powershell pwsh; do
    if command -v "$_c" >/dev/null 2>&1; then echo "$_c"; return 0; fi
  done
  return 1
}

do_script_tests() {
  _ps=$(ps_exe) || { fail "PowerShell is not on PATH, so the offline script tests cannot run"; return 1; }
  if [ -f tools/Test-BridgeClient.ps1 ]; then
    run_quiet "tools/Test-BridgeClient.ps1" "$_ps" -NoProfile -ExecutionPolicy Bypass -File tools/Test-BridgeClient.ps1
  fi
  if [ -f tools/Build-ShareBundle.ps1 ]; then
    run_quiet "tools/Build-ShareBundle.ps1 -SelfTest" "$_ps" -NoProfile -ExecutionPolicy Bypass -File tools/Build-ShareBundle.ps1 -SelfTest
  fi
}

# Every entry "## P-..." in the problem log must name a check that exists:
#   - 檢查：tools/Test-BridgeClient.ps1        (or "- Check: <path>")
check_problem_log() {
  [ -f "$PROBLEM_LOG" ] || return 0
  tr -d '\r' < "$PROBLEM_LOG" | awk '
    function emit_missing() { if (id != "" && !has) print id "\t" }
    /^```/   { fence = !fence; next }
    fence    { next }
    /^## P-/ { emit_missing(); id = $0; sub(/^## +/, "", id); sub(/[ \t].*$/, "", id); has = 0; next }
    /^## /   { emit_missing(); id = ""; next }
    id != "" && /^- / {
      p = ""
      if (index($0, "- 檢查：") == 1)      p = substr($0, length("- 檢查：") + 1)
      else if (index($0, "- 檢查:") == 1)  p = substr($0, length("- 檢查:") + 1)
      else if (index($0, "- Check:") == 1) p = substr($0, length("- Check:") + 1)
      else next
      gsub(/`/, "", p); sub(/^[ \t]+/, "", p); sub(/[ \t].*$/, "", p)
      print id "\t" p; has = 1
    }
    END { emit_missing() }
  ' > "$SCRATCH/problem-log.txt"
  _bad=0
  while IFS='	' read -r _id _path; do
    [ -n "$_id" ] || continue
    if [ -z "$_path" ]; then fail "problem log: $_id has no check line"; _bad=1
    elif [ ! -e "$_path" ]; then fail "problem log: $_id points to a check that does not exist: $_path"; _bad=1
    fi
  done < "$SCRATCH/problem-log.txt"
  [ "$_bad" = 0 ] && say "guard: ok    problem log (every entry names an existing check)"
  return 0
}

# Protection may only get stricter. Each line of the verdict table is "<case-id><TAB>blocked|allowed".
# A case that was blocked on the base branch must still be blocked, unless its id is listed in the approvals file.
check_verdicts() {
  git cat-file -e "$1:$VERDICTS" 2>/dev/null || return 0
  if [ ! -f "$VERDICTS" ]; then fail "$VERDICTS was deleted"; return 0; fi
  git show "$1:$VERDICTS" | tr -d '\r' | awk -F '\t' '$2 == "blocked" { print $1 }' > "$SCRATCH/was-blocked.txt"
  tr -d '\r' < "$VERDICTS" | awk -F '\t' '$2 == "blocked" { print $1 }' > "$SCRATCH/now-blocked.txt"
  : > "$SCRATCH/loosened.txt"
  while IFS= read -r _case; do
    [ -n "$_case" ] || continue
    grep -F -x -q -- "$_case" "$SCRATCH/now-blocked.txt" && continue
    if [ -f "$APPROVALS" ] && grep -F -q -- "$_case" "$APPROVALS"; then continue; fi
    printf '%s\n' "$_case" >> "$SCRATCH/loosened.txt"
  done < "$SCRATCH/was-blocked.txt"
  if [ -s "$SCRATCH/loosened.txt" ]; then
    fail "protection got looser: these cases were blocked on $1 and are not blocked now (or were removed):"
    sed 's/^/         /' "$SCRATCH/loosened.txt" >&2
    say "         The owner can allow this by listing the case ids in $APPROVALS." >&2
  else
    say "guard: ok    protection verdicts (nothing got looser)"
  fi
}

cmd_setup() {
  git config core.hooksPath .githooks
  git config alias.guard '!sh tools/guard/guard.sh'
  for _line in ".githooks/* text eol=lf" "*.sh text eol=lf" "tools/guard/policy.txt text eol=lf"; do
    if [ ! -f .gitattributes ] || ! tr -d '\r' < .gitattributes | grep -F -x -q -- "$_line"; then
      printf '%s\n' "$_line" >> .gitattributes
      say "guard: added to .gitattributes: $_line"
    fi
  done
  say "guard: setup done. Hooks: .githooks   Commands: git guard check | git guard test"
}

# Agent hook registrations. The rules live in policy.txt; these files only say "call tools/guard/hook.ps1".
# Claude Code, Copilot CLI and Cursor (Grok Build) read .claude/settings.json, which is kept in the repository.
# Codex and Gemini CLI read only their own file, so it is generated here when the owner starts using them.
agent_file() {
  case "$1" in
    codex)  echo .codex/hooks.json ;;
    gemini) echo .gemini/settings.json ;;
    cursor) echo .cursor/hooks.json ;;
    *)      return 1 ;;
  esac
}

agent_template() {
  case "$1" in
    codex) cat <<'JSON'
{
  "hooks": {
    "PreToolUse": [
      {
        "matcher": "Bash|apply_patch",
        "hooks": [
          {
            "type": "command",
            "command": "powershell -NoProfile -ExecutionPolicy Bypass -File tools/guard/hook.ps1 -Agent codex",
            "statusMessage": "PBI guard",
            "timeout": 30
          }
        ]
      }
    ]
  }
}
JSON
      ;;
    gemini) cat <<'JSON'
{
  "hooks": {
    "BeforeTool": [
      {
        "matcher": "run_shell_command|write_file|replace|read_file",
        "hooks": [
          {
            "name": "pbi-guard",
            "type": "command",
            "command": "powershell -NoProfile -ExecutionPolicy Bypass -File tools/guard/hook.ps1 -Agent gemini",
            "timeout": 30000,
            "description": "Blocks actions that the PBI AI Bridge development rules forbid"
          }
        ]
      }
    ]
  }
}
JSON
      ;;
    cursor) cat <<'JSON'
{
  "version": 1,
  "hooks": {
    "preToolUse": [
      {
        "command": "powershell -NoProfile -ExecutionPolicy Bypass -File tools/guard/hook.ps1 -Agent cursor",
        "matcher": "Shell|Read|Write|Delete",
        "timeout": 30
      }
    ]
  }
}
JSON
      ;;
  esac
}

cmd_agent() {
  _agent=${1:-}
  _file=$(agent_file "$_agent") || {
    say "usage: guard.sh agent codex | gemini | cursor"
    say "Claude Code, Copilot CLI and Cursor read .claude/settings.json, which is already in the repository."
    say "Use 'cursor' only if Cursor does not pick that file up on this computer."
    exit 2
  }
  if [ -f "$_file" ]; then
    if grep -F -q -- "tools/guard/hook.ps1 -Agent $_agent" "$_file"; then
      say "guard: $_file already calls the guard hook"; exit 0
    fi
    say "guard: $_file exists and does not call the guard hook. Merge this into it by hand:" >&2
    agent_template "$_agent" >&2
    exit 1
  fi
  mkdir -p "$(dirname "$_file")"
  agent_template "$_agent" > "$_file"
  say "guard: wrote $_file. Commit it; the pull request will need the owner's '$LABEL' label."
}

cmd_precommit() {
  need_policy; mktmp
  _branch=$(git symbolic-ref --quiet --short HEAD 2>/dev/null || true)
  case "$_branch" in
    main|master)
      fail "direct commits on '$_branch' are not allowed. Create a branch and open a pull request."
      exit 1 ;;
  esac
  _m=$(managed "$POLICY" --cached)
  if [ -n "$_m" ]; then
    say "guard: NOTE  managed files are staged. The pull request will need the owner's '$LABEL' label:"
    printf '%s\n' "$_m" | sed 's/^/         /'
  fi
  do_build
  do_tests
  finish
}

cmd_check() {
  need_policy; mktmp
  do_build
  do_tests
  do_script_tests
  check_problem_log
  if [ -f "$GUARD_DIR/accept.sh" ]; then
    run_quiet "phase acceptance ($GUARD_DIR/accept.sh)" sh "$GUARD_DIR/accept.sh"
  fi
  finish
}

cmd_ci() {
  need_policy; mktmp
  _base=${PBI_GUARD_BASE:-}
  if [ -z "$_base" ]; then
    say "guard: skip  base-branch rules (PBI_GUARD_BASE is empty: not a pull request)"
  elif ! git rev-parse --verify --quiet "$_base^{commit}" >/dev/null 2>&1; then
    fail "base ref '$_base' was not found (the checkout needs fetch-depth: 0)"
  else
    # Judge with the rules of this branch plus the rules of the base branch,
    # so a pull request cannot relax the rules that judge it.
    cp "$POLICY" "$SCRATCH/policy.txt"
    if git cat-file -e "$_base:$POLICY" 2>/dev/null; then
      printf '\n' >> "$SCRATCH/policy.txt"
      git show "$_base:$POLICY" >> "$SCRATCH/policy.txt"
    fi
    _m=$(managed "$SCRATCH/policy.txt" "$_base...HEAD")
    if [ -z "$_m" ]; then
      say "guard: ok    no managed files changed"
    else
      case ",$(printf '%s' "${PBI_GUARD_LABELS:-}" | tr -d ' ')," in
        *",$LABEL,"*)
          say "guard: ok    managed files changed, approved by the '$LABEL' label:"
          printf '%s\n' "$_m" | sed 's/^/         /' ;;
        *)
          fail "managed files changed. The owner must review them and add the '$LABEL' label to the pull request:"
          printf '%s\n' "$_m" | sed 's/^/         /' >&2 ;;
      esac
    fi
    check_verdicts "$_base"
  fi
  finish
}

case "${1:-}" in
  setup)     cmd_setup ;;
  agent)     cmd_agent "${2:-}" ;;
  precommit) cmd_precommit ;;
  check)     cmd_check ;;
  ci)        cmd_ci ;;
  test)      exec sh "$GUARD_DIR/test.sh" ;;
  *)         echo "usage: guard.sh setup | agent NAME | precommit | check | ci | test" >&2; exit 2 ;;
esac
