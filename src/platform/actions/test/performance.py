#!/usr/bin/env python3
"""Run the Platform performance budgets on a disposable Linux Compose stamp."""

import json
import os
from pathlib import Path
import secrets
import shutil
import subprocess
import tempfile
import threading
from concurrent.futures import ThreadPoolExecutor
from contextlib import contextmanager

from performance_seed import Api, STAFF, complete_upload, ready_video, seed, stage_upload, wait_for

ROOT = Path(__file__).resolve().parents[4]
PLATFORM = ROOT / "src/platform"
SCRIPTS = PLATFORM / "tests/integration/Herberger.Platform.IntegrationTests/performance"
UI = PLATFORM / "src/Herberger.Platform.ManagementUi"
ADMIN = "performance-admin@example.org"
MEMORY_BUDGET = 1024 ** 3


def run(*args, capture=False, env=None, cwd=ROOT, timeout=300):
    result = subprocess.run(args, check=True, cwd=cwd, env=env, text=True, timeout=timeout,
                            stdout=subprocess.PIPE if capture else None)
    return result.stdout.strip() if capture else None


class Stamp:
    def __init__(self, directory):
        self.directory = directory
        self.project = "herberger-perf-" + secrets.token_hex(6)
        self.certificate = directory / "tls.pem"
        self.secret_files()
        self.override = directory / "performance.compose.json"
        self.override.write_text(json.dumps({"services": {
            "mail": {
                "image": "axllent/mailpit:v1.27.4",
                "networks": ["egress"],
                "ports": ["127.0.0.1:0:8025"],
            },
            "toxiproxy": {
                "image": "ghcr.io/shopify/toxiproxy:2.12.0",
                "networks": ["egress"],
                "ports": ["127.0.0.1:0:8474", "127.0.0.1:0:8666"],
            },
        }}))
        self.operator = directory / "operator.env"
        self.operator.write_text(
            f"HERBERGER_PLATFORM_IMAGE={os.environ.get('HERBERGER_TEST_PLATFORM_IMAGE', 'herberger-platform:ci')}\n"
            "HERBERGER_RUSTFS_IMAGE=rustfs/rustfs@sha256:2b7ab5b97481d4670de29826b09999ec809ad94e1825cec39642023477742620\n"
            "HERBERGER_HTTPS_PORT=127.0.0.1:0\n"
            "HERBERGER_PUBLIC_BASE_URL=https://localhost\n"
            "HERBERGER_CLUB_NAME=Performance Test Club\n"
            f"HERBERGER_FIRST_ADMINISTRATOR_EMAIL={ADMIN}\n"
            "HERBERGER_SMTP_HOST=mail\n"
            "HERBERGER_SMTP_PORT=1025\n"
            "HERBERGER_SMTP_USERNAME=\n"
            "HERBERGER_SMTP_FROM=platform@example.org\n"
            "HERBERGER_SMTP_USE_STARTTLS=false\n"
        )

    def secret_files(self):
        files = self.directory / "secrets"
        files.mkdir()
        for name in ("postgres_password", "s3_access_key", "s3_secret_key", "tls_certificate_password"):
            (files / name).write_text(secrets.token_hex(16))
        key = self.directory / "tls.key"
        subprocess.run(
            ["openssl", "req", "-x509", "-newkey", "rsa:2048", "-noenc", "-days", "1", "-subj", "/CN=localhost",
             "-addext", "subjectAltName=DNS:localhost", "-keyout", key, "-out", self.certificate],
            check=True, stdout=subprocess.DEVNULL, stderr=subprocess.PIPE, timeout=30,
        )
        run("openssl", "pkcs12", "-export", "-inkey", key, "-in", self.certificate,
            "-passout", f"file:{files / 'tls_certificate_password'}", "-out", files / "tls_certificate")
        # Compose's non-root Platform user reads the mounted file, not the private temporary directory.
        (files / "tls_certificate").chmod(0o644)
        key.unlink()

    def compose(self, *args, **kwargs):
        return run("docker", "compose", "--project-name", self.project, "--project-directory", self.directory,
                   "--env-file", self.operator, "-f", PLATFORM / "deploy/workload/compose.yaml",
                   "-f", self.override, *args, **kwargs)

    def url(self, scheme, service, port):
        published = self.compose("port", service, str(port), capture=True)
        return f"{scheme}://localhost:{published.rsplit(':', 1)[1]}"

    def container(self, service):
        return self.compose("ps", "-q", service, capture=True)

    def qdisc(self, service, *args):
        pid = run("docker", "inspect", "--format", "{{.State.Pid}}", self.container(service), capture=True)
        privilege = () if os.geteuid() == 0 else ("sudo", "-n")
        run(*privilege, "nsenter", "-t", pid, "-n", "tc", "qdisc", *args)


