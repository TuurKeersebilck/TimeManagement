using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using TimeManagementBackend.Data;
using TimeManagementBackend.Exceptions;
using TimeManagementBackend.Helpers;
using TimeManagementBackend.Models;
using TimeManagementBackend.Models.DTOs;

namespace TimeManagementBackend.Services;

public class PublicHolidayService(AppDbContext db, HttpClient httpClient, ILogger<PublicHolidayService> logger) : IPublicHolidayService
{
    private const string NagerBaseUrl = "https://date.nager.at/api/v3";

    // ─── Configuration ────────────────────────────────────────────────────────

    public async Task<AppConfigurationDto> GetConfigurationAsync(CancellationToken ct = default)
    {
        var config = await db.AppConfigurations.FirstOrDefaultAsync(ct);
        if (config == null)
            return new AppConfigurationDto
            {
                EnableAdjustmentRequestEmails = true,
                EnableMissedClockInEmails = true,
                EnableSettlementEmails = true,
                EnableVacationRequestEmails = true,
            };
        return ToConfigDto(config);
    }

    public async Task<IEnumerable<WorkdayTargetDto>> GetGlobalWorkdayTargetsAsync(CancellationToken ct = default)
    {
        return await db.WorkdayTargets
            .Where(t => t.UserId == null)
            .OrderBy(t => t.DayOfWeek)
            .Select(t => new WorkdayTargetDto { DayOfWeek = t.DayOfWeek, Hours = t.Hours })
            .ToListAsync(ct);
    }

    public async Task<IEnumerable<WorkdayTargetDto>> SetGlobalWorkdayTargetsAsync(
        IEnumerable<WorkdayTargetDto> targets, CancellationToken ct = default)
    {
        var rows = await WorkdayTargetHelper.UpsertWorkdayTargetsAsync(db, null, targets, ct);
        return rows.Select(t => new WorkdayTargetDto { DayOfWeek = t.DayOfWeek, Hours = t.Hours });
    }

    public async Task<AppConfigurationDto> SetNotificationEmailAsync(string? email, CancellationToken ct = default)
    {
        var normalized = string.IsNullOrWhiteSpace(email) ? null : email.Trim().ToLowerInvariant();

        var config = await db.AppConfigurations.FirstOrDefaultAsync(ct);
        if (config == null)
        {
            config = new AppConfiguration { NotificationEmail = normalized };
            db.AppConfigurations.Add(config);
        }
        else
        {
            config.NotificationEmail = normalized;
        }

        await db.SaveChangesAsync(ct);
        return ToConfigDto(config);
    }

    public async Task<AppConfigurationDto> SetCountryAsync(string countryCode, CancellationToken ct = default)
    {
        var normalized = countryCode.Trim().ToUpperInvariant();

        var config = await db.AppConfigurations.FirstOrDefaultAsync(ct);
        if (config == null)
        {
            config = new AppConfiguration { CountryCode = normalized };
            db.AppConfigurations.Add(config);
        }
        else
        {
            config.CountryCode = normalized;
        }

        await db.SaveChangesAsync(ct);

        // Eagerly refresh holidays for current and next year — best-effort, a fetch
        // failure here shouldn't block setting the country.
        var currentYear = DateTime.UtcNow.Year;
        await TryFetchAndStoreAsync(normalized, currentYear, ct);
        await TryFetchAndStoreAsync(normalized, currentYear + 1, ct);

        return ToConfigDto(config);
    }

    // ─── Holidays ─────────────────────────────────────────────────────────────

    public async Task<IEnumerable<PublicHolidayDto>> GetHolidaysAsync(int year, CancellationToken ct = default)
    {
        var config = await db.AppConfigurations.FirstOrDefaultAsync(ct);
        if (config?.CountryCode == null) return [];

        // Auto-fetch if nothing stored yet for this year. Only non-custom rows count —
        // an admin-added custom holiday alone shouldn't block the real auto-fetch forever.
        var exists = await db.PublicHolidays
            .AnyAsync(h => h.CountryCode == config.CountryCode && h.Year == year && !h.IsCustom, ct);
        // Every year asked for would be another request to the provider and more rows, so not any number.
        if (!exists && Math.Abs(year - DateTime.UtcNow.Year) <= 10)
            await TryFetchAndStoreAsync(config.CountryCode, year, ct);

        return await db.PublicHolidays
            .Where(h => h.CountryCode == config.CountryCode && h.Year == year)
            .OrderBy(h => h.Date)
            .Select(h => ToDto(h))
            .ToListAsync(ct);
    }

