# Changelog

## [v0.8.1] - 2026-12-01

### Improvements

- The team calendar is easier to read. Every employee now has their own color from a palette of 12, kept when they log in again or on another device, so two people no longer share a color by chance. Names are sorted alphabetically everywhere on the calendar, and people whose account is disabled no longer show up.
- In the year view, a day when several people are off shows a dot per person instead of only the first person's color.

### Bug Fixes

- Worked hours on screen didn't match the payroll export on days without a logged break. When a minimum break is set, the export, settlements and flex balance already deduct it on those days, but the time-tracking page, its week and month totals, All Time Logs, the Employees page and the weekly hours chart showed the hours without it. For example, five days of 8h30 without a break showed 42h30 on screen and 40h in the export. Everything now shows the same hours, and on All Time Logs hovering the hours shows when a minimum break was deducted. The live timer for today still counts every minute until the day is over.
- On the team calendar, a day with only a public holiday can be opened again, the selected day is cleared when you switch months, and switching months quickly no longer shows the wrong month's data.

## [v0.8.0] - 2026-11-23

### New Features

- Vacation now needs your admin's approval. Employees plan their days on the Vacations page as before, but they're saved as a draft first: only the employee sees them, they show as dashed "draft" days on the calendar, and they can be removed and planned again as often as needed. When the planning is done, **Submit request** sends everything at once, after a summary of every period and the total number of days. A bar at the bottom of the page, a badge on My Vacations and a reminder when leaving the page make sure drafts aren't forgotten. Drafts and requests waiting for review already count against the balance, so nobody can ask for more days than they have.
- Admins review requests on the new **Vacation Requests** page, with a badge in the menu for the number waiting. Each request shows the dates, the number of days, the employee's note, the balance left after approval and who else is off (or asking to be off) on those days. **Approve** books the days; **Deny** lets you add a reason. Either way the employee gets a notification and an email. Each submit sends the admin one email listing every period, with a button that opens the review page. It can be switched off under App Settings → Email types → Vacation request emails.
- Employees can cancel a request until it's reviewed. Approved days can still be removed (the admin gets a notification), but not changed: to move them, remove them and request the new dates. Admins still book leave directly, for themselves or on behalf of an employee, without a request.
- Leave types can now be set to **No balance limit** and **Only admins can register**, under Settings → Vacation Types. Together they make a sick leave type: available to everyone without assigning a balance, and only an admin can enter, change or remove those days. Employees see them in their overview, marked "Set by admin". On an employee's page, unlimited types show how many days were taken this year, and **Plan leave / sick days** opens the planner for that employee. Overtime and the payroll export treat them like any other leave.
- Settlements stay up to date when something changes afterwards, such as a sick day registered late. An unconfirmed settlement is recalculated whenever it's opened or generated again. A confirmed one can be **reopened**: its carry-over to next month is removed, the month is recalculated and you confirm it again (next month has to be reopened first if it's already confirmed). The settlement also lists the manual flex adjustments from that month on, each with a remove button, so a correction made by hand for a day that's now registered doesn't count twice.
- The notification panel has a new design: an icon and short title per type (green for approved, red for denied, amber for things that need attention), the message below it and a short time such as "5 min ago" or "Yesterday", with the full date on hover. Notifications are grouped into Today and Earlier, with an **All / Unread** filter. Each one can be marked as read or removed without opening it (on hover, or always on a phone), and **Mark all as read** clears the badge. Notifications are removed automatically after 90 days.

### Improvements

- Leave types without a balance limit (such as sick leave) no longer show a "0 days" card on everyone's Vacations page; the card appears once a day of that type was taken.
- After your session expires, logging in again takes you back to the page you were on, such as the review page opened from an email, instead of the dashboard.
- On a phone, the notification panel opens downward and stays on the screen, also when opened from the side menu.

### Bug Fixes

- New notifications didn't appear until the page was reloaded. The bell now checks every minute while the app is open, and right away when you come back to the tab.
- Clicking a notification about an auto-closed session or a confirmed settlement did nothing; it now opens the right page.
- Confirming a settlement left next month's unconfirmed settlement on its old balance. It's now recalculated with the new carry-over.
- In the settlement window, confirmation prompts opened behind the window and couldn't be clicked. They're now shown inside it.

