#!/usr/bin/env bash
# Release directories of NewWords.Api on the production host.
#
#   release.sh begin <commit sha>     create an empty release, print name= and path=
#   release.sh activate <release>     switch the service to it, or restore what ran before
#   release.sh discard <release>      delete a release that was never activated
#   release.sh rollback [release]     switch to the previous or the named release
#
# Layout of $DEPLOY_PATH:
#   releases/<UTC stamp>-<sha12>/     one published build with its rendered settings (0700)
#     .commit                         the commit it was built from
#     .previous                       the release that was active before it
#     .verified                       present once it passed its check
#     logs -> ../../logs
#   current -> releases/<release>     what the systemd unit runs
#   logs/                             application logs of all releases
#
# A release passes its check when /health answers 2xx and reports its commit.
# documents/production-deployment.md describes the operations.
#
# The script runs from stdin (`ssh host bash -s <command> < deploy/release.sh`),
# so it must not read files next to it.

set -euo pipefail

DEPLOY_PATH="${DEPLOY_PATH:-/var/www/NewWords.Api}"
SERVICE_NAME="${SERVICE_NAME:-new-words-api.service}"
PORT="${PORT:-5000}"
UNIT_DIR="${UNIT_DIR:-/etc/systemd/system}"
DOTNET="${DOTNET:-/home/ubuntu/dotnet/dotnet}"
KEEP_RELEASES=3

RELEASES="$DEPLOY_PATH/releases"
CURRENT="$DEPLOY_PATH/current"
UNIT="$UNIT_DIR/$SERVICE_NAME"

# Nobody may be reading: when the SSH connection is lost, the script goes on.
log() {
    printf '%s\n' "$*" >&2 || true
}

fail() {
    log "::error::$*"
    exit 1
}

# Deploys and rollbacks started on the host itself bypass the workflow queue.
acquire_lock() {
    [[ -d "$DEPLOY_PATH" ]] || fail "$DEPLOY_PATH does not exist"
    exec 9> "$DEPLOY_PATH/.release.lock"
    flock -w 300 9 || fail "another deploy or rollback is still running on this host"
}

current_release() {
    [[ -L "$CURRENT" ]] || return 0
    basename "$(readlink "$CURRENT")"
}

is_verified() {
    [[ "$1" =~ ^[A-Za-z0-9-]+$ && -e "$RELEASES/$1/.verified" ]]
}

# Newest first: the names start with a UTC stamp.
verified_releases() {
    local dir
    for dir in "$RELEASES"/*/; do
        [[ -e "$dir.verified" ]] || continue
        basename "$dir"
    done | LC_ALL=C sort -r
}

point_current_at() {
    rm -f "$DEPLOY_PATH/.current.new" \
        && ln -s "releases/$1" "$DEPLOY_PATH/.current.new" \
        && mv -T "$DEPLOY_PATH/.current.new" "$CURRENT"
}

# Drop-ins in $UNIT.d/ belong to the operator and keep applying.
install_unit() {
    sudo tee "$UNIT" > /dev/null <<UNIT_FILE || return 1
[Unit]
Description=NewWords Api
After=network.target

[Service]
Type=simple
User=$(id -un)
WorkingDirectory=$CURRENT
ExecStart=$DOTNET $CURRENT/NewWords.Api.dll
Restart=always
RestartSec=10
SyslogIdentifier=dotnet-app
Environment=ASPNETCORE_ENVIRONMENT=Production

[Install]
WantedBy=multi-user.target
UNIT_FILE
    sudo systemctl daemon-reload && { sudo systemctl enable "$SERVICE_NAME" || true; }
}

# check_running <commit>: waits until /health answers 2xx with the commit. An
# empty commit means the flat files, whose build may have no /health: any HTTP
# answer will do.
check_running() {
    local commit="$1"
    local deadline=$((SECONDS + ${CHECK_TIMEOUT:-60}))
    local answer

    while true; do
        answer="$(curl -s -m 5 -w ' HTTP %{http_code}' "http://127.0.0.1:$PORT/health" || true)"
        if [[ -z "$commit" ]]; then
            [[ "$answer" != *" HTTP "[1-5]?? ]] || return 0
        elif [[ "$answer" == *"\"commit\":\"$commit\""*" HTTP 2"?? ]]; then
            return 0
        fi
        if ((SECONDS >= deadline)); then
            log "Check failed, expected commit '${commit:-any}'. Last answer of /health: $answer"
            return 1
        fi
        sleep 1
    done
}

restart_and_check() {
    sudo systemctl restart "$SERVICE_NAME" && check_running "$1"
}

show_journal() {
    sudo journalctl -u "$SERVICE_NAME" --no-pager -n 50 >&2 || true
}

begin() {
    local commit="$1"
    local name

    [[ "$commit" =~ ^[0-9a-f]{40}$ ]] || fail "'$commit' is not a full commit SHA"
    [[ -d "$DEPLOY_PATH" ]] || fail "$DEPLOY_PATH does not exist"
    mkdir -p "$RELEASES" "$DEPLOY_PATH/logs"
    # Releases hold rendered secrets.
    chmod 700 "$RELEASES"
    name="$(date -u +%Y%m%dT%H%M%SZ)-${commit:0:12}"
    mkdir -m 700 "$RELEASES/$name"
    printf '%s\n' "$commit" > "$RELEASES/$name/.commit"
    ln -s ../../logs "$RELEASES/$name/logs"
    printf 'name=%s\npath=%s\n' "$name" "$RELEASES/$name"
}

# Puts back what ran before `activate <name>`: the release <old>, or the flat
# files when <old> is empty, with the unit file that ran them.
restore() {
    local name="$1"
    local old="$2"
    local unit_before="$RELEASES/$name/.unit-before"
    local old_commit=""

    show_journal
    if [[ -n "$old" ]]; then
        old_commit="$(cat "$RELEASES/$old/.commit")"
        point_current_at "$old"
    else
        rm -f "$CURRENT"
    fi
    if [[ -e "$unit_before" ]]; then
        sudo cp "$unit_before" "$UNIT"
        sudo systemctl daemon-reload
        if restart_and_check "$old_commit"; then
            log "Restored ${old:-the flat files}."
        else
            show_journal
            log "::error::${old:-the flat files} did not pass the check after being restored; the API may be down"
        fi
    else
        sudo systemctl stop "$SERVICE_NAME"
        log "Nothing ran before this release; the service is stopped."
    fi
    [[ "$(current_release)" == "$name" ]] || rm -rf "${RELEASES:?}/$name"
}

remove_flat_files() {
    find "$DEPLOY_PATH" -mindepth 1 -maxdepth 1 \
        ! -name releases ! -name current ! -name logs ! -name .release.lock \
        -exec rm -rf -- {} +
}

prune() {
    local active
    local keep
    local dir
    local name

    active="$(current_release)"
    keep="$(verified_releases | sed -n "1,${KEEP_RELEASES}p")"
    keep+=$'\n'"$active"$'\n'"$(cat "$RELEASES/$active/.previous" 2>/dev/null || true)"
    for dir in "$RELEASES"/*/; do
        name="$(basename "$dir")"
        grep -Fqx -- "$name" <<< "$keep" || rm -rf "${RELEASES:?}/$name"
    done
}

