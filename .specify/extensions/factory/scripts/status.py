"""Private helper for Factory lifecycle decisions and artifact freshness."""

import argparse
import hashlib
import json
import os
import re
import stat
import sys
import tempfile
import uuid
from collections.abc import Callable, Mapping
from pathlib import Path
from typing import Literal, NamedTuple, TypedDict


ALLOWED_STATUSES = frozenset({"Draft", "Ready", "Completed"})
STATUS_MARKER = b"**Status**:"
STATUS_LINE = re.compile(
    rb"^(?P<prefix>\*\*Status\*\*: )(?P<value>(?:[^ \t].*?)?)(?P<suffix>[ \t]*)$"
)
HEADING = re.compile(rb"^[ \t]{0,3}(#{1,6})(?:[ \t]+|$)")
SHA256 = re.compile(r"[0-9a-f]{64}")
ATTEMPT_ID = re.compile(r"[0-9a-f]{32}")
BASELINE_VERSION = 1
CONSTITUTION = ".specify/memory/constitution.md"
CONTRACTS = "contracts/"
DESIGN_DOCS = ("research.md", "data-model.md", "quickstart.md")
TASK_MARKER = re.compile(rb"(?m)^[ \t]*- \[([ xX])\]")
Operation = Literal["plan", "tasks"]


class Baseline(TypedDict):
    version: int
    artifact: str
    inputs: dict[str, str]
    output_sha256: str


class Snapshot(NamedTuple):
    fingerprints: dict[str, str]
    buffers: dict[str, str]
    issues: list[str]


def _line_parts(line):
    if line.endswith(b"\r\n"):
        return line[:-2], b"\r\n"
    if line.endswith(b"\n") or line.endswith(b"\r"):
        return line[:-1], line[-1:]
    return line, b""


def _status_value(content: bytes) -> tuple[slice | None, str]:
    candidates = []
    offset = 0
    frontmatter = False
    first_content = True
    for line in content.splitlines(keepends=True):
        body, _ = _line_parts(line)
        if offset == 0 and body == b"---":
            frontmatter = True
        elif frontmatter:
            frontmatter = body not in {b"---", b"..."}
        elif body.strip():
            heading = HEADING.match(body)
            if heading and not (first_content and heading[1] == b"#"):
                break
            if body.lstrip().startswith((b"```", b"~~~")):
                break
            if body.startswith(STATUS_MARKER):
                candidates.append((offset, STATUS_LINE.fullmatch(body)))
            first_content = False
        offset += len(line)

    if not candidates:
        return None, "No canonical Status line was found"
    if len(candidates) != 1:
        return None, "Multiple Status lines were found in the header"
    start, match = candidates[0]
    if match is None:
        return None, "The Status line is malformed"
    return slice(start + match.start("value"), start + match.end("value")), ""


def _sha256(content: bytes) -> str:
    return hashlib.sha256(content).hexdigest()


def spec_fingerprint(content: bytes) -> str:
    value, _ = _status_value(content)
    if value is not None:
        content = content[:value.start] + content[value.stop:]
    return _sha256(content)


def _error(message):
    return {"status": "error", "message": message}


def _skipped(message):
    return {"status": "skipped", "message": message}


def _replace_bytes(
    path: Path, original: bytes | None, updated: bytes, verify: Callable[[], None] | None = None
):
    temporary_path = None
    result = None
    try:
        mode = stat.S_IMODE(path.stat().st_mode) if original is not None else 0o600
        descriptor, temporary_name = tempfile.mkstemp(
            prefix=f".{path.name}.", suffix=".tmp", dir=path.parent
        )
        temporary_path = Path(temporary_name)
        with os.fdopen(descriptor, "wb") as stream:
            stream.write(updated)
            stream.flush()
            os.fsync(stream.fileno())
        os.chmod(temporary_path, mode)

        if verify is not None:
            verify()
        if _existing_bytes(path) != original:
            result = _error(f"{path} changed during the update; no change was written.")
        else:
            os.replace(temporary_path, path)
    except (OSError, ValueError) as error:
        result = _error(f"Could not safely update {path}: {error}")
    finally:
        if temporary_path is not None:
            try:
                temporary_path.unlink(missing_ok=True)
            except OSError as error:
                message = f"Could not remove temporary file {temporary_path}: {error}"
                if result is None:
                    result = _error(message)
                else:
                    result["message"] += f" {message}"
    return result


