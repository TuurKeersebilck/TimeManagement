using System.Globalization;
using System.Text;

namespace TimeManagementBackend.Helpers;

/// <summary>
/// Writes the payroll export. The admin keys these numbers into the payroll provider by hand, so
/// the format is a contract: ';'-separated, decimal hours with a dot, text that can't run as a formula.
/// </summary>
public static class PayrollCsv
{
    /// <param name="WorkedFromHome">Null when nothing was worked that day.</param>
    public sealed record DayRow(
        DateOnly Date,
        string EmployeeName,
        long WorkedMinutes,
        long OvertimeMinutes,
        string LeaveType,
        decimal? LeaveDays,
        bool? WorkedFromHome);

    public sealed record TotalsRow(
        string EmployeeName,
        long WorkedMinutes,
        long OvertimeMinutes,
        long FlexBalanceMinutes,
        decimal? PaidOutHours,
        string? Outcome,
        string? Notes);

    // Semicolon-separated: Excel with Belgian/Dutch regional settings splits on ';', not ','.
    private const string Separator = ";";

    public static string Write(IEnumerable<DayRow> days, IEnumerable<TotalsRow> totals)
    {
        var sb = new StringBuilder();
        // The daily table comes first so it can be read or copied as-is from row 1.
        AppendDays(sb, days);
        sb.AppendLine();
        AppendTotals(sb, totals);
        return sb.ToString();
    }

    private static void AppendDays(StringBuilder sb, IEnumerable<DayRow> days)
    {
        sb.AppendLine(Row("Date", "Day", "Employee", "Hours Worked", "Overtime", "Leave Type", "Leave Days", "WFH"));
        foreach (var day in days.OrderBy(d => d.Date).ThenBy(d => d.EmployeeName))
        {
            sb.AppendLine(Row(
                day.Date.ToString("yyyy-MM-dd"),
                day.Date.DayOfWeek.ToString(),
                Escape(day.EmployeeName),
                Hours(day.WorkedMinutes),
                Hours(day.OvertimeMinutes),
                Escape(day.LeaveType),
                Hours(day.LeaveDays),
                day.WorkedFromHome switch { true => "Yes", false => "No", null => "" }));
        }
    }

    /// <summary>The daily overtime adds up to the flex balance; carry-overs and manual flex adjustments
    /// make up any difference. Then what was decided at settlement (blank until confirmed).</summary>
    private static void AppendTotals(StringBuilder sb, IEnumerable<TotalsRow> totals)
    {
        sb.AppendLine(Row("Employee", "Total Hours Worked", "Total Overtime", "Adjustments", "Flex Balance",
            "Approved Overtime (settlement)", "Outcome", "Notes"));
        foreach (var total in totals)
        {
            sb.AppendLine(Row(
                Escape(total.EmployeeName),
                Hours(total.WorkedMinutes),
                Hours(total.OvertimeMinutes),
                Hours(total.FlexBalanceMinutes - total.OvertimeMinutes),
                Hours(total.FlexBalanceMinutes),
                Hours(total.PaidOutHours),
                Escape(total.Outcome ?? ""),
                Escape(total.Notes ?? "")));
        }
    }

    private static string Row(params string[] cells) => string.Join(Separator, cells);

    /// <summary>Minutes as decimal hours with two decimals and no trailing zeros: 8, 7.5, 7.67.</summary>
    private static string Hours(long minutes) => Hours(Math.Round(minutes / 60m, 2, MidpointRounding.AwayFromZero));

    /// <summary>A decimal with a dot and no trailing zeros: 8, 7.75, 0.5. Empty when there is none.</summary>
    private static string Hours(decimal? value) => value?.ToString("0.##", CultureInfo.InvariantCulture) ?? "";

    private static string Escape(string value)
    {
        if (value.Length > 0 && value[0] is ('=' or '+' or '-' or '@' or '\t' or '\r'))
            value = "'" + value;
        if (value.Contains(';') || value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r'))
            return $"\"{value.Replace("\"", "\"\"")}\"";
        return value;
    }
}