@contextmanager
def stamp_running(stamp):
    try:
        stamp.compose("up", "-d", "--no-build", "--wait", "--wait-timeout", "180")
        base = stamp.url("https", "platform", 8443)
        Api(base, stamp.certificate).request("/health/ready")
        yield base
    finally:
        stamp.compose("down", "--volumes", "--remove-orphans", "--timeout", "5")


def videos(directory):
    playback = directory / "playback.mp4"
    run("ffmpeg", "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=1280x720:rate=25",
        "-t", "20", "-threads", "2", "-c:v", "libx264", "-preset", "ultrafast",
        "-pix_fmt", "yuv420p", "-g", "25", "-movflags", "+faststart", playback)
    # A larger MKV keeps real remux processes running long enough to observe overlap.
    intake = directory / "intake.mkv"
    loops = (112 * 1024 ** 2) // playback.stat().st_size
    run("ffmpeg", "-v", "error", "-stream_loop", str(loops), "-i", playback, "-c", "copy", intake)
    return playback, intake


def media_workers(container):
    rows = run("docker", "top", container, "-eo", "pid,comm", capture=True, timeout=10).splitlines()
    return {pid: name for pid, name in (line.split() for line in rows[1:]) if name in ("ffmpeg", "ffprobe")}


def exercise_concurrency(container, client, match_id, managers, intake):
    if len({manager_id for manager_id, _ in managers}) != 10:
        raise RuntimeError("The load requires ten distinct Staff Managers")
    with ThreadPoolExecutor(max_workers=12) as pool:
        for _ in range(3):
            uploads = [stage_upload(client, match_id, intake) for _ in range(2)]
            start = threading.Barrier(3)

            def complete(path):
                start.wait(timeout=10)
                return complete_upload(client, path)

            completions = [pool.submit(complete, path) for path in uploads]
            start.wait(timeout=10)

            def two_workers():
                workers = media_workers(container)
                if len(workers) > 2:
                    raise RuntimeError(f"Platform exceeded its two-process media limit: {workers}")
                return workers if list(workers.values()) == ["ffmpeg", "ffmpeg"] else None

            try:
                before = wait_for("two simultaneous media processes", two_workers, timeout=12, interval=0.03)
            except TimeoutError as error:
                print(f"{error}; will retry with a new upload pair", flush=True)
                before = set()
            if before:
                batch_start = threading.Barrier(11)

                def discover(manager):
                    batch_start.wait(timeout=10)
                    manager.request(STAFF + "/manager/jobs/available?limit=10")

                batch = [pool.submit(discover, manager) for _, manager in managers]
                batch_start.wait(timeout=10)
                for request in batch:
                    request.result()
                overlap = before == two_workers()
            else:
                overlap = False
            for completion in completions:
                ready_video(client, completion.result())
            if overlap:
                print("Observed two media processes during a batch of ten authenticated Manager requests", flush=True)
                return
    raise RuntimeError("Did not observe two media processes overlapping an authenticated batch from ten Managers")


def check_resources(container, initial):
    state = json.loads(run("docker", "inspect", container, capture=True))[0]
    if (state["RestartCount"] != 0 or state["State"]["OOMKilled"]
            or state["State"]["StartedAt"] != initial["State"]["StartedAt"] or not state["State"]["Running"]):
        raise RuntimeError("Platform was killed, restarted or stopped during the performance run")
    peak, *events = run("docker", "exec", container, "cat", "/sys/fs/cgroup/memory.peak",
                        "/sys/fs/cgroup/memory.events", capture=True).splitlines()
    counters = {name: int(value) for name, value in (line.split() for line in events)}
    if counters["oom"] or counters["oom_kill"]:
        raise RuntimeError("Platform cgroup reported an OOM during the performance run")
    print(f"Platform cgroup memory peak: {peak} bytes (budget: {MEMORY_BUDGET})", flush=True)
    if int(peak) > MEMORY_BUDGET:
        raise RuntimeError("Platform exceeded its 1 GiB cgroup memory budget")


