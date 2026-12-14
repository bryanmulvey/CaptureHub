#!/usr/bin/env bash
# Generates throwaway DEVELOPMENT secrets (git-ignored). Idempotent: existing secrets are kept.
# Never reuse these for anything real; production secrets are created by the operator (docs/runbooks).
set -euo pipefail
dir="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)/infra/secrets/dev"
mkdir -p "$dir"
umask 077
if [[ ! -s "$dir/db_password" ]]; then
  head -c 32 /dev/urandom | base64 | tr -d '/+=\n' | cut -c1-32 > "$dir/db_password"
fi
if [[ ! -s "$dir/db_connection" ]]; then
  printf 'Host=db;Port=5432;Database=capturehub;Username=capturehub;Password=%s;Include Error Detail=false' "$(cat "$dir/db_password")" > "$dir/db_connection"
fi
chmod 0644 "$dir/db_password" "$dir/db_connection" # readable by the non-root container user; directory stays 0700-ish on the host
echo "Dev secrets ready in infra/secrets/dev (git-ignored)."
