# When a PC cannot reach the server

## What you decide (Settings, all on the server)
| Setting | Default | Meaning |
|---|---|---|
| If a PC cannot reach this server for a while, let it be used freely | **0 (off)** | 1 = a PC opens up for free use when the server stays out of contact; 0 = it stays locked, as before |
| Free use starts after the PC has been out of contact for | 5 min | the waiting time before it opens |
| Only if the PC's own network is connected | 1 (on) | stops "pull the cable to get free time" (see below) |
| Warning before it locks again when the server returns | 60 sec | how long the customer has to finish or ask staff when the server comes back |

Nothing is fixed in the program. When you change a setting, every connected PC receives the new rules immediately, and **each PC keeps the last rules it received**, saved on its disk. So the rules still apply while the server is unreachable, and after the PC restarts. A PC that has never reached the server has no rules yet and stays locked.

## What happens
1. The connection to the server is lost (server PC off, crashed, restarting, network trouble). Existing rules still apply: a running session keeps counting down by itself and locks at the end of its grace time.
2. If the owner switched free use on, and the PC has been out of contact for the chosen minutes, **the PC opens for free use**: no timer, no limit. A small amber label in the corner says "Server not reachable, Free use".
3. When the server answers again, **the server is in charge again**. If a session is running, the PC stays open under it. If not, the customer gets a message ("The server is back. This PC will lock in 60 seconds unless staff start a session for it") and then it locks.
4. The PC tells the server how long it was in free use, and the audit log shows a line such as `pc.free_use: 25 min of free use while the server could not be reached`. Review these: they are the time you did not charge for.

## Be clear about the trade-off
This setting trades control for continuity. It is **off by default** for that reason.
- **The server being down is not the only way to look "unreachable".** The "only if the PC's own network is connected" setting (on by default) means a PC whose cable is pulled or whose Wi-Fi is off does **not** go free, because its own network adapter is down, while a PC whose network is fine but whose server is dead does. Keep it on.
- A customer with Windows administrator rights could still block the server on the PC itself (for example with a firewall rule) and wait. Customers should use standard accounts (see CLIENT-SETUP.md).
- The server being off for many hours means every PC becomes free, and sessions that were running when it died are decided only when it returns. Use a UPS for the server and the network switch so this stays rare.
- While a PC is in free use you cannot start a session on it, view it remotely, or send it commands: the server cannot reach it.

## Settings of other situations that you might confuse with this
- **A PC losing power or restarting** (not the server): the time off is not charged. See POWER-AND-RECOVERY.md.
- **One PC offline while others are fine:** same rule applies per PC, using that PC's own waiting time.

## Test it
1. Settings: switch free use on, set 2 minutes. Wait until the PCs are connected.
2. Stop the server service. A locked client stays locked for about 2 minutes, then shows "Server not reachable, Free use" and can be used.
3. Pull a client's network cable *while the server is running*: it must **not** open, even after the time. Plug it back.
4. Start the server again: the customer sees the warning, and the PC locks after the warning time unless you start a session on it.
5. Check the audit log for `pc.free_use`.
6. Set the option back to 0: PCs that lose the server stay locked.