def _existing_bytes(path: Path) -> bytes | None:
    try:
        return path.read_bytes()
    except FileNotFoundError:
        return None


def _within(path: Path, boundary: Path) -> Path:
    resolved = path.resolve()
    if not resolved.is_relative_to(boundary):
        raise ValueError(f"{path} resolves outside {boundary}.")
    return resolved


def _feature(value: object) -> Path:
    if not isinstance(value, str) or not Path(value).is_absolute():
        raise ValueError("An absolute feature directory from native setup is required.")
    path = Path(value).resolve(strict=True)
    if not path.is_dir():
        raise ValueError(f"Feature path is not a directory: {path}")
    return path


def _feature_key(feature: Path) -> str:
    return _sha256(os.fsencode(os.path.normcase(feature)))


def _operation(value: object) -> Operation:
    if value == "plan":
        return "plan"
    if value == "tasks":
        return "tasks"
    raise ValueError("The generation operation must be plan or tasks.")


def _attempt_id(value: object) -> str:
    if not isinstance(value, str) or ATTEMPT_ID.fullmatch(value) is None:
        raise ValueError("A valid ID from the current pre-hook is required.")
    return value


def _is_digest(value: object) -> bool:
    return isinstance(value, str) and SHA256.fullmatch(value) is not None


def _record_path(root: Path, feature: Path, operation: Operation) -> Path:
    path = root / ".specify" / "factory" / "freshness" / _feature_key(feature) / f"{operation}.json"
    if path.resolve() != path:
        raise ValueError(f"Freshness records must not be redirected by links: {path}")
    return path


def _baseline(data: bytes, operation: Operation) -> Baseline:
    record = json.loads(data)
    artifact = f"{operation}.md"
    if (
        not isinstance(record, dict)
        or type(record.get("version")) is not int
        or record["version"] != BASELINE_VERSION
        or record.get("artifact") != artifact
        or not _is_digest(record.get("output_sha256"))
    ):
        raise ValueError(f"Invalid or unsupported baseline for {artifact}.")
    inputs = record.get("inputs")
    required = {"spec.md", "plan.md"} if operation == "tasks" else {"spec.md"}
    optional = {CONSTITUTION, CONTRACTS, *DESIGN_DOCS} if operation == "tasks" else {CONSTITUTION}
    if not isinstance(inputs, dict) or not (required | optional) <= inputs.keys():
        raise ValueError(f"Incomplete tracked inputs for {artifact}.")
    contract_paths = set(inputs) - required - optional
    if any(not _is_digest(inputs[key]) for key in required) or any(
        inputs[key] != "missing" and not _is_digest(inputs[key]) for key in optional
    ):
        raise ValueError(f"Invalid input fingerprint for {artifact}.")
    if contract_paths and (
        operation != "tasks"
        or inputs[CONTRACTS] == "missing"
        or any(
            not key.startswith(CONTRACTS)
            or any(part in {"", ".", ".."} for part in key.split("/"))
            or not _is_digest(inputs[key])
            for key in contract_paths
        )
    ):
        raise ValueError(f"Invalid contract membership for {artifact}.")
    return Baseline(version=BASELINE_VERSION, artifact=artifact,
                    inputs=inputs, output_sha256=record["output_sha256"])


def _read_file(path: Path, boundary: Path, *, optional: bool = False) -> bytes | None:
    resolved = _within(path, boundary)
    try:
        metadata = resolved.stat()
    except FileNotFoundError:
        if optional and path == resolved:
            return None
        raise
    if not stat.S_ISREG(metadata.st_mode):
        raise ValueError(f"Expected a regular file: {path}")
    return resolved.read_bytes()


