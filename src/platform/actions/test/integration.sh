#!/usr/bin/env bash
set -euo pipefail

# Keep the development certificate and Aspire's generated user secrets out of the runner's home.
test_home=$(mktemp -d "${RUNNER_TEMP:-${TMPDIR:-/tmp}}/herberger-integration.XXXXXXXX")
trap 'rm -r -- "$test_home"' EXIT
export NUGET_PACKAGES="${NUGET_PACKAGES:-$HOME/.nuget/packages}"
export DOCKER_CONFIG="${DOCKER_CONFIG:-$HOME/.docker}"
export HOME="$test_home"
export DOTNET_CLI_HOME="$test_home"
export XDG_CONFIG_HOME="$test_home/.config"
export XDG_DATA_HOME="$test_home/.local/share"
export SSL_CERT_DIR="$test_home/.aspnet/dev-certs/trust:/usr/lib/ssl/certs"

dotnet dev-certs https --trust
dotnet dev-certs https --check --trust
timeout --verbose --kill-after=30s 30m dotnet test --project tests/integration/Herberger.Platform.IntegrationTests --no-build "$@"
