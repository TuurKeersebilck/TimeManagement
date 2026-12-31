namespace TimeManagementBackend.Models.DTOs;

public class AdminDaySummaryDto
{
    public string UserId { get; set; } = string.Empty;
    public string EmployeeName { get; set; } = string.Empty;
    public string EmployeeEmail { get; set; } = string.Empty;
    public DateOnly Date { get; set; }
    public double TotalHours { get; set; }
    /// <summary>Minutes deducted from <see cref="TotalHours"/> because the logged breaks were below the daily minimum; null if none.</summary>
    public int? BreakAutoDeductedMinutes { get; set; }
    public string? Description { get; set; }
    public bool WorkedFromHome { get; set; }
    public bool HasOpenSession { get; set; }
    public bool HasInvalidatedSession { get; set; }
    public List<AdminSessionDto> Sessions { get; set; } = [];
}

public class AdminSessionDto
{
    public int Id { get; set; }
    public DateTimeOffset ClockIn { get; set; }
    public DateTimeOffset? ClockOut { get; set; }
    public WorkSessionStatus Status { get; set; }
    public double Hours { get; set; }
    public List<AdminBreakDto> Breaks { get; set; } = [];
}

public class AdminBreakDto
{
    public int Id { get; set; }
    public DateTimeOffset BreakStart { get; set; }
    public DateTimeOffset? BreakEnd { get; set; }
}

public class EmployeeDto
{
    public string Id { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public decimal WeeklyHoursLogged { get; set; }
    public decimal? ResolvedWeeklyTarget { get; set; }
    public bool IsDisabled { get; set; }
    public int ColorSlot { get; set; }
}

public class EmployeeTargetDto
{
    public bool HasOverride { get; set; }
    public int? MinimumBreakMinutes { get; set; }          // null = using global default
    public int? ResolvedMinimumBreakMinutes { get; set; }
}

public class SetEmployeeTargetDto
{
    public int? MinimumBreakMinutes { get; set; }
}

public class WorkFromHomeDto
{
    public bool WorkedFromHome { get; set; }
}

public class WeekSummaryDto
{
    public string WeekLabel { get; set; } = string.Empty;
    public string WeekStart { get; set; } = string.Empty; // "YYYY-MM-DD"
    public decimal HoursLogged { get; set; }
    public decimal? Target { get; set; }
}

public class MyTargetDto
{
    public decimal? DailyHours { get; set; }
    public decimal? WeeklyHours { get; set; }
    public int? MinimumBreakMinutes { get; set; }
}

public class VacationTypeDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? Color { get; set; }
    public bool IsUnlimited { get; set; }
    public bool IsAdminOnly { get; set; }
    public int AssignedEmployeeCount { get; set; }
}

public class VacationTypeFormDto
{
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? Color { get; set; }
    public bool IsUnlimited { get; set; }
    public bool IsAdminOnly { get; set; }
}

public class EmployeeVacationBalanceDto
{
    public int Id { get; set; }
    public int VacationTypeId { get; set; }
    public string VacationTypeName { get; set; } = string.Empty;
    public string? VacationTypeColor { get; set; }
    public decimal YearlyBalance { get; set; }
}

public class AssignVacationTypeDto
{
    public int VacationTypeId { get; set; }
    public decimal YearlyBalance { get; set; }
}

public class UpdateVacationBalanceDto
{
    public decimal YearlyBalance { get; set; }
}

public class AdminVacationDayDto
{
    public int Id { get; set; }
    public string UserId { get; set; } = string.Empty;
    public string EmployeeName { get; set; } = string.Empty;
    public int EmployeeColorSlot { get; set; }
    public int VacationTypeId { get; set; }
    public string VacationTypeName { get; set; } = string.Empty;
    public string? VacationTypeColor { get; set; }
    public DateOnly Date { get; set; }
    public decimal Amount { get; set; }
    public string? Note { get; set; }
}

/// <summary>Totals for the admin time-logs cards, following the same employee/date filters as the table.</summary>
public class TimeLogSummaryDto
{
    /// <summary>Hours worked in the period, computed like the settlement (minimum break auto-deducted).</summary>
    public decimal WorkedHours { get; set; }

    /// <summary>
    /// Flex built up in the period: worked minus target, plus manual admin adjustments. Settlement
    /// carry-overs are excluded — they only move earlier flex into a later month.
    /// </summary>
    public decimal FlexHours { get; set; }

    /// <summary>Days worked from home in the period.</summary>
    public int WfhDays { get; set; }
}
