#!/usr/bin/env bash
# Lets the workflow steps reach the production host as `ssh production`.
set -euo pipefail

umask 077
mkdir -p "$HOME/.ssh"
printf '%s\n' "${SSH_PRIVATE_KEY:?}" > "$HOME/.ssh/id_ed25519"
cat > "$HOME/.ssh/config" <<CONFIG
Host production
    HostName ${SSH_HOST:?}
    Port ${SSH_PORT:-22}
    User ${SSH_USERNAME:?}
    IdentityFile $HOME/.ssh/id_ed25519
    BatchMode yes
    StrictHostKeyChecking accept-new
    ConnectTimeout 15
    ServerAliveInterval 15
CONFIG
