using TimeManagementBackend.Models;
using TimeManagementBackend.Models.DTOs;

namespace TimeManagementBackend.Services;

public interface IAdminService
{
    Task<IEnumerable<AdminDaySummaryDto>> GetAllDaySummariesAsync(string? userId = null, DateOnly? dateFrom = null, DateOnly? dateTo = null, CancellationToken ct = default);
    Task<TimeLogSummaryDto> GetTimeLogSummaryAsync(string? userId = null, DateOnly? dateFrom = null, DateOnly? dateTo = null, CancellationToken ct = default);
    Task<IEnumerable<EmployeeDto>> GetEmployeesAsync(UserRole? role = null, CancellationToken ct = default);
    Task DisableEmployeeAsync(string userId, CancellationToken ct = default);
    Task EnableEmployeeAsync(string userId, CancellationToken ct = default);
    Task DeleteEmployeeAsync(string userId, CancellationToken ct = default);

    // Vacation types
    Task<IEnumerable<VacationTypeDto>> GetVacationTypesAsync(CancellationToken ct = default);
    Task<VacationTypeDto> CreateVacationTypeAsync(VacationTypeFormDto dto, CancellationToken ct = default);
    Task<VacationTypeDto> UpdateVacationTypeAsync(int id, VacationTypeFormDto dto, CancellationToken ct = default);
    Task DeleteVacationTypeAsync(int id, CancellationToken ct = default);

    // Employee vacation balances
    Task<IEnumerable<EmployeeVacationBalanceDto>> GetEmployeeBalancesAsync(string userId, CancellationToken ct = default);
    Task<EmployeeVacationBalanceDto> AssignVacationTypeAsync(string userId, AssignVacationTypeDto dto, CancellationToken ct = default);
    Task<EmployeeVacationBalanceDto> UpdateEmployeeBalanceAsync(int balanceId, UpdateVacationBalanceDto dto, CancellationToken ct = default);
    Task RemoveEmployeeVacationTypeAsync(int balanceId, CancellationToken ct = default);

    // Vacation overview (admin calendar)
    Task<IEnumerable<AdminVacationDayDto>> GetAllVacationDaysAsync(string? userId = null, int? vacationTypeId = null, int? year = null, int? month = null, bool excludeDisabledUsers = false, CancellationToken ct = default);

    // Payroll export
    Task<string> GeneratePayrollCsvAsync(int year, int month, string? userId = null, CancellationToken ct = default);

    // Working hours targets
    Task<EmployeeTargetDto> GetEmployeeTargetAsync(string userId, CancellationToken ct = default);
    Task<EmployeeTargetDto> SetEmployeeTargetAsync(string userId, SetEmployeeTargetDto dto, CancellationToken ct = default);
    /// <summary>WFH as the employee's clock-in switch would start for that day: what's set for the day, else (from today on) their default WFH weekdays.</summary>
    Task<WorkFromHomeDto> GetWorkFromHomeAsync(string userId, DateOnly date, CancellationToken ct = default);
    Task<IEnumerable<WeekSummaryDto>> GetEmployeeWeeklySummaryAsync(string userId, int weeks, CancellationToken ct = default);

    // Workday targets (per-employee schedule)
    Task<IEnumerable<WorkdayTargetDto>> GetEmployeeWorkdayTargetsAsync(string userId, CancellationToken ct = default);
    Task<IEnumerable<WorkdayTargetDto>> SetEmployeeWorkdayTargetsAsync(string userId, IEnumerable<WorkdayTargetDto> targets, CancellationToken ct = default);

    // Time bank adjustments
    Task<IEnumerable<TimeBankAdjustmentDto>> GetTimeBankAdjustmentsAsync(string userId, int? year, int? month, CancellationToken ct = default);
    Task<TimeBankAdjustmentDto> CreateTimeBankAdjustmentAsync(string userId, CreateTimeBankAdjustmentDto dto, string adminUserId, CancellationToken ct = default);
    Task DeleteTimeBankAdjustmentAsync(int id, CancellationToken ct = default);
}
