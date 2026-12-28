#!/usr/bin/env bash
set -euo pipefail

scenarios=src/platform/tests/integration/Herberger.Platform.IntegrationTests/performance
bash "$scenarios/overlap-test.sh"

# Use the workload's pinned default even if the caller has an operator override.
unset HERBERGER_RUSTFS_IMAGE

stamp=$(mktemp -d "${RUNNER_TEMP:-/tmp}/herberger-perf-XXXXXXXX")
project=$(basename "$stamp" | tr '[:upper:]' '[:lower:]')
compose=(docker compose --project-name "$project" --env-file "$stamp/operator.env"
  -f "$stamp/compose.yaml" -f "$stamp/compose.performance.yaml")
k6_pid=
sampler_pid=

cleanup() {
  local status=$?
  trap - EXIT
  if [[ -n $k6_pid ]] && kill -0 "$k6_pid" 2>/dev/null; then
    kill "$k6_pid"
    wait "$k6_pid" || true
  fi
  if [[ -f $stamp/operator.env && -f $stamp/compose.performance.yaml ]]; then
    if (( status != 0 )); then
      "${compose[@]}" ps --all || echo 'Could not inspect the performance stamp.' >&2
      "${compose[@]}" logs --no-color init platform || echo 'Could not read performance stamp logs.' >&2
    fi
    "${compose[@]}" down --volumes --remove-orphans || status=1
  fi
  if [[ -n $sampler_pid ]]; then
    if kill -0 "$sampler_pid" 2>/dev/null; then kill "$sampler_pid"; fi
    wait "$sampler_pid" || true
  fi
  rm -rf -- "$stamp"
  exit "$status"
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

cp src/platform/deploy/workload/compose.yaml "$stamp/compose.yaml"
cat > "$stamp/operator.env" <<'EOF'
HERBERGER_PLATFORM_IMAGE=herberger-platform:ci
HERBERGER_HTTPS_PORT=127.0.0.1:0
HERBERGER_PUBLIC_BASE_URL=https://localhost
HERBERGER_CLUB_NAME=Performance Test Club
HERBERGER_FIRST_ADMINISTRATOR_EMAIL=admin@example.test
HERBERGER_SMTP_HOST=mailpit
HERBERGER_SMTP_PORT=1025
HERBERGER_SMTP_FROM=platform@example.test
HERBERGER_SMTP_USE_STARTTLS=false
EOF

cat > "$stamp/compose.performance.yaml" <<'EOF'
services:
  mailpit:
    image: axllent/mailpit@sha256:1f1a10999bb1ff72519f4d2693b1e08d878dd90f3beeb6abb5ecf1889f960721
    networks: [egress]
    ports: ["127.0.0.1:0:8025"]
  platform:
    depends_on:
      mailpit:
        condition: service_started
EOF

config=$("${compose[@]}" config --format json)
for service in postgres rustfs mailpit; do
  image=$(jq -er --arg service "$service" '.services[$service].image' <<< "$config")
  if [[ ! $image =~ ^[^@[:space:]]+@sha256:[0-9a-f]{64}$ ]]; then
    echo "The performance stamp's $service image must be pinned by digest: $image" >&2
    exit 1
  fi
done

mkdir "$stamp/secrets"
for secret in postgres_password s3_access_key s3_secret_key tls_certificate_password; do
  value=$(openssl rand -hex 24)
  printf '%s' "$value" > "$stamp/secrets/$secret"
done
openssl req -x509 -newkey rsa:2048 -noenc -days 1 -subj /CN=localhost \
  -addext 'subjectAltName=DNS:localhost,IP:127.0.0.1' \
  -keyout "$stamp/key.pem" -out "$stamp/cert.pem" 2> "$stamp/openssl.log" || {
  cat "$stamp/openssl.log" >&2
  exit 1
}
openssl pkcs12 -export -inkey "$stamp/key.pem" -in "$stamp/cert.pem" \
  -passout "file:$stamp/secrets/tls_certificate_password" -out "$stamp/secrets/tls_certificate"
# Compose bind-mounts the files into containers that run as non-root. The temp directory stays private.
chmod 0644 "$stamp/secrets/"*

"${compose[@]}" up --no-build --wait --wait-timeout 120 postgres rustfs
"${compose[@]}" up --no-build -d platform
container=$("${compose[@]}" ps --all --quiet platform)
platform_address=$("${compose[@]}" port platform 8443)
mail_address=$("${compose[@]}" port mailpit 8025)
export HERBERGER_URL="https://$platform_address"
ready_url="$HERBERGER_URL/health/ready"
wait_for_readiness() {
  local expected_status=$1 expected_body=$2 status deadline=$((SECONDS + 60))
  while (( SECONDS < deadline )); do
    if status=$(curl -sS --cacert "$stamp/cert.pem" --max-time 5 -o "$stamp/ready.json" -w '%{http_code}' "$ready_url") &&
       [[ $status == "$expected_status" ]] && jq -e "$expected_body" "$stamp/ready.json" >/dev/null; then
      return 0
    fi
    sleep 1
  done
  echo "Timed out waiting for readiness HTTP $expected_status ($expected_body), last HTTP status: $status." >&2
  return 1
}

wait_for_readiness 503 '.status == "initializing" and .check == "bootstrap"'
# Only the failing supervisor should open read-only connections.
cat > "$stamp/compose.fault.yaml" <<'EOF'
services:
  init:
    environment:
      PGOPTIONS: "-c default_transaction_read_only=on"
EOF
"${compose[@]}" -f "$stamp/compose.fault.yaml" up --no-build --no-deps -d init
wait_for_readiness 503 '.status == "initialization-failed" and .check == "migrations"'
for path in / /api/client/v1/teams /api/management/v1/members /api/staff/v1/manager/jobs/available; do
  status=$(curl -sS --cacert "$stamp/cert.pem" --max-time 5 -o "$stamp/problem.json" -w '%{http_code}' "$HERBERGER_URL$path")
  test "$status" = 503
  jq -e '.type == "https://herberger.app/problems/not-ready"' "$stamp/problem.json"
done
"${compose[@]}" up --no-build --force-recreate --no-deps -d init
"${compose[@]}" up --no-build --wait --wait-timeout 120 platform
export HERBERGER_INSECURE_TLS=true
export HERBERGER_ADMIN_EMAIL=admin@example.test
HERBERGER_ADMIN_PASSWORD=$(openssl rand -hex 24)
export HERBERGER_ADMIN_PASSWORD
curl -fsS --cacert "$stamp/cert.pem" --max-time 5 "$HERBERGER_URL/health/ready"
printf '\n'

message_id=
for (( attempt = 0; attempt < 60; attempt++ )); do
  message_id=$(curl -fsS --max-time 5 "http://$mail_address/api/v1/messages" | jq -r '.messages[0].ID // empty')
  if [[ -n $message_id ]]; then break; fi
  sleep 1
done
if [[ -z $message_id ]]; then
  echo 'The bootstrap invitation did not arrive in Mailpit.' >&2
  exit 1
fi
token=$(curl -fsS --max-time 5 "http://$mail_address/api/v1/message/$message_id" |
  jq -er '.Text | capture("/invitations/(?<token>[A-Za-z0-9_-]+)").token')
printf '{"password":"%s"}' "$HERBERGER_ADMIN_PASSWORD" |
  curl -fsS --cacert "$stamp/cert.pem" --max-time 10 -H 'Content-Type: application/json' --data-binary @- \
    "$HERBERGER_URL/api/management/v1/auth/invitations/$token/activate"

export HERBERGER_VIDEO_FILE="$stamp/fixture.mp4"
ffmpeg -hide_banner -loglevel error -f lavfi -i 'testsrc2=size=640x360:rate=30' \
  -t 15 -c:v libx264 -b:v 2M -pix_fmt yuv420p -movflags +faststart "$HERBERGER_VIDEO_FILE"

peak=0
sample_memory() {
  local sample bytes oom oom_kill state
  local counters=$'^([0-9]+)\noom ([0-9]+)\noom_kill ([0-9]+)$'
  state=$(docker inspect --format '{{.RestartCount}} {{.State.OOMKilled}} {{.State.Status}}' "$container")
  if [[ $state != '0 false running' ]]; then
    echo "Platform did not remain running (restart count, OOM-killed, state): $state." >&2
    return 1
  fi
  sample=$(docker exec "$container" sh -ec 'cat /sys/fs/cgroup/memory.peak; grep -E "^oom(_kill)? " /sys/fs/cgroup/memory.events')
  if [[ $sample =~ $counters ]]; then
    bytes=${BASH_REMATCH[1]}
    oom=${BASH_REMATCH[2]}
    oom_kill=${BASH_REMATCH[3]}
  else
    echo 'Could not read cgroup v2 memory counters for the Platform.' >&2
    return 1
  fi
  if (( bytes > peak )); then peak=$bytes; fi
  if (( bytes > 1073741824 || oom > 0 || oom_kill > 0 )); then
    echo "Platform exceeded its memory budget or OOMed: peak=$bytes bytes, OOM events=$oom, OOM kills=$oom_kill." >&2
    return 1
  fi
}

sample_media_processes() {
  docker exec "$container" sh -ec '
    while [ ! -e /tmp/herberger-performance-sampling-done ]; do
      before=$(date +%s%3N)
      processes=
      for stat in /proc/[0-9]*/stat; do
        # Processes may exit before their stat file can be opened.
        if ! { IFS= read -r line < "$stat"; } 2>/dev/null; then continue; fi
        set -f
        set -- $line
        set +f
        case "$2:$3" in
          "(ffmpeg):Z"|"(ffprobe):Z"|"(ffmpeg):X"|"(ffprobe):X") ;;
          "(ffmpeg):"*|"(ffprobe):"*) processes="$processes $1:${22}" ;;
        esac
      done
      printf "media %s %s%s\n" "$before" "$(date +%s%3N)" "$processes"
      sleep 0.025
    done
  ' >> "$stamp/media-processes.log"
}

