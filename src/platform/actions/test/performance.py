"""Run the Platform latency and resource gates on an isolated Linux Compose stamp."""

import json
import os
from pathlib import Path
import re
import secrets
import shutil
import signal
import ssl
import subprocess
from tempfile import TemporaryDirectory
import urllib.error
import urllib.request


PLATFORM = Path(__file__).resolve().parents[2]
SCRIPTS = PLATFORM / "tests/integration/Herberger.Platform.IntegrationTests/performance"
UI = PLATFORM / "src/Herberger.Platform.ManagementUi"
ADMIN_EMAIL = "admin@example.org"
MEMORY_BUDGET = 1024**3
PROCESS_SAMPLER = """
while :; do
  count=0
  for entry in /proc/[0-9]*/comm; do
    if { IFS= read -r name < "$entry"; } 2>/dev/null; then
      case "$name" in
        ffmpeg|ffprobe)
          if { IFS= read -r stat < "${entry%/comm}/stat"; } 2>/dev/null; then
            case "${stat#*) }" in Z\\ *|X\\ *) ;; *) count=$((count+1));; esac
          fi;;
      esac
    fi
  done
  if [ "$count" -ge 2 ]; then printf '%s %s\\n' "$(date +%s%3N)" "$count"; fi
  sleep 0.02
done
"""


def capture(*args, **kwargs):
    return subprocess.check_output(args, text=True, timeout=30, **kwargs).strip()


def run(*args, **kwargs):
    subprocess.run(args, check=True, **kwargs)


def configure_stamp(directory):
    shutil.copyfile(PLATFORM / "deploy/workload/compose.yaml", directory / "compose.yaml")
    secret_dir = directory / "secrets"
    secret_dir.mkdir()
    for name in ("postgres_password", "s3_access_key", "s3_secret_key", "tls_certificate_password"):
        path = secret_dir / name
        path.write_text(secrets.token_hex(24), encoding="ascii")
        path.chmod(0o444)
    certificate = directory / "localhost.crt"
    key = directory / "localhost.key"
    run("openssl", "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "1",
        "-subj", "/CN=localhost", "-addext", "subjectAltName=DNS:localhost",
        "-keyout", key, "-out", certificate, timeout=30)
    bundle = secret_dir / "tls_certificate"
    run("openssl", "pkcs12", "-export", "-inkey", key, "-in", certificate, "-out", bundle,
        "-passout", f"file:{secret_dir / 'tls_certificate_password'}", timeout=30)
    bundle.chmod(0o444)
    (directory / "operator.env").write_text(
        "HERBERGER_PLATFORM_IMAGE=herberger-platform:ci\n"
        "HERBERGER_PUBLIC_BASE_URL=https://localhost\n"
        "HERBERGER_HTTPS_PORT=127.0.0.1:0\n"
        "HERBERGER_CLUB_NAME=Performance Club\n"
        f"HERBERGER_FIRST_ADMINISTRATOR_EMAIL={ADMIN_EMAIL}\n"
        "HERBERGER_SMTP_HOST=localhost\n"
        "HERBERGER_SMTP_FROM=platform@example.org\n"
        "HERBERGER_SMTP_USERNAME=\n", encoding="ascii",
    )
    return certificate


def activate_administrator(compose, compose_env, base, tls):
    # Read the first invitation from this disposable stamp's outbox instead of requiring a relay.
    invitation = capture(*compose, "exec", "-T", "postgres", "psql", "-XAt", "-v", "ON_ERROR_STOP=1",
                         "-U", "herberger", "-d", "herberger", "-c",
                         f"SELECT model->>'token' FROM app.email_delivery WHERE recipient = '{ADMIN_EMAIL}'",
                         env=compose_env)
    if not re.fullmatch(r"[A-Za-z0-9_-]{43}", invitation):
        raise RuntimeError("The stamp did not queue a valid first administrator invitation.")
    password = secrets.token_urlsafe(24)
    activation = urllib.request.Request(
        f"{base}/api/management/v1/auth/invitations/{invitation}/activate",
        json.dumps({"password": password}).encode(), {"Content-Type": "application/json"}, method="POST",
    )
    try:
        with urllib.request.urlopen(activation, context=tls, timeout=10) as response:
            if response.status != 204:
                raise RuntimeError(f"First administrator activation returned HTTP {response.status}.")
    except urllib.error.HTTPError as error:
        raise RuntimeError(f"First administrator activation returned HTTP {error.code}.") from None
    return password


def make_video(path, resource=False):
    size = "1280x720" if resource else "640x360"
    noise = ("-vf", "noise=alls=20:allf=t") if resource else ()
    run("ffmpeg", "-v", "error", "-f", "lavfi", "-i", f"testsrc2=size={size}:rate=30",
        "-t", "16" if resource else "12", *noise, "-c:v", "libx264", "-preset", "ultrafast",
        "-threads", "2", "-pix_fmt", "yuv420p", "-movflags", "+faststart", path, timeout=120)


