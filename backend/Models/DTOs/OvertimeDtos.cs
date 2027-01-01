namespace TimeManagementBackend.Models.DTOs;

public class PerDayOvertimeDto
{
    public DateOnly Date { get; set; }

    /// <summary>Hours worked across all Closed sessions for this day. Open/Invalidated sessions = 0.</summary>
    public decimal WorkedHours { get; set; }

    /// <summary>Effective target hours (applies vacation fractions, holidays, weekends).</summary>
    public decimal TargetHours { get; set; }

    /// <summary>WorkedHours − TargetHours. Positive = surplus, negative = deficit. Never negative while <see cref="IsProvisional"/>.</summary>
    public decimal FlexDelta { get; set; }

    /// <summary>
    /// True for today: the day isn't over, so a shortfall isn't counted yet (FlexDelta is 0 until
    /// the target is reached) and WorkedHours covers only the sessions closed so far.
    /// </summary>
    public bool IsProvisional { get; set; }

    /// <summary>Minutes auto-deducted from WorkedHours because the logged breaks were below the daily minimum. Null = no deduction applied.</summary>
    public int? BreakAutoDeductedMinutes { get; set; }
}

public enum ComplianceFlagType
{
    DailyOvertime,
    WeeklyOvertime,
}

public class ComplianceFlagDto
{
    /// <summary>Day of the violation (for weekly: ISO week's Monday).</summary>
    public DateOnly Date { get; set; }

    public ComplianceFlagType Type { get; set; }
    public decimal HoursWorked { get; set; }

    /// <summary>The threshold that was exceeded: target + overtime allowance.</summary>
    public decimal Threshold { get; set; }
}

/// <summary>A manual correction or settlement carry-over that is part of a month's balance.</summary>
public class BalanceAdjustmentDto
{
    public DateOnly Date { get; set; }
    public decimal Hours { get; set; }
    public string Reason { get; set; } = string.Empty;
}

public class OvertimeResultDto
{
    public int Year { get; set; }
    public int Month { get; set; }
    public List<PerDayOvertimeDto> PerDay { get; set; } = [];

    /// <summary>Σ FlexDelta over all included days + TimeBankAdjustment.Hours for this month.</summary>
    public decimal RunningBalanceHours { get; set; }

    /// <summary>What was added to or taken from the balance besides the days themselves.</summary>
    public List<BalanceAdjustmentDto> Adjustments { get; set; } = [];

    /// <summary>
    /// The balance the month was settled with, or null while it isn't confirmed. It can differ from
    /// <see cref="RunningBalanceHours"/>, which always follows the current hours and rules.
    /// </summary>
    public decimal? SettledBalanceHours { get; set; }

    public List<ComplianceFlagDto> ComplianceFlags { get; set; } = [];
}
