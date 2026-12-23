---
description: "Save a handoff note (.copilot/handoff.md) so a new chat session can resume this work"
argument-hint: "Optional note to include in the handoff"
agent: "agent"
---

Prepare a handoff for a brand-new chat session.

1. Inspect the workspace state:
   - `git branch --show-current`, `git log --oneline -10`, `git status --short`
   - Current task, decisions made, files modified/created, tests/build results and exact commands.
2. Write `.copilot/handoff.md` (overwrite it) with these sections:
   - **Task**: what we are doing and why.
   - **Repo/Branch**: path, branch, HEAD commit, branch base.
   - **State**: completed work, key code decisions, files touched (path + what changed).
   - **Verification**: build/test commands run and results.
   - **Open items**: pending tasks, blockers, untracked files, known issues.
   - **Constraints**: user preferences and environment facts (OS, frameworks, what not to touch).
   - **Next step**: the single next action to take.
   - **Extra note**: content of the argument, if any.
3. Keep it factual and compact. No code blocks of unchanged code. Reference file paths relative to repo root.
4. Confirm written path and show only the Next step line.