### Maintenance

- Updated all dependencies and resolved every open security alert. Backend: Entity Framework Core and Identity 10, the PostgreSQL driver 10, AutoMapper 17, MailKit 5, Swashbuckle 11 and Serilog 11; the backend stays on .NET 10. Frontend: Vue 3.5, Vue Router 5, VueUse 15, Vite 8.3, Vitest 5 and happy-dom 21, among others.
- The frontend is now built with Node 24; Node 20 is no longer supported.
- Removed packages that weren't used (SQLite, an extra OpenAPI package and a table library).

## [v0.7.3] - 2026-10-27

### Improvements

- The flex balance no longer starts every working day a full day behind. Before, everyone showed −8h from midnight until they clocked in, and the balance dropped again when someone clocked out for lunch. Hours still to go today now only count once the day is over, while overtime counts as soon as you clock out. The day also turns over at midnight Belgian time instead of 01:00 or 02:00. This applies to the dashboard, the employee's overview, settlements and the payroll export, which no longer marks today as "Missing Log".
- On the time-tracking page, today's progress shows the time still to go (for example "To go 5h12m of 8h00m") instead of a red negative balance, and switches to the green overtime once the target is reached. Today's row in your history reads "in progress" until then.
- The time-tracking page shows hours and balances as hours and minutes again (7h36m, +3h59m) instead of decimal hours. Admin pages, the weekly chart and the payroll export keep decimal hours.
- An info icon next to "This week" on the time-tracking page lists the limits for voluntary overtime: at most 11h per day, 50h per week and 240h of overtime per calendar year. It's for information only; nothing is enforced.

### Maintenance

- Updated frontend dependencies (axios 1.20.0, source-map-js 1.2.2).

## [v0.7.2] - 2026-10-01

### New Features

- Admins can now set whether a day was worked from home, right in the Edit hours / Add hours dialog on All Time Logs, together with the hours. Work from home can also be planned ahead: pick a future date (or today, before the employee clocks in) and only the switch is shown. On that day the employee's clock-in starts with the admin's choice instead of their default work-from-home weekdays; they can still change it. Planning work from home isn't added to the adjustment history, since no hours change.
- The day description on the time-tracking page is now saved as you type while you're clocked in, so you can add to it throughout the day instead of writing it all at clock-out. It stays after a reload or on another device, and a second session on the same day continues the same text instead of replacing it. A small label shows whether it's saved.

### Bug Fixes

- On a day split into several sessions, the work-from-home switch went back to "office" after clocking out. It now starts with what's already set for that day.

## [v0.7.1] - 2026-09-30

### New Features

- Admins can now edit, add and delete an employee's hours themselves on All Time Logs, instead of waiting for an adjustment request. The pencil at the end of a row opens that day's sessions and breaks; "Add hours" (with an employee selected) enters a day that has none, such as a forgotten clock-in; "Delete day" removes all of a day's hours after a confirmation. Sessions that were closed automatically after a forgotten clock-out can be fixed in place. Changes apply immediately and are kept in the adjustment request history marked "Admin edit", with an optional reason; the employee isn't notified. A day the employee is still clocked in on can be edited once they clock out, and editing a month that's already settled shows a warning.

### Improvements

- The Help page has a new "For admins" part, visible to admins only, explaining the dashboard, correcting time logs, how the flex balance and monthly settlements work, both payroll exports, managing employees, leave and holidays, and the settings and emails. It replaces an older admin section that no longer matched how settlements and the export work.

### Bug Fixes

- An employee who started partway through a month was counted as missing every working day before their first day, so the dashboard and that month's settlement showed a large deficit (for example −33h instead of −1h) while the All Time Logs cards didn't. The balance now counts from an employee's first logged day — and for a disabled employee until their last — everywhere: dashboard, settlements, the employee's own overview, the new payroll export and the time logs cards.
- The new payroll export listed those days before an employee's start as "Missing Log"; they're now left out.
- The flex balance on the All Time Logs cards could differ by a few hundredths of an hour from the monthly balance because per-day values were rounded before being added up. It now adds up exact minutes.