sample_memory
# Use the prepared Chromium with H.264 support. On GitHub-hosted runners the
# browser sandbox cannot start; the browser only visits this disposable loopback stamp.
if [[ ${RUNNER_ENVIRONMENT:-} == github-hosted ]]; then
  if [[ -z ${K6_BROWSER_EXECUTABLE_PATH:-} ]]; then
    K6_BROWSER_EXECUTABLE_PATH=$(cd src/platform/src/Herberger.Platform.ManagementUi &&
      node -p 'require("@playwright/test").chromium.executablePath()')
    export K6_BROWSER_EXECUTABLE_PATH
  fi
  export K6_BROWSER_ARGS="${K6_BROWSER_ARGS-no-sandbox}"
fi
for script in management-ui media-range; do
  k6 run "$scenarios/$script.js" &
  k6_pid=$!
  while kill -0 "$k6_pid" 2>/dev/null; do
    sample_memory
    sleep 1
  done
  wait "$k6_pid"
  k6_pid=
  sample_memory
done

# A high-bitrate clip gives the real stream-copy processes time to overlap.
export HERBERGER_INTAKE_FILE="$stamp/intake.mp4"
ffmpeg -hide_banner -loglevel error -f lavfi -i 'testsrc2=size=1280x720:rate=30' \
  -t 60 -c:v libx264 -preset ultrafast -pix_fmt yuv420p -b:v 16M -minrate 16M -maxrate 16M \
  -bufsize 16M -x264-params nal-hrd=cbr -movflags +faststart "$HERBERGER_INTAKE_FILE"

sample_memory
# Keep Docker exec startup and cgroup sampling out of the media observation interval.
sample_media_processes &
sampler_pid=$!
k6 run --log-format raw --console-output "$stamp/manager-batches.log" "$scenarios/memory-workload.js" &
k6_pid=$!
last_memory_sample=$SECONDS
while kill -0 "$k6_pid" 2>/dev/null; do
  if (( SECONDS > last_memory_sample )); then
    sample_memory
    last_memory_sample=$SECONDS
  fi
  sleep 0.025
done
wait "$k6_pid"
k6_pid=
docker exec "$container" touch /tmp/herberger-performance-sampling-done
wait "$sampler_pid"
sampler_pid=
sample_memory
awk -f "$scenarios/overlap.awk" "$stamp/media-processes.log" "$stamp/manager-batches.log"
echo "Platform peak memory: $peak bytes (limit: 1073741824)."
