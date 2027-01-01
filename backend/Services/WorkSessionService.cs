using AutoMapper;
using Microsoft.EntityFrameworkCore;
using TimeManagementBackend.Data;
using TimeManagementBackend.Exceptions;
using TimeManagementBackend.Helpers;
using TimeManagementBackend.Models;
using TimeManagementBackend.Models.DTOs;

namespace TimeManagementBackend.Services;

public class WorkSessionService(AppDbContext db, IMapper mapper, TimeProvider? clock = null) : IWorkSessionService
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private const int AllowedDeltaMinutes = 5;

    // ── Clock actions ──────────────────────────────────────────────────────────

    public async Task<WorkSessionDto> ClockInAsync(string userId, ClockInDto dto, CancellationToken ct = default)
    {
        var serverStamp = TruncateToMinute(_clock.GetUtcNow());
        var effectiveTime = ResolveEffectiveTime(dto.RecordedAt, serverStamp);

        await using var tx = await db.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.Serializable, ct);
        try
        {
            if (await db.WorkSessions.AnyAsync(
                s => s.UserId == userId && s.Status == WorkSessionStatus.Open, ct))
                throw new ValidationException("You are already clocked in.");

            // The ±5 minutes may not reach back into hours that were already clocked: clocking in and
            // out over and over would count the same minutes again each time.
            var latestClockOut = await db.WorkSessions
                .Where(s => s.UserId == userId && s.Status == WorkSessionStatus.Closed
                            && s.ClockOut > effectiveTime
                            && s.ClockOut <= serverStamp.AddMinutes(AllowedDeltaMinutes))
                .MaxAsync(s => s.ClockOut, ct);
            effectiveTime = latestClockOut ?? effectiveTime;

            // The company's date, never the client's: a device set to another timezone could otherwise
            // log hours on the day before or after, past leave and settled months.
            var date = TimeCalculationHelper.BusinessDate(effectiveTime);

            var vacationTotal = await db.VacationDays
                .Where(v => v.UserId == userId && v.Date == date)
                .SumAsync(v => (decimal?)v.Amount, ct) ?? 0m;

            if (vacationTotal >= 1.0m)
                throw new ValidationException(
                    "You have a full-day vacation scheduled today and cannot clock in.");

            var session = new WorkSession
            {
                UserId = userId,
                Date = date,
                ClockIn = effectiveTime,
                ClockInServerStamp = serverStamp,
                Status = WorkSessionStatus.Open,
            };
            db.WorkSessions.Add(session);

            await UpsertWorkDayAsync(userId, date, workedFromHome: dto.WorkedFromHome, ct: ct);

            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                throw new ValidationException("You are already clocked in.");
            }

            await tx.CommitAsync(ct);
            await db.Entry(session).Collection(s => s.Breaks).LoadAsync(ct);
            return mapper.Map<WorkSessionDto>(session);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task<WorkSessionDto> ClockOutAsync(string userId, ClockOutDto dto, CancellationToken ct = default)
    {
        var serverStamp = TruncateToMinute(_clock.GetUtcNow());
        var effectiveTime = ResolveEffectiveTime(dto.RecordedAt, serverStamp);

        await using var tx = await db.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.Serializable, ct);
        try
        {
            var session = await db.WorkSessions
                .Include(s => s.Breaks)
                .FirstOrDefaultAsync(s => s.UserId == userId && s.Status == WorkSessionStatus.Open, ct)
                ?? throw new ValidationException("You are not clocked in.");

            if (session.Breaks.Any(b => b.BreakEnd == null))
                throw new ValidationException("You must end your break before clocking out.");

            effectiveTime = NotBeforeUpcomingClockIn(effectiveTime, session, serverStamp);
            if (effectiveTime < session.ClockIn)
                throw new ValidationException(
                    $"Clock-out time cannot be before clock-in at {session.ClockIn:HH:mm} UTC.");

            session.ClockOut = effectiveTime;
            session.ClockOutServerStamp = serverStamp;
            session.Status = WorkSessionStatus.Closed;

            if (dto.Description != null)
                await UpsertWorkDayAsync(userId, session.Date, description: dto.Description, ct: ct);

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return mapper.Map<WorkSessionDto>(session);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task<BreakRecordDto> StartBreakAsync(string userId, StartBreakDto dto, CancellationToken ct = default)
    {
        var serverStamp = TruncateToMinute(_clock.GetUtcNow());
        var effectiveTime = ResolveEffectiveTime(dto.RecordedAt, serverStamp);

        await using var tx = await db.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.Serializable, ct);
        try
        {
            var session = await db.WorkSessions
                .Include(s => s.Breaks)
                .FirstOrDefaultAsync(s => s.UserId == userId && s.Status == WorkSessionStatus.Open, ct)
                ?? throw new ValidationException("You are not clocked in.");

            if (session.Breaks.Any(b => b.BreakEnd == null))
                throw new ValidationException("You are already on a break.");

            effectiveTime = NotBeforeUpcomingClockIn(effectiveTime, session, serverStamp);
            if (effectiveTime < session.ClockIn)
                throw new ValidationException(
                    $"Break cannot start before clock-in at {session.ClockIn:HH:mm} UTC.");

            var lastBreakEnd = session.Breaks
                .Where(b => b.BreakEnd != null)
                .Select(b => b.BreakEnd!.Value)
                .OrderByDescending(t => t)
                .FirstOrDefault();

            if (lastBreakEnd != default && effectiveTime < lastBreakEnd)
                throw new ValidationException(
                    $"Break cannot start before the previous break ended at {lastBreakEnd:HH:mm} UTC.");

            var vacationTotal = await db.VacationDays
                .Where(v => v.UserId == userId && v.Date == session.Date)
                .SumAsync(v => (decimal?)v.Amount, ct) ?? 0m;

            if (TimeCalculationHelper.IsHalfDayOfLeave(vacationTotal))
                throw new ValidationException("Breaks are not permitted on half-day vacation days.");

            var breakRecord = new BreakRecord
            {
                WorkSessionId = session.Id,
                BreakStart = effectiveTime,
                BreakStartServerStamp = serverStamp,
            };

            try
            {
                db.BreakRecords.Add(breakRecord);
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                throw new ValidationException("You are already on a break.");
            }

            await tx.CommitAsync(ct);
            return mapper.Map<BreakRecordDto>(breakRecord);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task<BreakRecordDto> EndBreakAsync(string userId, EndBreakDto dto, CancellationToken ct = default)
    {
        var serverStamp = TruncateToMinute(_clock.GetUtcNow());
        var effectiveTime = ResolveEffectiveTime(dto.RecordedAt, serverStamp);

        await using var tx = await db.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.Serializable, ct);
        try
        {
            var session = await db.WorkSessions
                .Include(s => s.Breaks)
                .FirstOrDefaultAsync(s => s.UserId == userId && s.Status == WorkSessionStatus.Open, ct)
                ?? throw new ValidationException("You are not clocked in.");

            var openBreak = session.Breaks.FirstOrDefault(b => b.BreakEnd == null)
                ?? throw new ValidationException("You are not on a break.");

            // BreakStart has seconds precision while end stamps are minute-truncated, so a
            // break ended within its starting minute would otherwise get a negative duration
            if (effectiveTime < openBreak.BreakStart)
                effectiveTime = openBreak.BreakStart;

            var config = await db.AppConfigurations.FirstOrDefaultAsync(ct);
            var target = await db.EmployeeTargets.FirstOrDefaultAsync(t => t.UserId == userId, ct);
            var leaveToday = await db.VacationDays
                .Where(v => v.UserId == userId && v.Date == session.Date)
                .SumAsync(v => (decimal?)v.Amount, ct) ?? 0m;
            // Leave can be booked during the break, which then has no minimum any more.
            var minimumMinutes = TimeCalculationHelper.MinimumBreakOnDay(
                TimeCalculationHelper.ResolveMinimumBreakMinutes(target, config), session.Date, leaveToday);

            if (minimumMinutes is > 0)
            {
                // The minimum applies to the day's total break time, not to each break: breaks
                // already completed today (in this or an earlier closed session) count toward it,
                // so a second break after a full lunch isn't locked for another full minimum.
                var earlierBreaks = await db.WorkSessions
                    .Where(s => s.UserId == userId && s.Date == session.Date && s.Id != session.Id
                                && s.Status == WorkSessionStatus.Closed)
                    .SelectMany(s => s.Breaks)
                    .Where(b => b.BreakEnd != null)
                    .Select(b => new { b.BreakStart, b.BreakEnd })
                    .ToListAsync(ct);

                var completedToday = earlierBreaks.Aggregate(TimeSpan.Zero, (sum, b) => sum + (b.BreakEnd!.Value - b.BreakStart))
                    + session.Breaks
                        .Where(b => b.BreakEnd != null)
                        .Aggregate(TimeSpan.Zero, (sum, b) => sum + (b.BreakEnd!.Value - b.BreakStart));

                var elapsed = (int)(completedToday + (effectiveTime - openBreak.BreakStart)).TotalMinutes;
                if (elapsed < minimumMinutes.Value)
                    throw new BreakTooShortException(minimumMinutes.Value, Math.Max(0, elapsed));
            }

            openBreak.BreakEnd = effectiveTime;
            openBreak.BreakEndServerStamp = serverStamp;

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return mapper.Map<BreakRecordDto>(openBreak);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    // ── Undo ───────────────────────────────────────────────────────────────────

    /// <summary>
    /// Reverts the employee's most recent clock action if it is <paramref name="action"/> and was
    /// taken in the current or previous minute (server stamps are minute-truncated, so the window
    /// is 1–2 minutes). Meant for fat-fingered taps; older mistakes go through adjustment requests.
    /// A started break is deleted rather than ended, so no few-second "break" is left on the day.
    /// </summary>
    public async Task UndoActionAsync(string userId, ClockAction action, CancellationToken ct = default)
    {
        var windowStart = TruncateToMinute(_clock.GetUtcNow()).AddMinutes(-1);

        await using var tx = await db.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.Serializable, ct);
        try
        {
            var openSession = await db.WorkSessions
                .Include(s => s.Breaks)
                .FirstOrDefaultAsync(s => s.UserId == userId && s.Status == WorkSessionStatus.Open, ct);

            // Work out the most recent action from the current state. Only the employee's own clock
            // actions are undoable, never admin edits or approved adjustment requests: those stamp
            // records with the exact time, while clock actions stamp them truncated to the minute.
            // `effective` is checked against `stamp` as a second guard: a live action's effective
            // time is within the ±5 min client tolerance of its stamp.
            ClockAction lastAction;
            DateTimeOffset stamp, effective;
            Action revert;

            if (openSession != null)
            {
                var openBreak = openSession.Breaks.FirstOrDefault(b => b.BreakEnd == null);
                // Breaks in a session run one after another, so the highest id ended last; stamps
                // can tie when two breaks end in the same minute.
                var lastEndedBreak = openSession.Breaks
                    .Where(b => b.BreakEnd != null)
                    .MaxBy(b => b.Id);

                if (openBreak != null)
                {
                    lastAction = ClockAction.BreakStart;
                    stamp = openBreak.BreakStartServerStamp;
                    effective = openBreak.BreakStart;
                    revert = () => db.BreakRecords.Remove(openBreak);
                }
                else if (lastEndedBreak != null)
                {
                    lastAction = ClockAction.BreakEnd;
                    stamp = lastEndedBreak.BreakEndServerStamp!.Value;
                    effective = lastEndedBreak.BreakEnd!.Value;
                    revert = () =>
                    {
                        lastEndedBreak.BreakEnd = null;
                        lastEndedBreak.BreakEndServerStamp = null;
                    };
                }
                else
                {
                    lastAction = ClockAction.ClockIn;
                    stamp = openSession.ClockInServerStamp;
                    effective = openSession.ClockIn;
                    revert = () => db.WorkSessions.Remove(openSession);
                }
            }
            else
            {
                // Only clock-outs inside the window can qualify; among those, skip records written
                // by an adjustment, so one approved just now can't hide the employee's own clock-out.
                var recentlyClosed = await db.WorkSessions
                    .Where(s => s.UserId == userId && s.Status == WorkSessionStatus.Closed
                                && s.ClockOutServerStamp >= windowStart)
                    .ToListAsync(ct);
                var lastClosed = recentlyClosed
                    .Where(s => IsClockActionStamp(s.ClockOutServerStamp!.Value))
                    .OrderByDescending(s => s.ClockOutServerStamp)
                    .ThenByDescending(s => s.Id)
                    .FirstOrDefault()
                    ?? throw new ValidationException("There is nothing recent to undo.");

                lastAction = ClockAction.ClockOut;
                stamp = lastClosed.ClockOutServerStamp!.Value;
                effective = lastClosed.ClockOut!.Value;
                revert = () =>
                {
                    lastClosed.ClockOut = null;
                    lastClosed.ClockOutServerStamp = null;
                    lastClosed.Status = WorkSessionStatus.Open;
                };
            }

            if (lastAction != action)
                throw new ValidationException("That is no longer your most recent action, so it can't be undone.");
            if (stamp < windowStart || !IsClockActionStamp(stamp)
                || Math.Abs((effective - stamp).TotalMinutes) > AllowedDeltaMinutes + 1)
                throw new ValidationException("Too late to undo. Request a time adjustment instead.");

            revert();
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    // ── Read endpoints ─────────────────────────────────────────────────────────

    public async Task<TodayStatusDto> GetTodayAsync(string userId, CancellationToken ct = default)
    {
        // Somebody who is still clocked in after midnight is still working on the day they started:
        // without it the page would offer to clock in instead of out.
        var today = await db.WorkSessions
            .Where(s => s.UserId == userId && s.Status == WorkSessionStatus.Open)
            .Select(s => (DateOnly?)s.Date)
            .FirstOrDefaultAsync(ct) ?? TimeCalculationHelper.BusinessDate(_clock.GetUtcNow());

        var sessions = await db.WorkSessions
            .AsNoTracking()
            .Include(s => s.Breaks)
            .Where(s => s.UserId == userId && s.Date == today)
            .OrderBy(s => s.ClockIn)
            .ToListAsync(ct);

        var workDay = await db.WorkDays
            .AsNoTracking()
            .FirstOrDefaultAsync(d => d.UserId == userId && d.Date == today, ct);

        return new TodayStatusDto
        {
            OpenSession = mapper.Map<WorkSessionDto>(sessions.FirstOrDefault(s => s.Status == WorkSessionStatus.Open)),
            ClosedSessions = mapper.Map<List<WorkSessionDto>>(
                sessions.Where(s => s.Status == WorkSessionStatus.Closed).ToList()),
            WorkDay = workDay != null ? mapper.Map<WorkDayDto>(workDay) : null,
        };
    }

    public async Task<TodayLiveDto?> GetTodayLiveAsync(string userId, CancellationToken ct = default)
    {
        var session = await db.WorkSessions
            .AsNoTracking()
            .Include(s => s.Breaks)
            .FirstOrDefaultAsync(s => s.UserId == userId && s.Status == WorkSessionStatus.Open, ct);

        if (session == null) return null;

        var now = _clock.GetUtcNow();
        var openBreakStart = session.Breaks.FirstOrDefault(b => b.BreakEnd == null)?.BreakStart;

        var closedBreakMinutes = session.Breaks
            .Where(b => b.BreakEnd != null)
            .Sum(b => (b.BreakEnd!.Value - b.BreakStart).TotalMinutes);

        var ongoingBreakMinutes = openBreakStart.HasValue
            ? (now - openBreakStart.Value).TotalMinutes
            : 0;

        var elapsedMinutes = (now - session.ClockIn).TotalMinutes - closedBreakMinutes - ongoingBreakMinutes;

        return new TodayLiveDto
        {
            SessionId = session.Id,
            ClockIn = session.ClockIn,
            ElapsedMinutes = Math.Max(0, elapsedMinutes),
            IsOnBreak = openBreakStart.HasValue,
            BreakStartedAt = openBreakStart,
        };
    }

    public async Task<IEnumerable<WorkDaySummaryDto>> GetSummariesAsync(
        string userId, DateOnly? dateFrom, DateOnly? dateTo, CancellationToken ct = default)
    {
        var query = db.WorkSessions
            .AsNoTracking()
            .Include(s => s.Breaks)
            .Where(s => s.UserId == userId && s.Status != WorkSessionStatus.Invalidated)
            .AsQueryable();

        if (dateFrom.HasValue) query = query.Where(s => s.Date >= dateFrom.Value);
        if (dateTo.HasValue) query = query.Where(s => s.Date <= dateTo.Value);

        var sessions = await query
            .OrderByDescending(s => s.Date)
            .ThenBy(s => s.ClockIn)
            .ToListAsync(ct);

        var vacations = await db.VacationDays
            .AsNoTracking()
            .Include(v => v.VacationType)
            .Where(v => v.UserId == userId)
            .ToListAsync(ct);

        var workDays = await db.WorkDays
            .AsNoTracking()
            .Where(d => d.UserId == userId)
            .ToListAsync(ct);

        var vacationByDate = vacations
            .GroupBy(v => v.Date)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(v => v.Amount).First());

        // Not from the list above: that one leaves out days whose leave type was deleted since.
        var leaveByDate = await db.VacationDays
            .Where(v => v.UserId == userId)
            .GroupBy(v => v.Date)
            .Select(g => new { Date = g.Key, Total = g.Sum(v => v.Amount) })
            .ToDictionaryAsync(g => g.Date, g => g.Total, ct);

        var workDayByDate = workDays.ToDictionary(d => d.Date);

        var config = await db.AppConfigurations.AsNoTracking().FirstOrDefaultAsync(ct);
        var employeeTarget = await db.EmployeeTargets.AsNoTracking().FirstOrDefaultAsync(t => t.UserId == userId, ct);
        var minimumBreakMinutes = TimeCalculationHelper.ResolveMinimumBreakMinutes(employeeTarget, config);

        return sessions
            .GroupBy(s => s.Date)
            .Select(g =>
            {
                // Same per-day rule as the overtime balance and payroll (breaks topped up to the
                // daily minimum), so the day rows and week/month totals match them.
                var (workedMinutes, _) = TimeCalculationHelper.CalculateDayWorkedMinutes(
                    g, TimeCalculationHelper.MinimumBreakOnDay(minimumBreakMinutes, g.Key, leaveByDate.GetValueOrDefault(g.Key)));
                var totalHours = workedMinutes / 60.0;

                vacationByDate.TryGetValue(g.Key, out var vacation);
                workDayByDate.TryGetValue(g.Key, out var workDay);

                return new WorkDaySummaryDto
                {
                    Date = g.Key,
                    TotalWorkedHours = Math.Max(0, totalHours),
                    HasOpenSession = g.Any(s => s.Status == WorkSessionStatus.Open),
                    WorkDay = workDay != null ? mapper.Map<WorkDayDto>(workDay) : null,
                    Sessions = mapper.Map<List<WorkSessionDto>>(g.ToList()),
                    VacationAmount = vacation?.Amount,
                    VacationTypeName = vacation?.VacationType?.Name,
                };
            })
            .OrderByDescending(s => s.Date)
            .ToList();
    }

    public async Task<WorkScheduleDto> GetMyWorkScheduleAsync(string userId, CancellationToken ct = default)
    {
        var config = await db.AppConfigurations.FirstOrDefaultAsync(ct);
        var employeeTarget = await db.EmployeeTargets
            .FirstOrDefaultAsync(t => t.UserId == userId, ct);
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct)
            ?? throw new ResourceNotFoundException("User not found.");

        var allTargets = await db.WorkdayTargets
            .Where(t => t.UserId == userId || t.UserId == null)
            .ToListAsync(ct);

        // Mon–Sun order (DayOfWeek: Sun=0, Mon=1 … Sat=6 — sort Sunday last)
        var schedule = Enum.GetValues<DayOfWeek>()
            .OrderBy(d => d == DayOfWeek.Sunday ? 7 : (int)d)
            .Select(dow => new WorkdayTargetDto
            {
                DayOfWeek = dow,
                Hours = TimeCalculationHelper.ResolveWorkdayTarget(allTargets, userId, dow),
            })
            .ToList();

        var (dailyAllowanceHours, weeklyAllowanceHours) =
            TimeCalculationHelper.ResolveOvertimeAllowances(employeeTarget, config);

        return new WorkScheduleDto
        {
            WorkdayTargets = schedule,
            MinimumBreakMinutes = TimeCalculationHelper.ResolveMinimumBreakMinutes(employeeTarget, config),
            DailyOvertimeAllowanceHours = dailyAllowanceHours,
            WeeklyOvertimeAllowanceHours = weeklyAllowanceHours,
            DefaultWfhWeekdays = Enum.GetValues<DayOfWeek>()
                .Where(d => (user.DefaultWfhWeekdaysMask & (1 << (int)d)) != 0)
                .ToList(),
        };
    }

    public async Task SetDefaultWfhWeekdaysAsync(string userId, List<DayOfWeek> weekdays, CancellationToken ct = default)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct)
            ?? throw new ResourceNotFoundException("User not found.");

        user.DefaultWfhWeekdaysMask = weekdays.Distinct().Aggregate(0, (mask, d) => mask | (1 << (int)d));
        await db.SaveChangesAsync(ct);
    }

    public async Task<WorkDayDto> UpdateDayAsync(
        string userId, DateOnly date, UpdateWorkDayDto dto, CancellationToken ct = default)
    {
        var workDay = await db.WorkDays
            .FirstOrDefaultAsync(d => d.UserId == userId && d.Date == date, ct);

        if (workDay == null)
        {
            workDay = new WorkDay { UserId = userId, Date = date };
            db.WorkDays.Add(workDay);
        }

        if (dto.WorkedFromHome.HasValue) workDay.WorkedFromHome = dto.WorkedFromHome.Value;
        if (dto.Description != null) workDay.Description = dto.Description;

        await db.SaveChangesAsync(ct);
        return mapper.Map<WorkDayDto>(workDay);
    }

    // ── Helpers ────────────────────────────────────────────────────────────────

    /// <summary>
    /// Whether a server stamp came from the employee's own clock action, which always truncates it
    /// to the minute (adjustment requests and admin edits stamp the exact time).
    /// </summary>
    private static bool IsClockActionStamp(DateTimeOffset stamp) => stamp.UtcTicks % TimeSpan.TicksPerMinute == 0;

    private static DateTimeOffset TruncateToMinute(DateTimeOffset dt) =>
        new DateTimeOffset(dt.Year, dt.Month, dt.Day, dt.Hour, dt.Minute, 0, TimeSpan.Zero);

    /// <summary>
    /// A clock-in can lie a few minutes ahead: entered that way, or right after a clock-out that was.
    /// Whatever is pressed in the meantime happens at that clock-in instead of being refused.
    /// </summary>
    private static DateTimeOffset NotBeforeUpcomingClockIn(
        DateTimeOffset time, WorkSession session, DateTimeOffset serverStamp) =>
        time < session.ClockIn && session.ClockIn > serverStamp
            && session.ClockIn <= serverStamp.AddMinutes(AllowedDeltaMinutes)
            ? session.ClockIn
            : time;

    private static DateTimeOffset ResolveEffectiveTime(DateTimeOffset? clientTime, DateTimeOffset serverStamp)
    {
        if (!clientTime.HasValue) return serverStamp;
        var clientTruncated = TruncateToMinute(clientTime.Value.ToUniversalTime());
        return Math.Abs((clientTruncated - serverStamp).TotalMinutes) <= AllowedDeltaMinutes
            ? clientTruncated
            : serverStamp;
    }

    private async Task UpsertWorkDayAsync(
        string userId, DateOnly date,
        bool? workedFromHome = null, string? description = null,
        CancellationToken ct = default)
    {
        var workDay = await db.WorkDays
            .FirstOrDefaultAsync(d => d.UserId == userId && d.Date == date, ct);

        if (workDay == null)
        {
            workDay = new WorkDay { UserId = userId, Date = date };
            db.WorkDays.Add(workDay);
        }

        if (workedFromHome.HasValue) workDay.WorkedFromHome = workedFromHome.Value;
        if (description != null) workDay.Description = description;
    }
}
