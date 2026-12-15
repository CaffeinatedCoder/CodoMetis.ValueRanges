#!/usr/bin/env bash
# PreToolUse gate for Bash: refuses the raw toolchain commands that tools/verdict.sh owns --
# `dotnet build`, `dotnet test`, `dotnet msbuild` and `dotnet run tools/oracles.cs seeds` -- and points
# at the script, so every session gets the short verdict and the load rules (docs/testing.md#running-tests-as-an-agent).
#
# DISABLED BY DEFAULT. The hook is registered in .claude/settings.json and does nothing until the
# maintainer switches it on, because sessions that are mid-task still run the raw commands. Either:
#
#   touch ~/.cache/valueranges-verdict/guard-on     # on, for every session on this machine, at once
#   rm ~/.cache/valueranges-verdict/guard-on        # off again
#   VALUERANGES_VERDICT_GUARD=1 claude              # on, for the sessions started with it
#
# Exit 0 allows the call; exit 2 refuses it and hands stderr to the agent. A command is cut into
# segments at ; && || | and newlines, and each segment is matched after leading VAR=value words, so
# `cd x && dotnet test` is refused while `echo dotnet test` is not. `dotnet pack`, `dotnet run
# tools/changelog.cs` and `dotnet run tools/oracles.cs status|clones|pg-surface` stay allowed.
# A command that quotes the words inside a string argument is not seen; the guard stops the habit, it
# is not a sandbox.

switch_file="${HOME:-/nonexistent}/.cache/valueranges-verdict/guard-on"
if [ "${VALUERANGES_VERDICT_GUARD:-}" != 1 ] && [ ! -e "$switch_file" ]; then exit 0; fi

command -v jq >/dev/null 2>&1 || exit 0
command=$(jq -r '.tool_input.command // empty' 2>/dev/null)
[ -n "$command" ] || exit 0

hit=$(printf '%s\n' "$command" | sed -e 's/&&/\n/g' -e 's/||/\n/g' -e 's/[;|]/\n/g' | awk '
    { s = $0; sub(/^[ \t(]+/, "", s)
      while (s ~ /^[A-Za-z_][A-Za-z0-9_]*=[^ \t]*[ \t]+/) sub(/^[A-Za-z_][A-Za-z0-9_]*=[^ \t]*[ \t]+/, "", s)
      if (s ~ /^dotnet[ \t]+(build|test|msbuild)([ \t)]|$)/) { print s; exit }
      if (s ~ /^dotnet[ \t]+run[ \t]+(.*[ \t])?(\.\/)?tools\/oracles\.cs[ \t]+seeds([ \t)]|$)/) { print s; exit }
    }')
[ -n "$hit" ] || exit 0

cat >&2 <<EOM
Refused: raw dotnet build/test and the seed run do not run from here. tools/verdict.sh runs them with
the CLI in English, keeps the full log under .git/, takes the machine-wide lock for containers and
seed runs (one at a time across all sessions), and prints a verdict of about 15 lines:

  tools/verdict.sh build
  tools/verdict.sh fast                                   # build + conventions + the two EF translation projects
  tools/verdict.sh test <project> [--filter <expr>] [--pg 16|18]
  tools/verdict.sh touched <integration-class>...         # on PostgreSQL 16
  tools/verdict.sh seeds <name>...                        # by name; the full proof is the release gate's

Full integration runs belong to CI (PostgreSQL 16 and 18 on every push). Refused: $hit
EOM
exit 2
