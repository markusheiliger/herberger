#!/usr/bin/env bash
set -euo pipefail

stamp=$(mktemp -d)
project="herberger-perf-${stamp##*.}"
project=${project,,}
compose=(docker compose --project-name "$project" --env-file "$stamp/operator.env"
  -f "$stamp/compose.yaml" -f "$stamp/compose.test.yaml")
monitor=
cleanup() {
  local status=$?
  if [[ -n "$monitor" ]]; then
    touch "$stamp/stop-monitor"
    wait "$monitor" || status=1
  fi
  if [[ -f "$stamp/operator.env" && -f "$stamp/compose.test.yaml" ]]; then
    "${compose[@]}" down --volumes --remove-orphans || status=1
  fi
  rm -rf -- "$stamp"
  exit "$status"
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

cp src/platform/deploy/workload/compose.yaml "$stamp/compose.yaml"
cat > "$stamp/compose.test.yaml" <<'YAML'
services:
  mailpit:
    image: axllent/mailpit:v1.27
    networks: [egress]
    ports: ["127.0.0.1:0:8025"]
YAML
cat > "$stamp/operator.env" <<'ENV'
HERBERGER_PLATFORM_IMAGE=herberger-platform:ci
HERBERGER_PUBLIC_BASE_URL=https://localhost
HERBERGER_HTTPS_PORT=127.0.0.1:0
HERBERGER_CLUB_NAME=Performance Test Club
HERBERGER_FIRST_ADMINISTRATOR_EMAIL=admin@example.test
HERBERGER_SMTP_HOST=mailpit
HERBERGER_SMTP_PORT=1025
HERBERGER_SMTP_FROM=platform@example.test
HERBERGER_SMTP_USE_STARTTLS=false
ENV

mkdir "$stamp/secrets"
for name in postgres_password s3_access_key s3_secret_key tls_certificate_password; do
  openssl rand -hex 16 > "$stamp/secrets/$name"
done
touch "$stamp/secrets/smtp_password"
openssl req -x509 -newkey rsa:2048 -nodes -days 1 -subj /CN=localhost \
  -addext 'subjectAltName=DNS:localhost,IP:127.0.0.1' \
  -keyout "$stamp/key.pem" -out "$stamp/cert.pem" 2>/dev/null
openssl pkcs12 -export -inkey "$stamp/key.pem" -in "$stamp/cert.pem" \
  -out "$stamp/secrets/tls_certificate" -passout "file:$stamp/secrets/tls_certificate_password"
# The temp directory is private to the runner; the mounted files must be readable by the container users.
chmod 0644 "$stamp/secrets/"*

if ! "${compose[@]}" up --detach --no-build --wait --wait-timeout 180; then
  "${compose[@]}" logs --no-color --tail 30
  exit 1
fi
export HERBERGER_URL="https://$("${compose[@]}" port platform 8443)"
export HERBERGER_INSECURE_TLS=true
curl --fail --silent --show-error --insecure "$HERBERGER_URL/health/ready"
mailpit="http://$("${compose[@]}" port mailpit 8025)"

message_id=
for ((second = 0; second < 90; second++)); do
  message_id=$(curl --fail --silent --show-error --max-time 3 "$mailpit/api/v1/messages" | jq -r '.messages[0].ID // empty')
  if [[ -n "$message_id" ]]; then
    break
  fi
  sleep 1
done
if [[ -z "$message_id" ]]; then
  echo 'The test SMTP relay did not receive the first administrator invitation.' >&2
  exit 1
fi

invitation=$(curl --fail --silent --show-error "$mailpit/api/v1/message/$message_id" |
  jq -er '.Text | match("/invitations/[A-Za-z0-9_-]+").string')
export HERBERGER_ADMIN_EMAIL=admin@example.test
export HERBERGER_ADMIN_PASSWORD="Perf-$(openssl rand -hex 20)!"
curl --fail --silent --show-error --insecure -H 'Content-Type: application/json' \
  --data "$(jq -cn '{password: env.HERBERGER_ADMIN_PASSWORD}')" \
  "$HERBERGER_URL/api/management/v1/auth$invitation/activate"

export HERBERGER_VIDEO_FILE="$stamp/video.mp4"
ffmpeg -v error -f lavfi -i testsrc2=size=640x360:rate=25 -t 10 \
  -c:v libx264 -g 50 -pix_fmt yuv420p -movflags +faststart "$HERBERGER_VIDEO_FILE"

platform=$("${compose[@]}" ps --quiet platform)
sample_memory() {
  local current peak=0
  while [[ ! -f "$stamp/stop-monitor" ]]; do
    if ! current=$(docker exec "$platform" cat /sys/fs/cgroup/memory.current) ||
      [[ ! "$current" =~ ^[0-9]+$ ]]; then
      echo 'Could not sample Platform container memory (cgroup v2).' >&2
      return 1
    fi
    if (( current > 1073741824 )); then
      echo "Platform container memory exceeded 1 GiB: $current bytes." >&2
      return 1
    fi
    if (( current > peak )); then peak=$current; fi
    sleep 1
  done
  echo "Platform container peak sampled memory: $peak bytes."
}

sample_memory &
monitor=$!
performance=src/platform/tests/integration/Herberger.Platform.IntegrationTests/performance
status=0
: > "$stamp/media-range.log"
k6 run --log-format raw --log-output "file=$stamp/media-range.log" "$performance/media-range.js" || status=1
playback=$(sed -n 's/^HERBERGER_ACCEPTED_PLAYBACK=//p' "$stamp/media-range.log")
if [[ -z "$playback" ]]; then
  cat "$stamp/media-range.log" >&2
  echo 'No accepted Client video was available for the first-frame check.' >&2
  status=1
else
  NODE_EXTRA_CA_CERTS="$stamp/cert.pem" node "$performance/playback-first-frame.mjs" "$playback" || status=1
fi
k6 run "$performance/management-ui.js" || status=1
exit "$status"
