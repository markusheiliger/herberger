"""Build Copilot CLI commands for unattended workflow sessions. Standard library only."""

from decimal import Decimal, InvalidOperation
from pathlib import Path


def validate_ai_credit_cap(value):
    """Return a positive finite Copilot credit cap, or None when no cap was configured."""
    value = (value or "").strip()
    if not value:
        return None
    try:
        cap = Decimal(value)
    except InvalidOperation:
        raise ValueError(f"`{value}` is not a valid maximum AI credit value.") from None
    if not cap.is_finite() or cap <= 0:
        raise ValueError("The maximum AI credit value must be a positive finite number.")
    return value


def copilot_command(prompt, share_file, model, max_ai_credits=None):
    # The result and session files live outside the checkout; without --add-dir the CLI denies the
    # write, and an unattended run has nobody to approve it.
    command = ["copilot", "-p", prompt, "--no-ask-user", "--deny-tool=shell(git push)",
               f"--model={model or 'auto'}", f"--add-dir={Path(share_file).parent}",
               "--secret-env-vars=COPILOT_GITHUB_TOKEN,GH_TOKEN", f"--share={share_file}"]
    cap = validate_ai_credit_cap(max_ai_credits)
    if cap is not None:
        command.extend(["--max-ai-credits", cap])
    return command