    public async Task<IEnumerable<PublicHolidayDto>> RefreshHolidaysAsync(int year, CancellationToken ct = default)
    {
        var config = await db.AppConfigurations.FirstOrDefaultAsync(ct)
            ?? throw new ResourceNotFoundException("No country configured.");

        if (config.CountryCode == null)
            throw new ResourceNotFoundException("No country configured.");

        await FetchAndStoreAsync(config.CountryCode, year, ct, preserveOverrides: false);
        return await GetHolidaysAsync(year, ct);
    }

    public async Task<PublicHolidayDto> AddCustomHolidayAsync(CreateHolidayDto dto, CancellationToken ct = default)
    {
        var config = await db.AppConfigurations.FirstOrDefaultAsync(ct)
            ?? throw new ResourceNotFoundException("No country configured.");

        if (!DateOnly.TryParse(dto.Date, out var date))
            throw new Exceptions.ValidationException("Invalid date format. Use YYYY-MM-DD.");

        var holiday = new PublicHoliday
        {
            Date = date,
            Name = dto.Name.Trim(),
            CountryCode = config.CountryCode ?? "CUSTOM",
            Year = date.Year,
            IsCustom = true,
        };

        db.PublicHolidays.Add(holiday);
        await db.SaveChangesAsync(ct);
        return ToDto(holiday);
    }

    public async Task<PublicHolidayDto> SetIsWorkingDayAsync(int id, bool isWorkingDay, CancellationToken ct = default)
    {
        var holiday = await db.PublicHolidays.FindAsync([id], ct)
            ?? throw new ResourceNotFoundException("Holiday not found.");

        holiday.IsWorkingDay = isWorkingDay;
        await db.SaveChangesAsync(ct);
        return ToDto(holiday);
    }

    public async Task DeleteHolidayAsync(int id, CancellationToken ct = default)
    {
        var holiday = await db.PublicHolidays.FindAsync([id], ct)
            ?? throw new ResourceNotFoundException("Holiday not found.");

        db.PublicHolidays.Remove(holiday);
        await db.SaveChangesAsync(ct);
    }

    // ─── Available countries ──────────────────────────────────────────────────

    public async Task<IEnumerable<AvailableCountryDto>> GetAvailableCountriesAsync(CancellationToken ct = default)
    {
        try
        {
            var countries = await httpClient.GetFromJsonAsync<List<NagerCountryDto>>(
                $"{NagerBaseUrl}/AvailableCountries", ct);

            if (countries == null) return [];
            return countries.Select(c => new AvailableCountryDto
            {
                CountryCode = c.CountryCode,
                Name = c.Name,
            }).OrderBy(c => c.Name);
        }
        catch
        {
            return [];
        }
    }

    // ─── Internals ────────────────────────────────────────────────────────────

    /// <summary>Best-effort wrapper for auto-fetch call sites — logs and swallows failures
    /// instead of breaking the caller's request.</summary>
    private async Task TryFetchAndStoreAsync(string countryCode, int year, CancellationToken ct, bool preserveOverrides = true)
    {
        try
        {
            await FetchAndStoreAsync(countryCode, year, ct, preserveOverrides);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Auto-fetch of public holidays failed for {CountryCode} {Year}.", countryCode, year);
        }
    }

