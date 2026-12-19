# CLAUDE.md

@AGENTS.md

Working rules for Claude Code in this repository.

## Fixing bugs and review findings

### Before editing
- Find the root cause first. Fix the cause, not the symptom.
- Run an impact analysis: find every caller and usage of the code you plan to change (methods, properties, events, bindings, DI registrations, XAML references). List which features depend on it.
- If the change touches shared code, a public signature, or behavior used by more than one feature, stop and ask before editing.
- If the code you will change has weak test coverage, first write characterization tests that lock in the current behavior the fix must preserve, not the defect. Cover the defect with a regression test that fails before the fix and passes after it.

### While editing
- Keep the diff minimal and scoped to the finding. Do not refactor, rename, or reformat unrelated code.
- Never modify or delete existing tests to make them pass. If an existing test fails, treat it as a regression you caused, unless you can show the test itself is wrong; then ask.
- Do not suppress warnings, add `#pragma`, or loosen nullability to make the build pass.

### After editing
- Run `dotnet build` and the full `dotnet test` for the whole solution, not just the new test. All must pass.
- Re-check the impact list: for each dependent feature, state why it is unaffected or what test covers it.
- Before committing, run an independent review of the diff with a fresh Claude subagent that has no context of the fix (for example /code-review). Its only question: what else could this change break? Do not use CodeRabbit for this step.

## Code comments

### What a comment is for
- A comment explains why the code is the way it is: intent, a non-obvious constraint, a workaround and its reason, a known limitation. It does not repeat what the code already says.
- Write comments for a future reader of the code who has never seen our conversation.

### Never write
- Comments addressed to me or referring to the chat: "as you asked", "fixed per your request", "now this handles the case we discussed", "changed from X to Y".
- Change logs or history in comments ("previously this used...", "updated to...", "new version"). History belongs in commit messages and PR descriptions.
- Comments that narrate the edit ("added null check here", "moved this from Foo").
- Commented-out code. Delete it; git keeps the history.
- TODO or FIXME without a clear reason. If something must be done later, say so in your summary to me instead, and I will decide whether it becomes an issue.

### Keep comments in sync with code
- When you change a method's signature, behavior, parameters, return value, or exceptions, update or remove every comment and XML doc (`/// <summary>`, `<param>`, `<returns>`, `<exception>`) that describes it, in the same change.
- Remove `<param>` tags for parameters that no longer exist and add them for new ones.
- When you touch a method, read the comments around it. If a comment no longer matches the code, fix or delete it, even if you did not write it.
- A wrong comment is worse than no comment. If unsure whether a comment is still true, check the code; if it is not, delete it.

### XML docs
- Public APIs get XML docs that describe the contract (what it does, inputs, outputs, exceptions), not the implementation.
- Private and internal code gets comments only where the why is not obvious.

## Handling CodeRabbit findings
- Triage every finding first: fix, reject with a reason, or defer to an issue. Do not fix nitpicks blindly.
- Reply in the review thread with the reason when you reject a finding.
- Batch all accepted fixes into one commit and one push per review round.
- Maximum two review rounds per PR. After round two, fix only critical and major findings; move the rest to issues.

### CodeRabbit CLI budget
- The CodeRabbit CLI is limited to 3 runs per hour. Treat each run as expensive.
- Run it only once per batch: after all fixes for a round are done, the full build and tests pass, and the Claude subagent review is clean.
- Never run it after a single small fix, and never run it in a loop.
- The coderabbit:code-reviewer agent uses the CLI too and counts toward the same limit.
- If the CLI reports a rate limit, do not retry. Stop and tell me how long until the next run is available.
- Review the whole batch of changes in one run, not file by file.

## Talking to me
- Explanations, reasoning, and answers to my questions go in your chat reply, never into the code.
- At the end of a fix, summarize: what caused the bug, what you changed, which features you checked for impact, and anything you deferred.
