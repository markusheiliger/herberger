"""`/handover <reason>`: skip Copilot's findings and ask people to review.

Only applies to an open spec pull request that is ready for review and whose latest Copilot review
covers the current head and has findings. Requests a review from the human assignees of the spec's
issue and records who skipped the findings, why, and which review they came from, so the pull
request keeps the decision.
"""

from github import COPILOT_LOGINS, assignees, command_block

USAGE = ("Say why Copilot's findings need no work, for example:\n\n"
         + command_block("/handover The findings are style preferences the spec does not require"))


def latest_copilot_review(github, number):
    reviews = [r for r in github.paginate(f"pulls/{number}/reviews?per_page=100")
               if r["user"]["login"] in COPILOT_LOGINS]
    return reviews[-1] if reviews else None


def handle(context, text):
    reason = " ".join(text.split())
    if not reason:
        context.reply(USAGE)
        return
    github, pull = context.github, context.pull
    number = pull["number"]
    if pull.get("draft"):
        context.reply("Implementation is still running; there are no Copilot findings to skip yet.")
        return
    review = latest_copilot_review(github, number)
    if not review:
        context.reply("Copilot has not reviewed this pull request; there are no findings to skip.")
        return
    if review.get("commit_id") != pull["head"]["sha"]:
        context.reply("Copilot has not reviewed the latest changes yet; wait for its review.")
        return
    comments = github.paginate(f"pulls/{number}/reviews/{review['id']}/comments?per_page=100")
    findings = [c for c in comments if not c.get("in_reply_to_id")]
    if not findings:
        context.reply("Copilot's latest review has no findings, so its assignees were already asked to review.")
        return
    requested = github.request_reviews(number, assignees(github.spec_issues().get(context.spec)), context.log)
    count = f"{len(findings)} finding" + ("" if len(findings) == 1 else "s")
    who = (f"Requested a review from {', '.join(f'`{login}`' for login in requested)}." if requested
           else "Request a reviewer: the spec's issue has no assignees, or they could not be requested.")
    context.reply(f"@{context.author} handed over without fixing the {count} of "
                  f"[Copilot's review]({review['html_url']}).\n\n**Reason:** {reason}\n\n{who}")
