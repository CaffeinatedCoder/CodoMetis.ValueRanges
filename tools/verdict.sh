#!/usr/bin/env bash
# tools/verdict.sh -- runs the dotnet toolchain and prints a verdict, not the transcript.
#
# Why it exists: every agent session ran `dotnet build` / `dotnet test` / `dotnet run tools/oracles.cs
# seeds` itself and filtered the output ad hoc (this machine's CLI prints German: "0 Fehler",
# "Bestanden!"), and several sessions ran full integration suites and seed proofs at the same time.
# This script owns those runs. It pins the CLI to English, runs the command with its output in a log,
# reads the exit code of the command itself, reads test outcomes from the .trx file (never from a
# string in the console), and prints at most about 15 lines. Success is never concluded from the
# absence of an error string: a pass needs exit 0 *and* a result file that counted tests (or, for a
# build, exit 0 and no error line).
#
# The load rules (maintainer, 2026-12-16): no full integration run locally -- CI runs both projects on
# PostgreSQL 16 and 18 for every push; locally only build, conventions, EF translation, the touched
# integration classes on PostgreSQL 16 and seeds by name; one test process at a time; the full seed
# proof once, before the tag. A run that starts containers or a seed run takes a machine-wide lock
# (all worktrees, all sessions) and waits for it, visibly.
#
# Usage:
#   tools/verdict.sh build
#   tools/verdict.sh test <project> [--filter <expr>] [--pg 16|18] [--ef-float <ef> <npgsql>]
#   tools/verdict.sh fast
#   tools/verdict.sh touched <class-name>...
#   tools/verdict.sh seeds <name>...
#   tools/verdict.sh full --i-am-the-gate
#
# <project> is a folder under test/ or one of: unit, nodatime, conventions, ef, efnodatime, schemakit,
# aspnet (no database) and integration, infinity (live PostgreSQL, locked).
#
# Exit 0 is a pass, 1 a failed verdict, 2 a usage or environment error. The full log of the last step
# is .git/.../verdict-last.log of the worktree you run it in. Environment: VERDICT_LOCK_TIMEOUT
# (seconds to wait for the lock, default 3600), VERDICT_LOCK_POLL (seconds between looks, default 5),
# VALUERANGES_VERDICT_LOCK_DIR (lock location), VERDICT_STATE_DIR (where the log and results go).
#
# Written for bash 3.2 (macOS) and the Linux CI image.

# ---- repository root: walk up to the slnx marker, never a positional ../.. ---------------------------

here=$(CDPATH= cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)
root=$here
while [ ! -f "$root/CodoMetis.ValueRanges.slnx" ]; do
    parent=$(dirname -- "$root")
    if [ "$parent" = "$root" ]; then echo 'verdict.sh: CodoMetis.ValueRanges.slnx not found above the script' >&2; exit 2; fi
    root=$parent
done
cd "$root" || exit 2

gitdir=${VERDICT_STATE_DIR:-$(git rev-parse --absolute-git-dir 2>/dev/null)} || gitdir="$root/.git"
[ -n "$gitdir" ] || gitdir="$root/.git"
mkdir -p "$gitdir" 2>/dev/null
log="$gitdir/verdict-last.log"
trxdir="$gitdir/verdict-trx"

# ---- environment the runs depend on --------------------------------------------------------------------

export DOTNET_CLI_UI_LANGUAGE=en DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 CI=true
if [ -z "${DOCKER_HOST:-}" ] && [ -S "$HOME/.orbstack/run/docker.sock" ]; then
    export DOCKER_HOST="unix://$HOME/.orbstack/run/docker.sock"
fi

usage() {
    sed -n '/^# Usage:/,/^# Exit 0/p' "$0" | sed -e '$d' -e 's/^# \{0,1\}//' >&2
    exit "${1:-2}"
}

