using TimeManagementBackend.Helpers;
using TimeManagementBackend.Models;

namespace TimeManagementBackend.Tests.Helpers;

public class TimeCalculationHelperTests
{
    // ── GetWeekStart ──────────────────────────────────────────────────────────

    [Theory]
    // A whole ISO week must collapse onto the same Monday, Sunday included — getting
    // Sunday wrong is the classic off-by-one that silently misgroups weekly overtime.
    [InlineData("2026-03-02", "2026-03-02")] // Monday itself
    [InlineData("2026-03-03", "2026-03-02")] // Tuesday
    [InlineData("2026-03-06", "2026-03-02")] // Friday
    [InlineData("2026-03-07", "2026-03-02")] // Saturday
    [InlineData("2026-03-08", "2026-03-02")] // Sunday belongs to the week that started Mar 2
    [InlineData("2026-03-09", "2026-03-09")] // next Monday starts a new week
    public void GetWeekStart_ReturnsMondayOfIsoWeek(string date, string expectedMonday)
    {
        var result = TimeCalculationHelper.GetWeekStart(DateOnly.Parse(date));

        Assert.Equal(DateOnly.Parse(expectedMonday), result);
        Assert.Equal(DayOfWeek.Monday, result.DayOfWeek);
    }

    [Fact]
    public void GetWeekStart_CrossesMonthAndYearBoundaries()
    {
        // 1 Jan 2027 is a Friday, so its week starts in the previous month and year.
        Assert.Equal(new DateOnly(2026, 12, 28), TimeCalculationHelper.GetWeekStart(new DateOnly(2027, 1, 1)));
    }

    [Fact]
    public void GetCurrentWeekBounds_SpansMondayToSunday()
    {
        var (start, end) = TimeCalculationHelper.GetCurrentWeekBounds();

        Assert.Equal(DayOfWeek.Monday, start.DayOfWeek);
        Assert.Equal(DayOfWeek.Sunday, end.DayOfWeek);
        Assert.Equal(6, end.DayNumber - start.DayNumber);
        Assert.Equal(start, TimeCalculationHelper.GetWeekStart(DateOnly.FromDateTime(DateTime.UtcNow)));
    }

    // ── IsWeekend ─────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("2026-03-07", true)]  // Saturday
    [InlineData("2026-03-08", true)]  // Sunday
    [InlineData("2026-03-06", false)] // Friday
    [InlineData("2026-03-09", false)] // Monday
    public void IsWeekend_IdentifiesSaturdayAndSunday(string date, bool expected)
        => Assert.Equal(expected, TimeCalculationHelper.IsWeekend(DateOnly.Parse(date)));

    // ── ResolveMinimumBreakMinutes ────────────────────────────────────────────

    [Fact]
    public void ResolveMinimumBreakMinutes_PrefersEmployeeOverrideOverGlobalDefault()
    {
        var target = new EmployeeTarget { MinimumBreakMinutes = 15 };
        var config = new AppConfiguration { MinimumBreakMinutes = 30 };

        Assert.Equal(15, TimeCalculationHelper.ResolveMinimumBreakMinutes(target, config));
    }

    [Fact]
    public void ResolveMinimumBreakMinutes_FallsBackToGlobalWhenEmployeeHasNoOverride()
    {
        var target = new EmployeeTarget { MinimumBreakMinutes = null };
        var config = new AppConfiguration { MinimumBreakMinutes = 30 };

        Assert.Equal(30, TimeCalculationHelper.ResolveMinimumBreakMinutes(target, config));
        Assert.Equal(30, TimeCalculationHelper.ResolveMinimumBreakMinutes(null, config));
    }

