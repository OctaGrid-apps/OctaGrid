# CLAUDE.md

@AGENTS.md

Use the project subagents in `.claude/agents/` for the roles in AGENTS.md. Their frontmatter selects Claude models and tools. Path-scoped reminders live in `.claude/rules/`.

The [Claude hooks](docs/DEVELOPMENT.md#claude-code-hooks) require PowerShell 7. The stop hook only builds. Run the platform validation in AGENTS.md separately.