rel() { case $1 in "$root"/*) printf '%s' "${1#"$root"/}" ;; *) printf '%s' "$1" ;; esac; }

# ---- the machine-wide lock ---------------------------------------------------------------------------------

lock_dir=${VALUERANGES_VERDICT_LOCK_DIR:-${HOME:-${TMPDIR:-/tmp}}/.cache/valueranges-verdict/lock}
lock_held=no
child=""

started_at() { ps -o lstart= -p "$1" 2>/dev/null | sed 's/^ *//; s/ *$//'; }

release_lock() {
    if [ "$lock_held" = yes ] && [ "$(cat "$lock_dir/pid" 2>/dev/null)" = "$$" ]; then
        rm -rf "$lock_dir"
    fi
    lock_held=no
}

on_exit() {
    if [ -n "$child" ]; then kill "$child" 2>/dev/null; wait "$child" 2>/dev/null; fi
    release_lock
}
trap on_exit EXIT
trap 'exit 130' INT
trap 'exit 143' TERM HUP

holder_alive() { # the lock directory's holder is a live process that has not been replaced by a pid reuse
    pid=$(cat "$lock_dir/pid" 2>/dev/null) || return 1
    [ -n "$pid" ] && kill -0 "$pid" 2>/dev/null || return 1
    [ "$(started_at "$pid")" = "$(cat "$lock_dir/started" 2>/dev/null)" ]
}

holder_text() {
    pid=$(cat "$lock_dir/pid" 2>/dev/null)
    since=$(cat "$lock_dir/since" 2>/dev/null)
    now=$(date +%s)
    mins=$(( (now - ${since:-$now}) / 60 ))
    printf 'pid %s, %s, in %s, for %s min' "$pid" "$(cat "$lock_dir/command" 2>/dev/null)" "$(cat "$lock_dir/worktree" 2>/dev/null)" "$mins"
}

take_lock() { # $1 = command text
    mkdir -p "$(dirname -- "$lock_dir")"
    timeout=${VERDICT_LOCK_TIMEOUT:-3600}
    poll=${VERDICT_LOCK_POLL:-5}
    waited=0; told=-60
    while :; do
        if mkdir "$lock_dir" 2>/dev/null; then
            printf '%s' "$$" > "$lock_dir/pid"
            started_at "$$" > "$lock_dir/started"
            date +%s > "$lock_dir/since"
            printf '%s' "$1" > "$lock_dir/command"
            printf '%s' "$root" > "$lock_dir/worktree"
            lock_held=yes
            return 0
        fi
        if ! holder_alive; then
            # Stale: move it aside atomically, then check that what we moved is the dead holder's and
            # not a lock another waiter took in the meantime.
            aside="$lock_dir.stale.$$"
            if mv "$lock_dir" "$aside" 2>/dev/null; then
                p=$(cat "$aside/pid" 2>/dev/null)
                if [ -n "$p" ] && kill -0 "$p" 2>/dev/null && [ "$(started_at "$p")" = "$(cat "$aside/started" 2>/dev/null)" ]; then
                    mv "$aside" "$lock_dir" 2>/dev/null || rm -rf "$aside"
                else
                    echo "lock: removed a stale lock (pid ${p:-?} is gone)"
                    rm -rf "$aside"
                fi
            fi
            continue
        fi
        if [ $((waited - told)) -ge 60 ]; then
            echo "waiting for $(holder_text) (one container or seed run at a time on this machine)"
            told=$waited
        fi
        if [ "$waited" -ge "$timeout" ]; then
            echo "lock: gave up after ${timeout}s waiting for $(holder_text)" >&2
            exit 2
        fi
        sleep "$poll"
        waited=$((waited + poll))
    done
}

# ---- running a command with its output in the log ---------------------------------------------------------

rc=0
run() { # run <command...>: the output goes to the log, the exit code of the command itself to $rc
    "$@" > "$log" 2>&1 &
    child=$!
    wait "$child"
    rc=$?
    child=""
}

# ---- build --------------------------------------------------------------------------------------------------

# One block per error code: the first site and message, how many distinct sites. MSBuild prints a
# diagnostic once per referencing project and once in its summary; the trailing [X.csproj] comes off
# before the dedup.
build_errors() {
    grep -E ' error [A-Za-z]+[0-9]+:' "$log" | sed -e 's/^[[:space:]]*//' -e 's/ \[[^]]*\]$//' | sort -u |
        awk -v root="$root/" '
        {
            if (!match($0, /error [A-Za-z]+[0-9]+:/)) next
            pre = substr($0, 1, RSTART - 1); code = substr($0, RSTART + 6, RLENGTH - 7); msg = substr($0, RSTART + RLENGTH + 1)
            sub(/[: ]+$/, "", pre)
            if (index(pre, root) == 1) pre = substr(pre, length(root) + 1)
            if (match(pre, /\([0-9]+,[0-9]+\)$/)) { pos = substr(pre, RSTART + 1, RLENGTH - 2); sub(/,.*/, "", pos); pre = substr(pre, 1, RSTART - 1) ":" pos }
            if (!(code in n)) { order[++k] = code; first[code] = pre "  " msg }
            n[code]++
        }
        END {
            for (i = 1; i <= k; i++) { c = order[i]; printf "%s\t%s\t%d\n", c, first[c], n[c] }
        }'
}

report_build() { # $1 = label, $2 = elapsed seconds
    errs=$(build_errors)
    if [ "$rc" -eq 0 ] && [ -z "$errs" ]; then
        warns=$(grep -cE ' warning [A-Za-z]+[0-9]+:' "$log")
        echo "BUILD OK -- $1, ${2}s${warns:+, $warns warning lines}"
        return 0
    fi
    if [ -n "$errs" ]; then
        codes=$(printf '%s\n' "$errs" | wc -l | tr -d ' ')
        echo "BUILD FAILED -- $1: $codes error code(s) (exit $rc)"
        printf '%s\n' "$errs" | head -8 | awk -F'\t' '{ m = $2; if (length(m) > 170) m = substr(m, 1, 167) "..."; printf "  %s  %s%s\n", $1, m, ($3 > 1 ? "  (x" $3 " sites)" : "") }'
        [ "$codes" -gt 8 ] && echo "  ... and $((codes - 8)) more codes"
    else
        echo "BUILD FAILED -- $1: exit $rc and no 'error CODE:' line; last lines of the log:"
        tail -6 "$log" | cut -c1-170 | sed 's/^/  /'
    fi
    echo "log: $(rel "$log")"
    return 1
}

# build <target> <label> [extra msbuild args...]
do_build() {
    target=$1; label=$2; shift 2
    echo "\$ dotnet build $(rel "$target")${*:+ $*}"
    start=$SECONDS
    run dotnet build "$target" -nologo -v q "$@"
    report_build "$label" $((SECONDS - start))
}

# ---- test ---------------------------------------------------------------------------------------------------

# Counters of one or more .trx files: "total passed failed notexecuted"; 0 files -> all zero.
trx_counts() {
    cat "$@" 2>/dev/null | awk '
        match($0, /<Counters [^>]*>/) {
            c = substr($0, RSTART, RLENGTH)
            t += attr(c, "total"); p += attr(c, "passed"); f += attr(c, "failed"); n += attr(c, "notExecuted")
        }
        function attr(s, name,   m) { if (match(s, name "=\"[0-9]+\"")) { m = substr(s, RSTART + length(name) + 2, RLENGTH - length(name) - 3); return m + 0 } return 0 }
        END { printf "%d %d %d %d\n", t, p, f, n }'
}

# One row per failed test: name <TAB> the first two non-empty lines of its message (the first is often
# only "Assertion failed.").
trx_failures() {
    cat "$@" 2>/dev/null | awk '
        function unesc(s) { gsub(/&lt;/, "<", s); gsub(/&gt;/, ">", s); gsub(/&quot;/, "\"", s); gsub(/&apos;/, "\047", s); gsub(/&#xD;|\r/, "", s); gsub(/&amp;/, "\\&", s); return s }
        function emit(   k, i, out, lines) {
            k = split(buf, lines, "\n"); out = ""; i = 0
            for (j = 1; j <= k && i < 2; j++) { l = lines[j]; sub(/^[[:space:]]+/, "", l); if (l != "") { out = out (i ? " / " : "") l; i++ } }
            printf "%s\t%s\n", unesc(name), unesc(i ? out : "(no message)")
            bad = 0; inmsg = 0
        }
        /<UnitTestResult / {
            name = ""; bad = 0; inmsg = 0
            if (match($0, /testName="[^"]*"/)) name = substr($0, RSTART + 10, RLENGTH - 11)
            if ($0 ~ /outcome="Failed"/) bad = 1
            next
        }
        bad && !inmsg && /<Message>/ { s = $0; sub(/.*<Message>/, "", s); if (s ~ /<\/Message>/) { sub(/<\/Message>.*/, "", s); buf = s; emit() } else { buf = s; inmsg = 1 } next }
        bad && inmsg { if ($0 ~ /<\/Message>/) { s = $0; sub(/<\/Message>.*/, "", s); buf = buf "\n" s; emit() } else buf = buf "\n" $0; next }
        bad && /<\/UnitTestResult>/ { buf = ""; emit() }
        '
}

# test_project <project dir> <label> <extra dotnet-test args...> -- reports and returns 0/1. Needs the
# project built: callers build first, so a compile error reports as one.
test_project() {
    proj=$1; label=$2; shift 2
    mkdir -p "$trxdir"
    trx="$trxdir/$(basename -- "$proj").trx"
    rm -f "$trx"
    case $proj in
        *IntegrationTests) workers=(-- MSTest.Parallelize.Workers=4) ;;
        *) workers=() ;;
    esac
    echo "\$ dotnet test $(rel "$proj") --no-build${*:+ $*}${workers[*]:+ ${workers[*]}}"
    start=$SECONDS
    run dotnet test "$proj" --no-build -nologo --logger "trx;LogFileName=$trx" --results-directory "$trxdir" "$@" ${workers[@]+"${workers[@]}"}
    secs=$((SECONDS - start))
    if [ -f "$trx" ]; then
        set -- $(trx_counts "$trx"); total=$1; passed=$2; failed=$3; skipped=$4
    else
        total=0; passed=0; failed=0; skipped=0
    fi
    if [ "$rc" -eq 0 ] && [ "$total" -gt 0 ] && [ "$failed" -eq 0 ]; then
        echo "TESTS OK -- $label: $passed passed$([ "$skipped" -gt 0 ] && echo ", $skipped skipped"), ${secs}s"
        return 0
    fi
    if [ "$failed" -gt 0 ]; then
        echo "TESTS FAILED -- $label: $failed failed, $passed passed, $skipped skipped of $total (exit $rc, ${secs}s)"
        rows=$(trx_failures "$trx" | sort -u)
        printf '%s\n' "$rows" | head -8 | awk -F'\t' '{ m = $2; if (length(m) > 150) m = substr(m, 1, 147) "..."; printf "  %s -- %s\n", $1, m }'
        n=$(printf '%s\n' "$rows" | wc -l | tr -d ' ')
        [ "$n" -gt 8 ] && echo "  ... and $((n - 8)) more failing tests"
    elif [ "$rc" -eq 0 ]; then
        echo "TESTS NONE -- $label: exit 0 but no test ran (a filter that matches nothing?) (${secs}s)"
    else
        echo "TESTS DID NOT REPORT -- $label: exit $rc, $total tests counted; last lines of the log:"
        tail -6 "$log" | cut -c1-170 | sed 's/^/  /'
    fi
    echo "log: $(rel "$log")"
    return 1
}

# ---- project names --------------------------------------------------------------------------------------------

resolve_project() { # short name or folder name or path -> test/<dir>, or empty
    case $1 in
        unit)        d=CodoMetis.ValueRanges.Tests ;;
        nodatime)    d=CodoMetis.ValueRanges.NodaTime.Tests ;;
        conventions) d=CodoMetis.ValueRanges.Conventions.Tests ;;
        ef)          d=CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests ;;
        efnodatime)  d=CodoMetis.ValueRanges.EFCore.PostgreSQL.NodaTime.Tests ;;
        schemakit)   d=CodoMetis.ValueRanges.EFCore.PostgreSQL.SchemaKit.Tests ;;
        aspnet)      d=CodoMetis.ValueRanges.AspNetCore.Tests ;;
        integration) d=CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests ;;
        infinity)    d=CodoMetis.ValueRanges.EFCore.PostgreSQL.InfinityDisabled.IntegrationTests ;;
        *)           d=$(basename -- "${1%/}") ;;
    esac
    if ls "$root/test/$d/"*.csproj >/dev/null 2>&1; then printf 'test/%s' "$d"; fi
}