    [Theory]
    [InlineData("2026-03-06", 0.0, 30)] // Friday
    [InlineData("2026-03-06", 0.5, null)] // half a day of work needs no break
    [InlineData("2026-03-06", 1.0, 30)]
    [InlineData("2026-03-07", 0.0, null)] // Saturday: overtime, often just a few hours
    [InlineData("2026-03-08", 0.0, null)] // Sunday
    [InlineData("2026-03-09", 0.0, 30)] // Monday
    public void MinimumBreakOnDay_IsNoneInTheWeekendOrOnAHalfDayOfLeave(string date, double leaveAmount, int? expected)
    {
        Assert.Equal(expected, TimeCalculationHelper.MinimumBreakOnDay(30, DateOnly.Parse(date), (decimal)leaveAmount));
    }

    [Fact]
    public void ResolveMinimumBreakMinutes_IsNullWhenNeitherIsConfigured()
    {
        Assert.Null(TimeCalculationHelper.ResolveMinimumBreakMinutes(null, null));
        Assert.Null(TimeCalculationHelper.ResolveMinimumBreakMinutes(
            new EmployeeTarget(), new AppConfiguration()));
    }

    [Fact]
    public void ResolveMinimumBreakMinutes_TreatsExplicitZeroOverrideAsMeaningful()
    {
        // 0 is "this employee has no minimum", which must win over a global 30 rather
        // than being coalesced away as if it were null.
        var target = new EmployeeTarget { MinimumBreakMinutes = 0 };
        var config = new AppConfiguration { MinimumBreakMinutes = 30 };

        Assert.Equal(0, TimeCalculationHelper.ResolveMinimumBreakMinutes(target, config));
    }

    // ── ResolveOvertimeAllowances ─────────────────────────────────────────────

    [Fact]
    public void ResolveOvertimeAllowances_ResolvesDailyAndWeeklyIndependently()
    {
        // Only the daily value is overridden — the weekly one must still fall back.
        var target = new EmployeeTarget { DailyOvertimeAllowanceHours = 1.5m, WeeklyOvertimeAllowanceHours = null };
        var config = new AppConfiguration
        {
            DefaultDailyOvertimeAllowanceHours = 2m,
            DefaultWeeklyOvertimeAllowanceHours = 5m,
        };

        var (daily, weekly) = TimeCalculationHelper.ResolveOvertimeAllowances(target, config);

        Assert.Equal(1.5m, daily);
        Assert.Equal(5m, weekly);
    }

    [Fact]
    public void ResolveOvertimeAllowances_AreNullWhenNothingIsConfigured()
    {
        var (daily, weekly) = TimeCalculationHelper.ResolveOvertimeAllowances(null, null);

        Assert.Null(daily);
        Assert.Null(weekly);
    }

    // ── ResolveWorkdayTarget ──────────────────────────────────────────────────

    [Fact]
    public void ResolveWorkdayTarget_PrefersTheRowScopedToTheUser()
    {
        var targets = new List<WorkdayTarget>
        {
            new() { UserId = null,   DayOfWeek = DayOfWeek.Monday, Hours = 8m },
            new() { UserId = "u1",   DayOfWeek = DayOfWeek.Monday, Hours = 6m },
        };

        Assert.Equal(6m, TimeCalculationHelper.ResolveWorkdayTarget(targets, "u1", DayOfWeek.Monday));
    }

    [Fact]
    public void ResolveWorkdayTarget_FallsBackToGlobalRowForAnotherUser()
    {
        var targets = new List<WorkdayTarget>
        {
            new() { UserId = null, DayOfWeek = DayOfWeek.Monday, Hours = 8m },
            new() { UserId = "u1", DayOfWeek = DayOfWeek.Monday, Hours = 6m },
        };

        // u2 has no override, so it must not inherit u1's.
        Assert.Equal(8m, TimeCalculationHelper.ResolveWorkdayTarget(targets, "u2", DayOfWeek.Monday));
    }

    [Fact]
    public void ResolveWorkdayTarget_IsZeroWhenNeitherRowExists()
        => Assert.Equal(0m, TimeCalculationHelper.ResolveWorkdayTarget([], "u1", DayOfWeek.Monday));

