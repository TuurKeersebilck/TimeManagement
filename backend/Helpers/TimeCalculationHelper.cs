using TimeManagementBackend.Models;

namespace TimeManagementBackend.Helpers;

public static class TimeCalculationHelper
{
    /// <summary>The company's timezone, which decides where one business day ends and the next begins.</summary>
    public static readonly TimeZoneInfo BusinessTimeZone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Brussels");

    /// <summary>The calendar date at <paramref name="utcNow"/> in <see cref="BusinessTimeZone"/>.</summary>
    public static DateOnly BusinessDate(DateTimeOffset utcNow) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(utcNow, BusinessTimeZone).DateTime);

    /// <summary>Returns the Monday–Sunday bounds of the current ISO week (UTC).</summary>
    public static (DateOnly Start, DateOnly End) GetCurrentWeekBounds()
    {
        var weekStart = GetWeekStart(DateOnly.FromDateTime(DateTime.UtcNow));
        return (weekStart, weekStart.AddDays(6));
    }

    /// <summary>Returns the Monday of the ISO week containing <paramref name="date"/>.</summary>
    public static DateOnly GetWeekStart(DateOnly date)
    {
        var dow = (int)date.DayOfWeek;
        var daysFromMonday = dow == 0 ? 6 : dow - 1;
        return date.AddDays(-daysFromMonday);
    }

    /// <summary>Whether <paramref name="date"/> falls on a Saturday or Sunday.</summary>
    public static bool IsWeekend(DateOnly date) =>
        date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;

    /// <summary>Resolves the effective minimum break duration: the per-employee override, falling back to the global default.</summary>
    public static int? ResolveMinimumBreakMinutes(EmployeeTarget? employeeTarget, AppConfiguration? config) =>
        employeeTarget?.MinimumBreakMinutes ?? config?.MinimumBreakMinutes;

    /// <summary>Whether a day with <paramref name="leaveAmount"/> days of leave in total is half a day off.</summary>
    public static bool IsHalfDayOfLeave(decimal leaveAmount) => leaveAmount == 0.5m;

    /// <summary>
    /// The minimum break on <paramref name="date"/>, a day with <paramref name="leaveAmount"/> days of
    /// leave in total. There is none in the weekend: that work is overtime, often just a few hours.
    /// Someone who works half a day needs no break, and can't start one on such a day either.
    /// </summary>
    public static int? MinimumBreakOnDay(int? minimumBreakMinutes, DateOnly date, decimal leaveAmount) =>
        IsWeekend(date) || IsHalfDayOfLeave(leaveAmount) ? null : minimumBreakMinutes;

    /// <summary>
    /// Worked minutes for one employee's day: each closed session's clock time minus its completed
    /// breaks. The minimum break is a daily total: when the day's completed breaks (in closed
    /// sessions or a still-open one) add up to less, the difference is deducted too, so a missing
    /// or too short break doesn't inflate the hours. This is the single rule behind every per-day
    /// figure (overtime balance, payroll, settlements, time logs), so they always agree.
    /// Open and invalidated sessions contribute no minutes.
    /// </summary>
    public static (long WorkedMinutes, int? BreakAutoDeductedMinutes) CalculateDayWorkedMinutes(
        IEnumerable<WorkSession> daySessions, int? minimumBreakMinutes)
    {
        var sessions = daySessions as ICollection<WorkSession> ?? daySessions.ToList();
        var closedSessions = sessions.Where(s => s.Status == WorkSessionStatus.Closed && s.ClockOut.HasValue).ToList();
        if (closedSessions.Count == 0) return (0, null);

        long workedMinutes = 0;
        foreach (var s in closedSessions)
        {
            var breakMinutes = s.Breaks
                .Where(b => b.BreakEnd != null)
                .Sum(b => (long)(b.BreakEnd!.Value - b.BreakStart).TotalMinutes);
            workedMinutes += Math.Max(0, (long)(s.ClockOut!.Value - s.ClockIn).TotalMinutes - breakMinutes);
        }

        // Added up before rounding, like the live check when a break ends (EndBreakAsync), so a day
        // that passed that check never gets a minute deducted here.
        var loggedBreak = sessions
            .Where(s => s.Status != WorkSessionStatus.Invalidated)
            .SelectMany(s => s.Breaks)
            .Where(b => b.BreakEnd != null)
            .Aggregate(TimeSpan.Zero, (sum, b) => sum + (b.BreakEnd!.Value - b.BreakStart));

        var missingBreakMinutes = (minimumBreakMinutes ?? 0) - (int)loggedBreak.TotalMinutes;
        if (missingBreakMinutes > 0)
            return (Math.Max(0, workedMinutes - missingBreakMinutes), missingBreakMinutes);

        return (workedMinutes, null);
    }

    /// <summary>Resolves the effective daily/weekly overtime allowance: the per-employee override, falling back to the global default. Null if neither is set — callers doing arithmetic should treat null as 0.</summary>
    public static (decimal? Daily, decimal? Weekly) ResolveOvertimeAllowances(EmployeeTarget? employeeTarget, AppConfiguration? config) => (
        employeeTarget?.DailyOvertimeAllowanceHours ?? config?.DefaultDailyOvertimeAllowanceHours,
        employeeTarget?.WeeklyOvertimeAllowanceHours ?? config?.DefaultWeeklyOvertimeAllowanceHours
    );

    /// <summary>
    /// Resolves the effective workday-target hours for <paramref name="dayOfWeek"/>: the row
    /// scoped to <paramref name="userId"/> if one exists in <paramref name="targets"/>, falling
    /// back to the global row (UserId == null), and finally to 0 if neither exists.
    /// </summary>
    public static decimal ResolveWorkdayTarget(IEnumerable<WorkdayTarget> targets, string userId, DayOfWeek dayOfWeek)
    {
        WorkdayTarget? userRow = null;
        WorkdayTarget? globalRow = null;
        foreach (var t in targets)
        {
            if (t.DayOfWeek != dayOfWeek) continue;
            if (t.UserId == userId) userRow = t;
            else if (t.UserId == null) globalRow = t;
        }
        return (userRow ?? globalRow)?.Hours ?? 0m;
    }
}