def _contract_paths(feature: Path) -> list[str] | None:
    directory = feature / "contracts"
    if directory.resolve() != directory:
        raise ValueError(f"Cannot measure linked contracts directory: {directory}")
    try:
        metadata = directory.stat()
    except FileNotFoundError:
        return None
    if not stat.S_ISDIR(metadata.st_mode):
        raise ValueError(f"Expected a contracts directory: {directory}")

    def fail(error: OSError) -> None:
        raise error

    paths = []
    for folder, dirs, files in os.walk(directory, onerror=fail):
        for name in dirs:
            path = Path(folder) / name
            if path.resolve() != path:
                raise ValueError(f"Cannot measure linked contracts directory: {path}")
        paths.extend((Path(folder) / name).relative_to(feature).as_posix() for name in files)
    return sorted(paths)


def _snapshot(root: Path, feature: Path, operation: Operation, *, deliver: bool = False) -> Snapshot:
    fingerprints, buffers, issues = {}, {}, []

    def collect(key: str, base: Path, optional: bool = False) -> None:
        try:
            content = _read_file(base / key, base, optional=optional)
            if content is None:
                fingerprints[key] = "missing"
            else:
                fingerprints[key] = spec_fingerprint(content) if key == "spec.md" else _sha256(content)
                if deliver:
                    buffers[key] = content.decode("utf-8")
        except (OSError, RuntimeError, ValueError) as error:
            issues.append(f"{key}: {error}")

    collect("spec.md", feature)
    collect(CONSTITUTION, root, optional=True)
    if operation == "tasks":
        collect("plan.md", feature)
        for key in DESIGN_DOCS:
            collect(key, feature, optional=True)
        try:
            paths = _contract_paths(feature)
            fingerprints[CONTRACTS] = (
                "missing" if paths is None else _sha256(json.dumps(paths).encode("ascii"))
            )
            for key in paths or ():
                collect(key, feature)
        except (OSError, RuntimeError, ValueError) as error:
            issues.append(f"{CONTRACTS}: {error}")
    return Snapshot(fingerprints, buffers, issues)


def begin_attempt(payload: Mapping[str, object]) -> dict:
    return {"status": "started", "attempt_id": uuid.uuid4().hex,
            "operation": _operation(payload.get("operation"))}


def measure_inputs(root: Path, payload: Mapping[str, object]) -> dict:
    operation = _operation(payload.get("operation"))
    attempt = _attempt_id(payload.get("attempt_id"))
    feature = _feature(payload.get("feature_dir"))
    snapshot = _snapshot(root, feature, operation, deliver=True)
    if snapshot.issues:
        return _skipped("Could not deliver measured inputs: " + "; ".join(snapshot.issues))
    return {"status": "measured", "attempt_id": attempt, "operation": operation,
            "feature_key": _feature_key(feature), "consumed_inputs": snapshot.fingerprints,
            "buffers": snapshot.buffers}


def measure_output(payload: Mapping[str, object]) -> dict:
    operation = _operation(payload.get("operation"))
    attempt = _attempt_id(payload.get("attempt_id"))
    feature = _feature(payload.get("feature_dir"))
    if payload.get("feature_key") != _feature_key(feature):
        raise ValueError("Output measurement does not match the feature bound at input measurement.")
    buffer = payload.get("content")
    if not isinstance(buffer, str) or not buffer.strip():
        raise ValueError("A complete nonempty UTF-8 output buffer is required before saving.")
    return {"status": "measured", "attempt_id": attempt, "operation": operation,
            "feature_key": _feature_key(feature), "output_path": str(feature / f"{operation}.md"),
            "expected_output_sha256": _sha256(buffer.encode("utf-8"))}