    [Fact]
    public void ResolveWorkdayTarget_IgnoresRowsForOtherWeekdays()
    {
        var targets = new List<WorkdayTarget>
        {
            new() { UserId = "u1", DayOfWeek = DayOfWeek.Tuesday, Hours = 6m },
        };

        Assert.Equal(0m, TimeCalculationHelper.ResolveWorkdayTarget(targets, "u1", DayOfWeek.Monday));
    }

    [Fact]
    public void ResolveWorkdayTarget_HonoursAnExplicitZeroHourOverride()
    {
        // A part-timer who does not work Fridays has an override of 0, which must beat
        // the global 8 rather than being treated as "no row".
        var targets = new List<WorkdayTarget>
        {
            new() { UserId = null, DayOfWeek = DayOfWeek.Friday, Hours = 8m },
            new() { UserId = "u1", DayOfWeek = DayOfWeek.Friday, Hours = 0m },
        };

        Assert.Equal(0m, TimeCalculationHelper.ResolveWorkdayTarget(targets, "u1", DayOfWeek.Friday));
    }

    // ── CalculateDayWorkedMinutes ─────────────────────────────────────────────

    private static readonly DateOnly Day = new(2026, 3, 2);

    private static WorkSession Session(int fromHour, int toHour, (int Start, int End)? breakMinutesOfHour12 = null,
        WorkSessionStatus status = WorkSessionStatus.Closed)
    {
        var s = new WorkSession
        {
            Date = Day,
            ClockIn = TestAt(fromHour, 0),
            ClockOut = status == WorkSessionStatus.Open ? null : TestAt(toHour, 0),
            Status = status,
        };
        if (breakMinutesOfHour12 is { } b)
            s.Breaks.Add(new BreakRecord { BreakStart = TestAt(12, b.Start), BreakEnd = TestAt(12, b.End) });
        return s;
    }

    private static DateTimeOffset TestAt(int hour, int minute) =>
        new(Day.Year, Day.Month, Day.Day, hour, minute, 0, TimeSpan.Zero);

    [Fact]
    public void DayWorkedMinutes_DeductsTheMinimumOncePerDay_AcrossSplitShifts()
    {
        // Two sessions without any break: the minimum applies to the day, not to each session.
        var result = TimeCalculationHelper.CalculateDayWorkedMinutes([Session(8, 12), Session(13, 17)], 30);

        Assert.Equal(8 * 60 - 30, result.WorkedMinutes);
        Assert.Equal(30, result.BreakAutoDeductedMinutes);
    }

    [Fact]
    public void DayWorkedMinutes_AShortBreak_IsToppedUpToTheMinimum()
    {
        var result = TimeCalculationHelper.CalculateDayWorkedMinutes([Session(8, 17, (0, 5))], 30);

        Assert.Equal(9 * 60 - 30, result.WorkedMinutes); // the same as a day without any break
        Assert.Equal(25, result.BreakAutoDeductedMinutes);
    }

    [Theory]
    [InlineData(30)] // exactly the minimum
    [InlineData(45)]
    public void DayWorkedMinutes_ABreakOfAtLeastTheMinimum_IsDeductedAsLogged(int breakMinutes)
    {
        var result = TimeCalculationHelper.CalculateDayWorkedMinutes([Session(8, 17, (0, breakMinutes))], 30);

        Assert.Equal(9 * 60 - breakMinutes, result.WorkedMinutes);
        Assert.Null(result.BreakAutoDeductedMinutes);
    }

    [Fact]
    public void DayWorkedMinutes_ShortBreaksInSeveralSessions_AddUpToTheDailyMinimum()
    {
        var result = TimeCalculationHelper.CalculateDayWorkedMinutes(
            [Session(8, 13, (0, 15)), Session(12, 17, (30, 45))], 30);

        Assert.Equal(10 * 60 - 30, result.WorkedMinutes);
        Assert.Null(result.BreakAutoDeductedMinutes);
    }