## [v0.7.0] - 2026-09-30

### New Features

- The admin dashboard is now a live overview of today: one row per employee with start, break start and end, end, hours worked (with progress toward today's target) and this month's flex balance. A status marker shows who is working, on a break, clocked out, not clocked in, on leave or off. Hours for anyone still clocked in count up live instead of showing 0, and the page refreshes itself every minute.
- New "Export (new)" payroll export, made for entering hours into payroll: one row per employee per day with hours worked and that day's overtime as decimal hours rounded to the quarter hour (30 min = 0.5, 1h30 = 1.5), leave type and days, and whether the day was worked from home, followed by month totals and the approved overtime from the settlement. The original export is still available next to it.
- Settlement reminder emails — when the monthly settlements are generated on the 1st, the admin notification address gets an email that they're ready for review, followed by a reminder every Monday while any are still unconfirmed. Can be turned off under App Settings → Email types.
- All Time Logs has summary cards for flex balance, hours worked and work-from-home days that follow the selected employee and date range. The flex balance shows what was built up in that period (hours worked minus target, plus manual adjustments), without carry-overs from earlier settlements.

### Improvements

- All Time Logs opens on the current month, shows running hours for anyone still clocked in (including in the week subtotals), and refreshes every minute while the selected period includes today.
- Adjustment Requests, Employees, Vacation Types and App Settings moved into a collapsible Settings submenu under Admin. A badge shows how many adjustment requests are waiting for review, so they stay visible while the submenu is closed.
- The notification email setting is now called "Admin notification email", since it's used for both adjustment requests and settlement reminders.

### Bug Fixes

- The All Time Logs header counted admins and disabled accounts as employees, and its total flex balance added up every account's monthly balance into a meaningless figure. It has been replaced by the new summary cards.
- Admin accounts appeared in the employee filters and could appear in time log overviews and exports. Admins don't log hours, so they're now left out everywhere; disabled employees stay selectable, marked "(disabled)", for looking up past months.

## [v0.6.7] - 2026-08-10

### Improvements

- The Time Tracking page's session timeline showed nothing for a break until it ended, so starting a break gave no visible sign of it next to the clock-in time. It now shows the break's start time immediately, the same way an open session already shows "…" in place of a missing clock-out time.

## [v0.6.6] - 2026-07-29

### Improvements

- Payroll export is now a single flat table — one row per employee per day, with hours worked and a Vacation Type column that also flags public holidays and days with nothing logged ("Missing Log") — replacing the previous four-section report that broke work down per clock-in session. A compact Overtime Summary section still lists each employee's approved paid overtime hours, settlement outcome, and notes.

### Bug Fixes

- Icon badges, links, and calendar "today"/selected-day highlights that were hardcoded to indigo now follow the Warm/Slate palette switch in Account settings, instead of staying indigo regardless of the selected palette.
- The Time Tracking page's "This week" target showed a flat weekly-hours goal regardless of vacation days or public holidays taken that week. It now correctly reduces the target for full- and half-day vacation and holidays, including days later in the week that are already booked.

## [v0.6.5] - 2026-07-16

### New Features

- Admin time logs page now shows the employee's (or, with "All" selected, every employee's combined) live running flex balance in place of a plain "This month" hours total, surfacing an overtime endpoint that already existed but wasn't used anywhere. The dashboard's "not logged today" list no longer flags employees who are on a full-day vacation, since they aren't expected to log time.

### Bug Fixes

- Shifting the clock time before starting a break had no effect — break start was always stamped with the actual current server time, unlike clock-in, clock-out, and end-break, which all honored the shift. Break start now reconciles a shifted time the same way the other three actions do, and is rejected if it would land before clock-in or before the previous break ended.

## [v0.6.4] - 2026-07-09

### New Features