# The project's name without the package prefix, and the PostgreSQL major where a database is involved.
label_of() {
    l=${1##*/}; l=${l#CodoMetis.ValueRanges.}
    if is_integration "$1"; then l="$l, pg $pg"; fi
    printf '%s' "$l"
}

is_integration() { case $1 in *IntegrationTests) return 0 ;; *) return 1 ;; esac; }

# ---- subcommands ----------------------------------------------------------------------------------------------

# Parses the options shared by every test run into pg, ef_args; leaves the rest in $rest.
pg=16; ef_args=(); filter=""; rest=()
parse_common() {
    pg=16; ef_args=(); filter=""; rest=()
    while [ $# -gt 0 ]; do
        case $1 in
            --pg) [ $# -ge 2 ] || usage; pg=$2; shift 2
                  case $pg in 16|18) ;; *) echo "verdict.sh: --pg takes 16 or 18" >&2; exit 2 ;; esac ;;
            --filter) [ $# -ge 2 ] || usage; filter=$2; shift 2 ;;
            --ef-float) [ $# -ge 3 ] || usage; ef_args=("-p:EfFloat=$2" "-p:NpgsqlEfFloat=$3"); shift 3 ;;
            -h|--help) usage 0 ;;
            *) rest[${#rest[@]}]=$1; shift ;;
        esac
    done
    export VALUERANGES_POSTGRES_IMAGE="postgres:${pg}-alpine"
}

cmd_build() {
    case ${1:-} in -h|--help) usage 0 ;; esac
    do_build "$root/CodoMetis.ValueRanges.slnx" "solution"
}