    /// <param name="preserveOverrides">
    /// When true (auto-fetch), existing IsWorkingDay values are preserved so admin changes survive.
    /// When false (explicit refresh), always re-derive from the API Types field.
    /// </param>
    /// <exception cref="ValidationException">The provider request failed, or returned no data —
    /// callers that need failures surfaced (RefreshHolidaysAsync) let this propagate; auto-fetch
    /// call sites go through TryFetchAndStoreAsync instead.</exception>
    private async Task FetchAndStoreAsync(string countryCode, int year, CancellationToken ct, bool preserveOverrides = true)
    {
        List<NagerHolidayDto>? nagerHolidays;
        try
        {
            nagerHolidays = await httpClient.GetFromJsonAsync<List<NagerHolidayDto>>(
                $"{NagerBaseUrl}/PublicHolidays/{year}/{countryCode}", ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new ValidationException(
                $"Couldn't reach the holiday provider for {countryCode} {year}: {ex.Message}");
        }

        // A null or empty response is indistinguishable from "this country has no holidays this
        // year", which never happens in practice — treat it as a failed fetch rather than wiping
        // out whatever holidays are already stored with nothing to replace them.
        if (nagerHolidays == null || nagerHolidays.Count == 0)
            throw new ValidationException(
                $"The holiday provider returned no holidays for {countryCode} {year}.");

        var existing = await db.PublicHolidays
            .Where(h => h.CountryCode == countryCode && h.Year == year && !h.IsCustom)
            .ToListAsync(ct);

        // On explicit refresh, always use the API-derived defaults.
        // On auto-fetch, preserve any admin overrides so they survive incidental re-fetches.
        var overrides = preserveOverrides
            ? existing.ToDictionary(h => h.Date, h => h.IsWorkingDay)
            : [];

        db.PublicHolidays.RemoveRange(existing);

        var entities = nagerHolidays.Select(h =>
        {
            var date = DateOnly.Parse(h.Date);
            // Non-public holidays (Optional, Bank, Observance, etc.) default to working days.
            var apiDefault = !h.Types.Contains("Public", StringComparer.OrdinalIgnoreCase);
            return new PublicHoliday
            {
                Date = date,
                Name = h.LocalName,
                CountryCode = countryCode,
                Year = year,
                IsCustom = false,
                IsWorkingDay = overrides.TryGetValue(date, out var ov) ? ov : apiDefault,
            };
        });

        db.PublicHolidays.AddRange(entities);
        await db.SaveChangesAsync(ct);
    }

    public async Task<AppConfigurationDto> SetNotificationTogglesAsync(bool enableAdjustmentRequestEmails, bool enableMissedClockInEmails, bool? enableSettlementEmails = null, bool? enableVacationRequestEmails = null, CancellationToken ct = default)
    {
        var config = await db.AppConfigurations.FirstOrDefaultAsync(ct);
        if (config == null)
        {
            config = new AppConfiguration
            {
                EnableAdjustmentRequestEmails = enableAdjustmentRequestEmails,
                EnableMissedClockInEmails = enableMissedClockInEmails,
                EnableSettlementEmails = enableSettlementEmails ?? true,
                EnableVacationRequestEmails = enableVacationRequestEmails ?? true,
            };
            db.AppConfigurations.Add(config);
        }
        else
        {
            config.EnableAdjustmentRequestEmails = enableAdjustmentRequestEmails;
            config.EnableMissedClockInEmails = enableMissedClockInEmails;
            if (enableSettlementEmails is { } settlementEmails)
                config.EnableSettlementEmails = settlementEmails;
            if (enableVacationRequestEmails is { } vacationRequestEmails)
                config.EnableVacationRequestEmails = vacationRequestEmails;
        }

        await db.SaveChangesAsync(ct);
        return ToConfigDto(config);
    }

    public async Task<AppConfigurationDto> SetMinimumBreakMinutesAsync(int? minutes, CancellationToken ct = default)
    {
        var config = await db.AppConfigurations.FirstOrDefaultAsync(ct);
        if (config == null)
        {
            config = new AppConfiguration { MinimumBreakMinutes = minutes };
            db.AppConfigurations.Add(config);
        }
        else
        {
            config.MinimumBreakMinutes = minutes;
        }

        await db.SaveChangesAsync(ct);
        return ToConfigDto(config);
    }

    private static AppConfigurationDto ToConfigDto(AppConfiguration c) => new()
    {
        CountryCode = c.CountryCode,
        NotificationEmail = c.NotificationEmail,
        EnableAdjustmentRequestEmails = c.EnableAdjustmentRequestEmails,
        EnableMissedClockInEmails = c.EnableMissedClockInEmails,
        EnableSettlementEmails = c.EnableSettlementEmails,
        EnableVacationRequestEmails = c.EnableVacationRequestEmails,
        MinimumBreakMinutes = c.MinimumBreakMinutes,
    };

    private static PublicHolidayDto ToDto(PublicHoliday h) => new()
    {
        Id = h.Id,
        Date = h.Date.ToString("yyyy-MM-dd"),
        Name = h.Name,
        IsCustom = h.IsCustom,
        IsWorkingDay = h.IsWorkingDay,
    };
}
