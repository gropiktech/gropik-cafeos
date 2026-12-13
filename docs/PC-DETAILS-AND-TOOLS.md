# PC details, live numbers and tools

Select a PC in the dashboard. Below its controls you now see:

## Live (updates every few seconds)
- **CPU and memory** with a small chart of the last few minutes, **who is signed in**, **network speed** (down and up), **how long the PC has been up**, and how many programs are running. Each PC card also shows CPU and RAM at a glance.
- Not shown: **graphics card load and temperatures.** Windows does not give those without extra drivers or software; they can be added later.

## This PC (hardware and system)
Windows version, processor and threads, memory, graphics card (and its memory), every fixed disk with used space, every network adapter with IP address, MAC address and link speed, when it last started, and the agent version. These are saved on the server, so you can still read them **while the PC is off**.

## Tools
| Button | Who | What it does |
|---|---|---|
| **Programs** | any staff | Lists the 80 busiest programs (CPU, memory, window title), searchable and sortable. **Close** force-closes one. |
| **Sign user out** | any staff | Signs the customer out of Windows (they lose unsaved work; asks first). |
| **Wake up** | any staff | Sends a Wake-on-LAN signal to a switched-off PC. |
| **Run command** | **owner only, off by default** | Runs one Command Prompt or PowerShell command on the PC and shows the result. See below. |

Lock, Unlock, Restart, Shutdown, Message, Maintenance and Remote view are unchanged.

### Programs: what is protected
Windows itself (`System`, `lsass`, `csrss`, `winlogon`, `services`, `dwm` and similar) and Gropik's own programs cannot be closed from here. The dashboard greys them out, the server refuses them, and the PC refuses them again. A process id is only honoured if the program name still matches, so a program that has already ended (and whose id was reused) is never killed by mistake.
Limits: only a force-close is offered (Windows does not let a background service close another user's windows politely), and a "not responding" flag is not shown.

### Wake up
Works only if Wake-on-LAN is switched on in the PC's BIOS and network adapter settings, and the PC is on the same network. The PC's MAC address is learned when it first connects. Windows "Fast Startup" can stop it working from a full shutdown; turn Fast Startup off if a PC does not wake.

### Run command (read this)
This is full control of a customer PC. It runs as the **system account**, with no restrictions.
- **Off by default.** The owner turns it on in Settings ("Let the owner run commands on client PCs").
- **Owner only.** Staff accounts cannot use it, even if it is switched on.
- **Password every time.** The owner re-enters their password for each command; five wrong passwords lock it for 5 minutes.
- **Limited.** One command, no typing into it afterwards, a time limit (default 30 seconds, at most 120; the command is stopped if it runs longer), and the output is cut at 64 KB.
- **Logged.** The audit log records who ran what on which PC and how it ended (exit code). The command output is not stored.
- Anyone who gets the owner's password can run anything on every PC. Treat that password like the keys to the café, and turn the feature off again when you do not need it.

## What the server accepts from a PC
Everything a PC reports (hardware, numbers, process names) is treated as untrusted: text is cleaned, lengths are capped, numbers are clamped to sensible ranges, and nothing is accepted before the PC has said hello on its authenticated connection. Everything is shown as plain text.
