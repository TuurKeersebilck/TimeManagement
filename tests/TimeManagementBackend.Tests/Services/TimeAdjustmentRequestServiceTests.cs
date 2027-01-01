using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using TimeManagementBackend.Exceptions;
using TimeManagementBackend.Helpers;
using TimeManagementBackend.Models;
using TimeManagementBackend.Models.DTOs;
using TimeManagementBackend.Services;
using TimeManagementBackend.Tests.Infrastructure;

namespace TimeManagementBackend.Tests.Services;

/// <summary>
/// Time adjustment requests rewrite an employee's recorded day, and one route to approving them
/// is an emailed link that carries no session at all. These tests cover the snapshot rules that
/// keep a rewritten day coherent and the single-use, expiring nature of that token.
/// </summary>
[Collection(DatabaseCollection.Name)]
public class TimeAdjustmentRequestServiceTests(PostgresFixture fixture) : DatabaseTestBase(fixture)
{
    private static readonly DateOnly Date = new(2026, 3, 2);
    private const string BaseUrl = "https://logr.example.test";

    private readonly IEmailService _email = Substitute.For<IEmailService>();
    private readonly INotificationService _notifications = Substitute.For<INotificationService>();

    private TimeAdjustmentRequestService NewService(TimeProvider? clock = null)
    {
        var context = NewContext();
        return new TimeAdjustmentRequestService(
            context, CreateUserManager(context), _email, _notifications,
            NullLogger<TimeAdjustmentRequestService>.Instance, clock);
    }

    private static DateTimeOffset At(int hour, int minute = 0) =>
        new(Date.ToDateTime(new TimeOnly(hour, minute)), TimeSpan.Zero);

    private static DesiredDaySnapshotDto Snapshot(params SnapshotSessionDto[] sessions)
        => new() { Sessions = [.. sessions] };

    private static SnapshotSessionDto Session(
        DateTimeOffset clockIn, DateTimeOffset clockOut, int? id = null, params SnapshotBreakDto[] breaks)
        => new() { WorkSessionId = id, ClockIn = clockIn, ClockOut = clockOut, Breaks = [.. breaks] };

    private static SnapshotBreakDto Break(DateTimeOffset start, DateTimeOffset end, int? id = null)
        => new() { BreakRecordId = id, BreakStart = start, BreakEnd = end };