def k6(script, base, credentials):
    env = {**os.environ, **credentials, "HERBERGER_URL": base, "HERBERGER_INSECURE_TLS": "true"}
    if script == "media-playback.js":
        if not env.get("K6_BROWSER_EXECUTABLE_PATH"):
            env["K6_BROWSER_EXECUTABLE_PATH"] = run(
                "node", "-p", "require('@playwright/test').chromium.executablePath()", cwd=UI, capture=True,
            )
        # The test browser only opens the disposable loopback stamp, as in Playwright's default launch.
        env.setdefault("K6_BROWSER_ARGS", "no-sandbox")
    run("k6", "run", "--quiet", SCRIPTS / script, env=env, timeout=600)


def media_profiles(stamp, credentials):
    control = Api(stamp.url("http", "toxiproxy", 8474))
    control.request("/proxies", method="POST", status=201,
                    body={"name": "media", "listen": "0.0.0.0:8666", "upstream": "platform:8443"})
    base = stamp.url("https", "toxiproxy", 8666)
    toxics = "/proxies/media/toxics"
    for name, kb_per_s, up_ms, down_ms, loss in (
        ("wired club LAN", 12500, 2, 3, 0),
        ("club Wi-Fi", 6250, 10, 10, 0.1),
    ):
        print(f"Media profile: {name}", flush=True)
        if loss:
            # Toxiproxy is a TCP proxy. Apply packet loss at its network namespace, not by breaking TCP streams.
            stamp.qdisc("toxiproxy", "replace", "dev", "eth0", "root", "netem", "loss", "random", f"{loss}%")
        names = []
        for stream, delay in (("upstream", up_ms), ("downstream", down_ms)):
            for toxic, attributes in (("latency", {"latency": delay}), ("bandwidth", {"rate": kb_per_s})):
                toxic_name = f"{stream}-{toxic}"
                control.request(toxics, method="POST", status=200, body={
                    "name": toxic_name, "type": toxic, "stream": stream, "attributes": attributes,
                })
                names.append(toxic_name)
        k6("media-range.js", base, credentials)
        k6("media-playback.js", base, credentials)
        for toxic_name in names:
            control.request(f"{toxics}/{toxic_name}", method="DELETE", status=204)


def main():
    for tool in ("docker", "ffmpeg", "k6", "node", "nsenter", "openssl", "tc"):
        if not shutil.which(tool):
            raise RuntimeError(f"Missing performance test dependency: {tool}")
    with tempfile.TemporaryDirectory(prefix="herberger-performance-") as temporary:
        stamp = Stamp(Path(temporary))
        playback, intake = videos(stamp.directory)
        with stamp_running(stamp) as base:
            container = stamp.container("platform")
            initial = json.loads(run("docker", "inspect", container, capture=True))[0]
            admin, coach, client, match, managers = seed(
                base, stamp.url("http", "mail", 8025), stamp.certificate, ADMIN, managers=10,
            )
            video_id = complete_upload(client, stage_upload(client, match, playback))
            ready_video(client, video_id)
            # Bound S3 read speed during intake so real remuxes overlap even on fast runners.
            stamp.qdisc("rustfs", "replace", "dev", "eth0", "root",
                        "tbf", "rate", "100mbit", "burst", "256kb", "latency", "150ms")
            try:
                exercise_concurrency(container, client, match, managers, intake)
            finally:
                stamp.qdisc("rustfs", "del", "dev", "eth0", "root")
            media_profiles(stamp, {"HERBERGER_COACH_EMAIL": coach["email"], "HERBERGER_COACH_PASSWORD": coach["password"],
                                   "HERBERGER_VIDEO_ID": video_id})
            k6("management-ui.js", base, {"HERBERGER_ADMIN_EMAIL": admin["email"],
                                         "HERBERGER_ADMIN_PASSWORD": admin["password"]})
            check_resources(container, initial)


if __name__ == "__main__":
    main()
