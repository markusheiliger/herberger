Triage the `/task` lines suggested from Copilot's review {{review_url}} of pull request #{{pull}} in {{repository}}. The pull request implements the Spec Kit spec `specs/{{spec}}/`. The pull request's comments are the spec's implementation log, so every decision you help me make must end up on it.

```
{{tasks}}
```

1. Go through the lines above one at a time, in order. For each, read the review comment it links and explain why the task was suggested: what the finding says, the code it refers to, and the requirement or task in spec.md, plan.md or tasks.md it relates to. Then ask me to accept or decline the line. When I decline it, ask me for a short reason.
2. Do not change any file, and do not reply to or resolve review comments.
3. When every line is decided, show what you will post and ask me to confirm: the accepted lines unchanged, and each declined line with my reason. When I declined every line, also ask whether to hand the pull request over to its human reviewers, and for the reason the findings need no work.
4. After I confirm, post these comments on the pull request, each by writing its body to a temporary file and running `gh pr comment {{pull}} --repo {{repository}} --body-file <file>`, in this order:
   1. When I declined any line: a comment whose first line is `Declined findings of Copilot's review {{review_url}}:`, followed by one bullet per declined line: `` - `<the line>`: <my reason> ``.
   2. When I accepted any line: a comment with only the accepted lines, one per line.
   3. When I declined every line and agreed to hand over: a comment `/handover <my reason>`.
5. Report the URLs of the comments. `/task` lines become tasks in tasks.md, implementation continues and Copilot reviews again; `/handover` asks the spec issue's assignees to review.
