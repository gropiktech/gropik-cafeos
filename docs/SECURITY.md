# Gropik CaféOS: security notes

Written for the owner of a café. It says what is protected, what is not, and what you must do yourself.

## What is protected
| Risk | What the system does |
|---|---|
| Someone listens to the network | Everything uses **HTTPS (TLS 1.2/1.3)**. Plain HTTP is off. |
| A fake server on the LAN | Each client **pins the server's certificate fingerprint**. At setup you confirm the fingerprint against the dashboard (or pass it with `-Fingerprint`). A client refuses any other certificate, forever. |
| A stranger adds a PC | Pairing needs a **one-time code** (10 minutes, single use, 10 tries per minute) made by a signed-in owner. |
| Forged or replayed commands | Commands are **signed per PC**, expire after 30 seconds, and a repeated command ID is rejected. |
| Guessing staff passwords or PINs | Passwords and PINs are stored as **PBKDF2-SHA256 (210,000 rounds)**. 5 wrong tries lock an account (or a PC's PIN entry) for 5 minutes; 20 wrong sign-ins from one address are also blocked. PINs must be 8+ digits by default (set in Settings) and obvious patterns are refused. |
| Stolen sign-in tokens | Tokens are random, stored only as hashes, last 12 hours, and are revoked on sign-out, password change or disabling an account. |
| Customers reading keys or the database | The data folder `C:\ProgramData\Gropik` is limited to SYSTEM, Administrators and the service's own account. A customer on a standard account cannot read the PC key, state files or the server database. |
| A compromised web service | The server runs as a **least-privilege virtual account** (`NT SERVICE\GropikServer`), not SYSTEM. Only the client agent runs as SYSTEM, because it must restart the PC and start the lock screen. |
| Tampering with the history | The audit log is **hash-chained**: edits and deletions are detected (Audit log page, "Verify log integrity"). |
| Attacks through the dashboard page | Strict content-security headers, no inline scripts, no cookies (so no cross-site request forgery), all text shown as plain text, all database queries parameterised. |
| Exposure beyond your network | Firewall rules allow the server's ports from the **local subnet only** and only on Private/Domain networks. |

## Remote view and control
- **Transparency:** a red banner shows on the customer's screen for as long as staff are connected ("Name is viewing / controlling this PC"). Customers can always tell.
- **Who can start it:** signed-in staff only. The sign-in token is sent as the first WebSocket message (never in a URL, so it is not logged), and the page's own address is required (no cross-site connections).
- **One at a time:** one session per PC. Control stays off until staff turn it on; with control off, any input the viewer sends is discarded on the server.
- **Everything checked three times:** each input event is validated on the server, again on the agent, and again in the Launcher before anything is typed or clicked. Windows keys and Ctrl+Alt+Del are never forwarded.
- **Only our Launcher can use the local pipes.** The agent checks that the connecting program is the installed `GropikLauncher.exe` (Program Files, writable by administrators only). Without this, a customer's program could read staff keystrokes during control, show fake screens to staff, or guess maintenance PINs through the agent.
- **Video channel:** each PC sends video over its own binary connection, encrypted and pinned to the server certificate, signed in with the PC's key, accepted only for a session that is open, and every frame is structure-checked (size, blocks inside the picture, lengths add up exactly) before a browser ever sees it. The viewer's drawing code checks the same things again.
- **Audit:** `remote.start`, `remote.control_on`, `remote.control_off`, `remote.end` with who, which PC and how long. Keystrokes and screen contents are never stored.
- **Limits:** sessions end after 2 hours, when either side disconnects, or when the PC goes offline.

## Remote command and process tools
- **Run command** is the most powerful feature in the system, so it has the most gates: off by default, owner only, the owner's password re-entered for every command (five wrong tries lock it for 5 minutes), a time limit, an output limit, no interactive input, and an audit entry with the command text and how it ended. Output is not stored.
- It runs as the PC's system account. A stolen owner password therefore means full control of every client PC. Keep the feature off unless you need it.
- **Programs / close** is available to staff but protects Windows and Gropik's own programs in three places (dashboard, server, PC) and checks that a process id still belongs to the named program.
- Hardware and live numbers sent by PCs are untrusted input: cleaned, bounded, accepted only after hello, shown as plain text.
- The generic command endpoint only accepts the simple buttons (lock, unlock, restart, shutdown, message, sign out). The tools have their own endpoints with their own permission checks.

## What is NOT protected (be honest with yourself)
1. **A customer with physical access and an administrator account can defeat anything.** Use standard accounts, BIOS password and Safe Mode restrictions (see CLIENT-SETUP.md). Ctrl+Alt+Del cannot be blocked by software.
2. **A stolen server database allows offline guessing of PINs** (8 digits is only 100 million tries). Keep the server PC locked and its disk encrypted (BitLocker).
3. **Customers share your network.** Anyone on the LAN can reach the login page and try to flood it. Put customer PCs and the admin PC on a network that guests and customers' own phones/laptops cannot join (separate Wi-Fi or VLAN), and if your router allows it, allow the server's port only from the client PCs and the admin PC.
4. **The certificate is self-made.** Browsers on other PCs will warn. The setup trusts it on the server PC only. If `server.pfx` is deleted or lost, a new certificate is made and every client must be paired again.
5. **A staff member's browser is a window into customers' screens.** Anyone who gets a signed-in dashboard (an unlocked admin PC, a stolen token) can watch and control PCs. Lock the admin PC, sign out when you leave, and keep staff accounts individual.
6. **Staff PIN unlock needs the server.** With the server down nobody can use it. Keep a local administrator account for emergencies and keep its password somewhere safe.
7. **No automatic updates, no backups yet.** Copy `C:\ProgramData\Gropik\server.db` regularly (stop the service first, or copy while idle). Treat backups like passwords: they contain hashes.
8. **This code has not had an outside security review** and has never been compiled or run by me. Have someone you trust test it, including trying to break the lock screen and the pairing, before relying on it with real money.

## Your checklist
- Change the owner password on first login, then delete `first-run-owner.txt`.
- Give each staff member their own account and PIN. Never share one login.
- Standard Windows accounts for customers; admin accounts only for staff.
- Fixed IP for the server PC; customers cannot join the admin network.
- BitLocker on the server PC; regular backups of the database.
- Disable the owner/staff accounts of people who leave (Staff page, Disable).