- Employees can set default work-from-home weekdays in Account settings — the Clock In/Out screen prefills the WFH toggle on matching days, though it can still be flipped before clocking in.
- Calendar subscription links now warn before they expire — employees get an email once their 365-day calendar feed token has 14 days left, prompting them to regenerate it before their calendar silently stops updating.
- Employees can now see their own pending adjustment requests instead of only finding out about a duplicate via an error after refilling the form — the History tab lists pending requests and flags matching rows, and the request dialog warns and blocks a second submission for the same date.
- Team calendar and year view now show a color legend mapping each employee to their chip color.

### Improvements

- Navigating between pages no longer rebuilds the sidebar and header on every click — the app shell now persists across routes, so local UI state (like the Admin nav section being expanded) survives navigation and pages feel snappier to switch between.
- Per-employee workday-target and minimum-break overrides now have a one-click reset back to the default, instead of requiring the field to be cleared by hand.

### Bug Fixes

- Admin working-hours-target settings (both the global default and per-employee overrides) wrote to a legacy table nothing actually read — no daily/weekly hour target was being enforced for anyone. Both settings now write to the table the overtime engine actually reads.
- "Today's Δ" and the "This week" progress bar on Time Tracking always compared against a target of 0 hours, since the backend's day-of-week was compared as a string against a JS number — broken for every user, every day. This also fixes today's target not applying the leave-fraction adjustment.
- Settlement compliance flags shown to admins were always labeled "Weekly overtime" regardless of the actual violation, due to the same string/number comparison bug.
- A future-dated flex balance adjustment within the current month could be counted before the days it was meant to offset had actually occurred.
- Auto-invalidating a stale open session left its break record open too, an accumulating data-integrity leak that didn't affect totals. The session's max-hours fallback was also brought in line with its configured default.
- Refreshing public holidays could silently fail — leaving the admin with a false success message — or wipe existing holidays on an empty response; adding one custom holiday for a year could also permanently block that year's automatic refresh.
- Disabling an employee didn't revoke their active session — their existing login kept working for clock-in/out and vacation requests until it naturally expired (up to 90 days with "remember me").
- Payroll CSV export was vulnerable to formula injection via employee-entered descriptions and vacation notes, and rendered every employee's clock times in the exporting admin's browser timezone instead of a fixed org timezone.
- Adjustment requests and flex balance adjustments could still be created or approved against an already-settled month, bypassing the existing lock on deleting them.
- Removed a dead admin endpoint and an unused registration call; an admin's own name no longer appears twice in the "manage vacation on behalf of" dropdown.

## [v0.6.3] - 2026-07-07

### New Features

- Employee dashboard removed — after login, employees land directly on the Clock In/Out screen instead of a separate dashboard page. Two stat cards with no prior equivalent there (This week, This month) were added to the time-tracking view; the existing live counter and monthly balance banner already covered the other two dashboard cards. Old dashboard links and bookmarks still work.
- My Vacations now shows only your own vacation days — teammates' entries moved exclusively to the Team Calendar. The list below the calendar is renamed "Upcoming" and filtered to today-and-future days, matching the dashboard widget.
- Team calendar shows public holidays — a holiday marker appears on calendar cells and in the day-detail panel, matching the styling already used in My Vacations.
- Team calendar year view — a new 12-month grid colored by employee, plus holidays, opened via a "Year view" button next to "Today". The remaining employee filter dropdown was removed now that per-employee coloring and the day-detail panel already answer "who's off" without it.
- Auto-deduct a default break when none was logged — if a day's sessions have zero recorded break minutes, the resolved minimum break (employee override, else the global default) is now deducted from that day's worked time in the flex balance and settlement calculations, so an unrecorded break no longer inflates hours. A coffee icon with a tooltip on the time-tracking history table shows when this happened.

### Improvements

- Team calendar entries are now colored per employee — a stable, colorblind-safe palette — instead of by vacation type, since the type filter was removed for privacy. Every chip still carries the employee's name so identity never rides on color alone.
- Admin nav section renamed from "Manage" to "Admin" and now defaults to open, instead of only expanding once you're already on an admin route.

### Bug Fixes

