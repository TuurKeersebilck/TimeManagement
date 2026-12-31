using AutoMapper;
using AutoMapper.QueryableExtensions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using TimeManagementBackend.Data;
using TimeManagementBackend.Exceptions;
using TimeManagementBackend.Helpers;
using TimeManagementBackend.Models;
using TimeManagementBackend.Models.DTOs;

namespace TimeManagementBackend.Services;

public class AdminService(
    AppDbContext context,
    UserManager<User> userManager,
    IMapper mapper,
    IOvertimeCalculationService overtimeService) : IAdminService
{
    private readonly AppDbContext _context = context;
    private readonly UserManager<User> _userManager = userManager;
    private readonly IMapper _mapper = mapper;
    private readonly IOvertimeCalculationService _overtimeService = overtimeService;

    private static double CalcSessionHours(WorkSession s)
    {
        if (s.Status != WorkSessionStatus.Closed || !s.ClockOut.HasValue) return 0;
        var raw = (s.ClockOut.Value - s.ClockIn).TotalHours;
        var breakHours = s.Breaks
            .Where(b => b.BreakEnd.HasValue)
            .Sum(b => (b.BreakEnd!.Value - b.BreakStart).TotalHours);
        return Math.Max(0, raw - breakHours);
    }

    /// <summary>
    /// Each user's minimum break per day, for <see cref="TimeCalculationHelper.CalculateDayWorkedMinutes"/>:
    /// the per-employee override, else the global default, and none on a half day of leave.
    /// </summary>
    private sealed record MinimumBreaks(
        Dictionary<string, int?> Overrides,
        int? Global,
        Dictionary<(string UserId, DateOnly Date), decimal> Leave)
    {
        public int? For(string userId, DateOnly date) => TimeCalculationHelper.MinimumBreakOnDay(
            Overrides.TryGetValue(userId, out var own) ? own : Global,
            Leave.GetValueOrDefault((userId, date)));
    }

    /// <summary>Loads <see cref="MinimumBreaks"/> for these users, for days from <paramref name="from"/> to <paramref name="to"/>.</summary>
    private async Task<MinimumBreaks> LoadMinimumBreaksAsync(
        IEnumerable<string> userIds, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var ids = userIds.Distinct().ToList();
        var config = await _context.AppConfigurations.AsNoTracking().FirstOrDefaultAsync(ct);
        var overrides = await _context.EmployeeTargets.AsNoTracking()
            .Where(t => ids.Contains(t.UserId))
            .ToDictionaryAsync(t => t.UserId, t => TimeCalculationHelper.ResolveMinimumBreakMinutes(t, config), ct);
        var leave = await _context.VacationDays.AsNoTracking()
            .Where(v => ids.Contains(v.UserId) && v.Date >= from && v.Date <= to)
            .GroupBy(v => new { v.UserId, v.Date })
            .Select(g => new { g.Key.UserId, g.Key.Date, Total = g.Sum(v => v.Amount) })
            .ToDictionaryAsync(g => (g.UserId, g.Date), g => g.Total, ct);
        return new MinimumBreaks(overrides, TimeCalculationHelper.ResolveMinimumBreakMinutes(null, config), leave);
    }

    /// <summary>Worked hours of one user's sessions, per day with the minimum-break rule, summed.</summary>
    private static double SumDailyWorkedHours(IEnumerable<WorkSession> sessions, MinimumBreaks minimumBreaks, string userId)
        => sessions
            .GroupBy(s => s.Date)
            .Sum(day => TimeCalculationHelper.CalculateDayWorkedMinutes(day, minimumBreaks.For(userId, day.Key)).WorkedMinutes) / 60.0;

    private static readonly DayOfWeek[] s_weekdays =
        [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday];

    private static decimal SumWeeklyTarget(IEnumerable<WorkdayTarget> targets, string userId)
        => s_weekdays.Sum(day => TimeCalculationHelper.ResolveWorkdayTarget(targets, userId, day));

    public async Task<WorkFromHomeDto> GetWorkFromHomeAsync(string userId, DateOnly date, CancellationToken ct = default)
    {
        var workDay = await _context.WorkDays.AsNoTracking()
            .FirstOrDefaultAsync(d => d.UserId == userId && d.Date == date, ct);
        if (workDay != null)
            return new WorkFromHomeDto { WorkedFromHome = workDay.WorkedFromHome };

        // A past day without a WorkDay was never marked WFH; the default only applies to days to come.
        if (date < DateOnly.FromDateTime(DateTime.UtcNow))
            return new WorkFromHomeDto { WorkedFromHome = false };

        var mask = await _context.Users.Where(u => u.Id == userId).Select(u => (int?)u.DefaultWfhWeekdaysMask)
            .FirstOrDefaultAsync(ct) ?? throw new ResourceNotFoundException("Employee not found.");
        return new WorkFromHomeDto { WorkedFromHome = (mask & (1 << (int)date.DayOfWeek)) != 0 };
    }

    public async Task<IEnumerable<AdminDaySummaryDto>> GetAllDaySummariesAsync(string? userId = null, DateOnly? dateFrom = null, DateOnly? dateTo = null, CancellationToken ct = default)
    {
        // Admins don't log hours, so any session of theirs (e.g. from before a role change)
        // stays out of the time logs, the dashboard and the exports.
        var sessionQuery = _context.WorkSessions
            .AsNoTracking()
            .Include(s => s.User)
            .Include(s => s.Breaks)
            .Where(s => s.User.Role == UserRole.Employee);

        if (!string.IsNullOrEmpty(userId))
            sessionQuery = sessionQuery.Where(s => s.UserId == userId);
        if (dateFrom.HasValue)
            sessionQuery = sessionQuery.Where(s => s.Date >= dateFrom.Value);
        if (dateTo.HasValue)
            sessionQuery = sessionQuery.Where(s => s.Date <= dateTo.Value);

        var sessions = await sessionQuery.ToListAsync(ct);

        var userIdList = sessions.Select(s => s.UserId).Distinct().ToList();
        var dateList = sessions.Select(s => s.Date).Distinct().ToList();

        var workDays = await _context.WorkDays
            .AsNoTracking()
            .Where(d => userIdList.Contains(d.UserId) && dateList.Contains(d.Date))
            .ToListAsync(ct);

        var minimumBreaks = await LoadMinimumBreaksAsync(
            userIdList, dateList.DefaultIfEmpty().Min(), dateList.DefaultIfEmpty().Max(), ct);

        return sessions
            .GroupBy(s => new { s.UserId, s.Date })
            .Select(g =>
            {
                var first = g.First();
                var workDay = workDays.FirstOrDefault(d => d.UserId == g.Key.UserId && d.Date == g.Key.Date);
                // Same per-day rule as the overtime balance and payroll export, so they reconcile.
                var (workedMinutes, breakAutoDeductedMinutes) = TimeCalculationHelper.CalculateDayWorkedMinutes(
                    g, minimumBreaks.For(g.Key.UserId, g.Key.Date));
                var totalHours = workedMinutes / 60.0;

                return new AdminDaySummaryDto
                {
                    UserId = g.Key.UserId,
                    EmployeeName = first.User.FullName,
                    EmployeeEmail = first.User.Email ?? string.Empty,
                    Date = g.Key.Date,
                    TotalHours = totalHours,
                    BreakAutoDeductedMinutes = breakAutoDeductedMinutes,
                    Description = workDay?.Description,
                    WorkedFromHome = workDay?.WorkedFromHome ?? false,
                    HasOpenSession = g.Any(s => s.Status == WorkSessionStatus.Open),
                    HasInvalidatedSession = g.Any(s => s.Status == WorkSessionStatus.Invalidated),
                    Sessions = g
                        .OrderBy(s => s.ClockIn)
                        .Select(s => new AdminSessionDto
                        {
                            Id = s.Id,
                            ClockIn = s.ClockIn,
                            ClockOut = s.ClockOut,
                            Status = s.Status,
                            Hours = CalcSessionHours(s),
                            Breaks = s.Breaks
                                .OrderBy(b => b.BreakStart)
                                .Select(b => new AdminBreakDto { Id = b.Id, BreakStart = b.BreakStart, BreakEnd = b.BreakEnd })
                                .ToList(),
                        })
                        .ToList(),
                };
            })
            .OrderByDescending(s => s.Date)
            .ToList();
    }

    public async Task<TimeLogSummaryDto> GetTimeLogSummaryAsync(
        string? userId = null, DateOnly? dateFrom = null, DateOnly? dateTo = null, CancellationToken ct = default)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var to = dateTo is { } requestedTo && requestedTo < today ? requestedTo : today;

        var employeesQuery = _context.Users.AsNoTracking().Where(u => u.Role == UserRole.Employee);
        if (!string.IsNullOrEmpty(userId))
            employeesQuery = employeesQuery.Where(u => u.Id == userId);
        var employeeIds = await employeesQuery.Select(u => u.Id).ToListAsync(ct);

        // Which days count for an employee (from their start, until they leave) is decided by the
        // shared balance calculation; the first logged day here only limits how many months we
        // need to calculate. Someone who hasn't clocked in yet only has today.
        var firstDayByUser = await _context.WorkSessions
            .AsNoTracking()
            .Where(s => employeeIds.Contains(s.UserId))
            .GroupBy(s => s.UserId)
            .Select(g => new { UserId = g.Key, First = g.Min(s => s.Date) })
            .ToDictionaryAsync(a => a.UserId, a => a.First, ct);

        // Summed in whole minutes: per-day hours are rounded to 0.01h (< 30 s), so rounding them
        // back to minutes recovers the exact values the monthly balance is built from, instead of
        // letting the rounding drift add up over a long period.
        long workedMinutes = 0, flexMinutes = 0;
        decimal adjustmentHours = 0;
        foreach (var employeeId in employeeIds)
        {
            var firstDay = firstDayByUser.TryGetValue(employeeId, out var first) ? first : today;
            var start = dateFrom is { } from && from > firstDay ? from : firstDay;
            if (start > to)
                continue;

            // Same per-day numbers as the monthly settlement, summed over just the requested days.
            for (var month = new DateOnly(start.Year, start.Month, 1); month <= to; month = month.AddMonths(1))
            {
                var result = await _overtimeService.CalculateAsync(employeeId, month.Year, month.Month, ct);
                foreach (var day in result.PerDay.Where(d => d.Date >= start && d.Date <= to))
                {
                    workedMinutes += (long)Math.Round(day.WorkedHours * 60);
                    flexMinutes += (long)Math.Round(day.FlexDelta * 60);
                }
            }

            adjustmentHours += await _context.TimeBankAdjustments
                .Where(a => a.UserId == employeeId
                         && a.SourceSettlementId == null
                         && a.EffectiveDate >= start
                         && a.EffectiveDate <= to)
                .SumAsync(a => (decimal?)a.Hours, ct) ?? 0m;
        }

        var wfhQuery = _context.WorkDays
            .AsNoTracking()
            .Where(d => employeeIds.Contains(d.UserId) && d.WorkedFromHome && d.Date <= to
                     && _context.WorkSessions.Any(s => s.UserId == d.UserId && s.Date == d.Date
                                                    && s.Status != WorkSessionStatus.Invalidated));
        if (dateFrom.HasValue)
            wfhQuery = wfhQuery.Where(d => d.Date >= dateFrom.Value);

        return new TimeLogSummaryDto
        {
            WorkedHours = Math.Round(workedMinutes / 60m, 2),
            FlexHours = Math.Round((flexMinutes + (long)Math.Round(adjustmentHours * 60)) / 60m, 2),
            WfhDays = await wfhQuery.CountAsync(ct),
        };
    }

    public async Task<IEnumerable<EmployeeDto>> GetEmployeesAsync(UserRole? role = null, CancellationToken ct = default)
    {
        var (weekStart, weekEnd) = TimeCalculationHelper.GetCurrentWeekBounds();

        var usersQuery = _context.Users.AsNoTracking().AsQueryable();
        if (role.HasValue)
            usersQuery = usersQuery.Where(u => u.Role == role.Value);

        var users = await usersQuery
            .OrderBy(u => u.FullName)
            .ToListAsync(ct);

        var weekSessions = await _context.WorkSessions
            .AsNoTracking()
            .Include(s => s.Breaks)
            .Where(s => s.Status != WorkSessionStatus.Invalidated && s.Date >= weekStart && s.Date <= weekEnd)
            .ToListAsync(ct);

        var minimumBreaks = await LoadMinimumBreaksAsync(users.Select(u => u.Id), weekStart, weekEnd, ct);

        var allWorkdayTargets = await _context.WorkdayTargets
            .AsNoTracking()
            .ToListAsync(ct);

        var weeklyByUser = weekSessions
            .GroupBy(s => s.UserId)
            .ToDictionary(g => g.Key, g => (decimal)SumDailyWorkedHours(g, minimumBreaks, g.Key));

        return users.Select(u =>
        {
            var weeklyLogged = weeklyByUser.TryGetValue(u.Id, out var h) ? h : 0m;
            var resolvedWeekly = (decimal?)SumWeeklyTarget(allWorkdayTargets, u.Id);

            return new EmployeeDto
            {
                Id = u.Id,
                FullName = u.FullName,
                Email = u.Email ?? string.Empty,
                WeeklyHoursLogged = Math.Round(weeklyLogged, 2),
                ResolvedWeeklyTarget = resolvedWeekly,
                IsDisabled = u.IsDisabled,
                ColorSlot = u.ColorSlot,
            };
        });
    }

    public async Task DisableEmployeeAsync(string userId, CancellationToken ct = default)
    {
        var user = await _context.Users.FindAsync([userId], ct)
            ?? throw new ResourceNotFoundException($"User {userId} not found.");
        user.IsDisabled = true;
        await _context.SaveChangesAsync(ct);
    }

    public async Task EnableEmployeeAsync(string userId, CancellationToken ct = default)
    {
        var user = await _context.Users.FindAsync([userId], ct)
            ?? throw new ResourceNotFoundException($"User {userId} not found.");
        user.IsDisabled = false;

        // Their slot may have been handed to someone else while they were disabled.
        var slotTaken = await _context.Users.AnyAsync(u => !u.IsDisabled && u.Id != userId && u.ColorSlot == user.ColorSlot, ct);
        if (slotTaken)
            user.ColorSlot = await EmployeeColorSlots.NextFreeAsync(_context.Users, excludeUserId: userId, ct);

        await _context.SaveChangesAsync(ct);
    }

    public async Task DeleteEmployeeAsync(string userId, CancellationToken ct = default)
    {
        var user = await _userManager.FindByIdAsync(userId)
            ?? throw new ResourceNotFoundException($"User {userId} not found.");

        if (!user.IsDisabled)
            throw new Exceptions.ValidationException("Employee must be disabled before permanent deletion.");

        // Delete all related data before removing the identity user record
        await _context.BreakRecords.Where(b => b.WorkSession.UserId == userId).ExecuteDeleteAsync(ct);
        await _context.WorkSessions.Where(s => s.UserId == userId).ExecuteDeleteAsync(ct);
        await _context.WorkDays.Where(d => d.UserId == userId).ExecuteDeleteAsync(ct);
        await _context.WorkdayTargets.Where(t => t.UserId == userId).ExecuteDeleteAsync(ct);
        await _context.TimeBankAdjustments.Where(a => a.UserId == userId).ExecuteDeleteAsync(ct);
        await _context.MonthlySettlements.Where(s => s.UserId == userId).ExecuteDeleteAsync(ct);
        await _context.TimeAdjustmentRequests.Where(e => e.UserId == userId).ExecuteDeleteAsync(ct);
        await _context.EmployeeVacationBalances.Where(b => b.UserId == userId).ExecuteDeleteAsync(ct);
        await _context.VacationDays.Where(d => d.UserId == userId).ExecuteDeleteAsync(ct);
        await _context.VacationRequests.Where(r => r.UserId == userId).ExecuteDeleteAsync(ct);
        await _context.EmployeeTargets.Where(t => t.UserId == userId).ExecuteDeleteAsync(ct);
        await _context.Notifications.Where(n => n.RecipientUserId == userId).ExecuteDeleteAsync(ct);
        await _context.PasswordResetTokens.Where(t => t.UserId == userId).ExecuteDeleteAsync(ct);

        var result = await _userManager.DeleteAsync(user);
        if (!result.Succeeded)
            throw new Exception(string.Join(", ", result.Errors.Select(e => e.Description)));
    }

    // ─── Vacation types ───────────────────────────────────────────────────────

    public async Task<IEnumerable<VacationTypeDto>> GetVacationTypesAsync(CancellationToken ct = default)
    {
        return await _context.VacationTypes
            .AsNoTracking()
            .OrderBy(v => v.Name)
            .ProjectTo<VacationTypeDto>(_mapper.ConfigurationProvider)
            .ToListAsync(ct);
    }

    public async Task<VacationTypeDto> CreateVacationTypeAsync(VacationTypeFormDto dto, CancellationToken ct = default)
    {
        var entity = new VacationType
        {
            Name = dto.Name,
            Description = dto.Description,
            Color = dto.Color,
            IsUnlimited = dto.IsUnlimited,
            IsAdminOnly = dto.IsAdminOnly,
        };

        _context.VacationTypes.Add(entity);
        await _context.SaveChangesAsync(ct);

        return _mapper.Map<VacationTypeDto>(entity);
    }

    public async Task<VacationTypeDto> UpdateVacationTypeAsync(int id, VacationTypeFormDto dto, CancellationToken ct = default)
    {
        var entity = await _context.VacationTypes
            .FirstOrDefaultAsync(v => v.Id == id, ct)
            ?? throw new ResourceNotFoundException($"Vacation type {id} not found.");

        entity.Name = dto.Name;
        entity.Description = dto.Description;
        entity.Color = dto.Color;
        entity.IsUnlimited = dto.IsUnlimited;
        entity.IsAdminOnly = dto.IsAdminOnly;

        await _context.SaveChangesAsync(ct);

        // entity.EmployeeBalances isn't loaded here, so the mapper's own count resolver
        // would read an empty in-memory collection — fetch the real count separately.
        var result = _mapper.Map<VacationTypeDto>(entity);
        result.AssignedEmployeeCount = await _context.EmployeeVacationBalances.CountAsync(b => b.VacationTypeId == id, ct);
        return result;
    }

    public async Task DeleteVacationTypeAsync(int id, CancellationToken ct = default)
    {
        var entity = await _context.VacationTypes.FindAsync([id], ct)
            ?? throw new ResourceNotFoundException($"Vacation type {id} not found.");

        entity.IsDeleted = true;
        entity.DeletedAt = DateTimeOffset.UtcNow;

        // Pending requests for a removed type can't be approved any more; close them so they
        // don't sit in the review list (the employee can request again with another type).
        var now = DateTimeOffset.UtcNow;
        await _context.VacationRequests
            .Where(r => r.VacationTypeId == id && r.Status == VacationRequestStatus.Pending)
            .ExecuteUpdateAsync(u => u
                .SetProperty(r => r.Status, VacationRequestStatus.Rejected)
                .SetProperty(r => r.ReviewedAt, now)
                .SetProperty(r => r.ReviewNote, "This leave type was removed."), ct);

        // Unsent drafts of the type would only block the employee's next submit.
        await _context.VacationRequests
            .Where(r => r.VacationTypeId == id && r.Status == VacationRequestStatus.Draft)
            .ExecuteDeleteAsync(ct);

        await _context.SaveChangesAsync(ct);
    }

    // ─── Employee vacation balances ───────────────────────────────────────────

    public async Task<IEnumerable<EmployeeVacationBalanceDto>> GetEmployeeBalancesAsync(string userId, CancellationToken ct = default)
    {
        return await _context.EmployeeVacationBalances
            .AsNoTracking()
            // Rows of an unlimited type are dormant: they don't limit anything, so they aren't listed.
            .Where(b => b.UserId == userId && !b.VacationType.IsUnlimited)
            .OrderBy(b => b.VacationType.Name)
            .Select(b => new EmployeeVacationBalanceDto
            {
                Id = b.Id,
                VacationTypeId = b.VacationTypeId,
                VacationTypeName = b.VacationType.Name,
                VacationTypeColor = b.VacationType.Color,
                YearlyBalance = b.YearlyBalance,
            })
            .ToListAsync(ct);
    }

    public async Task<EmployeeVacationBalanceDto> AssignVacationTypeAsync(string userId, AssignVacationTypeDto dto, CancellationToken ct = default)
    {
        var type = await _context.VacationTypes.FirstOrDefaultAsync(v => v.Id == dto.VacationTypeId, ct)
            ?? throw new ResourceNotFoundException($"Vacation type {dto.VacationTypeId} not found.");
        if (type.IsUnlimited)
            throw new ValidationException($"\"{type.Name}\" has no balance limit and is already available to every employee.");

        var entity = new EmployeeVacationBalance
        {
            UserId = userId,
            VacationTypeId = dto.VacationTypeId,
            YearlyBalance = dto.YearlyBalance,
        };

        _context.EmployeeVacationBalances.Add(entity);
        await _context.SaveChangesAsync(ct);

        await _context.Entry(entity).Reference(e => e.VacationType).LoadAsync(ct);

        return new EmployeeVacationBalanceDto
        {
            Id = entity.Id,
            VacationTypeId = entity.VacationTypeId,
            VacationTypeName = entity.VacationType.Name,
            VacationTypeColor = entity.VacationType.Color,
            YearlyBalance = entity.YearlyBalance,
        };
    }

    public async Task<EmployeeVacationBalanceDto> UpdateEmployeeBalanceAsync(int balanceId, UpdateVacationBalanceDto dto, CancellationToken ct = default)
    {
        var entity = await _context.EmployeeVacationBalances
            .Include(b => b.VacationType)
            .FirstOrDefaultAsync(b => b.Id == balanceId, ct)
            ?? throw new ResourceNotFoundException($"Balance {balanceId} not found.");

        entity.YearlyBalance = dto.YearlyBalance;
        await _context.SaveChangesAsync(ct);

        return new EmployeeVacationBalanceDto
        {
            Id = entity.Id,
            VacationTypeId = entity.VacationTypeId,
            VacationTypeName = entity.VacationType.Name,
            VacationTypeColor = entity.VacationType.Color,
            YearlyBalance = entity.YearlyBalance,
        };
    }

    public async Task RemoveEmployeeVacationTypeAsync(int balanceId, CancellationToken ct = default)
    {
        var entity = await _context.EmployeeVacationBalances.FindAsync([balanceId], ct)
            ?? throw new ResourceNotFoundException($"Balance {balanceId} not found.");

        _context.EmployeeVacationBalances.Remove(entity);
        await _context.SaveChangesAsync(ct);
    }

    // ─── Working hours targets ────────────────────────────────────────────────

    public async Task<EmployeeTargetDto> GetEmployeeTargetAsync(string userId, CancellationToken ct = default)
    {
        var config = await _context.AppConfigurations.FirstOrDefaultAsync(ct);
        var target = await _context.EmployeeTargets.FirstOrDefaultAsync(t => t.UserId == userId, ct);

        return new EmployeeTargetDto
        {
            HasOverride = target?.MinimumBreakMinutes.HasValue ?? false,
            MinimumBreakMinutes = target?.MinimumBreakMinutes,
            ResolvedMinimumBreakMinutes = TimeCalculationHelper.ResolveMinimumBreakMinutes(target, config),
        };
    }

    public async Task<EmployeeTargetDto> SetEmployeeTargetAsync(string userId, SetEmployeeTargetDto dto, CancellationToken ct = default)
    {
        var target = await _context.EmployeeTargets.FirstOrDefaultAsync(t => t.UserId == userId, ct);
        if (target == null)
        {
            target = new EmployeeTarget { UserId = userId };
            _context.EmployeeTargets.Add(target);
        }

        target.MinimumBreakMinutes = dto.MinimumBreakMinutes;
        await _context.SaveChangesAsync(ct);

        return await GetEmployeeTargetAsync(userId, ct);
    }

    public async Task<IEnumerable<WeekSummaryDto>> GetEmployeeWeeklySummaryAsync(string userId, int weeks, CancellationToken ct = default)
    {
        var (thisWeekStart, _) = TimeCalculationHelper.GetCurrentWeekBounds();

        // Build week ranges from oldest to newest
        var weekRanges = Enumerable.Range(0, weeks)
            .Select(i => thisWeekStart.AddDays(-7 * (weeks - 1 - i)))
            .Select(start => (Start: start, End: start.AddDays(6)))
            .ToList();

        var from = weekRanges[0].Start;
        var to = weekRanges[^1].End;

        var sessions = await _context.WorkSessions
            .AsNoTracking()
            .Include(s => s.Breaks)
            .Where(s => s.UserId == userId && s.Status != WorkSessionStatus.Invalidated && s.Date >= from && s.Date <= to)
            .ToListAsync(ct);

        var minimumBreaks = await LoadMinimumBreaksAsync([userId], from, to, ct);

        var workdayTargets = await _context.WorkdayTargets
            .AsNoTracking()
            .Where(t => t.UserId == userId || t.UserId == null)
            .ToListAsync(ct);
        var weeklyTarget = (decimal?)SumWeeklyTarget(workdayTargets, userId);

        return weekRanges.Select(w =>
        {
            var hoursLogged = (decimal)SumDailyWorkedHours(
                sessions.Where(s => s.Date >= w.Start && s.Date <= w.End), minimumBreaks, userId);

            // ISO week number
            var weekNum = (w.Start.DayOfYear - 1) / 7 + 1;

            return new WeekSummaryDto
            {
                WeekLabel = $"W{weekNum}",
                WeekStart = w.Start.ToString("yyyy-MM-dd"),
                HoursLogged = Math.Round(hoursLogged, 2),
                Target = weeklyTarget,
            };
        });
    }

    // ─── Payroll export ───────────────────────────────────────────────────────

    /// <summary>Everything the payroll export reads for one month, loaded once.</summary>
    private sealed record PayrollData(
        DateOnly MonthStart,
        DateOnly LastDate,
        List<User> Employees,
        Dictionary<(string UserId, DateOnly Date), AdminDaySummaryDto> DaySummaries,
        Func<string, DayOfWeek, decimal> BaseWeekdayTarget,
        Dictionary<DateOnly, string> HolidayByDate,
        Dictionary<(string UserId, DateOnly Date), AdminVacationDayDto> VacationsByUserDate,
        Dictionary<string, MonthlySettlement> SettlementByUser);

    private async Task<PayrollData> LoadPayrollDataAsync(int year, int month, string? userId, CancellationToken ct)
    {
        var monthStart = new DateOnly(year, month, 1);
        var monthEnd = monthStart.AddMonths(1).AddDays(-1);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var lastDate = monthEnd < today ? monthEnd : today;

        var employeesQuery = _context.Users.AsNoTracking().Where(u => u.Role == UserRole.Employee);
        if (!string.IsNullOrEmpty(userId))
            employeesQuery = employeesQuery.Where(u => u.Id == userId);
        var employees = await employeesQuery.OrderBy(u => u.FullName).ToListAsync(ct);
        var employeeIds = employees.Select(e => e.Id).ToList();

        var daySummaries = await GetAllDaySummariesAsync(userId, monthStart, lastDate, ct);
        var hoursByUserDate = daySummaries.ToDictionary(s => (s.UserId, s.Date), s => s);

        var workdayTargets = await _context.WorkdayTargets
            .AsNoTracking()
            .Where(t => t.UserId == null || employeeIds.Contains(t.UserId))
            .ToListAsync(ct);

        var holidaysQuery = _context.PublicHolidays
            .AsNoTracking()
            .Where(h => h.Date.Year == year && h.Date.Month == month && !h.IsWorkingDay);
        var holidayByDate = (await holidaysQuery.ToListAsync(ct))
            .Where(h => !TimeCalculationHelper.IsWeekend(h.Date))
            .ToDictionary(h => h.Date, h => h.Name);

        var vacationsQuery = _context.VacationDays
            .AsNoTracking()
            .Where(d => d.Date.Year == year && d.Date.Month == month);
        if (!string.IsNullOrEmpty(userId))
            vacationsQuery = vacationsQuery.Where(d => d.UserId == userId);

        var vacationsByUserDate = (await vacationsQuery
            .Select(d => new AdminVacationDayDto
            {
                Id = d.Id,
                UserId = d.UserId,
                EmployeeName = d.User.FullName,
                VacationTypeId = d.VacationTypeId,
                VacationTypeName = d.VacationType.Name,
                Date = d.Date,
                Amount = d.Amount,
                Note = d.Note,
            })
            .ToListAsync(ct))
            .GroupBy(v => (v.UserId, v.Date))
            .ToDictionary(g => g.Key, g => g.OrderByDescending(v => v.Amount).First());

        var settlementsQuery = _context.MonthlySettlements
            .AsNoTracking()
            .Where(s => s.Year == year && s.Month == month && s.Status == SettlementStatus.Settled);
        if (!string.IsNullOrEmpty(userId))
            settlementsQuery = settlementsQuery.Where(s => s.UserId == userId);
        var settlementByUser = await settlementsQuery
            .ToDictionaryAsync(s => s.UserId, s => s, ct);

        return new PayrollData(
            monthStart,
            lastDate,
            employees,
            hoursByUserDate,
            (empUserId, dayOfWeek) => TimeCalculationHelper.ResolveWorkdayTarget(workdayTargets, empUserId, dayOfWeek),
            holidayByDate,
            vacationsByUserDate,
            settlementByUser);
    }

    /// <summary>
    /// Payroll export for entering hours into payroll: one ';'-separated row per employee per day with
    /// exact worked hours and that day's overtime — the difference with the day's target, negative
    /// when short — as decimal hours (30 min = 0.5, 40 min = 0.67), leave type and days, and WFH.
    /// Month totals follow: the overtime adds up to the flex balance (plus any carry-over or manual
    /// adjustment, shown separately), next to the settlement's approved overtime.
    /// </summary>
    public async Task<string> GeneratePayrollCsvAsync(int year, int month, string? userId = null, CancellationToken ct = default)
    {
        var data = await LoadPayrollDataAsync(year, month, userId, ct);

        var rows = new List<PayrollRow>();
        var totalsByUser = new Dictionary<string, (long WorkedMinutes, long OvertimeMinutes, long FlexBalanceMinutes)>();

        foreach (var emp in data.Employees)
        {
            // Same per-day numbers as the monthly settlement and the dashboard's flex balance
            // (auto-deducted minimum break, leave-adjusted targets), so the export reconciles with it.
            var balance = await _overtimeService.CalculateAsync(emp.Id, year, month, ct);
            var perDayByDate = balance.PerDay.ToDictionary(d => d.Date);

            for (var date = data.MonthStart; date <= data.LastDate; date = date.AddDays(1))
            {
                var baseTarget = data.BaseWeekdayTarget(emp.Id, date.DayOfWeek);
                data.HolidayByDate.TryGetValue(date, out var holidayName);
                var isHoliday = baseTarget > 0 && holidayName != null;
                var hasVacation = data.VacationsByUserDate.TryGetValue((emp.Id, date), out var vacation);
                data.DaySummaries.TryGetValue((emp.Id, date), out var daySummary);
                perDayByDate.TryGetValue(date, out var perDay);

                // Exact minutes: the balance's per-day hours are rounded to 0.01h (< 30 s), so
                // rounding back to minutes recovers the exact value; hours are only formatted
                // (two decimals) when the row is written.
                var workedMinutes = ToMinutes(perDay?.WorkedHours ?? 0m);
                // Worked minus target, negative when short — the day's contribution to the flex
                // balance (never negative for today, which isn't over yet, like the balance itself).
                var overtimeMinutes = ToMinutes(perDay?.FlexDelta ?? 0m);
                var hasWorked = workedMinutes > 0 || daySummary?.Sessions.Any(s => s.Status == WorkSessionStatus.Closed) == true;

                if (baseTarget == 0 && !hasWorked && !hasVacation && !isHoliday)
                    continue;

                // A scheduled working day that the balance gives no target, without leave or a
                // holiday explaining it, lies before the employee's start or after they left —
                // not a "Missing Log", so leave it out like any other day they weren't employed.
                var outsideEmployment = baseTarget > 0 && !isHoliday && !hasVacation && perDay?.TargetHours == 0;
                if (outsideEmployment && !hasWorked)
                    continue;

                string leaveTypeCell;
                if (isHoliday)
                    leaveTypeCell = $"Holiday: {holidayName}";
                else if (hasVacation)
                    leaveTypeCell = vacation!.VacationTypeName;
                else if (baseTarget > 0 && !hasWorked && daySummary?.HasOpenSession != true
                         && perDay?.IsProvisional != true)
                    leaveTypeCell = "Missing Log";
                else
                    leaveTypeCell = "";

                rows.Add(new PayrollRow(
                    date,
                    emp.FullName,
                    workedMinutes,
                    overtimeMinutes,
                    leaveTypeCell,
                    hasVacation ? vacation!.Amount : null,
                    hasWorked ? (daySummary?.WorkedFromHome == true ? "Yes" : "No") : ""));
            }

            // Totals over every day of the month, not only the rows written: skipped days (no
            // target, nothing worked) contribute 0, so this equals the sum of the rows.
            totalsByUser[emp.Id] = (
                balance.PerDay.Sum(d => ToMinutes(d.WorkedHours)),
                balance.PerDay.Sum(d => ToMinutes(d.FlexDelta)),
                ToMinutes(balance.RunningBalanceHours));
        }

        var sb = new System.Text.StringBuilder();

        // The daily table comes first so it can be read or copied as-is from row 1.
        sb.AppendLine(CsvRow("Date", "Day", "Employee", "Hours Worked", "Overtime", "Leave Type", "Leave Days", "WFH"));
        foreach (var row in rows.OrderBy(r => r.Date).ThenBy(r => r.EmployeeName))
        {
            sb.AppendLine(CsvRow(
                row.Date.ToString("yyyy-MM-dd"),
                row.Date.DayOfWeek.ToString(),
                CsvEscape(row.EmployeeName),
                FormatMinutesAsHours(row.WorkedMinutes),
                FormatMinutesAsHours(row.OvertimeMinutes),
                CsvEscape(row.LeaveType),
                row.LeaveDays is { } days ? FormatHours(days) : "",
                row.Wfh));
        }

        // Month totals: the daily overtime adds up to the flex balance; carry-overs and manual flex
        // adjustments make up any difference. Then what was decided at settlement (blank until confirmed).
        sb.AppendLine();
        sb.AppendLine(CsvRow("Employee", "Total Hours Worked", "Total Overtime", "Adjustments", "Flex Balance",
            "Approved Overtime (settlement)", "Outcome", "Notes"));
        foreach (var emp in data.Employees)
        {
            data.SettlementByUser.TryGetValue(emp.Id, out var settlement);
            var totals = totalsByUser[emp.Id];
            sb.AppendLine(CsvRow(
                CsvEscape(emp.FullName),
                FormatMinutesAsHours(totals.WorkedMinutes),
                FormatMinutesAsHours(totals.OvertimeMinutes),
                FormatMinutesAsHours(totals.FlexBalanceMinutes - totals.OvertimeMinutes),
                FormatMinutesAsHours(totals.FlexBalanceMinutes),
                settlement?.PaidOutHours is { } paid ? FormatHours(paid) : "",
                CsvEscape(settlement?.Outcome?.ToString() ?? ""),
                CsvEscape(settlement?.Notes ?? "")));
        }

        return sb.ToString();
    }

    private sealed record PayrollRow(
        DateOnly Date,
        string EmployeeName,
        long WorkedMinutes,
        long OvertimeMinutes,
        string LeaveType,
        decimal? LeaveDays,
        string Wfh);

    // Semicolon-separated: Excel with Belgian/Dutch regional settings splits on ';', not ','.
    private const string CsvSeparator = ";";

    private static string CsvRow(params string[] cells) => string.Join(CsvSeparator, cells);

    private static long ToMinutes(decimal hours) => (long)Math.Round(hours * 60);

    /// <summary>Minutes as decimal hours with two decimals and no trailing zeros: 8, 7.5, 7.67.</summary>
    private static string FormatMinutesAsHours(long minutes) =>
        FormatHours(Math.Round(minutes / 60m, 2, MidpointRounding.AwayFromZero));

    /// <summary>Decimal hours with a dot and no trailing zeros: 8, 7.75, 0.5.</summary>
    private static string FormatHours(decimal hours) =>
        hours.ToString("0.##", CultureInfo.InvariantCulture);

    private static string CsvEscape(string value)
    {
        if (value.Length > 0 && (value[0] == '=' || value[0] == '+' || value[0] == '-' || value[0] == '@'))
            value = "'" + value;
        if (value.Contains(';') || value.Contains(',') || value.Contains('"') || value.Contains('\n'))
            return $"\"{value.Replace("\"", "\"\"")}\"";
        return value;
    }

    // ─── Workday targets (per-employee schedule) ──────────────────────────────

    public async Task<IEnumerable<WorkdayTargetDto>> GetEmployeeWorkdayTargetsAsync(string userId, CancellationToken ct = default)
    {
        return await _context.WorkdayTargets
            .Where(t => t.UserId == userId)
            .OrderBy(t => t.DayOfWeek)
            .Select(t => new WorkdayTargetDto { DayOfWeek = t.DayOfWeek, Hours = t.Hours })
            .ToListAsync(ct);
    }

    public async Task<IEnumerable<WorkdayTargetDto>> SetEmployeeWorkdayTargetsAsync(
        string userId, IEnumerable<WorkdayTargetDto> targets, CancellationToken ct = default)
    {
        var rows = await WorkdayTargetHelper.UpsertWorkdayTargetsAsync(_context, userId, targets, ct);
        return rows.Select(t => new WorkdayTargetDto { DayOfWeek = t.DayOfWeek, Hours = t.Hours });
    }

    // ─── Vacation overview ────────────────────────────────────────────────────

    public async Task<IEnumerable<AdminVacationDayDto>> GetAllVacationDaysAsync(
        string? userId = null,
        int? vacationTypeId = null,
        int? year = null,
        int? month = null,
        bool excludeDisabledUsers = false,
        CancellationToken ct = default)
    {
        var query = _context.VacationDays
            .AsNoTracking()
            .AsQueryable();

        if (excludeDisabledUsers)
            query = query.Where(d => !d.User.IsDisabled);

        if (!string.IsNullOrEmpty(userId))
            query = query.Where(d => d.UserId == userId);

        if (vacationTypeId.HasValue)
            query = query.Where(d => d.VacationTypeId == vacationTypeId.Value);

        if (year.HasValue)
            query = query.Where(d => d.Date.Year == year.Value);

        if (month.HasValue)
            query = query.Where(d => d.Date.Month == month.Value);

        return await query
            .OrderBy(d => d.Date)
            .ThenBy(d => d.User.FullName)
            .Select(d => new AdminVacationDayDto
            {
                Id = d.Id,
                UserId = d.UserId,
                EmployeeName = d.User.FullName,
                EmployeeColorSlot = d.User.ColorSlot,
                VacationTypeId = d.VacationTypeId,
                VacationTypeName = d.VacationType.Name,
                VacationTypeColor = d.VacationType.Color,
                Date = d.Date,
                Amount = d.Amount,
                Note = d.Note,
            })
            .ToListAsync(ct);
    }

    // ── Time bank adjustments ─────────────────────────────────────────────────

    public async Task<IEnumerable<TimeBankAdjustmentDto>> GetTimeBankAdjustmentsAsync(
        string userId, int? year, int? month, CancellationToken ct = default)
    {
        var query = _context.TimeBankAdjustments
            .Where(a => a.UserId == userId)
            .AsQueryable();

        if (year.HasValue && month.HasValue)
        {
            var from = new DateOnly(year.Value, month.Value, 1);
            var to = new DateOnly(year.Value, month.Value, DateTime.DaysInMonth(year.Value, month.Value));
            query = query.Where(a => a.EffectiveDate >= from && a.EffectiveDate <= to);
        }
        else if (year.HasValue)
        {
            var from = new DateOnly(year.Value, 1, 1);
            var to = new DateOnly(year.Value, 12, 31);
            query = query.Where(a => a.EffectiveDate >= from && a.EffectiveDate <= to);
        }

        return await query
            .OrderByDescending(a => a.EffectiveDate)
            .ThenByDescending(a => a.CreatedAt)
            .ProjectTo<TimeBankAdjustmentDto>(_mapper.ConfigurationProvider)
            .ToListAsync(ct);
    }

    public async Task<TimeBankAdjustmentDto> CreateTimeBankAdjustmentAsync(
        string userId, CreateTimeBankAdjustmentDto dto, string adminUserId, CancellationToken ct = default)
    {
        if (!await _context.Users.AnyAsync(u => u.Id == userId, ct))
            throw new ResourceNotFoundException("Employee not found.");

        if (await SettlementLockHelper.IsMonthSettledAsync(_context, userId, dto.EffectiveDate, ct))
            throw new ValidationException(
                "Cannot create a time bank adjustment for a month that has already been settled.");

        var adjustment = new TimeBankAdjustment
        {
            UserId = userId,
            EffectiveDate = dto.EffectiveDate,
            Hours = dto.Hours,
            Reason = dto.Reason,
            CreatedByUserId = adminUserId,
            CreatedAt = DateTimeOffset.UtcNow,
        };

        _context.TimeBankAdjustments.Add(adjustment);
        await _context.SaveChangesAsync(ct);

        var adminName = await _context.Users
            .Where(u => u.Id == adminUserId)
            .Select(u => u.FullName)
            .FirstOrDefaultAsync(ct);

        // adjustment.CreatedByUser isn't loaded here, so the mapper's own resolver would
        // read a null navigation — set the already-fetched admin name directly instead.
        var result = _mapper.Map<TimeBankAdjustmentDto>(adjustment);
        result.CreatedByName = adminName;
        return result;
    }

    public async Task DeleteTimeBankAdjustmentAsync(int id, CancellationToken ct = default)
    {
        var adjustment = await _context.TimeBankAdjustments.FindAsync([id], ct)
            ?? throw new ResourceNotFoundException("Time bank adjustment not found.");

        if (adjustment.SourceSettlementId.HasValue)
            throw new ValidationException(
                "This adjustment was created automatically by a monthly settlement and cannot be deleted manually.");

        if (await SettlementLockHelper.IsMonthSettledAsync(_context, adjustment.UserId, adjustment.EffectiveDate, ct))
            throw new ValidationException(
                "Cannot delete a time bank adjustment from a month that has already been settled.");

        _context.TimeBankAdjustments.Remove(adjustment);
        await _context.SaveChangesAsync(ct);
    }
}
