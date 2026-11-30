using Microsoft.EntityFrameworkCore;
using TimeManagementBackend.Models;

namespace TimeManagementBackend.Services;

/// <summary>
/// Hands out the per-user calendar color slot. The slot count must match the
/// <c>--employee-color-N</c> palette in <c>frontend/src/style.css</c>.
/// </summary>
public static class EmployeeColorSlots
{
    public const int Count = 12;

    /// <summary>
    /// The least-used slot among active users (lowest index wins a tie), so colors
    /// stay distinct until the team is larger than the palette.
    /// </summary>
    public static async Task<int> NextFreeAsync(IQueryable<User> users, string? excludeUserId = null, CancellationToken ct = default)
    {
        var taken = await users
            .Where(u => !u.IsDisabled && u.Id != excludeUserId)
            .Select(u => u.ColorSlot)
            .ToListAsync(ct);

        var usage = new int[Count];
        foreach (var slot in taken)
            if (slot >= 0 && slot < Count) usage[slot]++;

        var best = 0;
        for (var i = 1; i < Count; i++)
            if (usage[i] < usage[best]) best = i;
        return best;
    }
}
