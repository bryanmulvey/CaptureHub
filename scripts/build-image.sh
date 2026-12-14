#!/usr/bin/env bash
# Builds the application image. Usage: scripts/build-image.sh [tag]   (default tag: capturehub-app:dev)
#
# Behind a TLS-intercepting proxy (corporate network, CI sandbox) the build containers do not trust the proxy CA.
# Set CAPTUREHUB_BUILD_CA_DIR to a directory containing `ca-bundle.crt` and the build will trust it (build stages only).
# Set CAPTUREHUB_BUILD_HOST_NETWORK=1 if build containers must share the host network to reach a local proxy.
# TLS verification is never disabled.
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")/.."
tag="${1:-capturehub-app:dev}"
args=(build -t "$tag" -f Dockerfile)
if [[ -n "${CAPTUREHUB_BUILD_CA_DIR:-}" ]]; then
  [[ -f "$CAPTUREHUB_BUILD_CA_DIR/ca-bundle.crt" ]] || { echo "ca-bundle.crt not found in CAPTUREHUB_BUILD_CA_DIR" >&2; exit 2; }
  args+=(--build-context "extra-ca=$CAPTUREHUB_BUILD_CA_DIR")
fi
if [[ "${CAPTUREHUB_BUILD_HOST_NETWORK:-0}" == "1" ]]; then
  args+=(--network host)
  [[ -n "${HTTPS_PROXY:-}" ]] && args+=(--build-arg "HTTPS_PROXY=$HTTPS_PROXY" --build-arg "https_proxy=$HTTPS_PROXY")
fi
exec docker "${args[@]}" .