cmd_test() {
    case ${1:-} in ''|-h|--help) usage "$([ -z "${1:-}" ] && echo 2 || echo 0)" ;; esac
    parse_common "$@"
    [ ${#rest[@]} -eq 1 ] || usage
    proj=$(resolve_project "${rest[0]}")
    [ -n "$proj" ] || { echo "verdict.sh: no test project '${rest[0]}' under test/" >&2; exit 2; }
    if is_integration "$proj"; then take_lock "test $proj --pg $pg${filter:+ --filter $filter}"; fi
    do_build "$root/$proj" "$(label_of "$proj")" ${ef_args[@]+"${ef_args[@]}"} || exit 1
    fargs=(); [ -n "$filter" ] && fargs=(--filter "$filter")
    test_project "$proj" "$(label_of "$proj")" ${fargs[@]+"${fargs[@]}"} ${ef_args[@]+"${ef_args[@]}"} || exit 1
}

cmd_fast() {
    case ${1:-} in -h|--help) usage 0 ;; '') ;; *) usage ;; esac
    do_build "$root/CodoMetis.ValueRanges.slnx" "solution" || exit 1
    for short in conventions ef efnodatime; do
        proj=$(resolve_project "$short")
        test_project "$proj" "$short" || exit 1
    done
}

cmd_touched() {
    case ${1:-} in ''|-h|--help) usage "$([ -z "${1:-}" ] && echo 2 || echo 0)" ;; esac
    parse_common "$@"
    [ ${#rest[@]} -ge 1 ] || usage
    # Each class is looked up in the integration projects, so a typo is a usage error and not a
    # run that ran nothing.
    projects=""
    for cls in "${rest[@]}"; do
        found=""
        for d in "$root"/test/*IntegrationTests; do
            if grep -rqE --include='*.cs' "class[[:space:]]+$cls([^A-Za-z0-9_]|\$)" "$d" 2>/dev/null; then found=$(basename -- "$d"); break; fi
        done
        [ -n "$found" ] || { echo "verdict.sh: no class '$cls' in the integration projects (touched takes integration classes; use 'test <project> --filter' for another)" >&2; exit 2; }
        projects="$projects $found $cls"
    done
    take_lock "touched ${rest[*]} --pg $pg"
    done_projects=""
    for found in $(printf '%s\n' $projects | awk 'NR % 2 == 1' | sort -u); do
        expr=""
        set -- $projects
        while [ $# -ge 2 ]; do
            [ "$1" = "$found" ] && expr="${expr:+$expr|}FullyQualifiedName~.$2."
            shift 2
        done
        do_build "$root/test/$found" "$(label_of "$found")" || exit 1
        test_project "test/$found" "$(label_of "$found")" --filter "$expr" || exit 1
    done
}

cmd_seeds() {
    case ${1:-} in ''|-h|--help) usage "$([ -z "${1:-}" ] && echo 2 || echo 0)" ;; esac
    for name in "$@"; do
        case $name in -*|'') echo "verdict.sh: seeds takes seed names (a part of the .patch file name), not options" >&2; exit 2 ;; esac
    done
    take_lock "seeds $*"
    caught=0; bad=0; lines=""
    for name in "$@"; do
        echo "\$ dotnet run tools/oracles.cs seeds $name"
        run dotnet run tools/oracles.cs seeds "$name"
        c=$(grep -c '^CAUGHT' "$log")
        other=$(grep -E '^(MISSED|ERROR|SKIPPED|no seed matches|A SEED IS NOT CAUGHT)' "$log" | cut -c1-200)
        caught=$((caught + c))
        if [ "$rc" -ne 0 ] || [ "$c" -eq 0 ] || printf '%s\n' "$other" | grep -qE '^(MISSED|ERROR|no seed matches)'; then
            bad=$((bad + 1))
            lines="$lines
$name: exit $rc, $c caught
$other"
        fi
    done
    if [ "$bad" -eq 0 ]; then
        echo "SEEDS OK -- $caught seed/oracle pair(s) caught for: $*"
        return 0
    fi
    echo "SEEDS FAILED -- $bad of $# name(s) not caught ($caught pairs caught)"
    printf '%s\n' "$lines" | sed '/^$/d' | head -10 | sed 's/^/  /'
    echo "log: $(rel "$log") (the last name only)"
    exit 1
}

cmd_full() {
    case ${1:-} in -h|--help) usage 0 ;; esac
    gate=no; args=()
    for a in "$@"; do if [ "$a" = --i-am-the-gate ]; then gate=yes; else args[${#args[@]}]=$a; fi; done
    if [ "$gate" != yes ]; then
        cat >&2 <<'EOM'
Refused: the full integration projects do not run locally. CI runs both on PostgreSQL 16 and 18 for
every push (.github/workflows/dotnet.yml); locally run build, fast, `touched <class>` or
`test <project> --filter <expr>`. Only the release gate passes --i-am-the-gate.
EOM
        exit 2
    fi
    parse_common ${args[@]+"${args[@]}"}
    take_lock "full --pg $pg"
    for short in integration infinity; do
        proj=$(resolve_project "$short")
        do_build "$root/$proj" "$(label_of "$proj")" || exit 1
        test_project "$proj" "$(label_of "$proj")" || exit 1
    done
}

sub=${1:-}
[ $# -gt 0 ] && shift
case $sub in
    build)   cmd_build "$@" ;;
    test)    cmd_test "$@" ;;
    fast)    cmd_fast "$@" ;;
    touched) cmd_touched "$@" ;;
    seeds)   cmd_seeds "$@" ;;
    full)    cmd_full "$@" ;;
    -h|--help|help) usage 0 ;;
    *)       usage 2 ;;
esac
