# Client PC setup and honest limits of the lock screen

## How locking works
- The **agent** (SYSTEM service) decides locked or unlocked. The **Launcher** (runs on the customer's desktop) only draws it.
- Locked: full-screen cover over every monitor, always on top, cannot be closed. Windows keys, Alt+Tab, Alt+Esc, Ctrl+Esc and Alt+F4 are blocked while locked.
- Unlocked with a session: a small timer in the bottom-right corner (green; amber in the warning window; red during grace).
- Fails closed: if the Launcher cannot reach the agent for 20 seconds it locks the screen ("Waiting for the Gropik service").
- The lock state is saved, so restarting the PC does not give a free unlocked desktop. The agent restarts the Launcher if it is killed.

## Staff maintenance mode
- On a locked PC, staff press **Ctrl+Shift+M** and enter their username, PIN and a reason. The request goes Launcher, agent, server: the server checks the PIN, applies the lockout, writes the audit entry and decides. The agent never sees or stores the PIN.
- The sign-in box closes by itself after 60 seconds so it is never left open for the next customer.
- Maintenance unlocks the PC with no billing for a limited time (Settings, default 30 minutes), shows an amber timer, and relocks on its own. A PC with a running session cannot enter maintenance, and a PC in maintenance cannot start a session.
- It needs the server: with the server down, nobody can use the PIN. Keep a local administrator account for that case.
- Each staff member has their own PIN (Staff page). Use 6+ digits; patterns like 123456 are rejected.

## What it cannot stop on its own
A software lock screen is a deterrent, not a vault. **Ctrl+Alt+Del cannot be blocked by any program**, and an administrator can always stop the services. So set up the PC like this:
1. Customers use a **standard (non-admin) Windows account**, ideally set to log in automatically (netplwiz).
2. Staff/admin accounts have their own password and are never used for customers.
3. For the customer account, turn on these Windows policies (Local Group Policy, User Configuration, Administrative Templates, System, Ctrl+Alt+Del Options): **Remove Task Manager**, **Remove Lock Computer**, **Remove Change Password**, **Remove Logoff**. Without them Ctrl+Alt+Del leads straight to Task Manager, which can end the Launcher (the agent restarts it within about 15 seconds, but the desktop is exposed meanwhile).
4. Keep the BIOS locked (boot order, password) and block Safe Mode access for standard users.

## Testing safely
This version locks the PC it is installed on. Install on a **spare PC or a VM first**, and keep a second administrator account. To remove it: `.\setup.ps1 -Uninstall` as Administrator. For development on your own PC you can run `GropikLauncher.exe --fail-open` by hand (it will not lock when the agent is absent).

## Checklist (real Windows)
1. Pair and install the agent: within about 10 seconds the lock screen appears.
2. Start a session from the dashboard: lock screen disappears, timer shows bottom-right.
3. Wait into the warning window: the timer turns amber. Into grace: red.
4. Let the session expire: the lock screen returns.
5. Pause: locks; Resume: unlocks.
6. Dashboard Message: the pop-up appears; OK closes it.
7. Dashboard Unlock with no session: unlocks; Lock locks again.
8. Press Win, Alt+Tab, Alt+F4 while locked: nothing happens.
9. Kill GropikLauncher in Task Manager: it comes back within about 15 seconds.
10. Stop the server mid-session: the timer keeps running and the PC locks when grace ends.
11. Restart the PC while locked: it comes back locked. Restart while a session is running: it comes back unlocked with the right time left.
12. Maintenance: Ctrl+Shift+M on the lock screen, sign in with username, PIN and reason: the PC unlocks with an amber timer; wrong PINs are refused and eventually locked out; it relocks at the end.
13. Remote view: start it from the dashboard. A red banner appears at the top of the PC. With control off nothing you do in the viewer affects the PC. With control on, mouse and keyboard work. Disconnect removes the banner.