activate() {
    local name="$1"
    local dir="$RELEASES/$name"
    local commit
    local old

    [[ -n "$name" && -f "$dir/.commit" ]] || fail "release '$name' does not exist"
    acquire_lock
    commit="$(cat "$dir/.commit")"
    old="$(current_release)"
    [[ "$old" != "$name" ]] || fail "release $name is already active"
    [[ -z "$old" ]] || printf '%s\n' "$old" > "$dir/.previous"
    [[ ! -e "$UNIT" ]] || cp "$UNIT" "$dir/.unit-before"

    # Stopping the script must not leave an unchecked release active.
    # shellcheck disable=SC2064 # expand now: the locals are gone when it fires
    trap "trap '' INT TERM HUP; restore '$name' '$old' || true; exit 1" INT TERM HUP
    if ! { install_unit && point_current_at "$name" && restart_and_check "$commit"; }; then
        trap '' INT TERM HUP
        restore "$name" "$old" || true
        fail "release $name failed its check; see the journal above"
    fi
    touch "$dir/.verified"
    trap - INT TERM HUP
    log "Release $name is active."

    rm -f "$dir/.unit-before"
    # The release is good: a leftover that cannot be deleted does not fail the deploy.
    if ! { { [[ -n "$old" ]] || remove_flat_files; } && prune; }; then
        log "::warning::old releases or files could not be removed from $DEPLOY_PATH"
    fi
    log "Releases that can be rolled back to:"$'\n'"$(verified_releases)"
}

discard() {
    local name="$1"

    [[ "$name" =~ ^[A-Za-z0-9-]+$ ]] || fail "'$name' is not a release name"
    acquire_lock
    if [[ "$name" == "$(current_release)" ]] || is_verified "$name"; then
        log "Release $name is in use; not removed."
        return 0
    fi
    rm -rf "${RELEASES:?}/$name"
}

rollback() {
    local target="$1"
    local active

    acquire_lock
    active="$(current_release)"
    [[ -n "$active" ]] || fail "there is no release to go back to: $CURRENT does not exist"
    if [[ -z "$target" ]]; then
        target="$(cat "$RELEASES/$active/.previous" 2>/dev/null || true)"
        [[ -n "$target" ]] || fail "there is no release before $active to go back to"
    fi
    is_verified "$target" \
        || fail "unknown release '$target'. Releases that can be rolled back to: $(verified_releases | tr '\n' ' ')"
    [[ "$target" != "$active" ]] || fail "release $target is already active"

    if point_current_at "$target" && restart_and_check "$(cat "$RELEASES/$target/.commit")"; then
        log "Rolled back from $active to $target."
        return 0
    fi
    show_journal
    if point_current_at "$active" && restart_and_check "$(cat "$RELEASES/$active/.commit")"; then
        fail "release $target failed its check; $active is running again"
    fi
    fail "release $target failed its check and $active did not come back either; the API may be down"
}

main() {
    # With the default action, the first log line after a lost connection would
    # kill the script between the switch and the end of the check.
    trap '' PIPE
    case "${1:-}" in
        begin | activate | discard | rollback) "$1" "${2:-}" ;;
        *) fail "usage: release.sh begin <sha> | activate <release> | discard <release> | rollback [release]" ;;
    esac
}

main "$@"