    [Fact]
    public void DayWorkedMinutes_ShortBreaksInSeveralSessions_BelowTheMinimum_AreToppedUpOnce()
    {
        var result = TimeCalculationHelper.CalculateDayWorkedMinutes(
            [Session(8, 13, (0, 5)), Session(12, 17, (30, 40))], 30);

        Assert.Equal(10 * 60 - 30, result.WorkedMinutes);
        Assert.Equal(15, result.BreakAutoDeductedMinutes);
    }

    [Fact]
    public void DayWorkedMinutes_WorkedLessThanTheMissingBreak_IsZeroNotNegative()
    {
        // 12:00 to 13:00 with a 50 minute break leaves 10 minutes, less than the 40 still missing.
        var result = TimeCalculationHelper.CalculateDayWorkedMinutes([Session(12, 13, (0, 50))], 90);

        Assert.Equal(0, result.WorkedMinutes);
    }

    [Fact]
    public void DayWorkedMinutes_BreaksWithSeconds_AreAddedUpBeforeRounding()
    {
        // 15:30 + 14:30 is the full 30 minutes, and the live check when ending a break accepts it.
        var session = Session(8, 17);
        session.Breaks.Add(new BreakRecord { BreakStart = TestAt(10, 0), BreakEnd = TestAt(10, 15).AddSeconds(30) });
        session.Breaks.Add(new BreakRecord { BreakStart = TestAt(12, 0), BreakEnd = TestAt(12, 14).AddSeconds(30) });

        var result = TimeCalculationHelper.CalculateDayWorkedMinutes([session], 30);

        Assert.Null(result.BreakAutoDeductedMinutes);
    }

    [Fact]
    public void DayWorkedMinutes_ABreakInAnInvalidatedSession_DoesNotCount()
    {
        var result = TimeCalculationHelper.CalculateDayWorkedMinutes(
            [Session(8, 12), Session(12, 17, (0, 30), WorkSessionStatus.Invalidated)], 30);

        Assert.Equal(4 * 60 - 30, result.WorkedMinutes);
        Assert.Equal(30, result.BreakAutoDeductedMinutes);
    }

    [Fact]
    public void DayWorkedMinutes_NoMinimum_LeavesAShortBreakAlone()
    {
        var result = TimeCalculationHelper.CalculateDayWorkedMinutes([Session(8, 17, (0, 5))], null);

        Assert.Equal(9 * 60 - 5, result.WorkedMinutes);
        Assert.Null(result.BreakAutoDeductedMinutes);
    }

    [Fact]
    public void DayWorkedMinutes_ABreakInTheStillOpenSession_CountsTowardTheMinimum()
    {
        var full = TimeCalculationHelper.CalculateDayWorkedMinutes(
            [Session(8, 12), Session(12, 0, (0, 30), WorkSessionStatus.Open)], 30);
        var partly = TimeCalculationHelper.CalculateDayWorkedMinutes(
            [Session(8, 12), Session(12, 0, (0, 10), WorkSessionStatus.Open)], 30);

        Assert.Equal((4 * 60, null), full);
        Assert.Equal((4 * 60 - 20, 20), partly);
    }

    [Fact]
    public void DayWorkedMinutes_OnlyAnOpenSession_IsZeroWithoutDeduction()
    {
        var result = TimeCalculationHelper.CalculateDayWorkedMinutes(
            [Session(8, 0, status: WorkSessionStatus.Open)], 30);

        Assert.Equal(0, result.WorkedMinutes);
        Assert.Null(result.BreakAutoDeductedMinutes);
    }

    [Fact]
    public void DayWorkedMinutes_NeverGoesNegative()
    {
        var result = TimeCalculationHelper.CalculateDayWorkedMinutes([Session(8, 8)], 30);

        Assert.Equal(0, result.WorkedMinutes);
    }
}