- Team calendar exposed vacation type and notes to non-admin employees over the network — the API now strips those fields for non-admin callers; admins keep full detail.
- The "Start Break" live counter began several seconds ahead because the break start time was truncated to the minute; it now records the real start instant. Break end still clamps to no earlier than start, avoiding a negative duration for breaks ended within the same minute.
- Remember-me sessions expired after 30 days, forcing frequent re-logins — extended to 90 days.
- Adjustment request emails showed clock-in/out and break times in raw UTC while every other view converts to local time — emails now render times in Europe/Brussels (CET/CEST).

## [v0.6.2] - 2026-07-06

### New Features

- Settlement allocation — confirming a monthly settlement now decides where the employee's balance goes, all in one dialog with three always-available fields: pay out (appears in the payroll CSV), carry over to next month's flex balance, and deduct from next month (start it in deficit). The admin stays in full control — the dialog compares the allocation against the computed balance and shows a hint when they differ (unallocated hours are forfeited or forgiven), but never blocks the decision. Carried or deducted hours automatically create the flex balance adjustment for next month, so the separate manual adjustment step per employee is no longer part of the monthly routine.
- The settlement outcome (Paid / Unpaid) is now derived from the allocation instead of being picked by hand, and the payroll CSV splits the Overtime Paid column from a new Carried Forward column so carried hours are never counted as paid.
- Flex balance adjustments created by a settlement are labeled on the employee detail page and protected from manual deletion; hand-made adjustments still work as before for off-cycle corrections.

## [v0.6.1] - 2026-07-06

### New Features

- Admin-managed vacations — admins can plan, edit, or remove vacation days on behalf of an employee from an employee selector in the existing vacation planner, reusing the same balance checks and validation as self-service requests. The employee is notified whenever an admin changes their vacation on their behalf.

### Bug Fixes

