using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;
using TimeManagementBackend.Config;

namespace TimeManagementBackend.Services;

public class EmailService(SmtpConfig config, ILogger<EmailService> logger) : IEmailService
{
    private const int TimeoutSeconds = 30;

    public async Task SendPasswordResetEmailAsync(string toEmail, string toName, string resetLink)
    {
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress("Logr", config.From));
        message.To.Add(new MailboxAddress(toName, toEmail));
        message.Subject = "Reset your password";

        message.Body = new TextPart("html")
        {
            Text = $"""
                <div style="font-family:sans-serif;max-width:480px;margin:0 auto">
                  <h2 style="color:#1e293b">Reset your password</h2>
                  <p style="color:#475569">Hi {System.Net.WebUtility.HtmlEncode(toName)},</p>
                  <p style="color:#475569">
                    Click the button below to reset your password.
                    This link expires in <strong>1 hour</strong> and can only be used once.
                  </p>
                  <a href="{resetLink}"
                     style="display:inline-block;margin:16px 0;padding:12px 24px;background:#6366f1;color:#fff;border-radius:8px;text-decoration:none;font-weight:600">
                    Reset password
                  </a>
                  <p style="color:#94a3b8;font-size:13px">
                    If you didn't request this, you can safely ignore this email.
                  </p>
                </div>
                """
        };

