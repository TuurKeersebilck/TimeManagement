using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using TimeManagementBackend.Data;
using TimeManagementBackend.Exceptions;
using TimeManagementBackend.Helpers;
using TimeManagementBackend.Models;
using TimeManagementBackend.Models.DTOs;

namespace TimeManagementBackend.Services;

public class TimeAdjustmentRequestService(
    AppDbContext db,
    UserManager<User> userManager,
    IEmailService emailService,
    INotificationService notificationService,
    ILogger<TimeAdjustmentRequestService> logger,
    TimeProvider? clock = null) : ITimeAdjustmentRequestService
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private const int TokenExpiryDays = 30;

    private const string DayChangedMessage =
        "The hours of this day were changed after the request was sent, so it can't be applied. " +
        "Reject it and ask for a new request, or edit the day directly.";

    public async Task<AdjustmentRequestDto> CreateRequestAsync(
        string userId,
        CreateAdjustmentRequestDto dto,
        string appUrl,
        CancellationToken ct = default)
    {
        if (dto.Date > TimeCalculationHelper.BusinessDate(_clock.GetUtcNow()))
            throw new ValidationException("Cannot submit an adjustment request for a future date.");

        ValidateSnapshot(dto.DesiredDaySnapshot, dto.Date);

        if (await SettlementLockHelper.IsMonthSettledAsync(db, userId, dto.Date, ct))
            throw new ValidationException(
                "Cannot submit an adjustment request for a month that has already been settled.");

        var existingPending = await db.TimeAdjustmentRequests
            .AnyAsync(r => r.UserId == userId && r.Date == dto.Date &&
                           r.Status == AdjustmentRequestStatus.Pending, ct);
        if (existingPending)
            throw new ValidationException(
                "A pending adjustment request already exists for this date. Please wait for it to be reviewed.");

        var rawToken = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var tokenHash = HashToken(rawToken);
        var snapshotJson = JsonSerializer.Serialize(dto.DesiredDaySnapshot,
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });

        var request = new TimeAdjustmentRequest
        {
            UserId = userId,
            Date = dto.Date,
            DesiredDaySnapshot = snapshotJson,
            Reason = dto.Reason,
            Status = AdjustmentRequestStatus.Pending,
            ApprovalTokenHash = tokenHash,
            ExpiresAt = DateTimeOffset.UtcNow.AddDays(TokenExpiryDays),
            TokenUsed = false,
            RequestedAt = DateTimeOffset.UtcNow,
        };

        db.TimeAdjustmentRequests.Add(request);
        await db.SaveChangesAsync(ct);

        var user = await userManager.FindByIdAsync(userId);
        var reviewLink = BuildReviewLink(appUrl, rawToken);
        var summary = FormatSnapshotSummary(dto.DesiredDaySnapshot);

        var config = await db.AppConfigurations.FirstOrDefaultAsync(ct);
        var notificationEmail = config?.NotificationEmail;

        if (!string.IsNullOrEmpty(notificationEmail) && (config?.EnableAdjustmentRequestEmails ?? true))
        {
            try
            {
                await emailService.SendAdjustmentRequestEmailAsync(
                    notificationEmail, "Admin", user?.FullName ?? "Unknown",
                    dto.Date, summary, dto.Reason, reviewLink);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to send adjustment request email to {Email}", notificationEmail);
            }
        }
        else
        {
            logger.LogWarning(
                "Adjustment request {RequestId} created but no notification email is configured.",
                request.Id);
        }

        try
        {
            await notificationService.NotifyAdminsAsync(
                $"{user?.FullName ?? "An employee"} submitted a time adjustment request for {dto.Date:d MMM yyyy}.",
                NotificationType.AdjustmentRequest, ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to create in-app notification for adjustment request {RequestId}", request.Id);
        }

        return MapToDto(request, user?.FullName ?? "Unknown");
    }

    public async Task<IEnumerable<AdjustmentRequestDto>> GetAllRequestsAsync(CancellationToken ct = default)
    {
        return await db.TimeAdjustmentRequests
            .AsNoTracking()
            .Include(r => r.User)
            .OrderByDescending(r => r.RequestedAt)
            .Select(r => new AdjustmentRequestDto
            {
                Id = r.Id,
                UserId = r.UserId,
                EmployeeName = r.User.FullName,
                Date = r.Date,
                DesiredDaySnapshot = r.DesiredDaySnapshot,
                Reason = r.Reason,
                Status = r.Status,
                RequestedAt = r.RequestedAt,
                ReviewedAt = r.ReviewedAt,
                IsAdminEdit = r.IsAdminEdit,
            })
            .ToListAsync(ct);
    }

    public async Task<IEnumerable<AdjustmentRequestDto>> GetUserRequestsAsync(string userId, CancellationToken ct = default)
    {
        return await db.TimeAdjustmentRequests
            .AsNoTracking()
            // Admin edits are silent: they stay in the admin's history, not the employee's list.
            .Where(r => r.UserId == userId && !r.IsAdminEdit)
            .OrderByDescending(r => r.RequestedAt)
            .Select(r => new AdjustmentRequestDto
            {
                Id = r.Id,
                UserId = r.UserId,
                EmployeeName = "",
                Date = r.Date,
                DesiredDaySnapshot = r.DesiredDaySnapshot,
                Reason = r.Reason,
                Status = r.Status,
                RequestedAt = r.RequestedAt,
                ReviewedAt = r.ReviewedAt,
                IsAdminEdit = r.IsAdminEdit,
            })
            .ToListAsync(ct);
    }

    public async Task<AdjustmentApprovalPreviewDto> GetApprovalPreviewAsync(string rawToken, CancellationToken ct = default)
    {
        var request = await LoadByTokenAsync(rawToken, ct);
        var snapshot = ParseSnapshot(request);

        // Approving would only reject it, so don't offer the button.
        if (await SettlementLockHelper.IsMonthSettledAsync(db, request.UserId, request.Date, ct))
            throw new ValidationException(
                "The month of this request has already been settled, so it can't be approved any more.");

        return new AdjustmentApprovalPreviewDto
        {
            EmployeeName = request.User.FullName,
            Date = request.Date,
            LoggedSessions = await db.WorkSessions
                .AsNoTracking()
                .Where(s => s.UserId == request.UserId && s.Date == request.Date)
                .OrderBy(s => s.ClockIn)
                .Select(s => new LoggedSessionDto
                {
                    ClockIn = s.ClockIn,
                    ClockOut = s.ClockOut,
                    Breaks = s.Breaks
                        .OrderBy(b => b.BreakStart)
                        .Select(b => new LoggedBreakDto { BreakStart = b.BreakStart, BreakEnd = b.BreakEnd })
                        .ToList(),
                })
                .ToListAsync(ct),
            DesiredDaySnapshot = snapshot,
            Reason = request.Reason,
            RequestedAt = request.RequestedAt,
        };
    }

    public async Task ApproveByTokenAsync(string rawToken, CancellationToken ct = default)
    {
        var request = await LoadByTokenAsync(rawToken, ct);
        var snapshot = ParseSnapshot(request);

        // Nobody can act on these from the email, so the request is closed instead of left pending.
        try { ValidateSnapshot(snapshot, request.Date); }
        catch (ValidationException ex)
        {
            throw await RejectAutomaticallyAsync(request, ex.Message, ct);
        }

        if (await SettlementLockHelper.IsMonthSettledAsync(db, request.UserId, request.Date, ct))
            throw await RejectAutomaticallyAsync(request, "the month has already been settled.", ct);

        await ApplyApprovalAsync(request, snapshot, adminUserId: null, ct);
    }

    public async Task ApproveByIdAsync(int requestId, string adminUserId, CancellationToken ct = default)
    {
        var request = await LoadForReviewAsync(requestId, ct);
        var snapshot = ParseSnapshot(request);

        ValidateSnapshot(snapshot, request.Date);

        if (await SettlementLockHelper.IsMonthSettledAsync(db, request.UserId, request.Date, ct))
            throw new ValidationException(
                "Cannot approve an adjustment request for a month that has already been settled.");

        await ApplyApprovalAsync(request, snapshot, adminUserId, ct);
    }

    public async Task RejectAsync(int requestId, string adminUserId, CancellationToken ct = default)
    {
        var request = await LoadForReviewAsync(requestId, ct);

        await ClaimAsync(request.Id, AdjustmentRequestStatus.Rejected, adminUserId, ct);

        logger.LogInformation("Adjustment request {RequestId} rejected by admin {AdminId}.", requestId, adminUserId);

        await NotifyEmployeeOfOutcomeAsync(request, approved: false, ct);
    }

    // ── Review helpers ────────────────────────────────────────────────────────

    /// <summary>
    /// The page in the app where the emailed link leads. The token sits in the fragment, which a
    /// browser never sends to a server, so it stays out of proxy and access logs. Opening the page
    /// changes nothing: only its Approve button does (mail scanners open every link in an email).
    /// Must match the frontend route "approve-adjustment".
    /// </summary>
    public static string BuildReviewLink(string appUrl, string rawToken) =>
        $"{appUrl.TrimEnd('/')}/approve-adjustment#token={Uri.EscapeDataString(rawToken)}";

    /// <summary>The pending request an emailed token belongs to; refuses an unknown, used or expired one.</summary>
    private async Task<TimeAdjustmentRequest> LoadByTokenAsync(string rawToken, CancellationToken ct)
    {
        var tokenHash = HashToken(rawToken);

        var request = await db.TimeAdjustmentRequests
            .AsNoTracking()
            .Include(r => r.User)
            .FirstOrDefaultAsync(r => r.ApprovalTokenHash == tokenHash, ct)
            ?? throw new ValidationException("Invalid or unknown approval link.");

        if (request.Status != AdjustmentRequestStatus.Pending)
            throw new ValidationException(AlreadyReviewedMessage(request.Status));
        if (request.TokenUsed)
            throw new ValidationException("This approval link has already been used.");
        if (request.ExpiresAt < DateTimeOffset.UtcNow)
            throw new ValidationException("This approval link has expired.");

        return request;
    }

    private async Task<TimeAdjustmentRequest> LoadForReviewAsync(int requestId, CancellationToken ct)
    {
        var request = await db.TimeAdjustmentRequests
            .AsNoTracking()
            .Include(r => r.User)
            .FirstOrDefaultAsync(r => r.Id == requestId, ct)
            ?? throw new ResourceNotFoundException("Adjustment request not found.");

        if (request.Status != AdjustmentRequestStatus.Pending)
            throw new ValidationException(AlreadyReviewedMessage(request.Status));

        return request;
    }

    private static string AlreadyReviewedMessage(AdjustmentRequestStatus status) =>
        $"This request has already been {status.ToString().ToLowerInvariant()}.";

    private static DesiredDaySnapshotDto ParseSnapshot(TimeAdjustmentRequest request)
    {
        try
        {
            var snapshot = JsonSerializer.Deserialize<DesiredDaySnapshotDto>(request.DesiredDaySnapshot,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (snapshot != null) return snapshot;
        }
        catch (JsonException)
        {
            // Reported below, the same as an empty snapshot.
        }

        throw new ValidationException("This request has an invalid snapshot and cannot be approved.");
    }

    /// <summary>
    /// Moves a pending request to its outcome in one statement, so two reviews at the same moment
    /// (the emailed page and the admin list, or a double click) can't both go through.
    /// </summary>
    private async Task ClaimAsync(
        int requestId, AdjustmentRequestStatus outcome, string? adminUserId, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var claimed = await db.TimeAdjustmentRequests
            .Where(r => r.Id == requestId && r.Status == AdjustmentRequestStatus.Pending)
            .ExecuteUpdateAsync(u => u
                .SetProperty(r => r.Status, outcome)
                .SetProperty(r => r.TokenUsed, true)
                .SetProperty(r => r.ReviewedAt, now)
                .SetProperty(r => r.ReviewedByUserId, adminUserId), ct);

        if (claimed == 0)
            throw new ValidationException("This request was just reviewed by someone else. Refresh to see its status.");
    }

    /// <summary>Closes a request that can't be approved any more; returns what to tell the admin.</summary>
    private async Task<ValidationException> RejectAutomaticallyAsync(
        TimeAdjustmentRequest request, string reason, CancellationToken ct)
    {
        await ClaimAsync(request.Id, AdjustmentRequestStatus.Rejected, null, ct);
        await NotifyEmployeeOfOutcomeAsync(request, approved: false, ct);
        return new ValidationException($"Request was automatically rejected: {reason}");
    }

    private async Task ApplyApprovalAsync(
        TimeAdjustmentRequest request, DesiredDaySnapshotDto snapshot, string? adminUserId, CancellationToken ct)
    {
        // One transaction: if the day can't be rewritten, the request stays pending.
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            await ClaimAsync(request.Id, AdjustmentRequestStatus.Approved, adminUserId, ct);
            await EnsureNoNewerHoursAreLostAsync(request, snapshot, ct);
            await ReconcileWorkSessionsAsync(request.UserId, request.Date, snapshot, ct);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }

        logger.LogInformation("Adjustment request {RequestId} approved by {Reviewer}.",
            request.Id, adminUserId is null ? "emailed token" : $"admin {adminUserId}");

        await NotifyEmployeeOfOutcomeAsync(request, approved: true, ct);
    }

    /// <summary>
    /// Approving replaces the whole day, but the employee may have worked on after sending the
    /// request: a session they clocked into later, or one that was running and that the request
    /// form left out. Those must not disappear unnoticed. A session that overlaps the requested
    /// hours is what the request corrects (such as a forgotten clock-out), and an invalidated one
    /// holds no hours, so both are still replaced.
    /// </summary>
    private async Task EnsureNoNewerHoursAreLostAsync(
        TimeAdjustmentRequest request, DesiredDaySnapshotDto snapshot, CancellationToken ct)
    {
        var requestedIds = snapshot.Sessions
            .Where(s => s.WorkSessionId.HasValue)
            .Select(s => s.WorkSessionId!.Value)
            .ToList();

        var unfinishedAtRequest = await db.WorkSessions
            .AsNoTracking()
            .Where(s => s.UserId == request.UserId && s.Date == request.Date
                        && !requestedIds.Contains(s.Id)
                        && s.Status != WorkSessionStatus.Invalidated
                        && (s.Status == WorkSessionStatus.Open || s.ClockOutServerStamp > request.RequestedAt))
            .Select(s => new { s.ClockIn, s.ClockOut })
            .ToListAsync(ct);

        var lost = unfinishedAtRequest.Any(e => !snapshot.Sessions.Any(s =>
            e.ClockIn < s.ClockOut && (e.ClockOut == null || e.ClockOut > s.ClockIn)));
        if (lost)
            throw new ValidationException(
                "The employee logged other hours on this day after sending this request, and approving it would delete them. " +
                "Reject it and ask for a new request, or edit the day directly.");
    }

    private async Task NotifyEmployeeOfOutcomeAsync(TimeAdjustmentRequest request, bool approved, CancellationToken ct)
    {
        var outcome = approved ? "approved" : "rejected";

        var msg = $"Your time adjustment request for {request.Date:d MMM yyyy} has been {outcome}.";
        var type = approved ? NotificationType.AdjustmentApproved : NotificationType.AdjustmentRejected;
        try { await notificationService.NotifyUserAsync(request.UserId, msg, type, ct); }
        catch (Exception ex) { logger.LogError(ex, "Failed to send {Outcome} notification for {RequestId}", outcome, request.Id); }

        if (!string.IsNullOrEmpty(request.User.Email))
        {
            try { await emailService.SendAdjustmentOutcomeEmailAsync(request.User.Email, request.User.FullName, request.Date, approved); }
            catch (Exception ex) { logger.LogError(ex, "Failed to send {Outcome} email for {RequestId}", outcome, request.Id); }
        }
    }

    // ── Core reconcile (replaces UpsertClockEventAsync) ───────────────────────

    private async Task ReconcileWorkSessionsAsync(
        string userId, DateOnly date, DesiredDaySnapshotDto snapshot, CancellationToken ct)
    {
        var existing = await db.WorkSessions
            .Include(s => s.Breaks)
            .Where(s => s.UserId == userId && s.Date == date)
            .ToListAsync(ct);

        var snapshotSessionIds = snapshot.Sessions
            .Where(s => s.WorkSessionId.HasValue)
            .Select(s => s.WorkSessionId!.Value)
            .ToHashSet();

        // Hard-delete sessions not in the snapshot so they never block settlement.
        // BreakRecords cascade via the required FK (ReferentialAction.Cascade in migration).
        db.WorkSessions.RemoveRange(existing.Where(s => !snapshotSessionIds.Contains(s.Id)));

        // Keep this untruncated: WorkSessionService.UndoActionAsync tells the employee's own clock
        // actions (stamped to the whole minute) apart from records written here by that difference.
        var now = DateTimeOffset.UtcNow;

        foreach (var sessionDto in snapshot.Sessions)
        {
            var clockIn = sessionDto.ClockIn.ToUniversalTime();
            var clockOut = sessionDto.ClockOut.ToUniversalTime();

            WorkSession session;
            if (sessionDto.WorkSessionId.HasValue)
            {
                session = existing.FirstOrDefault(s => s.Id == sessionDto.WorkSessionId.Value)
                    ?? throw new ValidationException(DayChangedMessage);
                // Update effective times only — ServerStamps are immutable once set.
                session.ClockIn = clockIn;
                session.ClockOut = clockOut;
                session.Status = WorkSessionStatus.Closed;
                // A forgotten clock-out never got one: it is filled in here and now.
                session.ClockOutServerStamp ??= now;
            }
            else
            {
                session = new WorkSession
                {
                    UserId = userId,
                    Date = date,
                    ClockIn = clockIn,
                    ClockInServerStamp = now,
                    ClockOut = clockOut,
                    ClockOutServerStamp = now,
                    Status = WorkSessionStatus.Closed,
                };
                db.WorkSessions.Add(session);
                // No mid-loop SaveChanges: add breaks via navigation property so EF
                // resolves the FK in a single SaveChanges call.
            }

            // Reconcile breaks for this session
            var snapshotBreakIds = sessionDto.Breaks
                .Where(b => b.BreakRecordId.HasValue)
                .Select(b => b.BreakRecordId!.Value)
                .ToHashSet();

            db.BreakRecords.RemoveRange(session.Breaks.Where(b => !snapshotBreakIds.Contains(b.Id)).ToList());

            foreach (var breakDto in sessionDto.Breaks)
            {
                var bStart = breakDto.BreakStart.ToUniversalTime();
                var bEnd = breakDto.BreakEnd.ToUniversalTime();

                if (breakDto.BreakRecordId.HasValue)
                {
                    var existingBreak = session.Breaks.FirstOrDefault(b => b.Id == breakDto.BreakRecordId.Value)
                        ?? throw new ValidationException(DayChangedMessage);
                    // Update effective times only — ServerStamps are immutable once set.
                    existingBreak.BreakStart = bStart;
                    existingBreak.BreakEnd = bEnd;
                }
                else
                {
                    session.Breaks.Add(new BreakRecord
                    {
                        BreakStart = bStart,
                        BreakStartServerStamp = now,
                        BreakEnd = bEnd,
                        BreakEndServerStamp = now,
                    });
                }
            }
        }
    }

    // ── Admin direct edit ─────────────────────────────────────────────────────

    public async Task EditDayAsAdminAsync(AdminEditDayDto dto, string adminUserId, CancellationToken ct = default)
    {
        var employee = await db.Users.FirstOrDefaultAsync(u => u.Id == dto.UserId, ct)
            ?? throw new ResourceNotFoundException("Employee not found.");
        if (employee.Role != UserRole.Employee)
            throw new ValidationException("Only employees log hours.");

        // A future day can't have hours yet, but its WFH can be planned ahead: the employee's
        // clock-in switch starts from it.
        if (dto.Date > TimeCalculationHelper.BusinessDate(_clock.GetUtcNow()))
        {
            if (dto.DesiredDaySnapshot.Sessions.Count > 0 || dto.WorkedFromHome is null)
                throw new ValidationException("Cannot add hours for a future date.");

            await SetWorkedFromHomeAsync(dto.UserId, dto.Date, dto.WorkedFromHome.Value, ct);
            await db.SaveChangesAsync(ct);
            logger.LogInformation(
                "Admin {AdminId} set {UserId}'s WFH on {Date} to {Wfh}.",
                adminUserId, dto.UserId, dto.Date, dto.WorkedFromHome.Value);
            return;
        }

        // Rewriting a day the employee is currently clocked in on would close their running
        // session under them; the day can be edited once they clock out.
        var clockedIn = await db.WorkSessions.AnyAsync(
            s => s.UserId == dto.UserId && s.Date == dto.Date && s.Status == WorkSessionStatus.Open, ct);
        if (clockedIn)
            throw new ValidationException(
                "This employee is still clocked in on this day. You can edit it once they clock out.");

        // An empty list is allowed here: it's how an admin removes a day's sessions.
        ValidateSnapshot(dto.DesiredDaySnapshot, dto.Date, allowEmpty: true);

        // Every session/break the edit refers to must still belong to this employee's day —
        // otherwise the day changed since the admin opened it (or the ids are wrong).
        var existingSessions = await db.WorkSessions
            .AsNoTracking()
            .Where(s => s.UserId == dto.UserId && s.Date == dto.Date)
            .Select(s => new { s.Id, BreakIds = s.Breaks.Select(b => b.Id).ToList() })
            .ToListAsync(ct);

        // No hours before or after: there's nothing for the history, only the WFH flag to set
        // (e.g. planned for today before the employee clocks in).
        if (existingSessions.Count == 0 && dto.DesiredDaySnapshot.Sessions.Count == 0)
        {
            if (dto.WorkedFromHome is { } wfhOnly)
            {
                await SetWorkedFromHomeAsync(dto.UserId, dto.Date, wfhOnly, ct);
                await db.SaveChangesAsync(ct);
            }
            return;
        }

        foreach (var session in dto.DesiredDaySnapshot.Sessions)
        {
            if (session.WorkSessionId is not { } sessionId)
                continue;
            var match = existingSessions.FirstOrDefault(s => s.Id == sessionId);
            if (match == null || session.Breaks.Any(b => b.BreakRecordId is { } id && !match.BreakIds.Contains(id)))
                throw new ValidationException("This day was changed in the meantime. Reload the page and try again.");
        }

        // Settled months are deliberately not blocked (the UI warns instead): the admin may have a
        // good reason, and the settlement itself keeps the numbers it was confirmed with.
        await ReconcileWorkSessionsAsync(dto.UserId, dto.Date, dto.DesiredDaySnapshot, ct);

        if (dto.WorkedFromHome is { } workedFromHome)
            await SetWorkedFromHomeAsync(dto.UserId, dto.Date, workedFromHome, ct);

        var now = DateTimeOffset.UtcNow;
        db.TimeAdjustmentRequests.Add(new TimeAdjustmentRequest
        {
            UserId = dto.UserId,
            Date = dto.Date,
            DesiredDaySnapshot = JsonSerializer.Serialize(dto.DesiredDaySnapshot,
                new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }),
            Reason = dto.Reason?.Trim() ?? string.Empty,
            Status = AdjustmentRequestStatus.Approved,
            IsAdminEdit = true,
            // No approval link is ever sent for an admin edit; the hash only satisfies the column.
            ApprovalTokenHash = HashToken(WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32))),
            ExpiresAt = now,
            TokenUsed = true,
            RequestedAt = now,
            ReviewedAt = now,
            ReviewedByUserId = adminUserId,
        });

        await db.SaveChangesAsync(ct);

        logger.LogInformation(
            "Admin {AdminId} edited {UserId}'s sessions on {Date} ({Count} session(s)).",
            adminUserId, dto.UserId, dto.Date, dto.DesiredDaySnapshot.Sessions.Count);
    }

    private async Task SetWorkedFromHomeAsync(string userId, DateOnly date, bool workedFromHome, CancellationToken ct)
    {
        var workDay = await db.WorkDays.FirstOrDefaultAsync(d => d.UserId == userId && d.Date == date, ct);
        if (workDay == null)
        {
            workDay = new WorkDay { UserId = userId, Date = date };
            db.WorkDays.Add(workDay);
        }
        workDay.WorkedFromHome = workedFromHome;
    }

    // ── Snapshot validation ───────────────────────────────────────────────────

    private static void ValidateSnapshot(DesiredDaySnapshotDto snapshot, DateOnly date, bool allowEmpty = false)
    {
        if (snapshot.Sessions.Count == 0 && !allowEmpty)
            throw new ValidationException("Snapshot must contain at least one session.");

        // The same id twice would show two entries but write only the last one.
        if (HasDuplicates(snapshot.Sessions.Select(s => s.WorkSessionId)) ||
            HasDuplicates(snapshot.Sessions.SelectMany(s => s.Breaks).Select(b => b.BreakRecordId)))
            throw new ValidationException("The same session or break is listed twice.");

        var now = DateTimeOffset.UtcNow;

        // Sort sessions by ClockIn for overlap checks
        var sessions = snapshot.Sessions
            .OrderBy(s => s.ClockIn.ToUniversalTime())
            .ToList();

        for (var i = 0; i < sessions.Count; i++)
        {
            var s = sessions[i];
            var clockIn = s.ClockIn.ToUniversalTime();
            var clockOut = s.ClockOut.ToUniversalTime();

            if (clockIn >= clockOut)
                throw new ValidationException($"Session {i + 1}: ClockIn must be before ClockOut.");

            // Emails and review screens show times without a date, so a session from another day or
            // one of several days would pass for a normal one.
            if (!StartsOn(s.ClockIn, date))
                throw new ValidationException($"Session {i + 1}: must start on {date:yyyy-MM-dd}.");

            if (clockOut - clockIn > TimeSpan.FromHours(24))
                throw new ValidationException($"Session {i + 1}: cannot be longer than 24 hours.");

            if (clockOut > now.AddMinutes(5))
                throw new ValidationException($"Session {i + 1}: times cannot be in the future.");

            // Adjacent session overlap check
            if (i > 0)
            {
                var prevOut = sessions[i - 1].ClockOut.ToUniversalTime();
                if (clockIn < prevOut)
                    throw new ValidationException($"Sessions {i} and {i + 1} overlap.");
            }

            // Validate breaks within this session
            var breaks = s.Breaks.OrderBy(b => b.BreakStart.ToUniversalTime()).ToList();
            for (var j = 0; j < breaks.Count; j++)
            {
                var b = breaks[j];
                var bStart = b.BreakStart.ToUniversalTime();
                var bEnd = b.BreakEnd.ToUniversalTime();

                if (bStart >= bEnd)
                    throw new ValidationException($"Session {i + 1}, break {j + 1}: BreakStart must be before BreakEnd.");

                if (bStart < clockIn)
                    throw new ValidationException($"Session {i + 1}, break {j + 1}: break starts before session ClockIn.");

                if (bEnd > clockOut)
                    throw new ValidationException($"Session {i + 1}, break {j + 1}: break ends after session ClockOut.");

                // Adjacent break overlap
                if (j > 0)
                {
                    var prevBreakEnd = breaks[j - 1].BreakEnd.ToUniversalTime();
                    if (bStart < prevBreakEnd)
                        throw new ValidationException($"Session {i + 1}: breaks {j} and {j + 1} overlap.");
                }
            }
        }
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static bool HasDuplicates(IEnumerable<int?> ids)
    {
        var known = ids.Where(id => id.HasValue).ToList();
        return known.Distinct().Count() != known.Count;
    }

    /// <summary>Whether a session starts on <paramref name="date"/>: as entered, in the business
    /// timezone or in UTC (which dates sessions), since these differ around midnight.</summary>
    private static bool StartsOn(DateTimeOffset clockIn, DateOnly date) =>
        DateOnly.FromDateTime(clockIn.DateTime) == date ||
        DateOnly.FromDateTime(clockIn.UtcDateTime) == date ||
        TimeCalculationHelper.BusinessDate(clockIn) == date;

    private static string HashToken(string rawToken)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(rawToken));
        return Convert.ToHexString(hash).ToLower();
    }

    // Emails render times in the app's local business timezone (CET/CEST) for readability;
    // all storage and calculations elsewhere stay UTC.
    private static readonly TimeZoneInfo s_emailDisplayTimeZone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Brussels");

    private static string FormatSnapshotSummary(DesiredDaySnapshotDto snapshot)
    {
        string Fmt(DateTimeOffset t)
        {
            var local = TimeZoneInfo.ConvertTime(t, s_emailDisplayTimeZone);
            var abbreviation = s_emailDisplayTimeZone.IsDaylightSavingTime(local) ? "CEST" : "CET";
            return $"{local:HH:mm} {abbreviation}";
        }

        var lines = new List<string>();
        for (var i = 0; i < snapshot.Sessions.Count; i++)
        {
            var s = snapshot.Sessions[i];
            lines.Add($"Session {i + 1}: {Fmt(s.ClockIn)} – {Fmt(s.ClockOut)}");
            foreach (var b in s.Breaks)
                lines.Add($"  Break: {Fmt(b.BreakStart)} – {Fmt(b.BreakEnd)}");
        }
        return string.Join("\n", lines);
    }

    private static AdjustmentRequestDto MapToDto(TimeAdjustmentRequest r, string employeeName) => new()
    {
        Id = r.Id,
        UserId = r.UserId,
        EmployeeName = employeeName,
        Date = r.Date,
        DesiredDaySnapshot = r.DesiredDaySnapshot,
        Reason = r.Reason,
        Status = r.Status,
        RequestedAt = r.RequestedAt,
        ReviewedAt = r.ReviewedAt,
        IsAdminEdit = r.IsAdminEdit,
    };
}