    private static string ToJson(DesiredDaySnapshotDto snapshot) =>
        JsonSerializer.Serialize(snapshot, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        });

    private static string HashToken(string rawToken) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken))).ToLower();

    private async Task<User> ArrangeUserAsync()
    {
        var user = Db.AddUser();
        Db.AddConfiguration(notificationEmail: "admin@example.test");
        await Db.SaveChangesAsync();
        return user;
    }

    private async Task<TimeAdjustmentRequest> ArrangePendingRequestAsync(
        string userId, DesiredDaySnapshotDto snapshot, DateOnly? date = null)
    {
        var request = new TimeAdjustmentRequest
        {
            UserId = userId,
            Date = date ?? Date,
            DesiredDaySnapshot = ToJson(snapshot),
            Reason = "Forgot to clock out",
            Status = AdjustmentRequestStatus.Pending,
            ApprovalTokenHash = HashToken(Guid.NewGuid().ToString()),
            ExpiresAt = DateTimeOffset.UtcNow.AddDays(30),
            RequestedAt = DateTimeOffset.UtcNow,
        };
        Db.TimeAdjustmentRequests.Add(request);
        await Db.SaveChangesAsync();
        return request;
    }

    // ── Creating a request ────────────────────────────────────────────────────

    [Fact]
    public async Task Create_StoresThePendingRequestAndHashesTheToken()
    {
        var user = await ArrangeUserAsync();

        await NewService().CreateRequestAsync(user.Id, new CreateAdjustmentRequestDto
        {
            Date = Date,
            Reason = "Forgot to clock out",
            DesiredDaySnapshot = Snapshot(Session(At(9), At(17))),
        }, BaseUrl);

        var saved = await NewContext().TimeAdjustmentRequests.SingleAsync();
        Assert.Equal(AdjustmentRequestStatus.Pending, saved.Status);
        Assert.False(saved.TokenUsed);
        Assert.Equal(64, saved.ApprovalTokenHash.Length); // SHA-256 as lowercase hex
        Assert.True(saved.ExpiresAt > DateTimeOffset.UtcNow.AddDays(29));
    }

    [Fact]
    public async Task Create_EmailsTheAdminAReviewLinkContainingTheRawToken()
    {
        var user = await ArrangeUserAsync();

        await NewService().CreateRequestAsync(user.Id, new CreateAdjustmentRequestDto
        {
            Date = Date,
            Reason = "Forgot to clock out",
            DesiredDaySnapshot = Snapshot(Session(At(9), At(17))),
        }, BaseUrl);

        var call = _email.ReceivedCalls().Single(c => c.GetMethodInfo().Name == nameof(IEmailService.SendAdjustmentRequestEmailAsync));
        var link = (string)call.GetArguments()[6]!;
        var rawToken = Uri.UnescapeDataString(link.Split("#token=").Last());

        Assert.StartsWith($"{BaseUrl}/approve-adjustment#token=", link);
        // The raw token is only ever in the email; the database keeps its hash.
        var saved = await NewContext().TimeAdjustmentRequests.SingleAsync();
        Assert.Equal(saved.ApprovalTokenHash, HashToken(rawToken));
        Assert.DoesNotContain(rawToken, saved.ApprovalTokenHash);
    }

    [Fact]
    public async Task Create_SkipsTheEmailWhenTheToggleIsOff()
    {
        var user = Db.AddUser();
        Db.AddConfiguration(notificationEmail: "admin@example.test", enableAdjustmentRequestEmails: false);
        await Db.SaveChangesAsync();

        await NewService().CreateRequestAsync(user.Id, new CreateAdjustmentRequestDto
        {
            Date = Date, Reason = "r", DesiredDaySnapshot = Snapshot(Session(At(9), At(17))),
        }, BaseUrl);

        await _email.DidNotReceiveWithAnyArgs().SendAdjustmentRequestEmailAsync(
            default!, default!, default!, default, default!, default!, default!);
        Assert.Equal(1, await NewContext().TimeAdjustmentRequests.CountAsync());
    }

    [Fact]
    public async Task Create_StillSucceedsWhenTheEmailFails()
    {
        // Losing the notification must not cost the employee their request.
        var user = await ArrangeUserAsync();
        _email.SendAdjustmentRequestEmailAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<DateOnly>(),
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>())
            .Throws(new InvalidOperationException("SMTP down"));

        await NewService().CreateRequestAsync(user.Id, new CreateAdjustmentRequestDto
        {
            Date = Date, Reason = "r", DesiredDaySnapshot = Snapshot(Session(At(9), At(17))),
        }, BaseUrl);

        Assert.Equal(1, await NewContext().TimeAdjustmentRequests.CountAsync());
    }

    [Fact]
    public async Task Create_NotifiesAdminsInApp()
    {
        var user = await ArrangeUserAsync();

        await NewService().CreateRequestAsync(user.Id, new CreateAdjustmentRequestDto
        {
            Date = Date, Reason = "r", DesiredDaySnapshot = Snapshot(Session(At(9), At(17))),
        }, BaseUrl);

        await _notifications.Received(1).NotifyAdminsAsync(
            Arg.Any<string>(), NotificationType.AdjustmentRequest, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Create_RefusesAFutureDate()
    {
        var user = await ArrangeUserAsync();
        var tomorrow = TimeCalculationHelper.BusinessDate(DateTimeOffset.UtcNow).AddDays(1);

        var ex = await Assert.ThrowsAsync<ValidationException>(() =>
            NewService().CreateRequestAsync(user.Id, new CreateAdjustmentRequestDto
            {
                Date = tomorrow,
                Reason = "r",
                DesiredDaySnapshot = Snapshot(Session(At(9), At(17))),
            }, BaseUrl));

        Assert.Contains("future date", ex.Message);
    }

    [Fact]
    public async Task Create_RefusesAMonthThatHasBeenSettled()
    {
        // Reopening a settled month would silently change a balance that has already been paid.
        var user = await ArrangeUserAsync();
        Db.AddSettlement(user.Id, Date.Year, Date.Month, SettlementStatus.Settled);
        await Db.SaveChangesAsync();

        var ex = await Assert.ThrowsAsync<ValidationException>(() =>
            NewService().CreateRequestAsync(user.Id, new CreateAdjustmentRequestDto
            {
                Date = Date, Reason = "r", DesiredDaySnapshot = Snapshot(Session(At(9), At(17))),
            }, BaseUrl));

        Assert.Contains("already been settled", ex.Message);
    }

    [Fact]
    public async Task Create_RefusesASecondPendingRequestForTheSameDay()
    {
        var user = await ArrangeUserAsync();
        await ArrangePendingRequestAsync(user.Id, Snapshot(Session(At(9), At(17))));

        var ex = await Assert.ThrowsAsync<ValidationException>(() =>
            NewService().CreateRequestAsync(user.Id, new CreateAdjustmentRequestDto
            {
                Date = Date, Reason = "r", DesiredDaySnapshot = Snapshot(Session(At(9), At(17))),
            }, BaseUrl));

        Assert.Contains("pending adjustment request already exists", ex.Message);
    }

    // ── Snapshot validation ───────────────────────────────────────────────────

    private async Task AssertSnapshotRejectedAsync(DesiredDaySnapshotDto snapshot, string expectedFragment)
    {
        var user = await ArrangeUserAsync();

        var ex = await Assert.ThrowsAsync<ValidationException>(() =>
            NewService().CreateRequestAsync(user.Id, new CreateAdjustmentRequestDto
            {
                Date = Date, Reason = "r", DesiredDaySnapshot = snapshot,
            }, BaseUrl));

        Assert.Contains(expectedFragment, ex.Message);
    }

    [Fact]
    public Task Snapshot_MustContainASession()
        => AssertSnapshotRejectedAsync(Snapshot(), "at least one session");

    [Fact]
    public Task Snapshot_RejectsASessionThatEndsBeforeItStarts()
        => AssertSnapshotRejectedAsync(Snapshot(Session(At(17), At(9))), "ClockIn must be before ClockOut");

    [Fact]
    public Task Snapshot_RejectsAZeroLengthSession()
        => AssertSnapshotRejectedAsync(Snapshot(Session(At(9), At(9))), "ClockIn must be before ClockOut");

    [Fact]
    public Task Snapshot_RejectsOverlappingSessions()
        => AssertSnapshotRejectedAsync(
            Snapshot(Session(At(9), At(13)), Session(At(12), At(17))), "overlap");

    [Fact]
    public Task Snapshot_AcceptsBackToBackSessions()
        => AssertSnapshotAcceptedAsync(Snapshot(Session(At(9), At(13)), Session(At(13), At(17))));

    [Fact]
    public Task Snapshot_RejectsABreakStartingBeforeTheSession()
        => AssertSnapshotRejectedAsync(
            Snapshot(Session(At(9), At(17), null, Break(At(8), At(9, 30)))),
            "starts before session ClockIn");

    [Fact]
    public Task Snapshot_RejectsABreakEndingAfterTheSession()
        => AssertSnapshotRejectedAsync(
            Snapshot(Session(At(9), At(17), null, Break(At(16, 30), At(18)))),
            "ends after session ClockOut");

    [Fact]
    public Task Snapshot_RejectsOverlappingBreaks()
        => AssertSnapshotRejectedAsync(
            Snapshot(Session(At(9), At(17), null, Break(At(12), At(13)), Break(At(12, 30), At(14)))),
            "overlap");

    [Fact]
    public Task Snapshot_RejectsABreakThatEndsBeforeItStarts()
        => AssertSnapshotRejectedAsync(
            Snapshot(Session(At(9), At(17), null, Break(At(13), At(12)))),
            "BreakStart must be before BreakEnd");

    [Fact]
    public async Task Snapshot_RejectsTimesInTheFuture()
    {
        var user = await ArrangeUserAsync();
        // Started two hours ago, so its date is never still to come, also around midnight.
        var start = DateTimeOffset.UtcNow.AddHours(-2);

        var ex = await Assert.ThrowsAsync<ValidationException>(() =>
            NewService().CreateRequestAsync(user.Id, new CreateAdjustmentRequestDto
            {
                Date = DateOnly.FromDateTime(start.UtcDateTime),
                Reason = "r",
                DesiredDaySnapshot = Snapshot(Session(start, start.AddHours(4))),
            }, BaseUrl));

        Assert.Contains("cannot be in the future", ex.Message);
    }

    private async Task AssertSnapshotAcceptedAsync(DesiredDaySnapshotDto snapshot)
    {
        var user = await ArrangeUserAsync();

        await NewService().CreateRequestAsync(user.Id, new CreateAdjustmentRequestDto
        {
            Date = Date, Reason = "r", DesiredDaySnapshot = snapshot,
        }, BaseUrl);

        Assert.Equal(1, await NewContext().TimeAdjustmentRequests.CountAsync());
    }

    // ── Approval by emailed token ─────────────────────────────────────────────

    private async Task<string> CreateAndCaptureTokenAsync(User user, DesiredDaySnapshotDto snapshot)
    {
        await NewService().CreateRequestAsync(user.Id, new CreateAdjustmentRequestDto
        {
            Date = Date, Reason = "Forgot to clock out", DesiredDaySnapshot = snapshot,
        }, BaseUrl);

        var call = _email.ReceivedCalls()
            .Last(c => c.GetMethodInfo().Name == nameof(IEmailService.SendAdjustmentRequestEmailAsync));
        var link = new Uri((string)call.GetArguments()[6]!);
        Assert.Equal("/approve-adjustment", link.AbsolutePath);
        Assert.StartsWith("#token=", link.Fragment);
        return Uri.UnescapeDataString(link.Fragment["#token=".Length..]);
    }

    private async Task<string> ArrangePendingRequestAsync(User user, string snapshotJson, DateTimeOffset expiresAt)
    {
        var rawToken = Guid.NewGuid().ToString();
        Db.TimeAdjustmentRequests.Add(new TimeAdjustmentRequest
        {
            UserId = user.Id,
            Date = Date,
            DesiredDaySnapshot = snapshotJson,
            Reason = "r",
            Status = AdjustmentRequestStatus.Pending,
            ApprovalTokenHash = HashToken(rawToken),
            ExpiresAt = expiresAt,
            RequestedAt = DateTimeOffset.UtcNow.AddDays(-31),
        });
        await Db.SaveChangesAsync();
        return rawToken;
    }

    [Fact]
    public async Task Create_EmailsALinkThatKeepsTheTokenOutOfTheRequestedUrl()
    {
        var user = await ArrangeUserAsync();
        var token = await CreateAndCaptureTokenAsync(user, Snapshot(Session(At(9), At(17))));

        var link = (string)_email.ReceivedCalls()
            .Last(c => c.GetMethodInfo().Name == nameof(IEmailService.SendAdjustmentRequestEmailAsync))
            .GetArguments()[6]!;

        Assert.StartsWith(BaseUrl, link);
        // Everything before the '#' is what a server or mail scanner requests.
        Assert.DoesNotContain(token, link[..link.IndexOf('#')]);
    }

    [Fact]
    public void ReviewLink_EscapesTheTokenSoAnOldLinkCannotAddToTheUrl()
        => Assert.Equal("https://logr.example.test/approve-adjustment#token=a%26b%23c%2F..",
            TimeAdjustmentRequestService.BuildReviewLink("https://logr.example.test/", "a&b#c/.."));

    [Fact]
    public async Task Preview_ByToken_ShowsTheRequestAndChangesNothing()
    {
        var user = await ArrangeUserAsync();
        var token = await CreateAndCaptureTokenAsync(
            user, Snapshot(Session(At(9), At(17), null, Break(At(12), At(12, 30)))));

        // Opened more than once: a mail scanner first, then the admin.
        await NewService().GetApprovalPreviewAsync(token);
        var preview = await NewService().GetApprovalPreviewAsync(token);

        Assert.Equal(user.FullName, preview.EmployeeName);
        Assert.Equal(Date, preview.Date);
        Assert.Equal("Forgot to clock out", preview.Reason);
        var session = Assert.Single(preview.DesiredDaySnapshot.Sessions);
        Assert.Equal(At(9), session.ClockIn);
        Assert.Equal(At(12, 30), Assert.Single(session.Breaks).BreakEnd);

        var saved = await NewContext().TimeAdjustmentRequests.SingleAsync();
        Assert.Equal(AdjustmentRequestStatus.Pending, saved.Status);
        Assert.False(saved.TokenUsed);
        Assert.Empty(await NewContext().WorkSessions.ToListAsync());
    }

    [Fact]
    public async Task Approve_ByToken_AppliesTheSnapshotAndConsumesTheToken()
    {
        var user = await ArrangeUserAsync();
        var token = await CreateAndCaptureTokenAsync(user, Snapshot(Session(At(9), At(17))));

        await NewService().ApproveByTokenAsync(token);

        var saved = await NewContext().TimeAdjustmentRequests.SingleAsync();
        Assert.Equal(AdjustmentRequestStatus.Approved, saved.Status);
        Assert.True(saved.TokenUsed);
        Assert.NotNull(saved.ReviewedAt);

        var session = await NewContext().WorkSessions.SingleAsync();
        Assert.Equal(At(9), session.ClockIn);
        Assert.Equal(At(17), session.ClockOut);
        Assert.Equal(WorkSessionStatus.Closed, session.Status);

        await _notifications.Received(1).NotifyUserAsync(
            user.Id, Arg.Any<string>(), NotificationType.AdjustmentApproved, Arg.Any<CancellationToken>());
        await _email.Received(1).SendAdjustmentOutcomeEmailAsync(user.Email!, user.FullName, Date, true);
    }

    [Fact]
    public async Task Approve_ByToken_CannotBeReplayed()
    {
        var user = await ArrangeUserAsync();
        var token = await CreateAndCaptureTokenAsync(user, Snapshot(Session(At(9), At(17))));
        await NewService().ApproveByTokenAsync(token);

        var ex = await Assert.ThrowsAsync<ValidationException>(() => NewService().ApproveByTokenAsync(token));

        Assert.Equal("This request has already been approved.", ex.Message);
        await Assert.ThrowsAsync<ValidationException>(() => NewService().GetApprovalPreviewAsync(token));
        Assert.Equal(1, await NewContext().WorkSessions.CountAsync()); // not applied twice
    }

    [Fact]
    public async Task Approve_AtTheSameMomentByTokenAndByAdmin_AppliesTheDayOnce()
    {
        var user = await ArrangeUserAsync();
        var admin = Db.AddUser(role: UserRole.Admin);
        await Db.SaveChangesAsync();
        var token = await CreateAndCaptureTokenAsync(user, Snapshot(Session(At(9), At(17))));
        var id = (await NewContext().TimeAdjustmentRequests.SingleAsync()).Id;

        // Another review holds the request's row, so both approvals below have read it as pending
        // and are waiting on the claim when it lets go.
        var holder = NewContext();
        await using var transaction = await holder.Database.BeginTransactionAsync();
        await holder.Database.ExecuteSqlAsync($"SELECT 1 FROM \"TimeAdjustmentRequests\" WHERE \"Id\" = {id} FOR UPDATE");

        var approvals = new[]
        {
            Record.ExceptionAsync(() => NewService().ApproveByTokenAsync(token)),
            Record.ExceptionAsync(() => NewService().ApproveByIdAsync(id, admin.Id)),
        };
        await WaitForBlockedQueriesAsync(2);
        await transaction.RollbackAsync();
        var outcomes = await Task.WhenAll(approvals);

        Assert.IsType<ValidationException>(Assert.Single(outcomes, e => e != null));
        Assert.Equal(1, await NewContext().WorkSessions.CountAsync());
    }

    /// <summary>Waits until that many queries on this test's database are waiting for a row lock.</summary>
    private async Task WaitForBlockedQueriesAsync(int count)
    {
        var context = NewContext();
        for (var attempt = 0; attempt < 100; attempt++)
        {
            var waiting = await context.Database.SqlQuery<int>(
                $"""SELECT count(*)::int AS "Value" FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'""")
                .SingleAsync();
            if (waiting >= count) return;
            await Task.Delay(50);
        }
        Assert.Fail($"Expected {count} queries to be waiting for the row lock.");
    }

    [Fact]
    public async Task Approve_RejectsAnUnknownToken()
    {
        var ex = await Assert.ThrowsAsync<ValidationException>(
            () => NewService().ApproveByTokenAsync("not-a-real-token"));

        Assert.Equal("Invalid or unknown approval link.", ex.Message);
    }

    [Fact]
    public async Task ApproveAndPreview_RefuseAnExpiredToken()
    {
        var user = await ArrangeUserAsync();
        var token = await ArrangePendingRequestAsync(
            user, ToJson(Snapshot(Session(At(9), At(17)))), DateTimeOffset.UtcNow.AddDays(-1));

        var approve = await Assert.ThrowsAsync<ValidationException>(() => NewService().ApproveByTokenAsync(token));
        var preview = await Assert.ThrowsAsync<ValidationException>(() => NewService().GetApprovalPreviewAsync(token));

        Assert.Equal("This approval link has expired.", approve.Message);
        Assert.Equal("This approval link has expired.", preview.Message);
        Assert.Empty(await NewContext().WorkSessions.ToListAsync());
    }

    [Fact]
    public async Task Approve_ByToken_AutoRejectsWhenTheMonthWasSettledInTheMeantime()
    {
        var user = await ArrangeUserAsync();
        var token = await CreateAndCaptureTokenAsync(user, Snapshot(Session(At(9), At(17))));
        Db.AddSettlement(user.Id, Date.Year, Date.Month, SettlementStatus.Settled);
        await Db.SaveChangesAsync();

        var ex = await Assert.ThrowsAsync<ValidationException>(() => NewService().ApproveByTokenAsync(token));

        Assert.Contains("automatically rejected", ex.Message);
        var saved = await NewContext().TimeAdjustmentRequests.SingleAsync();
        Assert.Equal(AdjustmentRequestStatus.Rejected, saved.Status);
        Assert.True(saved.TokenUsed);
        Assert.Empty(await NewContext().WorkSessions.ToListAsync());
        await _notifications.Received(1).NotifyUserAsync(
            user.Id, Arg.Is<string>(m => m.Contains("rejected")), NotificationType.AdjustmentRejected, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Approve_ByToken_RefusesAnUnreadableSnapshot()
    {
        var user = await ArrangeUserAsync();
        var token = await ArrangePendingRequestAsync(user, "{ this is not json", DateTimeOffset.UtcNow.AddDays(30));

        var ex = await Assert.ThrowsAsync<ValidationException>(() => NewService().ApproveByTokenAsync(token));

        Assert.Contains("invalid snapshot", ex.Message);
    }

    [Fact]
    public async Task Approve_WhenASessionInTheRequestIsGone_SaysSoAndLeavesItPending()
    {
        var user = await ArrangeUserAsync();
        var session = Db.AddClosedSession(user.Id, Date, TimeSpan.FromHours(9), TimeSpan.FromHours(16));
        await Db.SaveChangesAsync();
        var token = await CreateAndCaptureTokenAsync(user, Snapshot(Session(At(9), At(17), session.Id)));
        await NewContext().WorkSessions.ExecuteDeleteAsync();

        var ex = await Assert.ThrowsAsync<ValidationException>(() => NewService().ApproveByTokenAsync(token));

        Assert.Contains("changed after the request was sent", ex.Message);
        var saved = await NewContext().TimeAdjustmentRequests.SingleAsync();
        Assert.Equal(AdjustmentRequestStatus.Pending, saved.Status);
        Assert.False(saved.TokenUsed);
    }

    [Fact]
    public async Task Approve_ByToken_AutoRejectsASnapshotThatIsNoLongerValid()
    {
        var user = await ArrangeUserAsync();
        // Stored before the rule existed: a session of three days that reads as "09:00 – 17:00".
        var token = await ArrangePendingRequestAsync(
            user, ToJson(Snapshot(Session(At(9).AddDays(-2), At(17)))), DateTimeOffset.UtcNow.AddDays(30));

        var ex = await Assert.ThrowsAsync<ValidationException>(() => NewService().ApproveByTokenAsync(token));

        Assert.Contains("automatically rejected", ex.Message);
        Assert.Equal(AdjustmentRequestStatus.Rejected, (await NewContext().TimeAdjustmentRequests.SingleAsync()).Status);
        Assert.Empty(await NewContext().WorkSessions.ToListAsync());
    }

    [Fact]
    public async Task Preview_RefusesASettledMonthWithoutTouchingTheRequest()
    {
        var user = await ArrangeUserAsync();
        var token = await CreateAndCaptureTokenAsync(user, Snapshot(Session(At(9), At(17))));
        Db.AddSettlement(user.Id, Date.Year, Date.Month, SettlementStatus.Settled);
        await Db.SaveChangesAsync();

        await Assert.ThrowsAsync<ValidationException>(() => NewService().GetApprovalPreviewAsync(token));

        Assert.Equal(AdjustmentRequestStatus.Pending, (await NewContext().TimeAdjustmentRequests.SingleAsync()).Status);
    }

    [Fact]
    public async Task Preview_ShowsTheDayAsItIsLoggedNow()
    {
        var user = await ArrangeUserAsync();
        Db.AddClosedSession(user.Id, Date, TimeSpan.FromHours(9), TimeSpan.FromHours(16),
            (TimeSpan.FromHours(12), TimeSpan.FromHours(12.5)));
        Db.AddClosedSession(user.Id, Date.AddDays(1), TimeSpan.FromHours(8), TimeSpan.FromHours(9));
        await Db.SaveChangesAsync();
        var token = await CreateAndCaptureTokenAsync(user, Snapshot(Session(At(9), At(17))));

        var logged = Assert.Single((await NewService().GetApprovalPreviewAsync(token)).LoggedSessions);

        Assert.Equal(At(16), logged.ClockOut);
        Assert.Equal(At(12, 30), Assert.Single(logged.Breaks).BreakEnd);
    }

    // ── Hours logged after the request was sent ───────────────────────────────

    /// <summary>A session as the clock leaves it, with its server stamps at the given moments.</summary>
    private void AddSession(User user, DateTimeOffset clockIn, DateTimeOffset? clockOut,
        DateTimeOffset clockedInAt, DateTimeOffset? clockedOutAt, WorkSessionStatus status = WorkSessionStatus.Closed)
        => Db.WorkSessions.Add(new WorkSession
        {
            UserId = user.Id, Date = Date, Status = status,
            ClockIn = clockIn, ClockInServerStamp = clockedInAt,
            ClockOut = clockOut, ClockOutServerStamp = clockedOutAt,
        });

    [Theory]
    [InlineData(true)]  // still running
    [InlineData(false)] // clocked out since
    public async Task Approve_RefusesToDeleteHoursLoggedAfterTheRequest(bool stillOpen)
    {
        var user = await ArrangeUserAsync();
        var admin = Db.AddUser(role: UserRole.Admin);
        var request = await ArrangePendingRequestAsync(user.Id, Snapshot(Session(At(8), At(12))));
        AddSession(user, At(13), stillOpen ? null : At(17),
            clockedInAt: request.RequestedAt.AddMinutes(-30), // was running already: the form leaves it out
            clockedOutAt: stillOpen ? null : request.RequestedAt.AddHours(3),
            stillOpen ? WorkSessionStatus.Open : WorkSessionStatus.Closed);
        await Db.SaveChangesAsync();

        var ex = await Assert.ThrowsAsync<ValidationException>(() => NewService().ApproveByIdAsync(request.Id, admin.Id));

        Assert.Contains("would delete them", ex.Message);
        Assert.Equal(At(13), (await NewContext().WorkSessions.SingleAsync()).ClockIn);
        Assert.Equal(AdjustmentRequestStatus.Pending, (await NewContext().TimeAdjustmentRequests.SingleAsync()).Status);
    }

    [Theory]
    [InlineData(false)] // corrected before the request was sent: the request knows about it
    [InlineData(true)] // corrected afterwards: approving would delete hours the request never saw
    public async Task Approve_OnlyDeletesACorrectedForgottenClockOutTheRequestKnewAbout(bool correctedAfterRequest)
    {
        var user = await ArrangeUserAsync();
        var admin = Db.AddUser(role: UserRole.Admin);
        var forgotten = Db.AddOpenSession(user.Id, Date, TimeSpan.FromHours(9));
        forgotten.Status = WorkSessionStatus.Invalidated;
        await Db.SaveChangesAsync();
        Task CorrectAsync() => NewService().EditDayAsAdminAsync(new AdminEditDayDto
        {
            UserId = user.Id, Date = Date, DesiredDaySnapshot = Snapshot(Session(At(9), At(11), forgotten.Id)),
        }, admin.Id);

        if (!correctedAfterRequest) await CorrectAsync();
        var request = await ArrangePendingRequestAsync(user.Id, Snapshot(Session(At(13), At(17))));
        if (correctedAfterRequest) await CorrectAsync();
        var refusal = await Record.ExceptionAsync(() => NewService().ApproveByIdAsync(request.Id, admin.Id));

        Assert.Equal(correctedAfterRequest, refusal is ValidationException);
        Assert.Equal(At(correctedAfterRequest ? 9 : 13), (await NewContext().WorkSessions.SingleAsync()).ClockIn);
    }

    [Theory]
    [InlineData(WorkSessionStatus.Open)]
    [InlineData(WorkSessionStatus.Invalidated)]
    public async Task Approve_StillReplacesTheSessionWithAForgottenClockOut(WorkSessionStatus status)
    {
        var user = await ArrangeUserAsync();
        var admin = Db.AddUser(role: UserRole.Admin);
        var request = await ArrangePendingRequestAsync(user.Id, Snapshot(Session(At(9), At(17))));
        AddSession(user, At(9, 5), null, request.RequestedAt.AddHours(-9), null, status);
        await Db.SaveChangesAsync();

        await NewService().ApproveByIdAsync(request.Id, admin.Id);

        var session = await NewContext().WorkSessions.SingleAsync();
        Assert.Equal((At(9), At(17), WorkSessionStatus.Closed), (session.ClockIn, session.ClockOut!.Value, session.Status));
    }

    [Fact]
    public async Task Approve_DeletesASessionTheEmployeeLeftOutOnPurpose()
    {
        var user = await ArrangeUserAsync();
        var admin = Db.AddUser(role: UserRole.Admin);
        var request = await ArrangePendingRequestAsync(user.Id, Snapshot(Session(At(8), At(12))));
        AddSession(user, At(13), At(17), request.RequestedAt.AddHours(-6), request.RequestedAt.AddHours(-2));
        await Db.SaveChangesAsync();

        await NewService().ApproveByIdAsync(request.Id, admin.Id);

        Assert.Equal(At(8), (await NewContext().WorkSessions.SingleAsync()).ClockIn);
    }

    // ── Snapshots that would read differently than they count ─────────────────

    private async Task AssertCreateRefusedAsync(DesiredDaySnapshotDto snapshot, string message)
    {
        var user = await ArrangeUserAsync();
        var ex = await Assert.ThrowsAsync<ValidationException>(() => NewService().CreateRequestAsync(user.Id,
            new CreateAdjustmentRequestDto { Date = Date, Reason = "r", DesiredDaySnapshot = snapshot }, BaseUrl));
        Assert.Contains(message, ex.Message);
    }

    [Fact]
    public Task Create_RefusesASessionFromAnotherDay()
        => AssertCreateRefusedAsync(Snapshot(Session(At(9).AddDays(-2), At(17))), "must start on 2026-03-02");

    [Fact]
    public Task Create_RefusesASessionLongerThanADay()
        => AssertCreateRefusedAsync(Snapshot(Session(At(9), At(17).AddDays(2))), "longer than 24 hours");

    [Fact]
    public Task Create_RefusesTheSameBreakTwice()
        => AssertCreateRefusedAsync(Snapshot(Session(At(9), At(17), null,
            Break(At(12), At(13), id: 7), Break(At(14), At(14, 1), id: 7))), "listed twice");

    [Fact]
    public Task Create_AcceptsANightShiftThatStartsJustAfterLocalMidnight()
        // 00:30 in Brussels is still the previous day in UTC, which is how sessions are dated.
        => AssertSnapshotAcceptedAsync(Snapshot(Session(
            new DateTimeOffset(2026, 3, 3, 0, 30, 0, TimeSpan.FromHours(1)),
            new DateTimeOffset(2026, 3, 3, 6, 0, 0, TimeSpan.FromHours(1)))));

    // ── Approval and rejection by an admin ────────────────────────────────────

    [Fact]
    public async Task ApproveById_RecordsTheReviewingAdminAndNotifies()
    {
        var user = await ArrangeUserAsync();
        var admin = Db.AddUser("Adam Admin", UserRole.Admin);
        await Db.SaveChangesAsync();
        var request = await ArrangePendingRequestAsync(user.Id, Snapshot(Session(At(9), At(17))));

        await NewService().ApproveByIdAsync(request.Id, admin.Id);

        var saved = await NewContext().TimeAdjustmentRequests.SingleAsync();
        Assert.Equal(AdjustmentRequestStatus.Approved, saved.Status);
        Assert.Equal(admin.Id, saved.ReviewedByUserId);
        await _notifications.Received(1).NotifyUserAsync(
            user.Id, Arg.Any<string>(), NotificationType.AdjustmentApproved, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ApproveById_RejectsAnUnknownRequest()
    {
        var admin = Db.AddUser("Adam Admin", UserRole.Admin);
        await Db.SaveChangesAsync();

        await Assert.ThrowsAsync<ResourceNotFoundException>(() => NewService().ApproveByIdAsync(999, admin.Id));
    }

    [Fact]
    public async Task ApproveById_RefusesARequestThatIsNoLongerPending()
    {
        var user = await ArrangeUserAsync();
        var admin = Db.AddUser("Adam Admin", UserRole.Admin);
        await Db.SaveChangesAsync();
        var request = await ArrangePendingRequestAsync(user.Id, Snapshot(Session(At(9), At(17))));
        await NewService().ApproveByIdAsync(request.Id, admin.Id);

        await Assert.ThrowsAsync<ValidationException>(() => NewService().ApproveByIdAsync(request.Id, admin.Id));
    }

    [Fact]
    public async Task Reject_MarksTheRequestAndNotifiesTheEmployee()
    {
        var user = await ArrangeUserAsync();
        var admin = Db.AddUser("Adam Admin", UserRole.Admin);
        await Db.SaveChangesAsync();
        var request = await ArrangePendingRequestAsync(user.Id, Snapshot(Session(At(9), At(17))));

        await NewService().RejectAsync(request.Id, admin.Id);

        var saved = await NewContext().TimeAdjustmentRequests.SingleAsync();
        Assert.Equal(AdjustmentRequestStatus.Rejected, saved.Status);
        Assert.True(saved.TokenUsed); // the emailed link is dead once rejected
        Assert.Equal(admin.Id, saved.ReviewedByUserId);
        await _notifications.Received(1).NotifyUserAsync(
            user.Id, Arg.Any<string>(), NotificationType.AdjustmentRejected, Arg.Any<CancellationToken>());
        Assert.Empty(await NewContext().WorkSessions.ToListAsync());
    }

    // ── Reconciling the day ───────────────────────────────────────────────────

    [Fact]
    public async Task Approve_UpdatesAnExistingSessionWithoutTouchingItsServerStamps()
    {
        var user = await ArrangeUserAsync();
        var admin = Db.AddUser("Adam Admin", UserRole.Admin);
        await Db.SaveChangesAsync();
        var existing = Db.AddClosedSession(user.Id, Date, TimeSpan.FromHours(9), TimeSpan.FromHours(16));
        await Db.SaveChangesAsync();
        var originalStamp = existing.ClockInServerStamp;

        var request = await ArrangePendingRequestAsync(
            user.Id, Snapshot(Session(At(9), At(17), existing.Id)));
        await NewService().ApproveByIdAsync(request.Id, admin.Id);

        var saved = await NewContext().WorkSessions.SingleAsync();
        Assert.Equal(At(17), saved.ClockOut);
        // The audit trail of when the server actually saw the clock-in is immutable.
        Assert.Equal(originalStamp, saved.ClockInServerStamp);
    }

    [Fact]
    public async Task Approve_DeletesSessionsTheSnapshotOmits()
    {
        // A leftover session would keep blocking settlement for that month.
        var user = await ArrangeUserAsync();
        var admin = Db.AddUser("Adam Admin", UserRole.Admin);
        await Db.SaveChangesAsync();
        var keep = Db.AddClosedSession(user.Id, Date, TimeSpan.FromHours(9), TimeSpan.FromHours(12));
        Db.AddClosedSession(user.Id, Date, TimeSpan.FromHours(13), TimeSpan.FromHours(17));
        await Db.SaveChangesAsync();

        var request = await ArrangePendingRequestAsync(user.Id, Snapshot(Session(At(9), At(12), keep.Id)));
        await NewService().ApproveByIdAsync(request.Id, admin.Id);

        var remaining = Assert.Single(await NewContext().WorkSessions.ToListAsync());
        Assert.Equal(keep.Id, remaining.Id);
    }

    [Fact]
    public async Task Approve_CascadesTheDeleteToTheOrphanedBreaks()
    {
        var user = await ArrangeUserAsync();
        var admin = Db.AddUser("Adam Admin", UserRole.Admin);
        await Db.SaveChangesAsync();
        Db.AddClosedSession(user.Id, Date, TimeSpan.FromHours(9), TimeSpan.FromHours(17),
            aBreak: (new TimeSpan(12, 0, 0), new TimeSpan(12, 30, 0)));
        await Db.SaveChangesAsync();

        var request = await ArrangePendingRequestAsync(user.Id, Snapshot(Session(At(10), At(16))));
        await NewService().ApproveByIdAsync(request.Id, admin.Id);

        Assert.Empty(await NewContext().BreakRecords.ToListAsync());
        Assert.Single(await NewContext().WorkSessions.ToListAsync());
    }

    [Fact]
    public async Task Approve_AddsSessionsAndBreaksTheSnapshotIntroduces()
    {
        var user = await ArrangeUserAsync();
        var admin = Db.AddUser("Adam Admin", UserRole.Admin);
        await Db.SaveChangesAsync();

        var request = await ArrangePendingRequestAsync(user.Id, Snapshot(
            Session(At(9), At(12)),
            Session(At(13), At(17), null, Break(At(15), At(15, 15)))));
        await NewService().ApproveByIdAsync(request.Id, admin.Id);

        var context = NewContext();
        Assert.Equal(2, await context.WorkSessions.CountAsync());
        var record = Assert.Single(await context.BreakRecords.ToListAsync());
        Assert.Equal(At(15), record.BreakStart);
        Assert.Equal(At(15, 15), record.BreakEnd);
    }

    [Fact]
    public async Task Approve_LeavesOtherDaysUntouched()
    {
        var user = await ArrangeUserAsync();
        var admin = Db.AddUser("Adam Admin", UserRole.Admin);
        await Db.SaveChangesAsync();
        Db.AddClosedSession(user.Id, Date.AddDays(1), TimeSpan.FromHours(9), TimeSpan.FromHours(17));
        await Db.SaveChangesAsync();

        var request = await ArrangePendingRequestAsync(user.Id, Snapshot(Session(At(9), At(12))));
        await NewService().ApproveByIdAsync(request.Id, admin.Id);

        var sessions = await NewContext().WorkSessions.ToListAsync();
        Assert.Equal(2, sessions.Count);
        Assert.Contains(sessions, s => s.Date == Date.AddDays(1));
    }

    // ── Listing ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task GetUserRequests_ReturnsOnlyTheCallersOwn()
    {
        var user = await ArrangeUserAsync();
        var colleague = Db.AddUser("Colin Colleague");
        await Db.SaveChangesAsync();
        await ArrangePendingRequestAsync(user.Id, Snapshot(Session(At(9), At(17))));
        await ArrangePendingRequestAsync(colleague.Id, Snapshot(Session(At(9), At(17))));

        var mine = await NewService().GetUserRequestsAsync(user.Id);

        Assert.Equal(user.Id, Assert.Single(mine).UserId);
    }

    [Fact]
    public async Task GetAllRequests_IncludesEveryEmployeeNewestFirst()
    {
        var user = await ArrangeUserAsync();
        var colleague = Db.AddUser("Colin Colleague");
        await Db.SaveChangesAsync();
        await ArrangePendingRequestAsync(user.Id, Snapshot(Session(At(9), At(17))), Date);
        await Task.Delay(10);
        await ArrangePendingRequestAsync(colleague.Id, Snapshot(Session(At(9), At(17))), Date.AddDays(1));

        var all = (await NewService().GetAllRequestsAsync()).ToList();

        Assert.Equal(2, all.Count);
        Assert.True(all[0].RequestedAt >= all[1].RequestedAt);
        Assert.All(all, r => Assert.NotEmpty(r.EmployeeName));
    }

    // ── Admin direct edit ─────────────────────────────────────────────────────
    // Admins can rewrite a day themselves instead of waiting for an employee's request. It must
    // reuse the same snapshot rules, keep a history, and stay out of the employee's way.

    private static AdminEditDayDto AdminEdit(string userId, DesiredDaySnapshotDto snapshot, string? reason = null)
        => new() { UserId = userId, Date = Date, DesiredDaySnapshot = snapshot, Reason = reason };

    private async Task<(User Employee, User Admin)> ArrangeEmployeeAndAdminAsync()
    {
        var employee = await ArrangeUserAsync();
        var admin = Db.AddUser("Ada Admin", UserRole.Admin);
        await Db.SaveChangesAsync();
        return (employee, admin);
    }

    private async Task<List<WorkSession>> SessionsOnDateAsync(string userId) =>
        await NewContext().WorkSessions.Include(s => s.Breaks)
            .Where(s => s.UserId == userId && s.Date == Date).OrderBy(s => s.ClockIn).ToListAsync();

    [Fact]
    public async Task AdminEdit_UpdatesExistingSessionsAndBreaksInPlace()
    {
        var (employee, admin) = await ArrangeEmployeeAndAdminAsync();
        var existing = Db.AddClosedSession(employee.Id, Date, TimeSpan.FromHours(9), TimeSpan.FromHours(17),
            aBreak: (TimeSpan.FromHours(12), new TimeSpan(12, 30, 0)));
        await Db.SaveChangesAsync();
        var breakId = existing.Breaks.Single().Id;

        await NewService().EditDayAsAdminAsync(AdminEdit(employee.Id,
            Snapshot(Session(At(8, 30), At(17, 15), existing.Id, Break(At(12), At(12, 45), breakId)))), admin.Id);

        var session = Assert.Single(await SessionsOnDateAsync(employee.Id));
        Assert.Equal(existing.Id, session.Id);
        Assert.Equal(At(8, 30), session.ClockIn);
        Assert.Equal(At(17, 15), session.ClockOut);
        Assert.Equal(At(12, 45), Assert.Single(session.Breaks).BreakEnd);
    }

    [Fact]
    public async Task AdminEdit_CanAddHoursForADayWithoutSessions()
    {
        var (employee, admin) = await ArrangeEmployeeAndAdminAsync();

        await NewService().EditDayAsAdminAsync(AdminEdit(employee.Id, Snapshot(Session(At(9), At(17)))), admin.Id);

        var session = Assert.Single(await SessionsOnDateAsync(employee.Id));
        Assert.Equal(WorkSessionStatus.Closed, session.Status);
        Assert.Equal(Date, session.Date);
    }

    [Fact]
    public async Task AdminEdit_WithNoSessionsRemovesTheDay()
    {
        var (employee, admin) = await ArrangeEmployeeAndAdminAsync();
        Db.AddClosedSession(employee.Id, Date, TimeSpan.FromHours(9), TimeSpan.FromHours(17),
            aBreak: (TimeSpan.FromHours(12), new TimeSpan(12, 30, 0)));
        await Db.SaveChangesAsync();

        await NewService().EditDayAsAdminAsync(AdminEdit(employee.Id, Snapshot()), admin.Id);

        Assert.Empty(await SessionsOnDateAsync(employee.Id));
        Assert.Empty(await NewContext().BreakRecords.ToListAsync());
    }

    [Fact]
    public async Task AdminEdit_ResolvesAnAutoClosedSession()
    {
        // The common case: the employee forgot to clock out and the session was invalidated.
        var (employee, admin) = await ArrangeEmployeeAndAdminAsync();
        var invalidated = Db.AddOpenSession(employee.Id, Date, TimeSpan.FromHours(9));
        invalidated.Status = WorkSessionStatus.Invalidated;
        await Db.SaveChangesAsync();

        await NewService().EditDayAsAdminAsync(
            AdminEdit(employee.Id, Snapshot(Session(At(9), At(17, 30), invalidated.Id)), "Forgot to clock out"), admin.Id);

        var session = Assert.Single(await SessionsOnDateAsync(employee.Id));
        Assert.Equal(WorkSessionStatus.Closed, session.Status);
        Assert.Equal(At(17, 30), session.ClockOut);
    }

    [Fact]
    public async Task AdminEdit_RefusesADayTheEmployeeIsClockedInOn()
    {
        var (employee, admin) = await ArrangeEmployeeAndAdminAsync();
        var open = Db.AddOpenSession(employee.Id, Date, TimeSpan.FromHours(9));
        await Db.SaveChangesAsync();

        var ex = await Assert.ThrowsAsync<ValidationException>(() => NewService().EditDayAsAdminAsync(
            AdminEdit(employee.Id, Snapshot(Session(At(9), At(17), open.Id))), admin.Id));

        Assert.Contains("still clocked in", ex.Message);
        Assert.Equal(WorkSessionStatus.Open, Assert.Single(await SessionsOnDateAsync(employee.Id)).Status);
    }

    [Fact]
    public async Task AdminEdit_IsAllowedInASettledMonth()
    {
        // Admins have the final say; the UI warns that the settlement itself won't change.
        var (employee, admin) = await ArrangeEmployeeAndAdminAsync();
        Db.AddSettlement(employee.Id, Date.Year, Date.Month, SettlementStatus.Settled);
        await Db.SaveChangesAsync();

        await NewService().EditDayAsAdminAsync(AdminEdit(employee.Id, Snapshot(Session(At(9), At(17)))), admin.Id);

        Assert.Single(await SessionsOnDateAsync(employee.Id));
    }

    [Fact]
    public async Task AdminEdit_IsKeptInTheHistoryButHiddenFromTheEmployee()
    {
        var (employee, admin) = await ArrangeEmployeeAndAdminAsync();

        await NewService().EditDayAsAdminAsync(
            AdminEdit(employee.Id, Snapshot(Session(At(9), At(17))), "  Forgot to clock in  "), admin.Id);

        var record = Assert.Single(await NewContext().TimeAdjustmentRequests.ToListAsync());
        Assert.True(record.IsAdminEdit);
        Assert.Equal(AdjustmentRequestStatus.Approved, record.Status);
        Assert.Equal(admin.Id, record.ReviewedByUserId);
        Assert.Equal("Forgot to clock in", record.Reason);

        Assert.True(Assert.Single(await NewService().GetAllRequestsAsync()).IsAdminEdit);
        Assert.Empty(await NewService().GetUserRequestsAsync(employee.Id));

        // Silent by design: no notification, no email.
        await _notifications.DidNotReceiveWithAnyArgs().NotifyUserAsync(default!, default!, default, default);
        await _email.DidNotReceiveWithAnyArgs().SendAdjustmentOutcomeEmailAsync(default!, default!, default, default);
    }

    [Fact]
    public async Task AdminEdit_RejectsIdsFromAnotherDayAsAStaleEdit()
    {
        var (employee, admin) = await ArrangeEmployeeAndAdminAsync();
        var otherDay = Db.AddClosedSession(employee.Id, Date.AddDays(1), TimeSpan.FromHours(9), TimeSpan.FromHours(17));
        await Db.SaveChangesAsync();

        var ex = await Assert.ThrowsAsync<ValidationException>(() => NewService().EditDayAsAdminAsync(
            AdminEdit(employee.Id, Snapshot(Session(At(9), At(17), otherDay.Id))), admin.Id));

        Assert.Contains("changed in the meantime", ex.Message);
    }

    [Fact]
    public async Task AdminEdit_StillRejectsNonsense()
    {
        var (employee, admin) = await ArrangeEmployeeAndAdminAsync();

        var ex = await Assert.ThrowsAsync<ValidationException>(() => NewService().EditDayAsAdminAsync(
            AdminEdit(employee.Id, Snapshot(Session(At(9), At(13)), Session(At(12), At(17)))), admin.Id));

        Assert.Contains("overlap", ex.Message);
    }

    [Fact]
    public async Task AdminEdit_OnlyAppliesToEmployees()
    {
        var (_, admin) = await ArrangeEmployeeAndAdminAsync();

        await Assert.ThrowsAsync<ValidationException>(() => NewService().EditDayAsAdminAsync(
            AdminEdit(admin.Id, Snapshot(Session(At(9), At(17)))), admin.Id));
    }

    [Fact]
    public async Task AdminEdit_SetsWorkFromHomeTogetherWithTheHours()
    {
        var (employee, admin) = await ArrangeEmployeeAndAdminAsync();
        var edit = AdminEdit(employee.Id, Snapshot(Session(At(9), At(17))));
        edit.WorkedFromHome = true;

        await NewService().EditDayAsAdminAsync(edit, admin.Id);

        var workDay = await NewContext().WorkDays.SingleAsync(d => d.UserId == employee.Id && d.Date == Date);
        Assert.True(workDay.WorkedFromHome);
    }

    [Fact]
    public async Task AdminEdit_WithoutWorkFromHomeLeavesItAlone()
    {
        var (employee, admin) = await ArrangeEmployeeAndAdminAsync();
        Db.WorkDays.Add(new WorkDay { UserId = employee.Id, Date = Date, WorkedFromHome = true });
        await Db.SaveChangesAsync();

        await NewService().EditDayAsAdminAsync(AdminEdit(employee.Id, Snapshot(Session(At(9), At(17)))), admin.Id);

        Assert.True((await NewContext().WorkDays.SingleAsync(d => d.UserId == employee.Id)).WorkedFromHome);
    }

    [Fact]
    public async Task AdminEdit_PlansWorkFromHomeOnAFutureDayWithoutHistory()
    {
        // Planning ahead only sets the flag the employee's clock-in starts from; there are no
        // hours to change, so nothing goes into the adjustment history.
        var (employee, admin) = await ArrangeEmployeeAndAdminAsync();
        var tomorrow = TimeCalculationHelper.BusinessDate(DateTimeOffset.UtcNow).AddDays(1);

        await NewService().EditDayAsAdminAsync(new AdminEditDayDto
        {
            UserId = employee.Id, Date = tomorrow, DesiredDaySnapshot = Snapshot(), WorkedFromHome = true,
        }, admin.Id);

        var workDay = await NewContext().WorkDays.SingleAsync(d => d.UserId == employee.Id);
        Assert.Equal(tomorrow, workDay.Date);
        Assert.True(workDay.WorkedFromHome);
        Assert.Empty(await NewContext().TimeAdjustmentRequests.ToListAsync());
    }

    [Fact]
    public async Task HoursJustAfterMidnight_AreNotOnAFutureDay()
    {
        // Half past midnight in Brussels, when it is still the day before in UTC.
        var (employee, admin) = await ArrangeEmployeeAndAdminAsync();
        var clock = new FixedTimeProvider(At(0, 30).AddHours(-1));
        var night = Snapshot(Session(At(0, 5).AddHours(-1), At(0, 25).AddHours(-1)));

        await NewService(clock).CreateRequestAsync(employee.Id,
            new CreateAdjustmentRequestDto { Date = Date, Reason = "r", DesiredDaySnapshot = night }, BaseUrl);
        await NewService(clock).EditDayAsAdminAsync(AdminEdit(employee.Id, night), admin.Id);

        Assert.Single(await SessionsOnDateAsync(employee.Id));
    }

    [Fact]
    public async Task AdminEdit_RefusesHoursOnAFutureDay()
    {
        var (employee, admin) = await ArrangeEmployeeAndAdminAsync();
        var tomorrow = TimeCalculationHelper.BusinessDate(DateTimeOffset.UtcNow).AddDays(1);

        var ex = await Assert.ThrowsAsync<ValidationException>(() => NewService().EditDayAsAdminAsync(
            new AdminEditDayDto
            {
                UserId = employee.Id, Date = tomorrow, WorkedFromHome = true,
                DesiredDaySnapshot = Snapshot(Session(At(9), At(17))),
            }, admin.Id));

        Assert.Contains("future date", ex.Message);
        Assert.Empty(await NewContext().WorkDays.ToListAsync());
    }

    [Fact]
    public async Task AdminEdit_SetsOnlyWorkFromHomeOnADayWithoutHours()
    {
        var (employee, admin) = await ArrangeEmployeeAndAdminAsync();
        var edit = AdminEdit(employee.Id, Snapshot());
        edit.WorkedFromHome = true;

        await NewService().EditDayAsAdminAsync(edit, admin.Id);

        Assert.True((await NewContext().WorkDays.SingleAsync(d => d.UserId == employee.Id)).WorkedFromHome);
        Assert.Empty(await NewContext().TimeAdjustmentRequests.ToListAsync());
    }
}
