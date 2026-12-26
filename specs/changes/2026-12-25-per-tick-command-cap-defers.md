---
release: unreleased
specs: [heartbeat.md, sessions-and-connections.md]
---

# The Per-Tick Command Cap Defers Input Instead of Dropping It

## Why

The game loop runs at most 10 commands per session per tick. It took the next line off the
queue first and checked the cap second, so the line that hit the cap was discarded: no output,
no log, no "Slow down." A player who pasted 25 commands lost the 11th and the 22nd.

It also made the scenario gate flaky on CI. The drain keeps reading while the tick runs, so a
client that answers output quickly gets its next command into the same tick. When the CI
machine preempted the game thread, the runner fitted five steps (a command and a sync each)
into one tick, and the sixth step's command vanished: `quit` in `new-player.md`, `dig west` in
`dig-pack-area.md`. Its sync was still answered on the next tick, so the runner saw a command
with an echo, a prompt and no output.

## What

The cap is checked before the dequeue. Input over the cap stays queued, in order, and runs on
the next tick. The cap itself is unchanged at 10, and so are the queue depth limit and flood
protection, which still refuse input on purpose.

Tests: `GameLoopTests.Tick_CommandsOverThePerTickCap_WaitForTheNextTick` and
`GameLoopTests.Tick_InputArrivingWhileTheTickIsDraining_IsNeverLost`.
