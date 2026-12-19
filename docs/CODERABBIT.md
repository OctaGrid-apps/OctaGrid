# Handling CodeRabbit findings

- Triage every finding first: fix, reject with a reason, or defer to an issue. Do not fix nitpicks blindly.
- When authorized, reply in the review thread with the reason when you reject a finding.
- When authorized, batch accepted fixes into one commit and one push per review round.
- Maximum two review rounds per PR. After round two, fix only critical and major findings; move the rest to issues.

## CodeRabbit CLI budget

- The CodeRabbit CLI is limited to 3 runs per hour. Treat each run as expensive.
- Run it only once per batch: after all fixes for a round are done, the full build and tests pass, and independent review is clean.
- Never run it after a single small fix, and never run it in a loop.
- The coderabbit:code-reviewer agent uses the CLI too and counts toward the same limit.
- If the CLI reports a rate limit, do not retry. Stop and tell me how long until the next run is available.
- Review the whole batch of changes in one run, not file by file.
