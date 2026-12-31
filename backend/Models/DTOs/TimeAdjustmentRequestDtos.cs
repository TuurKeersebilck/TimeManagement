using System.ComponentModel.DataAnnotations;
using TimeManagementBackend.Models;

namespace TimeManagementBackend.Models.DTOs;

// ── Snapshot types ─────────────────────────────────────────────────────────────

public class SnapshotBreakDto
{
    /// <summary>Null for new breaks being added; set to the existing BreakRecord.Id for edits.</summary>
    public int? BreakRecordId { get; set; }

    [Required]
    public DateTimeOffset BreakStart { get; set; }

    [Required]
    public DateTimeOffset BreakEnd { get; set; }
}

public class SnapshotSessionDto
{
    /// <summary>Null for new sessions being added; set to the existing WorkSession.Id for edits.</summary>
    public int? WorkSessionId { get; set; }

    [Required]
    public DateTimeOffset ClockIn { get; set; }

    [Required]
    public DateTimeOffset ClockOut { get; set; }

    public List<SnapshotBreakDto> Breaks { get; set; } = [];
}

public class DesiredDaySnapshotDto
{
    [Required]
    public List<SnapshotSessionDto> Sessions { get; set; } = [];
}

// ── Request DTOs ───────────────────────────────────────────────────────────────

public class CreateAdjustmentRequestDto
{
    [Required]
    public DateOnly Date { get; set; }

    [Required]
    public DesiredDaySnapshotDto DesiredDaySnapshot { get; set; } = null!;

    [Required]
    [MaxLength(2000)]
    public string Reason { get; set; } = string.Empty;
}

/// <summary>An admin replacing an employee's sessions for one day directly (no request/approval step).</summary>
public class AdminEditDayDto
{
    [Required]
    public string UserId { get; set; } = string.Empty;

    [Required]
    public DateOnly Date { get; set; }

    /// <summary>The day's full intended state. An empty session list removes the day's sessions.</summary>
    [Required]
    public DesiredDaySnapshotDto DesiredDaySnapshot { get; set; } = null!;

    /// <summary>Optional note kept in the history of changes.</summary>
    [MaxLength(2000)]
    public string? Reason { get; set; }

    /// <summary>Sets the day's work-from-home flag; null leaves it as it is.</summary>
    public bool? WorkedFromHome { get; set; }
}

// ── Response DTOs ──────────────────────────────────────────────────────────────

public class AdjustmentRequestDto
{
    public int Id { get; set; }
    public string UserId { get; set; } = string.Empty;
    public string EmployeeName { get; set; } = string.Empty;
    public DateOnly Date { get; set; }

    /// <summary>Raw JSON string of the DesiredDaySnapshot. Frontend parses it for display.</summary>
    public string DesiredDaySnapshot { get; set; } = string.Empty;

    public string Reason { get; set; } = string.Empty;
    public AdjustmentRequestStatus Status { get; set; }
    public DateTimeOffset RequestedAt { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
    public bool IsAdminEdit { get; set; }
}

/// <summary>The token from the emailed link, sent in the body so it never ends up in a URL or log.</summary>
public class AdjustmentApprovalTokenDto
{
    [Required]
    [MaxLength(200)]
    public string Token { get; set; } = string.Empty;
}

/// <summary>A session as it is logged now; still running when it has no clock-out.</summary>
public class LoggedSessionDto
{
    public DateTimeOffset ClockIn { get; set; }
    public DateTimeOffset? ClockOut { get; set; }
    public List<LoggedBreakDto> Breaks { get; set; } = [];
}

public class LoggedBreakDto
{
    public DateTimeOffset BreakStart { get; set; }
    public DateTimeOffset? BreakEnd { get; set; }
}

/// <summary>What an admin sees before approving a request from the emailed link.</summary>
public class AdjustmentApprovalPreviewDto
{
    public string EmployeeName { get; set; } = string.Empty;
    public DateOnly Date { get; set; }

    /// <summary>The day as it is logged now, which approving replaces.</summary>
    public List<LoggedSessionDto> LoggedSessions { get; set; } = [];

    public DesiredDaySnapshotDto DesiredDaySnapshot { get; set; } = new();
    public string Reason { get; set; } = string.Empty;
    public DateTimeOffset RequestedAt { get; set; }
}

// ── TimeBankAdjustment DTOs ────────────────────────────────────────────────────

public class CreateTimeBankAdjustmentDto
{
    [Required]
    public DateOnly EffectiveDate { get; set; }

    [Required]
    public decimal Hours { get; set; }

    [Required]
    [MaxLength(2000)]
    public string Reason { get; set; } = string.Empty;
}

public class TimeBankAdjustmentDto
{
    public int Id { get; set; }
    public string UserId { get; set; } = string.Empty;
    public DateOnly EffectiveDate { get; set; }
    public decimal Hours { get; set; }
    public string Reason { get; set; } = string.Empty;
    public int? SourceSettlementId { get; set; }
    public string? CreatedByUserId { get; set; }
    public string? CreatedByName { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