def publish_baseline(
    root: Path, feature: Path, operation: Operation, attempt: object, receipt: object
) -> dict:
    artifact = f"{operation}.md"
    try:
        active_id = _attempt_id(attempt)
        if (
            not isinstance(receipt, dict)
            or receipt.get("attempt_id") != active_id
            or receipt.get("operation") != operation
            or receipt.get("feature_key") != _feature_key(feature)
        ):
            raise ValueError("No matching generation receipt for this attempt, operation and feature.")
        expected = receipt.get("expected_output_sha256")
        save = receipt.get("save_confirmation")
        if not _is_digest(expected) or save != {
            "attempt_id": active_id,
            "output_path": str(feature / artifact),
            "output_sha256": expected,
        }:
            raise ValueError("No matching successful final save confirmation.")
        consumed = receipt.get("consumed_inputs")

        def verify() -> None:
            snapshot = _snapshot(root, feature, operation)
            if snapshot.issues:
                raise ValueError("Could not verify current inputs: " + "; ".join(snapshot.issues))
            if consumed != snapshot.fingerprints:
                raise ValueError("Current tracked inputs do not match the consumed input fingerprints.")
            output = _read_file(feature / artifact, feature)
            if output is None or _sha256(output) != expected:
                raise ValueError(f"Current {artifact} does not match the pre-save output digest.")

        verify()
        path = _record_path(root, feature, operation)
        previous = _read_file(path, root, optional=True)
        record = {"version": BASELINE_VERSION, "artifact": artifact,
                  "inputs": consumed, "output_sha256": expected}
        path.parent.mkdir(parents=True, exist_ok=True)
        updated = (json.dumps(record, sort_keys=True) + "\n").encode("ascii")
        error = _replace_bytes(path, previous, updated, verify)
        if error is not None:
            return error
    except (OSError, RuntimeError, ValueError) as error:
        return _skipped(f"No baseline written for {artifact}: {error}")
    return {"status": "recorded", "message": f"Recorded verified freshness baseline for {artifact}."}


def _freshness(root: Path, feature: Path, operation: Operation) -> dict:
    artifact = f"{operation}.md"
    try:
        output = _read_file(feature / artifact, feature, optional=True)
        if output is None:
            return {"state": "missing"}
        raw = _read_file(_record_path(root, feature, operation), root, optional=True)
        if raw is None:
            return {"state": "unknown", "reason": "No verified generation baseline exists."}
        record = _baseline(raw, operation)
        if _sha256(output) != record["output_sha256"]:
            return {"state": "unknown", "reason": "Current output does not match the recorded save."}
        current = _snapshot(root, feature, operation)
        changed = sorted(key for key, value in current.fingerprints.items()
                         if record["inputs"].get(key) != value)
        if changed:
            return {"state": "stale", "changed_inputs": changed}
        if current.issues:
            return {"state": "unknown", "reason": "; ".join(current.issues)}
        if current.fingerprints != record["inputs"]:
            return {"state": "unknown", "reason": "Baseline input membership could not be verified."}
        return {"state": "fresh"}
    except (OSError, RuntimeError, ValueError) as error:
        return {"state": "unknown", "reason": str(error)}


def freshness_report(root: Path, feature: Path) -> dict:
    return {"status": "reported", "artifacts": {
        "plan.md": _freshness(root, feature, "plan"),
        "tasks.md": _freshness(root, feature, "tasks"),
    }}


def update_status(spec_path, target):
    """Apply target to exactly one recognized Status line or return an explicit result."""
    if not isinstance(target, str) or target not in ALLOWED_STATUSES:
        allowed = ", ".join(sorted(ALLOWED_STATUSES))
        return _error(f"Unsupported target {target!r}; expected one of: {allowed}.")

    path = Path(spec_path)
    try:
        original = path.read_bytes()
    except OSError as error:
        return _error(f"Cannot read spec {path}: {error}")

    value, diagnostic = _status_value(original)
    if value is None:
        return _skipped(f"{diagnostic}; the spec was left unchanged.")
    current_bytes = original[value]
    try:
        current = current_bytes.decode("ascii")
    except UnicodeDecodeError:
        current = None
    if current not in ALLOWED_STATUSES:
        display_value = current_bytes.decode("utf-8", errors="replace")
        return _skipped(
            f"Unrecognized Status value {display_value!r}; the spec was left unchanged."
        )
    if current == target:
        return {
            "status": "already_matching",
            "target": target,
            "message": f"Status is already {target}.",
        }

    replacement = original[:value.start] + target.encode("ascii") + original[value.stop:]
    result = _replace_bytes(path, original, replacement)
    if result is not None:
        return result
    return {
        "status": "updated",
        "target": target,
        "message": f"Status updated to {target}.",
    }


def _task_entries(feature: Path) -> list[bytes]:
    content = _read_file(feature / "tasks.md", feature)
    return TASK_MARKER.findall(content) if content is not None else []


