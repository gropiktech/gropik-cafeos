# Power cuts, restarts and sleep: what happens

Rule: **the customer is never charged for time the PC was off.** The server decides this; the PC cannot cheat it.

## How it works
- Every PC sends a sign of life every 10 seconds. The server remembers the last one.
- Every time the agent starts it gets a new random "run id". When a PC reconnects, the server compares: **new run id = the PC restarted or lost power**.
- If it restarted, the time between the last sign of life and now is turned into a **pause**, so the clock effectively stopped when the PC died.
- If the PC slept or hibernated, the agent measures how long and the server gives exactly that back (never more than the real gap).
- If the PC was running and only the network or server was down, nothing is credited: the customer could keep playing, and the PC counted down by itself.

## Scenarios
| What happens | What the customer sees | What the server does |
|---|---|---|
| Power cut, someone holds the power button, or the reset button is pressed | PC boots, lock screen says "Starting", then the timer continues where it stopped | Pauses from the last sign of life, resumes automatically when the PC is back |
| Customer shuts down or restarts Windows during a session | Same as above | Same: the restart time is not charged |
| Sleep or hibernate (power button, lid, idle) | On wake the timer continues where it stopped | Credits the slept time. (Setup turns sleep off, so this should be rare.) |
| Down longer than the limit (default **2 hours**) | PC stays on the lock screen: "Paused" | Session stays **paused for staff**: the dashboard says "Paused after a power interruption". Staff press Resume or End. |
| Server PC loses power, client PCs keep running | Nothing: timers keep counting on each PC | When the server returns, the PCs reconnect with the same run id: no credit |
| Everything loses power (whole café) | Each PC resumes where it stopped when it comes back | Each PC is credited from its last sign of life |
| Network cable pulled, PC still running | Timer keeps going; PC locks itself at the end of grace | No credit (the PC was usable) |
| PC dead and never comes back | Not applicable | Session stays open (never expires by itself while the PC is unknown). Staff press End. |

Settings (dashboard, Settings): **resume automatically** (1 or 0) and **how long a PC may be down and still resume automatically** (minutes).

## What is saved, and where
- **Server:** every session, pause and ledger entry is committed to the database before the server answers (`synchronous=FULL`), so a power cut never loses a change that was confirmed. The database is checked and backed up automatically every 24 hours to `C:\ProgramData\Gropik\backups` (14 kept). If the check ever fails the server logs a critical error: restore the newest backup.
- **Client PC:** the agent saves the session state every 5 seconds and, after a restart, continues from that without counting the time it was off. The server confirms and corrects it as soon as the PC reconnects. The lock state is saved too, so a restart never hands out a free unlocked PC.

## Limits (honest)
- Accuracy is about **10 seconds** (the heartbeat). A hard power-off credits from the last sign of life, so a customer can lose or gain up to that much.
- After a long outage the PC stays locked and "Paused" until staff act. That is deliberate: a PC that was off for hours usually means the customer left.
- Anyone with a Windows administrator account on a client could try to fake restarts to freeze their clock. Customers should use standard accounts (see CLIENT-SETUP.md).
- **Buy a UPS (battery backup) for the server PC and the network switch.** It turns most power cuts into a non-event and protects the database. Client PCs can lose power safely, but the server cannot be trusted to survive every cut without one.
- Fast Startup and sleep: setup turns sleep and hibernate off on all PCs. If you turn them back on, a woken PC is credited by the sleep measurement.

## Test it (README checklist item 11)
1. Start a 30-minute session on a client. Note the time left. **Pull the PC's power** (or hold the button) for 2 minutes. Power on: it comes back, locks briefly, then unlocks with about the same time left as before the cut.
2. Repeat with the Windows **Restart** command inside the session.
3. Put the PC to sleep (Start, Sleep) for 2 minutes and wake it: same result.
4. Set "resume automatically" to 0, repeat step 1: the session stays **Paused**; Resume continues it.
5. Stop the server service for 3 minutes while a client keeps running, start it again: the client's time is **not** credited.
6. In the audit log look for `session.interrupted`.
