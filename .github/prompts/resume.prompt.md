---
description: "Resume work in a new chat from .copilot/handoff.md and continue with the next task"
argument-hint: "Next task for this session (optional; overrides handoff Next step)"
agent: "agent"
---

Start this session from the previous handoff:

1. Read `.copilot/handoff.md` in the workspace root. If missing, stop and say so.
2. Verify quickly that the state is still valid (`git branch --show-current`, `git status --short`). Report any drift from the handoff.
3. Treat the handoff as context only; do not repeat its summary unless asked.
4. If the argument is non-empty, use it as the task for this session. Otherwise ask for or execute the handoff **Next step**.
5. Work on that task now, following the handoff **Constraints**.
