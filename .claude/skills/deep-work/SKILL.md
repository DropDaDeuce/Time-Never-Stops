---
name: deep-work
description: Deep reasoning lane for this repo's genuinely hard problems — a Harmony patch that transcribes a vanilla method, the sleep and daily-summary flow, MONO/IL2CPP parity, the reflection layer, multiplayer time sync, a defect whose cause is not yet identified, and equally the non-code hard work — authoring or auditing a plan, reconciling a doc against the source or against the decompile, a wide refactor, or any call that is expensive to reverse. Load it whenever the design or the cause is genuinely open, or the blast radius is wide. Not for bookkeeping (that is light-touch) or for typing out a change already designed.
paths:
  - TNS_Project/**
  - packaging/**
  - Docs/Plans/**
  - Docs/*.md
  - CLAUDE.md
  - README.md
  - CHANGELOG.md
model: fable
effort: max
---

# Deep work lane

Reasoning is running at the top tier for this turn (session default is `high`; this lane is `max`).
It reverts on the next prompt, so arming is a per-turn decision.

**Arm it when the work is hard, not when the budget feels spare.** The capacity is paid for. **When
you are genuinely unsure whether a task warrants this tier, arm it** — the cost of over-arming is
tokens Mathew has already bought; the cost of under-arming is a wrong design that gets built,
shipped to two package pages, and unpicked later. Those are not symmetric.

What still does *not* belong here: appending a Done entry, ticking a checkbox, claiming a board row,
or transcribing a change that is already fully designed. If a task turns out to be mechanical once
you look, do it and move on — don't manufacture depth to justify the lane.

## What this tier is actually for

Depth here goes into the failure modes this repo keeps paying for, not into longer prose:

- **Read the decompile before you reason about a game type.** `D:\Projects\Schedule 1\References\`
  is a full decompile of both arms, outside the repo. This repo's whole failure mode is guessing at
  a private game member and shipping a silent no-op — both entries that once sat under
  *Known-broken* were exactly that, and both died the moment someone read the source. **A claim
  about a game type that could have been checked there and was not is not a finding.** Read the
  MONO side for logic; the IL2CPP files prove names, signatures and visibility only.
- **"It compiles" is not evidence, and it is all a session can produce.** No tests, and no session
  can run this game. Say what you built and what remains unverified, and name what Mathew would have
  to do to settle it — a play session, a two-machine lobby, a `Latest.log` with
  `EnableDebugLogging` on.
- **Both arms, always.** A fix applied to one `#if` branch compiles fine and ships broken to half
  the players. The abstraction is nothing but the `using` alias block at the top of each file, so
  parity is a thing you check, not a thing the type system gives you.
- **Never reach for a FIELD by reflection if it has to work on IL2CPP.** Il2CppInterop regenerates
  native fields as `public unsafe` properties (`<Name>k__BackingField` → `_Name_k__BackingField`),
  so `AccessTools.Field` finds nothing and the call silently no-ops. Property setters are methods
  and work on both arms.
- **A transcription drifts from the thing it transcribes.** The 4AM bypass and silent sleep are
  hand-copies of vanilla methods. When the game updates, they get **re-read against the original**,
  not patched by feel — and the RPC hash suffix is a hash of the *signature*, so it moves when
  parameters change and collides between unrelated methods.
- **Doubt the doc.** The source is the truth; a doc that disagrees is the bug, and the same wrong
  fact has been found sitting in two sections of one file, one of them announcing the fix for the
  other. Pointers rot exactly like values do.
- **Delegate the refutation.** When a finding matters, hand it to the `verify` agent and let it try
  to break the claim while you keep going. Don't grade your own work.

## Repo rules still apply in full

`CLAUDE.md` is law. In particular: every change lands in **both** arms; `-Publish` is never run
unasked; a build takes the `BUILD` lock because it rewrites both tomls and copies into the live game
folder; and `Docs\Session_Board.md` gets read and claimed before your first edit.
