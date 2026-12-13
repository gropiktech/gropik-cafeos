# Plans, custom timers and reset

Nothing about prices or durations is fixed in the program. You build the price list; staff use it.

## Plans (Dashboard, Plans page; owner creates and edits, staff use them)
A plan is one line of your price list. Two types:
- **Timed**: a fixed number of minutes for a fixed price. Example: **1 Hour = 10** (you type the currency symbol once in Settings, default ₹).
- **Open timer**: counts up with no limit and ends when staff end it. The rate per hour can be **0** ("only timer start", no money) or a number such as 12 per hour. Charged per started minute, with an optional **minimum minutes**.

Each plan can also set its own **free time** and **grace time** (blank = use the defaults from Settings), an order in the list, and can be turned off without deleting it. Two sample plans come with a new install ("1 Hour" = 10 and "Open timer", free of charge). They are only examples: edit or turn them off.

## Starting a session
1. Click **Start session** on a PC.
2. Pick a plan, or **Custom** (any minutes, or an open timer, and any price).
3. Optionally type a different **price** (a discount or a special deal), or different free/grace minutes, for this one session.

The plan's name and price are copied into the session when it starts. **Editing or turning off a plan later never changes a session that is already running.**

## Adding time
The panel shows buttons for your first three timed plans (for example `+1 Hour`), and **Custom…** for any minutes and price. Each addition adds its own price to what the customer owes.

## What the customer owes
The PC panel shows the plan name and **to collect** amount, live: plan prices plus extensions, plus the running charge of an open timer. When a session ends (by staff or by running out), the final amount is saved with the session. Money is stored in whole minor units (paise, cents), so there are no rounding drifts.

*There are no receipts, daily totals or reports yet. The data is being collected from now on, so those can be added without losing history.*

## Reset
**Reset** puts the timer back to the beginning of the time already sold, with **no extra charge**. For a timed session the customer gets the full purchased time again (including added time). For an open timer, the elapsed time and running charge go back to zero and start counting again.
It is for mistakes (started on the wrong PC, started too early). It never deletes anything: it is recorded as a pause, and the audit log says who reset it and what the timer showed before ("was 40 min elapsed, 19 min left"). It asks for confirmation and cannot be used on a session that has already expired.

## Useful to know
- Free time and grace time still default from Settings, then the plan, then the single session, in that order.
- The maintenance "+30m" button uses the maintenance minutes from Settings, not a fixed number.
- A custom open timer has no price. Use an open plan with a rate if an open timer should charge.