- Admins were flagged by the "not logged today" widget on the admin dashboard, since the employee list didn't distinguish admin accounts from regular employees — the exclusion is now applied server-side via an optional role filter, next to the other places that already encode the "admins don't track time" rule.
- Admins landing on the shared personal dashboard (via the 404 page's "Go home" link, a stale bookmark, or a typed URL) now get redirected to the admin dashboard instead of seeing an employee-facing nag.
- Time adjustment approval links containing a `/` in their token broke approval for a large fraction of requests — the token is now generated as URL-safe base64 so it survives percent-encoding through ASP.NET Core's routing unchanged.

## [v0.6.0] - 2026-07-03

### New Features

- Flex balance adjustments — admins can carry a deficit or surplus into another month for an employee from the employee detail page, a UI for the existing TimeBankAdjustment model which previously had none.

### Bug Fixes

- The time bank adjustment endpoint always rejected requests with a 400 — the DTO's UserId field was marked required but the client never sends it (it comes from the route), so model validation failed before the request ever reached the handler.

## [v0.5.0] - 2026-07-02

### New Features

- Multi-session time tracking — the entire clock engine has been rewritten around a WorkSession / BreakRecord model. A single day can now contain multiple sessions (e.g. split shifts), each with their own breaks. The old ClockEvent model is fully removed.
- Flex balance and overtime — every closed day is scored against your per-weekday target. The dashboard and time-tracking view show your daily delta, and a running monthly flex balance so you always know where you stand. Days with an open session are excluded from the balance until you clock out.
- Monthly settlement workflow — at the end of each month, admin generates a settlement for each employee. The settlement records total hours worked, overtime, deficit, and outcome (Paid / Leave Deducted / Unpaid). A blocker check prevents confirmation if any open sessions or pending adjustment requests remain. Settled months are locked and form the basis of the payroll CSV export.
- Manual settlement generation — admins can generate settlements on demand for any completed month via a "Generate settlements" button, instead of waiting for the automatic nightly job. Safe to click repeatedly since it only fills in employees who don't have a settlement for that month yet.
- Payroll CSV export — the admin Settlements screen now exports a properly structured CSV from the confirmed settlement data, including regular hours, overtime hours, total hours, outcome, and notes per employee.
- Break minimum enforcement — a configurable minimum break duration (per employee or global) is enforced on the End Break button. A live countdown in M:SS ticks down; once the minimum is met, the elapsed time is shown and the button unlocks. The server re-validates on submission.
- Break elapsed and countdown display — while on a break the interface shows how long the current break has been running, and if a minimum applies, counts down the remaining time before the button is enabled.
- Admin settlement screen — admins can review each employee's monthly overtime / deficit breakdown, override hours if needed, add notes, choose an outcome, and confirm. The detail dialog shows per-day flex data alongside blockers.
- Adjustment request prefill — when requesting a time adjustment, existing Closed sessions for the selected date are automatically loaded into the form. Supports multiple sessions and multiple breaks per session, with IDs carried through so the backend reconcile can match against existing records rather than treating everything as new.
- Background jobs — a nightly job auto-invalidates sessions that were never closed (missed clock-out), and a separate job detects missed clock-in days and sends reminder emails.
- Per-weekday targets — working hour targets are now set per day of the week (Mon–Fri individually) rather than a single daily/weekly number, allowing flexible schedules.

### Improvements

- Admin adjustment requests view — the "Requested Times" column now parses the snapshot JSON and renders sessions and breaks as `HH:MM–HH:MM [break HH:MM–HH:MM]` instead of showing empty fields.
- Dashboard loading — all data (summaries, schedule, vacation, holidays, overtime) now loads in parallel on mount; the loading state stays active until everything is ready, eliminating the flash where stat cards rendered before vacation and holiday context was available.
- `isClockedIn` priority on dashboard — the status banner now correctly shows "Clocked in" even on weekends, rather than showing "Weekend" when you are actively working.
- MaxSessionHours raised to 13 — the maximum allowed session length is increased from 10 to 13 hours to accommodate long shifts.
- Settlements page guidance — added an explanation of what a settlement is and how it affects payroll, plus tooltips on the Outcome, Overtime hours, Deficit hours, and Notes fields in the confirm dialog clarifying what each one actually does — e.g. deficit hours are record-only and excluded from the payroll CSV, and notes are never shown to the employee.

### Bug Fixes

- Settlement confirmation was blocked even when no real blockers existed — reconcile now hard-deletes sessions not present in the snapshot instead of marking them Invalidated, which previously left stale open sessions that triggered the blocker check
- Flex balance incorrectly dipped negative on days with an open session — days with any open session are now skipped entirely from the balance calculation until closed
- Weekly target in the admin employee summary was read from the legacy `EmployeeTarget.WeeklyHours` field instead of summing the per-weekday `WorkdayTarget` rows
- `GetTodayLiveAsync` elapsed time did not subtract ongoing break time — a break started but not yet ended was excluded from closed-break minutes but not from the raw elapsed calculation
- All status and outcome values (WorkSessionStatus, SettlementOutcome, SettlementStatus) are now consistently serialised as strings (`"Open"`, `"Closed"`, `"Invalidated"`, `"Paid"`, `"Settled"`, etc.) across every endpoint — the admin sessions endpoint was incorrectly casting to `int` (0/1/2), causing broken status badges and outcome selectors throughout the admin UI
- Break minimum enforcement defaulted to "reached" before the work schedule had finished loading, allowing the End Break button to be clicked immediately on page load
- Description and WFH toggle changes now correctly invalidate the shared summaries cache so other views don't serve stale data
- Settlements detail dialog "Already settled" banner did not render for confirmed settlements
- Adjustment request admin view referenced non-existent `requestedClockIn` / `requestedBreakStart` fields — replaced with correct snapshot parsing
- Every `/api/work-sessions/*` request 404'd for every user — the frontend called the kebab-case route while the controller actually resolves to `/api/worksessions`
- Rapidly double-clicking a confirm dialog's action button (e.g. approving an adjustment request) could fire it twice, with the second request hitting a backend guard like "already approved" — the dialog now disables itself while a confirmation is in flight
- Changelog entries rendered literal `**asterisks**` instead of bold text in the What's New dialog
- Payroll CSV numbers were formatted using the server's current culture — on a comma-decimal locale this produced values like `179,00`, corrupting the comma-delimited file by shifting every column after it

## [v0.4.2] - 2026-06-16

### Bug Fixes

- Calendar feed URL input now correctly displays the generated URL — it was always set correctly but rendered empty due to a prop binding mismatch on the Input component
- Help page — Calendar sync section now explains that regenerating the feed URL invalidates the old one immediately, that any subscribed calendar app will stop syncing until re-subscribed, and that the new URL is only visible in the browser where it was generated

### Improvements

- Search engine indexing is now blocked via `robots.txt`, an `X-Robots-Tag` HTTP header, and `<meta name="robots">` tags — three layers so no crawler can index the app

### Security

- Bumped esbuild to address a moderate-severity vulnerability in the development toolchain (no production impact)

## [v0.4.1] - 2026-06-12

### Bug Fixes

- Missed clock-in reminder emails are no longer sent on weekends or public holidays — previously, Friday's missed clock-in triggered duplicate emails on both Saturday and Sunday
- Employees on a full-day vacation no longer receive a missed clock-in reminder for that day — half-day vacations still trigger the reminder

## [v0.4.0] - 2026-06-02

### New Features

- Help page — a dedicated `/help` route in the sidebar covers how time tracking works, vacation requests, calendar sync behaviour, in-app notifications, and emails; admins also see a section on team management and settings

## [v0.3.0] - 2026-06-01

### New Features

- First-run setup wizard — on a fresh install, a setup screen guides the admin through creating the first account; env-based admin seeding is removed
- In-app changelog viewer — see what's new without leaving the app; a subtle indicator in the sidebar highlights unseen releases
- Admins can disable and re-enable employee accounts — disabled users are blocked from logging in and kicked out of active sessions immediately
- Admins can permanently delete a disabled employee — requires disabling first; deletes all associated data
- iCalendar feed — employees can subscribe to a personal `.ics` URL to sync their approved vacation days with external calendar apps

### Bug Fixes

- Auth cookie SameSite policy changed from `None` to `Lax` — fixes cookie rejection in same-site deployments
- Disabled accounts are now kicked out on session resume, not just on login

### Improvements

- Upgraded PostgreSQL from 16 to 18
- Switched email provider to Mailjet SMTP relay

## [v0.2.0] - 2026-05-11

### New Features

- Seed initial admin user on startup
- Docker production deployment available
- Holiday awareness added to dashboard, history, admin logs, and CSV
- Invite-based onboarding now supported
- Improved admin time logs with filter chips, week subtotals, vacation rows, and stat cards
- Store timezone per clock event and validate LocalDate server-side
- Notify employee when adjustment request is approved or rejected

### Bug Fixes

- Reduced GHCR owner text case for registry name requirements
- Improved SMTP timeout, error logging, and startup warnings
- Pre-filled email field on registration screen
- Excluded weekend holidays from CSV, adjusted weekly targets for holidays/vacations, added sidebar GitHub link, removed duplicate notifications
- Adjusted daily and weekly targets for holidays and vacations
- Removed extra space below weekly hours chart, clarified label

### Improvements

- Moved Holidays list directly under Country & Public Holidays in Admin Settings

## [v0.1.0] - 2026-04-27

### New Features

- Added clocked-in banner state to employee dashboard
- Fixed notification type and navigated to correct page on click
- Improved minimum break duration settings (global and per-user)
- Added clock-out indicator and admin email notification toggles
- Introduced per-holiday 'day off' toggle for company-specific working days
- Implemented vacation-aware clocking, updated dashboard target, and enhanced CSV export
- Showed full day breakdown (clock-in, break, clock-out) in history
- Added WFH toggle on clock-in step with success toast on history toggle
- Admin can now approve adjustment requests and set token expiry to 30 days
- Notified admins in-app when an adjustment request is submitted
- Updated History tab, added WFH flag, improved overlap validation, and fixed local date issues
- Replaced time logs with a clock-in/out system
- Enhanced app branding with SVG favicon, logo, and footer
- Admin can export payroll (CSV) per employee per month
- Cleaned up vacation popover and added multi-entry support
- Provided context-aware vacation popovers with inline edit options
- Added password visibility toggle on login and register
- Notified admins in-app when a new vacation plan is submitted
- Allowed profile editing on the account page
- Shared team calendar for all roles
- Set daily & weekly working hours targets per employee
- Enhanced password management, including forgot/reset flow and security page
- Configured public holidays with country settings, calendar markers, range skipping, and year overview
- Planned vacation date ranges, inline calendar actions, and dashboard status updates
- Polished global user experience with focus rings, cursor states, and interaction consistency
- Migrated from MariaDB to PostgreSQL (Supabase)
- Added vacation calendar widget to the dashboard
- Included calendar view in user vacation planner
- Removed PrimeVue, primeicons, and Noir preset in Phase 4
- Migrated remaining views to shadcn-vue in Phases 3 and 2
- Applied rate limiting on auth endpoints
- Upgraded project to .NET 10 SDK
- Provided admin calendar & employee summaries for vacation overview
- Allowed employee view & balance enforcement for vacation planning
- Configured vacation types with admin settings and per-employee balances
- Admin dashboard now includes daily snapshot and employee navigation
- Updated time log overview and added an employee list
- Redesigned time logging to include break start/end, description, and validation
- Established a sidebar, dark/light mode, and role-based navigation

### Bug Fixes

- Added cursor-pointer to interactive UI elements for better user experience
- Fixed NullReferenceException when updating vacation day type
- Improved notification toggles to load correctly on settings page refresh
- Normalized all timestamps to UTC DateTimeOffset for consistency
- Reopened sidebar when resizing back to desktop mode
- Allowed vacation planning on working-day holidays
- Corrected Reka UI Switch prop/event (modelValue not checked)
- Optimistic update toggle in holiday refresh now uses API types
- Improved vacation popover scroll by pinning the header and making the body scrollable
- Added notification bell to logo area and improved vacation popover overflow handling
- Placed toasts at bottom-right and enhanced employee table click affordance
- Redirected admin users on login and applied year overlay theme tokens
- Handled vacation year boundary and API error scenarios
- Converted DbUpdateException to ValidationException for duplicate clock events
- Sent full ISO 8601 DateTimeOffset for adjustment request times
- Skipped public holidays in vacation ranges and validated time orderings
- Improved history visibility, addressed stale cache issues, enhanced clock reactivity, and fixed UTC date bugs
- Resolved clock event timezone validation failures for non-UTC users
- Corrected inaccurate API endpoints and routes in READMEs
- Enhanced toast positioning and improved clock UI/UX; overhauled README documentation
- Displayed toggle button when sidebar is collapsed on desktop
- Persisted sidebar state across navigations for user convenience
- Removed double password reveal icon and updated clock icon in sidebar
- Hardened production environment with CSRF protection, 404 messages, remember me functionality, and description length constraints
- Disabled 401 interceptor redirect for auth endpoint calls
- Added Account link to admin sidebar navigation
- Corrected HH to hh format for TimeSpan in payroll CSV
- Moved vercel.json into frontend directory for correct SPA routing
- Added vercel.json rewrite rule to fix SPA routing on refresh
- Fixed missing migration attributes and corrected migration ordering
- Enabled SameSite=None in production for cross-origin cookie authentication
- Enhanced security with CORS, JWT secret, HTTPS metadata, and DB fallback mechanisms
- Added disabled styles to btn-primary for silent vacation create button
- Addressed data integrity issues including duplicate checks, timezone corrections, soft deletes, and transaction management
- Strengthened auth & session security through logout invalidation, 401 handling, and profile/password updates
- Further secured application with CORS, JWT secret, HTTPS metadata, and DB fallback

### Improvements

- Added support for updated NuGet packages
- Improved clock in/out system functionality
- Fixed formatting and UI bugs
- Consistent error responses and status codes across API
- Optimized indexes, fixed N+1 query issues, and improved server-side filtering
- Enhanced authentication security