def _finding_count(payload: Mapping[str, object], key: str) -> int:
    value = payload.get(key)
    if type(value) is not int or value < 0:
        raise ValueError(f"No verified {key} finding count.")
    return value


def _lifecycle_target(feature: Path, payload: Mapping[str, object]) -> tuple[str | None, str]:
    event = payload.get("event")
    if event in ("after_specify", "after_clarify", "after_plan", "after_tasks"):
        return "Draft", ""
    if event == "after_analyze":
        mode = payload.get("analysis_mode")
        if mode == "graduate-intermediate":
            critical = _finding_count(payload, "critical")
            high = _finding_count(payload, "high")
            if critical or high:
                return "Draft", ""
            return None, "A clean intermediate Graduate analysis does not promote the spec."
        if mode != "standalone":
            return None, "No verified analysis mode."
        if _finding_count(payload, "critical"):
            return "Draft", ""
        if b" " in _task_entries(feature):
            return "Ready", ""
        return None, "No unchecked tasks remain."
    if event == "graduate-finalization":
        readiness = payload.get("readiness")
        if readiness in ("not ready (findings)", "not ready (clarification)"):
            return "Draft", ""
        if readiness != "ready":
            return None, "No verified final Graduate readiness."
        if b" " in _task_entries(feature):
            return "Ready", ""
        return None, "No unchecked tasks remain."
    if event == "after_implement":
        entries = _task_entries(feature)
        if entries and b" " not in entries:
            return "Completed", ""
        return None, "Implementation did not verify at least one task and zero unchecked tasks."
    if event == "after_converge":
        if payload.get("tasks_appended") is True:
            return "Ready", ""
        return None, "Convergence did not confirm that tasks were appended."
    return None, "No verified lifecycle event."


def apply_lifecycle(root: Path, payload: Mapping[str, object]) -> dict:
    if payload.get("outcome") != "completed":
        return _skipped("The preceding command did not verifiably complete; Status is unchanged.")
    event = payload.get("event")
    graduate_phase = os.environ.get("FACTORY_GRADUATE_PHASE")
    if graduate_phase is not None:
        if event == "graduate-finalization":
            return _skipped("Graduate finalization cannot run inside a workflow phase. Status is unchanged.")
        if (event == "after_analyze" or graduate_phase == "analyze") and (
            graduate_phase != "analyze"
            or event != "after_analyze"
            or payload.get("analysis_mode") != "graduate-intermediate"
        ):
            return _skipped("Graduate Analyze requires the intermediate Analyze hook. Status is unchanged.")
    try:
        feature = _feature(payload.get("feature_dir"))
        target, diagnostic = _lifecycle_target(feature, payload)
        if target is None:
            return _skipped(f"{diagnostic} Status is unchanged.")
        result = update_status(_within(feature / "spec.md", feature), target)
    except (OSError, RuntimeError, ValueError) as error:
        return _skipped(f"{error} Status is unchanged.")
    if event in ("after_plan", "after_tasks"):
        operation = "plan" if event == "after_plan" else "tasks"
        result["evidence"] = publish_baseline(
            root, feature, operation, payload.get("attempt_id"), payload.get("receipt")
        )
    return result


def _run_mode(mode: str, root: Path, payload: Mapping[str, object]) -> dict:
    if mode == "begin":
        return begin_attempt(payload)
    if mode == "read":
        return measure_inputs(root, payload)
    if mode == "measure":
        return measure_output(payload)
    if mode == "report":
        return freshness_report(root, _feature(payload.get("feature_dir")))
    if mode == "lifecycle":
        return apply_lifecycle(root, payload)
    raise ValueError(f"Unknown status helper mode: {mode}")


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("mode", choices=("begin", "read", "measure", "report", "lifecycle"))
    args = parser.parse_args(argv)

    try:
        payload = json.loads(sys.stdin.buffer.read().decode("utf-8-sig"))
        if not isinstance(payload, dict):
            raise ValueError("Expected one JSON object on standard input.")
        result = _run_mode(args.mode, Path.cwd().resolve(), payload)
    except (OSError, RuntimeError, ValueError) as error:
        result = _error(str(error))
    print(json.dumps(result))
    return 1 if result["status"] in {"error", "skipped"} else 0


if __name__ == "__main__":
    sys.exit(main())
