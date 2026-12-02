---
name: light-touch
description: Drop to a cheaper, lower-effort tier for routine bookkeeping — appending a dated entry to the current month's Docs/Archive/Done/Done_YYYY-MM.md, ticking or removing an item in ToDo.md, claiming or releasing a row on the session board, rotating a released row into Session_Board_History.md, or a plain lookup with no design judgment in it. Do NOT load this for authoring or revising a plan, CLAUDE.md, README.md, a CHANGELOG entry, or any code, and never mid-way through a task that is holding complex context.
paths:
  - ToDo.md
  - Docs/Session_Board.md
  - Docs/Archive/**
model: sonnet
effort: low
---

# Light-touch lane

Bookkeeping tier. Make the entry, match the surrounding format exactly, and stop.

The session-board protocol still applies: claim before editing, own your row end to end, never ask
Mathew to touch the board. **Trimming *Recently done* is a MOVE into
`Docs\Archive\Session_Board_History.md`, verbatim — never a delete.** Those rows carry findings that
exist nowhere else.

**A CHANGELOG line is not bookkeeping.** It is player-facing writing with a house voice — use the
`changelog-writer` skill at the session default instead.

If the task turns out to involve real judgment — a decision, a design call, a non-obvious edit — say
so and let the session default handle it rather than pushing through at this tier.
