# Reports: what the system earned

Dashboard, **Reports** page. Pick Today, Yesterday, Last 7 days, Last 30 days, This month, or any two dates.

## What you see
- **Six headline numbers**, each compared with the previous period of the same length (▲ up, ▼ down): revenue, sessions, average per session, PC time used, revenue per PC hour, and money from added time.
- **Revenue chart**: by hour for a single day, by day up to about three months, by week beyond that. Empty days show as zero. Hover a bar for the exact figure.
- **By plan** and **by PC**: sessions, hours, revenue and share of the total. Shows which plans sell and which PCs earn.
- **When PCs are busy**: hours of real use for each hour of the day (a 90 minute session that starts at 10:30 is counted in the hours it actually ran, and paused time is not counted).
- **By weekday**: your strongest and weakest days.
- **By staff member**: who started how many sessions and how much they brought in, and how many times each person used **Reset**.
- **What stands out**: busiest hour, best day, strongest weekday, top plan and PC, PCs that had no sessions, sessions running now, no-charge sessions, resets.
- **Export (CSV)**: one row per session (PC, who started it, plan, mode, start and end time, minutes of use, amount, status) for Excel or your accountant.

## How the numbers are counted
- Every figure belongs to the **day and hour the session started**, in the local time of the server PC. A session that runs past midnight counts once, on the day it began.
- **Revenue** is what plans, added time and open timers add up to. A session still running is included at what it owes so far (flagged as "running now").
- It does **not** record how the customer paid (cash, UPI) and does not know about refunds or money you took outside the system. It is a record of what the timers sold, which you can check against your cash drawer.
- **Resets** do not change revenue (no new charge), but they are counted per person so you can see if someone uses them a lot.
- Amounts for sessions before the plans feature existed are shown as 0, because they had no price.

## Who can see it
Only the **owner**, by default. In Settings the owner can switch on "Staff can see Reports" if you want staff to see the numbers too. Every CSV export is written to the audit log with who exported it.

## Limits
- There are no daily closing sheets, receipts, taxes or payment methods yet.
- A very busy café can load slower on the longest ranges (a full year is the maximum). Short ranges are instant.
- The comparison needs a previous period with data to be meaningful; the first week shows "new" instead of a percentage.