        await SendMessageAsync(message, $"password-reset to {toEmail}");
    }

    public async Task SendAdjustmentRequestEmailAsync(
        string toEmail,
        string toName,
        string requesterName,
        DateOnly date,
        string sessionsSummary,
        string reason,
        string reviewLink)
    {
        var message = BuildAdjustmentRequestMessage(
            config.From, toEmail, toName, requesterName, date, sessionsSummary, reason, reviewLink);
        await SendMessageAsync(message, $"adjustment-request to {toEmail}");
    }

    public static MimeMessage BuildAdjustmentRequestMessage(
        string fromEmail,
        string toEmail,
        string toName,
        string requesterName,
        DateOnly date,
        string sessionsSummary,
        string reason,
        string reviewLink)
    {
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress("Logr", fromEmail));
        message.To.Add(new MailboxAddress(toName, toEmail));
        message.Subject = $"Time adjustment request from {requesterName} — {date:yyyy-MM-dd}";

        message.Body = new TextPart("html")
        {
            Text = $"""
                <div style="font-family:sans-serif;max-width:520px;margin:0 auto">
                  <h2 style="color:#1e293b">Time Adjustment Request</h2>
                  <p style="color:#475569"><strong>{System.Net.WebUtility.HtmlEncode(requesterName)}</strong> has requested a time adjustment for <strong>{date:dddd, MMMM d yyyy}</strong>.</p>
                  <pre style="background:#f8fafc;border:1px solid #e2e8f0;border-radius:6px;padding:12px;font-size:13px;color:#334155;white-space:pre-wrap">{System.Net.WebUtility.HtmlEncode(sessionsSummary)}</pre>
                  <p style="color:#475569"><strong>Reason:</strong> {System.Net.WebUtility.HtmlEncode(reason)}</p>
                  <a href="{reviewLink}"
                     style="display:inline-block;margin:16px 0;padding:12px 28px;background:#22c55e;color:#fff;border-radius:8px;text-decoration:none;font-weight:600;font-size:15px">
                    Review Request
                  </a>
                  <p style="color:#94a3b8;font-size:12px;margin-top:8px">
                    You can check the request and approve it on the page that opens. Nothing changes until you do. This link expires in 30 days.
                  </p>
                </div>
                """
        };

        return message;
    }

    public async Task SendMissedClockInReminderAsync(string toEmail, string toName, DateOnly missedDate)
    {
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress("Logr", config.From));
        message.To.Add(new MailboxAddress(toName, toEmail));
        message.Subject = $"Missing time log — {missedDate:yyyy-MM-dd}";

        message.Body = new TextPart("html")
        {
            Text = $"""
                <div style="font-family:sans-serif;max-width:480px;margin:0 auto">
                  <h2 style="color:#1e293b">Missing Time Log</h2>
                  <p style="color:#475569">Hi {System.Net.WebUtility.HtmlEncode(toName)},</p>
                  <p style="color:#475569">
                    No clock-in was recorded for <strong>{missedDate:dddd, MMMM d yyyy}</strong>.
                    If this was a working day, please open the app and submit a time adjustment request with your hours and a brief reason.
                  </p>
                  <p style="color:#94a3b8;font-size:13px">
                    If you were absent or on leave, you can ignore this message.
                  </p>
                </div>
                """
        };

        await SendMessageAsync(message, $"missed-clock-in reminder to {toEmail} for {missedDate}");
    }

    public async Task SendSettlementReviewEmailAsync(
        string toEmail,
        IReadOnlyList<(DateOnly Month, int PendingCount)> pendingByMonth,
        string reviewLink,
        bool isReminder)
    {
        var total = pendingByMonth.Sum(p => p.PendingCount);
        var latest = pendingByMonth[^1].Month;

        var message = new MimeMessage();
        message.From.Add(new MailboxAddress("Logr", config.From));
        message.To.Add(new MailboxAddress("Admin", toEmail));
        message.Subject = isReminder
            ? $"Reminder: {total} settlement{(total == 1 ? "" : "s")} waiting for review"
            : $"Settlements for {latest:MMMM yyyy} are ready for review";

        var intro = isReminder
            ? "These monthly settlements are still waiting for your review:"
            : $"The settlements for <strong>{latest:MMMM yyyy}</strong> have been generated and are ready for review:";

        var rows = string.Join("", pendingByMonth.Select(p => $"""
            <tr>
              <td style="padding:6px 0;color:#334155">{p.Month:MMMM yyyy}</td>
              <td style="padding:6px 0;color:#334155;text-align:right"><strong>{p.PendingCount}</strong> employee{(p.PendingCount == 1 ? "" : "s")}</td>
            </tr>
            """));

        message.Body = new TextPart("html")
        {
            Text = $"""
                <div style="font-family:sans-serif;max-width:480px;margin:0 auto">
                  <h2 style="color:#1e293b">{(isReminder ? "Settlements awaiting review" : "Settlements ready for review")}</h2>
                  <p style="color:#475569">{intro}</p>
                  <table style="width:100%;border-collapse:collapse;border-top:1px solid #e2e8f0;border-bottom:1px solid #e2e8f0;font-size:14px">
                    {rows}
                  </table>
                  <a href="{reviewLink}"
                     style="display:inline-block;margin:16px 0;padding:12px 24px;background:#d97706;color:#fff;border-radius:8px;text-decoration:none;font-weight:600">
                    Review settlements
                  </a>
                  <p style="color:#94a3b8;font-size:13px">
                    You'll get a reminder every Monday while settlements are pending.
                    You can turn these emails off under App Settings → Email types.
                  </p>
                </div>
                """
        };

        await SendMessageAsync(message, $"settlement-review ({(isReminder ? "reminder" : "ready")}) to {toEmail}");
    }

    public async Task SendAdjustmentOutcomeEmailAsync(string toEmail, string toName, DateOnly date, bool approved)
    {
        var (statusWord, color, detail) = approved
            ? ("approved", "#22c55e", "Your time log for this day has been updated accordingly.")
            : ("rejected", "#ef4444", "No changes have been made to your time log. If you believe this is a mistake, please contact your manager.");

        var message = new MimeMessage();
        message.From.Add(new MailboxAddress("Logr", config.From));
        message.To.Add(new MailboxAddress(toName, toEmail));
        message.Subject = $"Your time adjustment request for {date:yyyy-MM-dd} has been {statusWord}";

        message.Body = new TextPart("html")
        {
            Text = $"""
                <div style="font-family:sans-serif;max-width:480px;margin:0 auto">
                  <h2 style="color:#1e293b">Time Adjustment Request {char.ToUpper(statusWord[0])}{statusWord[1..]}</h2>
                  <p style="color:#475569">Hi {System.Net.WebUtility.HtmlEncode(toName)},</p>
                  <p style="color:#475569">
                    Your time adjustment request for <strong>{date:dddd, MMMM d yyyy}</strong> has been
                    <strong style="color:{color}">{statusWord}</strong>.
                  </p>
                  <p style="color:#475569">{detail}</p>
                  <p style="color:#94a3b8;font-size:13px">You can view your time logs in the app at any time.</p>
                </div>
                """
        };

        await SendMessageAsync(message, $"adjustment-outcome ({statusWord}) to {toEmail}");
    }

    public async Task SendVacationRequestEmailAsync(
        string toEmail,
        string requesterName,
        IReadOnlyList<VacationRequestEmailItem> requests,
        string reviewLink)
    {
        var message = BuildVacationRequestMessage(config.From, toEmail, requesterName, requests, reviewLink);
        await SendMessageAsync(message, $"vacation-request ({requests.Count}) to {toEmail}");
    }

    /// <summary>The admin's vacation request email, built without sending it (also used by tests).</summary>
    public static MimeMessage BuildVacationRequestMessage(
        string from,
        string toEmail,
        string requesterName,
        IReadOnlyList<VacationRequestEmailItem> requests,
        string reviewLink)
    {
        var name = System.Net.WebUtility.HtmlEncode(requesterName);
        var rows = string.Join("", requests.Select(r =>
        {
            var noteHtml = string.IsNullOrWhiteSpace(r.Note)
                ? ""
                : $"""<br /><span style="color:#64748b;font-style:italic">{System.Net.WebUtility.HtmlEncode(r.Note)}</span>""";
            return $"""
                <li style="margin:0 0 10px">
                  <strong>{FormatPeriod(r.StartDate, r.EndDate)}</strong><br />
                  <span style="color:#64748b">{System.Net.WebUtility.HtmlEncode(r.VacationTypeName)} · {FormatDayCount(r.TotalDays)}</span>{noteHtml}
                </li>
                """;
        }));

        var total = requests.Sum(r => r.TotalDays);
        var subject = requests.Count == 1
            ? $"Vacation request from {requesterName}: {FormatPeriodShort(requests[0].StartDate, requests[0].EndDate)}"
            : $"Vacation request from {requesterName}: {requests.Count} periods, {FormatDayCount(total)}";

        var message = new MimeMessage();
        message.From.Add(new MailboxAddress("Logr", from));
        message.To.Add(new MailboxAddress("Admin", toEmail));
        message.Subject = subject;

        message.Body = new TextPart("html")
        {
            Text = $"""
                <div style="font-family:sans-serif;max-width:520px;margin:0 auto">
                  <h2 style="color:#1e293b">Vacation Request</h2>
                  <p style="color:#475569"><strong>{name}</strong> requested:</p>
                  <ul style="list-style:none;background:#f8fafc;border:1px solid #e2e8f0;border-radius:6px;padding:12px 12px 2px;font-size:14px;color:#334155">
                    {rows}
                  </ul>
                  <a href="{reviewLink}"
                     style="display:inline-block;margin:16px 0;padding:12px 28px;background:#6366f1;color:#fff;border-radius:8px;text-decoration:none;font-weight:600;font-size:15px">
                    Review request{(requests.Count == 1 ? "" : "s")}
                  </a>
                  <p style="color:#94a3b8;font-size:12px;margin-top:8px">
                    Opens Logr, where you can see their balance and who else is off before approving or denying each period.
                  </p>
                </div>
                """
        };

        return message;
    }

    public async Task SendVacationRequestOutcomeEmailAsync(
        string toEmail,
        string toName,
        string vacationTypeName,
        DateOnly startDate,
        DateOnly endDate,
        bool approved,
        string? reviewNote)
    {
        var message = BuildVacationRequestOutcomeMessage(
            config.From, toEmail, toName, vacationTypeName, startDate, endDate, approved, reviewNote);
        await SendMessageAsync(message, $"vacation-outcome ({(approved ? "approved" : "denied")}) to {toEmail}");
    }

    /// <summary>The employee's outcome email, built without sending it (also used by tests).</summary>
    public static MimeMessage BuildVacationRequestOutcomeMessage(
        string from,
        string toEmail,
        string toName,
        string vacationTypeName,
        DateOnly startDate,
        DateOnly endDate,
        bool approved,
        string? reviewNote)
    {
        var (statusWord, color, detail) = approved
            ? ("approved", "#22c55e", "The days are now in your vacation overview.")
            : ("denied", "#ef4444", "No days were booked. If you have questions, please contact your manager.");

        var noteHtml = string.IsNullOrWhiteSpace(reviewNote)
            ? ""
            : $"""<p style="color:#475569"><strong>Note from your admin:</strong> {System.Net.WebUtility.HtmlEncode(reviewNote)}</p>""";

        var message = new MimeMessage();
        message.From.Add(new MailboxAddress("Logr", from));
        message.To.Add(new MailboxAddress(toName, toEmail));
        message.Subject = $"Your vacation request for {FormatPeriodShort(startDate, endDate)} has been {statusWord}";

        message.Body = new TextPart("html")
        {
            Text = $"""
                <div style="font-family:sans-serif;max-width:480px;margin:0 auto">
                  <h2 style="color:#1e293b">Vacation Request {char.ToUpper(statusWord[0])}{statusWord[1..]}</h2>
                  <p style="color:#475569">Hi {System.Net.WebUtility.HtmlEncode(toName)},</p>
                  <p style="color:#475569">
                    Your request for <strong>{System.Net.WebUtility.HtmlEncode(vacationTypeName)}</strong>, {FormatPeriod(startDate, endDate)},
                    has been <strong style="color:{color}">{statusWord}</strong>.
                  </p>
                  {noteHtml}
                  <p style="color:#475569">{detail}</p>
                </div>
                """
        };

        return message;
    }

    private static readonly System.Globalization.CultureInfo EmailCulture = System.Globalization.CultureInfo.GetCultureInfo("en-GB");

    private static string FormatPeriod(DateOnly start, DateOnly end) => start == end
        ? start.ToString("dddd d MMMM yyyy", EmailCulture)
        : $"{start.ToString("dddd d MMMM", EmailCulture)} to {end.ToString("dddd d MMMM yyyy", EmailCulture)}";

    private static string FormatPeriodShort(DateOnly start, DateOnly end) => start == end
        ? start.ToString("d MMM yyyy", EmailCulture)
        : $"{start.ToString("d MMM", EmailCulture)} – {end.ToString("d MMM yyyy", EmailCulture)}";

    private static string FormatDayCount(decimal days)
    {
        var text = days.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        return $"{text} day{(days == 1m ? "" : "s")}";
    }

    public async Task SendInviteEmailAsync(string toEmail, string inviteLink)
    {
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress("Logr", config.From));
        message.To.Add(new MailboxAddress(toEmail, toEmail));
        message.Subject = "You've been invited to Logr";

        message.Body = new TextPart("html")
        {
            Text = $"""
                <div style="font-family:sans-serif;max-width:480px;margin:0 auto">
                  <h2 style="color:#1e293b">You've been invited to Logr</h2>
                  <p style="color:#475569">
                    Your employer has invited you to create an account on Logr, a time tracking tool.
                  </p>
                  <p style="color:#475569">
                    Click the button below to set up your account.
                    This link expires in <strong>48 hours</strong> and can only be used once.
                  </p>
                  <a href="{inviteLink}"
                     style="display:inline-block;margin:16px 0;padding:12px 24px;background:#6366f1;color:#fff;border-radius:8px;text-decoration:none;font-weight:600">
                    Accept invitation
                  </a>
                  <p style="color:#94a3b8;font-size:13px">
                    If you weren't expecting this email, you can safely ignore it.
                  </p>
                </div>
                """
        };

        await SendMessageAsync(message, $"invite to {toEmail}");
    }

    public async Task SendCalendarTokenExpiringEmailAsync(string toEmail, string toName, DateTimeOffset expiresAt)
    {
        var daysLeft = Math.Max(0, (expiresAt.UtcDateTime.Date - DateTime.UtcNow.Date).Days);

        var message = new MimeMessage();
        message.From.Add(new MailboxAddress("Logr", config.From));
        message.To.Add(new MailboxAddress(toName, toEmail));
        message.Subject = "Your calendar subscription link is expiring soon";

        message.Body = new TextPart("html")
        {
            Text = $"""
                <div style="font-family:sans-serif;max-width:480px;margin:0 auto">
                  <h2 style="color:#1e293b">Calendar Subscription Expiring Soon</h2>
                  <p style="color:#475569">Hi {System.Net.WebUtility.HtmlEncode(toName)},</p>
                  <p style="color:#475569">
                    Your vacation calendar subscription link expires in <strong>{daysLeft} day{(daysLeft == 1 ? "" : "s")}</strong>,
                    on <strong>{expiresAt:dddd, MMMM d yyyy}</strong>. Once it expires, your calendar app will stop receiving updates.
                  </p>
                  <p style="color:#475569">
                    Open the app and regenerate your calendar link from Account settings to keep it up to date.
                  </p>
                  <p style="color:#94a3b8;font-size:13px">
                    Regenerating replaces the old link, so you'll need to re-subscribe in your calendar app with the new one.
                  </p>
                </div>
                """
        };

        await SendMessageAsync(message, $"calendar-token-expiring to {toEmail}");
    }

    public async Task SendEmailChangedAsync(string oldEmail, string toName, string newEmail)
    {
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress("Logr", config.From));
        message.To.Add(new MailboxAddress(toName, oldEmail));
        message.Subject = "Your email address was changed";
        message.Body = new TextPart("html")
        {
            Text = $"""
                <div style="font-family:sans-serif;max-width:480px;margin:0 auto">
                  <h2 style="color:#1e293b">Your email address was changed</h2>
                  <p style="color:#475569">Hi {System.Net.WebUtility.HtmlEncode(toName)},</p>
                  <p style="color:#475569">
                    Your Logr account now uses <strong>{System.Net.WebUtility.HtmlEncode(newEmail)}</strong> to log in.
                    This address won't receive emails from Logr any more.
                  </p>
                  <p style="color:#475569">
                    If this wasn't you, contact your administrator right away.
                  </p>
                </div>
                """
        };

        await SendMessageAsync(message, "email address changed");
    }

    private async Task SendMessageAsync(MimeMessage message, string context)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(TimeoutSeconds));
        using var client = new SmtpClient();
        try
        {
            await client.ConnectAsync(config.Host, config.Port, SecureSocketOptions.StartTls, cts.Token);
            await client.AuthenticateAsync(config.User, config.Password, cts.Token);
            await client.SendAsync(message, cancellationToken: cts.Token);
            logger.LogInformation("Email sent: {Context}", context);
        }
        catch (OperationCanceledException)
        {
            logger.LogError(
                "SMTP timeout after {TimeoutSeconds}s — could not send {Context}. Host: {Host}:{Port}, User: {User}",
                TimeoutSeconds, context, config.Host, config.Port, config.User);
            throw new TimeoutException($"SMTP connection to {config.Host}:{config.Port} timed out after {TimeoutSeconds} seconds.");
        }
        catch (MailKit.Security.AuthenticationException ex)
        {
            logger.LogError(
                "SMTP authentication failed for {User} on {Host}:{Port} — {Message}",
                config.User, config.Host, config.Port, ex.Message);
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "SMTP error sending {Context} via {Host}:{Port} as {User}",
                context, config.Host, config.Port, config.User);
            throw;
        }
        finally
        {
            try
            {
                using var disconnectCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await client.DisconnectAsync(true, disconnectCts.Token);
            }
            catch { /* best-effort disconnect */ }
        }
    }
}
