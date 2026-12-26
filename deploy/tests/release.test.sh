#!/usr/bin/env bash
# Tests of release directories: the real steps of the deploy and rollback jobs
# and the real deploy/release.sh, against temporary directories and stub ssh,
# dotnet, mysql, sudo, systemctl, journalctl and curl. Every case has its own
# sandbox and they run at the same time.

set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
TEST_ROOT="$(mktemp -d)"
trap 'rm -rf "$TEST_ROOT"' EXIT

fail() {
    printf 'FAIL: %s\n' "$*" >&2
    exit 1
}

# ------------------------------------------------------------------- stubs

STUBS="$TEST_ROOT/stubs"
mkdir -p "$STUBS"

# The "host" is this sandbox.
cat > "$STUBS/ssh" <<'STUB'
#!/usr/bin/env bash
[[ $# == 2 && "$1" == production ]] || exit 255
grep -q '^Host production$' "$HOME/.ssh/config" || exit 255
exec bash -c "$2"
STUB

cat > "$STUBS/rsync" <<'STUB'
#!/usr/bin/env bash
set -euo pipefail
args=("${@/#production:/}")
if [[ "${FAIL:-}" == copy ]]; then
    cp publish/appsettings.json "${args[-1]}"
    exit 23
fi
exec /usr/bin/rsync "${args[@]}"
STUB

printf '#!/usr/bin/env bash\nexec "$@"\n' > "$STUBS/sudo"

# Publishing writes a build that knows its commit; $FAIL picks what breaks.
cat > "$STUBS/dotnet" <<'STUB'
#!/usr/bin/env bash
set -euo pipefail
[[ "$1" == publish ]] || exit 0
[[ "$2" == src/NewWords.Api ]] || exit 1
while (($#)); do
    case "$1" in
        --output) out="$2" ;;
        -p:SourceRevisionId=*) commit="${1#*=}" ;;
    esac
    shift
done
mkdir -p "$out"
[[ "${FAIL:-}" == settings ]] || cp "$APPSETTINGS_SOURCE" "$out/appsettings.json"
[[ "${FAIL:-}" != health ]] || : > "$out/unhealthy"
[[ "${FAIL:-}" != commit ]] || commit=0000000000000000000000000000000000000000
printf '%s' "$commit" > "$out/NewWords.Api.dll"
STUB

# Every script is in the ledger already.
cat > "$STUBS/mysql" <<'STUB'
#!/usr/bin/env bash
[[ "${FAIL:-}" != migration ]] || exit 1
echo 1
STUB

# A restart "runs" the real directory behind the unit's ExecStart, which logs
# next to its assembly.
cat > "$STUBS/systemctl" <<'STUB'
#!/usr/bin/env bash
set -euo pipefail
printf '%s\n' "$1" >> "$SANDBOX/systemctl.log"
case "$1" in
    restart)
        dll="$(sed -n 's/^ExecStart=[^ ]* //p' "$UNIT_DIR/$2")"
        rm -f "$SANDBOX/running"
        [[ -e "$dll" ]] || exit 1
        dir="$(realpath "$(dirname "$dll")")"
        printf 'started %s\n' "$dir" >> "$dir/logs/today.log"
        printf '%s\n' "$dir" > "$SANDBOX/running"
        ;;
    stop) rm -f "$SANDBOX/running" ;;
esac
STUB

