using Microsoft.AspNetCore.Identity;

namespace TimeManagementBackend.Models;

public class User : IdentityUser
{
    public string FullName { get; set; } = string.Empty;
    public UserRole Role { get; set; } = UserRole.Employee;
    public bool IsDisabled { get; set; } = false;
    /// <summary>Index into the calendar color palette, assigned on creation so teammates get distinct colors. See <c>EmployeeColorSlots</c>.</summary>
    public int ColorSlot { get; set; }
    public string? CalendarTokenHash { get; set; }
    public DateTimeOffset? CalendarTokenExpiresAt { get; set; }
    public DateTimeOffset? CalendarTokenExpiryNotifiedAt { get; set; }
    /// <summary>Bitmask of default-WFH weekdays: bit (1 &lt;&lt; (int)DayOfWeek) set means WFH defaults on for that day.</summary>
    public int DefaultWfhWeekdaysMask { get; set; } = 0;
    public ICollection<TimeAdjustmentRequest> AdjustmentRequests { get; set; } = new List<TimeAdjustmentRequest>();
    public ICollection<WorkSession> WorkSessions { get; set; } = new List<WorkSession>();
    public ICollection<WorkDay> WorkDays { get; set; } = new List<WorkDay>();
    public ICollection<TimeBankAdjustment> TimeBankAdjustments { get; set; } = new List<TimeBankAdjustment>();
    public ICollection<MonthlySettlement> MonthlySettlements { get; set; } = new List<MonthlySettlement>();
}