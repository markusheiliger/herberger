#!/usr/bin/env bash
# Installs or updates this VM's Herberger stamp. The Custom Script extension in stamp.bicep runs
# it as root on every deployment, from a folder with the files stamp.bicep wrote:
#   HERBERGER_IMAGE_TOKEN=<token> install.sh <image-artifact-url>
# The folder holds the Compose files, the Caddyfile, operator.env and, for authenticated SMTP, smtp_password, plus
# compose.preview.yaml and mail_password for previews. The image artifact is a zip with
# platform-image.tar.gz. Generated secrets stay on the VM and are created only once.
set -euo pipefail

image_url="$1"
bundle="$(cd "$(dirname "$0")" && pwd)"
stamp=/opt/herberger/stamp

cloud-init status --wait > /dev/null || true
if ! docker compose version > /dev/null 2>&1; then
  echo "Docker Compose is not installed; check the VM's cloud-init log." >&2
  exit 1
fi

mkdir -p "$stamp/secrets" "$stamp/caddy-routes"
chmod 700 "$stamp/secrets"
rm -f "$stamp"/compose*.yaml "$stamp"/caddy-routes/*.caddy
cp "$bundle"/compose*.yaml "$bundle/Caddyfile" "$bundle/operator.env" "$stamp/"

# Containers read the secrets as non-root users; the folder keeps them private on the VM.
secret() {
  [ -s "$stamp/secrets/$1" ] || openssl rand -hex "$2" > "$stamp/secrets/$1"
}
secret postgres_password 24
secret s3_access_key 10
secret s3_secret_key 20
set -a
# shellcheck source=/dev/null
. "$stamp/operator.env"
set +a

files=(-f compose.yaml -f compose.caddy.yaml)
if [[ ${HERBERGER_SMTP_USERNAME:-} =~ [^[:space:]] ]]; then
  if [[ ! -r "$bundle/smtp_password" || ! -s "$bundle/smtp_password" ]]; then
    echo "The secret 'smtp_password' is required when the mail relay needs authentication." >&2
    exit 1
  fi
  cp "$bundle/smtp_password" "$stamp/secrets/smtp_password"
  files+=(-f compose.smtp-auth.yaml)
else
  rm -f "$stamp/secrets/smtp_password"
fi
chmod 644 "$stamp"/secrets/*

echo "Loading $HERBERGER_PLATFORM_IMAGE"
# curl doesn't send the token on to the storage host the artifact URL redirects to.
curl --fail --silent --show-error --location --retry 5 \
  --header "Authorization: Bearer $HERBERGER_IMAGE_TOKEN" --output "$bundle/image.zip" "$image_url"
python3 -m zipfile -e "$bundle/image.zip" "$bundle/image"
gunzip --stdout "$bundle/image/platform-image.tar.gz" | docker load --quiet
rm -rf "$bundle/image.zip" "$bundle/image"
docker tag herberger-platform:ci "$HERBERGER_PLATFORM_IMAGE"

if [ -f "$stamp/compose.preview.yaml" ]; then
  files+=(-f compose.preview.yaml)
  if [ -s "$bundle/mail_password" ]; then
    hash="$(docker run --rm caddy:2 caddy hash-password --plaintext "$(cat "$bundle/mail_password")")"
    cat > "$stamp/caddy-routes/mail.caddy" <<EOF
handle /mail/* {
	basic_auth {
		preview $hash
	}
	reverse_proxy mailpit:8025
}
EOF
  fi
fi

cd "$stamp"
docker compose "${files[@]}" --env-file operator.env up --detach --no-build --remove-orphans
# Caddy only reads its configuration on start.
docker compose "${files[@]}" --env-file operator.env restart caddy

for _ in $(seq 1 60); do
  if docker compose "${files[@]}" --env-file operator.env exec -T platform \
      curl --fail --silent --output /dev/null http://localhost:8080/health/ready 2> /dev/null; then
    docker images herberger-platform --format '{{.Repository}}:{{.Tag}}' \
      | grep --invert-match --line-regexp --fixed-strings "$HERBERGER_PLATFORM_IMAGE" \
      | xargs --no-run-if-empty docker rmi > /dev/null || true
    docker image prune --force > /dev/null || true
    echo "The stamp is ready."
    exit 0
  fi
  sleep 5
done

echo "The Platform did not become ready." >&2
docker compose "${files[@]}" --env-file operator.env ps --all >&2
docker compose "${files[@]}" --env-file operator.env logs --tail 40 init platform >&2
exit 1