cat > "$STUBS/curl" <<'STUB'
#!/usr/bin/env bash
set -euo pipefail
for url in "$@"; do :; done
[[ "$url" == http://127.0.0.1:5999/health ]] || exit 6
running="$(cat "$SANDBOX/running" 2>/dev/null)" || { printf ' HTTP 000'; exit 7; }
commit="$(cat "$running/NewWords.Api.dll")"
if [[ "$commit" == flat ]]; then
    printf ' HTTP 404' # built before /health existed
elif [[ -e "$running/unhealthy" ]]; then
    # Even with the right commit, only 2xx is healthy.
    printf '{"status":"unavailable","commit":"%s"} HTTP 503' "$commit"
else
    printf '{"status":"ok","commit":"%s"} HTTP 200' "$commit"
fi
STUB

printf '#!/usr/bin/env bash\n' > "$STUBS/journalctl"

# Release names carry seconds; each one asked for here is a new second.
cat > "$STUBS/date" <<'STUB'
#!/usr/bin/env bash
[[ "$*" == "-u +%Y%m%dT%H%M%SZ" ]] || exec /usr/bin/env -i PATH=/usr/bin:/bin date "$@"
tick=$(($(cat "$SANDBOX/tick" 2>/dev/null || echo 100000) + 1))
echo "$tick" > "$SANDBOX/tick"
echo "20260101T${tick}Z"
STUB
chmod +x "$STUBS"/*

# ----------------------------------------------------------------- helpers

# Runs in the subshell of one case.
sandbox() {
    export SANDBOX="$TEST_ROOT/$1"
    export HOME="$SANDBOX/home"
    export PATH="$STUBS:$PATH"
    export APPSETTINGS_SOURCE="$REPO_ROOT/src/NewWords.Api/appsettings.json"
    export CHECK_TIMEOUT=1
    export DEPLOY_PATH="$SANDBOX/www" UNIT_DIR="$SANDBOX/systemd" PORT=5999
    UNIT="$UNIT_DIR/new-words-api.service"
    mkdir -p "$HOME" "$DEPLOY_PATH" "$UNIT.d" "$SANDBOX/repo"
    printf '[Service]\nEnvironment=Some__Key=value\n' > "$UNIT.d/50-operator.conf"
    cp -R "$REPO_ROOT/deploy" "$REPO_ROOT/migration_scripts" "$SANDBOX/repo"
    cd "$SANDBOX/repo"
    git init -q
    git config user.name test
    git config user.email test@example.invalid
    : > "$SANDBOX/systemctl.log"
}

# run_job <workflow> <job> [release input]
run_job() {
    python3 -I "$REPO_ROOT/deploy/tests/lib/run-workflow-job.py" "$REPO_ROOT/.github/workflows/$1.yml" "$2" \
        '{"SSH_HOST": "host", "SSH_USERNAME": "user", "SSH_PRIVATE_KEY": "key",
          "PRODUCTION_MYSQL_PASSWORD": "db-secret", "release": "'"${3:-}"'"}' > "$SANDBOX/job.log" 2>&1
}

# deploy [what fails]: a new commit through the deploy job, on a fresh runner.
deploy() {
    rm -rf publish
    git commit -q --allow-empty -m deploy
    GITHUB_SHA="$(git rev-parse HEAD)"
    export GITHUB_SHA
    FAIL="${1:-}" run_job deploy_to_production build-and-deploy
}

rollback() { run_job rollback_production rollback "${1:-}"; }

release_sh() { bash "$REPO_ROOT/deploy/release.sh" "$@"; }

# A release directory with a good build of <commit>, not active yet.
built_release() {
    release_sh begin "$1" | sed -n 's/^name=//p' > "$SANDBOX/name"
    printf '%s' "$1" > "$DEPLOY_PATH/releases/$(cat "$SANDBOX/name")/NewWords.Api.dll"
    cat "$SANDBOX/name"
}

current() { basename "$(readlink "$DEPLOY_PATH/current")"; }
releases() { ls "$DEPLOY_PATH/releases"; }
touches() { grep -cE '^(stop|restart)$' "$SANDBOX/systemctl.log" || true; }

# The service runs this release, and its unit goes through `current`.
assert_serving() {
    [[ "$(current)" == "$1" ]] || fail "current is $(current), not $1"
    [[ "$(cat "$SANDBOX/running")" == "$(realpath "$DEPLOY_PATH/releases/$1")" ]] || fail "$1 is not running"
    grep -Fqx "WorkingDirectory=$DEPLOY_PATH/current" "$UNIT" || fail "the unit does not run from current"
    grep -Fqx "ExecStart=/home/ubuntu/dotnet/dotnet $DEPLOY_PATH/current/NewWords.Api.dll" "$UNIT" \
        || fail "the unit does not start the current release"
}

flat_layout() {
    printf 'flat' > "$DEPLOY_PATH/NewWords.Api.dll"
    mkdir "$DEPLOY_PATH/logs"
    echo 'before releases' > "$DEPLOY_PATH/logs/today.log"
    printf '[Service]\nWorkingDirectory=%s\nExecStart=dotnet %s\n' \
        "$DEPLOY_PATH" "$DEPLOY_PATH/NewWords.Api.dll" > "$UNIT"
    realpath "$DEPLOY_PATH" > "$SANDBOX/running"
}

# ------------------------------------------------------------------- cases

case_good_deploy_switches() {
    deploy || fail "the deploy failed: $(cat "$SANDBOX/job.log")"
    local first
    first="$(current)"
    assert_serving "$first"
    deploy
    assert_serving "$(current)"
    [[ "$(current)" == *"-${GITHUB_SHA:0:12}" && "$(current)" != "$first" ]] || fail "the new release is not current"
    [[ "$(cat "$DEPLOY_PATH/current/.previous")" == "$first" ]] || fail "the previous release is not recorded"
    ! grep -qx stop "$SANDBOX/systemctl.log" || fail "a good deploy stopped the service"
    [[ "$(touches)" == 2 ]] || fail "one deploy is one restart"
    [[ "$(stat -c %a "$DEPLOY_PATH/releases" "$DEPLOY_PATH/current/" | sort -u)" == 700 ]] \
        || fail "release directories are readable by others"
    grep -q db-secret "$DEPLOY_PATH/current/appsettings.json" || fail "the settings were not rendered in the release"
}

# Nothing is touched when a step before the switch fails.
fails_before_switch() {
    deploy
    local before touched
    before="$(current)"
    touched="$(touches)"
    ! deploy "$1" || fail "the deploy succeeded"
    grep -q -- "--- failed: $2" "$SANDBOX/job.log" || fail "another step failed: $(cat "$SANDBOX/job.log")"
    assert_serving "$before"
    [[ "$(touches)" == "$touched" ]] || fail "the service was touched"
    [[ "$(releases)" == "$before" ]] || fail "the failed release is still there"
}
case_settings_failure() { fails_before_switch settings "Publish"; }
case_copy_failure() { fails_before_switch copy "Copy the release to the host"; }
case_migration_failure() { fails_before_switch migration "Apply DB migrations"; }

fails_after_switch() {
    deploy
    local before
    before="$(current)"
    ! deploy "$1" || fail "the deploy succeeded"
    grep -q -- "--- failed: Activate the release" "$SANDBOX/job.log" || fail "another step failed"
    assert_serving "$before"
    [[ "$(releases)" == "$before" ]] || fail "the failed release is still there"
}
case_health_failure() { fails_after_switch health; }
case_commit_failure() { fails_after_switch commit; }

# Every write to the lost connection fails, as when nobody reads the SSH channel.
case_connection_lost() {
    deploy
    local before name
    before="$(current)"
    name="$(built_release 1111111111111111111111111111111111111111)"
    : > "$DEPLOY_PATH/releases/$name/unhealthy"
    mkfifo "$SANDBOX/channel"
    (exec 3< "$SANDBOX/channel") & # opens the channel and leaves
    ! release_sh activate "$name" > "$SANDBOX/channel" 2>&1 || fail "an unhealthy release was activated"
    assert_serving "$before"

    name="$(built_release 2222222222222222222222222222222222222222)"
    (exec 3< "$SANDBOX/channel") &
    release_sh activate "$name" > "$SANDBOX/channel" 2>&1 || fail "the lost connection failed a good release"
    assert_serving "$name"
    [[ -e "$DEPLOY_PATH/current/.verified" ]] || fail "the release was not verified"
}

case_terminated_during_check() {
    deploy
    local before name
    before="$(current)"
    name="$(built_release 1111111111111111111111111111111111111111)"
    printf 'other' > "$DEPLOY_PATH/releases/$name/NewWords.Api.dll"
    CHECK_TIMEOUT=30 bash "$REPO_ROOT/deploy/release.sh" activate "$name" > "$SANDBOX/activate.log" 2>&1 &
    local pid=$!
    for _ in $(seq 200); do
        if [[ "$(current)" == "$name" && -e "$SANDBOX/running" ]]; then break; fi
        sleep 0.05
    done
    [[ "$(current)" == "$name" ]] || fail "the release was never switched to"
    kill -TERM "$pid"
    ! wait "$pid" || fail "a terminated activation succeeded"
    assert_serving "$before"
    [[ "$(releases)" == "$before" ]] || fail "the unchecked release is still there"
}

case_rollback() {
    deploy; local a; a="$(current)"
    deploy; local b; b="$(current)"
    deploy; local c; c="$(current)"
    rollback || fail "rollback failed: $(cat "$SANDBOX/job.log")"
    assert_serving "$b"
    rollback "$c" || fail "rollback to a named release failed"
    assert_serving "$c"
    rollback "$a" || fail "rollback to an older release failed"
    assert_serving "$a"
    # The release after a rollback goes back to what really ran, not to the bad one.
    deploy
    rollback
    assert_serving "$a"
}

case_rollback_check_fails() {
    deploy; local a; a="$(current)"
    deploy; local b; b="$(current)"
    : > "$DEPLOY_PATH/releases/$a/unhealthy"
    ! rollback || fail "a rollback to an unhealthy release succeeded"
    assert_serving "$b"
    rm "$DEPLOY_PATH/releases/$a/unhealthy"
    printf 'wrong' > "$DEPLOY_PATH/releases/$a/NewWords.Api.dll"
    ! rollback || fail "a rollback to the wrong commit succeeded"
    assert_serving "$b"
}

case_rollback_refused() {
    ! rollback || fail "rolled back without any release"
    deploy
    local only touched name
    only="$(current)"
    touched="$(touches)"
    ! rollback || fail "rolled back without a previous release"
    grep -q "no release before $only" "$SANDBOX/job.log" || fail "unclear refusal"
    # A release that never passed its check is unknown too.
    built_release 2222222222222222222222222222222222222222 > /dev/null
    for name in nope ../releases "$only/" "$(releases | tail -n 1)" "$only" "x; touch $SANDBOX/injected"; do
        ! rollback "$name" || fail "rolled back to '$name'"
    done
    [[ ! -e "$SANDBOX/injected" ]] || fail "the release input ran as a command"
    assert_serving "$only"
    [[ "$(touches)" == "$touched" ]] || fail "a refused rollback touched the service"
}

case_retention() {
    local names=() i
    for i in 1 2 3 4 5; do
        deploy
        names[i]="$(current)"
    done
    [[ "$(releases)" == "$(printf '%s\n' "${names[@]:3}")" ]] || fail "kept: $(releases)"
    # Back to the oldest: the next deploy keeps it as the previous release
    # although three newer ones passed.
    rollback "${names[3]}"
    built_release 4444444444444444444444444444444444444444 > /dev/null
    deploy
    [[ "$(releases)" == "$(printf '%s\n' "${names[@]:3}" "$(current)")" ]] || fail "kept: $(releases)"
    # discard spares the current and every verified release.
    release_sh discard "$(current)" 2>/dev/null
    release_sh discard "${names[4]}" 2>/dev/null
    [[ "$(releases | wc -l)" == 4 ]] || fail "discard removed a release in use"
}

case_flat_to_releases() {
    flat_layout
    deploy || fail "the first deploy failed: $(cat "$SANDBOX/job.log")"
    assert_serving "$(current)"
    [[ "$(ls "$DEPLOY_PATH")" == $'current\nlogs\nreleases' ]] || fail "flat files are left: $(ls "$DEPLOY_PATH")"
    ! rollback || fail "rolled back to the removed flat files"
}

case_flat_restored() {
    flat_layout
    local unit
    unit="$(cat "$UNIT")"
    ! deploy health || fail "the deploy succeeded"
    grep -q 'Restored the flat files' "$SANDBOX/job.log" || fail "the flat files were not checked"
    [[ "$(cat "$SANDBOX/running")" == "$(realpath "$DEPLOY_PATH")" ]] || fail "the flat files are not running"
    [[ "$(cat "$UNIT")" == "$unit" ]] || fail "the old unit was not restored"
    [[ ! -L "$DEPLOY_PATH/current" && -z "$(releases)" ]] || fail "the failed release is still there"
    deploy || fail "a second first deploy failed"
    assert_serving "$(current)"
    [[ ! -e "$DEPLOY_PATH/NewWords.Api.dll" ]] || fail "flat files are left"
}

# One log directory for all releases, and the operator's drop-in stays.
case_logs_and_drop_ins() {
    flat_layout
    deploy; local a; a="$(current)"
    deploy; local b; b="$(current)"
    rollback
    local expected=('before releases')
    for name in "$a" "$b" "$a"; do
        expected+=("started $(realpath "$DEPLOY_PATH/releases/$name")")
    done
    for i in 1 2 3; do deploy; done
    [[ ! -e "$DEPLOY_PATH/releases/$b" ]] || fail "$b should be pruned by now"
    [[ "$(head -n 4 "$DEPLOY_PATH/logs/today.log")" == "$(printf '%s\n' "${expected[@]}")" ]] \
        || fail "the log is $(cat "$DEPLOY_PATH/logs/today.log")"
    [[ "$(cat "$UNIT.d/50-operator.conf")" == *Some__Key=value ]] || fail "the drop-in was changed"
}

# --------------------------------------------------------------------- run

declare -A pids=()
for name in $(compgen -A function case_ | sort); do
    (
        set -Eeuo pipefail
        trap 'echo "FAIL: line $LINENO: $BASH_COMMAND" >&2' ERR
        sandbox "$name"
        "$name"
    ) > "$TEST_ROOT/$name.out" 2>&1 &
    pids[$name]=$!
done
failures=0
for name in $(printf '%s\n' "${!pids[@]}" | sort); do
    if wait "${pids[$name]}"; then
        printf 'PASS: %s\n' "${name#case_}"
    else
        failures=$((failures + 1))
        printf 'FAIL: %s\n' "${name#case_}"
        sed 's/^/    /' "$TEST_ROOT/$name.out"
    fi
done
((failures == 0)) || fail "$failures of ${#pids[@]} release cases failed"
printf 'Release checks passed (%s cases).\n' "${#pids[@]}"