def check_resource_load(directory, container, env):
    fixture = directory / "intake.mp4"
    make_video(fixture, resource=True)
    observations = directory / "processes.log"
    batches = directory / "batches.log"
    with observations.open("w", encoding="ascii") as output:
        sampler = subprocess.Popen(
            ["docker", "exec", container, "sh", "-c", PROCESS_SAMPLER], stdout=output,
        )
        try:
            run("k6", "run", "--console-output", batches, SCRIPTS / "resource-load.js",
                env={**env, "HERBERGER_VIDEO_FILE": str(fixture)}, timeout=420)
        finally:
            if sampler.poll() is None:
                sampler.terminate()
                sampler.wait(timeout=10)
            else:
                raise RuntimeError(f"Media process sampler exited early ({sampler.returncode}).")

    samples = [tuple(map(int, line.split())) for line in observations.read_text(encoding="ascii").splitlines()]
    log = batches.read_text(encoding="utf-8")
    if "intake-accepted" not in log:
        raise RuntimeError("The resource run did not observe all intake videos becoming accepted.")
    if any(count > 2 for _, count in samples):
        raise RuntimeError("More than two media processes were live at once.")
    intervals = [(int(start), int(end)) for start, end in re.findall(r"manager-batch (\d+) (\d+)", log)]
    if not any(start <= stamp <= end for start, end in intervals for stamp, _ in samples):
        raise RuntimeError("No successful batch from ten distinct Staff Managers overlapped two live media processes.")
    print("Observed two live media processes during an authenticated batch from ten distinct Staff Managers.",
          flush=True)


def check_container(container, started_at):
    inspect = json.loads(capture("docker", "inspect", container))[0]
    state = inspect["State"]
    if inspect["RestartCount"] or state["StartedAt"] != started_at or not state["Running"]:
        raise RuntimeError("The Platform container stopped or restarted during the performance run.")
    peak = int(capture("docker", "exec", container, "cat", "/sys/fs/cgroup/memory.peak"))
    events = dict(line.split() for line in capture(
        "docker", "exec", container, "cat", "/sys/fs/cgroup/memory.events",
    ).splitlines())
    if state["OOMKilled"] or int(events["oom"]) or int(events["oom_kill"]):
        raise RuntimeError("The Platform container recorded an out-of-memory event.")
    if peak > MEMORY_BUDGET:
        raise RuntimeError(f"Platform cgroup peak was {peak} bytes, greater than {MEMORY_BUDGET}.")
    print(f"Platform cgroup peak: {peak} bytes; no OOM or restart.", flush=True)


def verify_stamp(directory, compose, compose_env, certificate):
    run(*compose, "up", "-d", "--no-build", "--wait", "--wait-timeout", "180", timeout=240, env=compose_env)
    container = capture(*compose, "ps", "-q", "platform", env=compose_env)
    started_at = capture("docker", "inspect", "--format", "{{.State.StartedAt}}", container)
    port = capture(*compose, "port", "platform", "8443", env=compose_env).rsplit(":", 1)[1]
    base = f"https://localhost:{port}"
    tls = ssl.create_default_context(cafile=str(certificate))
    with urllib.request.urlopen(f"{base}/health/ready", context=tls, timeout=10) as response:
        if response.status != 200:
            raise RuntimeError(f"Platform readiness returned HTTP {response.status}.")

    playback = directory / "playback.mp4"
    make_video(playback)
    env = {
        **os.environ,
        # Match Playwright's Chromium launch flags on the CI runner; browse only this disposable stamp.
        "K6_BROWSER_ARGS": "no-sandbox,disable-dev-shm-usage",
        "K6_BROWSER_EXECUTABLE_PATH": capture("node", "-p", "require('playwright').chromium.executablePath()", cwd=UI),
        "HERBERGER_URL": base,
        "HERBERGER_INSECURE_TLS": "true",
        "HERBERGER_ADMIN_EMAIL": ADMIN_EMAIL,
        "HERBERGER_ADMIN_PASSWORD": activate_administrator(compose, compose_env, base, tls),
        "HERBERGER_VIDEO_FILE": str(playback),
    }
    for script in ("management-ui.js", "media-range.js", "media-playback.js"):
        run("k6", "run", SCRIPTS / script, env=env, timeout=360)
    check_resource_load(directory, container, env)
    check_container(container, started_at)


def interrupt(signum, _frame):
    raise SystemExit(128 + signum)


def main():
    signal.signal(signal.SIGTERM, interrupt)
    signal.signal(signal.SIGINT, interrupt)
    with TemporaryDirectory(prefix="herberger-performance-") as temporary:
        directory = Path(temporary)
        certificate = configure_stamp(directory)
        compose = ("docker", "compose", "--project-name", directory.name,
                   "--env-file", directory / "operator.env", "-f", directory / "compose.yaml")
        compose_env = {key: value for key, value in os.environ.items() if not key.startswith("HERBERGER_")}
        try:
            verify_stamp(directory, compose, compose_env, certificate)
        finally:
            run(*compose, "down", "--volumes", "--remove-orphans", timeout=90, env=compose_env)


if __name__ == "__main__":
    main()
