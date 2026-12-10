using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using OrthoFlowAI.Infrastructure.Data;

namespace OrthoFlowAI.Infrastructure.Identity;

/// <summary>
/// An access token stays valid for up to an hour, so a login that was stopped (staff who left, a
/// closed patient portal, a stopped clinic) would keep working until it runs out. Every request
/// asks here whether the account still works. The answer is kept for a few seconds so it costs
/// next to nothing, and is forgotten at once when an account is stopped or started on this server.
/// </summary>
public static class AccountStatus
{
    private static readonly TimeSpan KeepFor = TimeSpan.FromSeconds(20);
    private static readonly ConcurrentDictionary<string, (bool Works, DateTime Until)> Known = new();

    /// <summary>The login exists, is active, and still belongs to the clinic written in its token.</summary>
    public static async Task<bool> WorksAsync(ApplicationDbContext db, string userId, string? tokenClinicId, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var key = $"{userId}|{tokenClinicId}";
        if (Known.TryGetValue(key, out var known) && known.Until > now) return known.Works;

        var user = await db.Users.AsNoTracking().Where(u => u.Id == userId)
            .Select(u => new { u.IsActive, u.ClinicId }).FirstOrDefaultAsync(ct);
        var works = user is { IsActive: true } && (user.ClinicId ?? "") == (tokenClinicId ?? "");

        if (Known.Count > 20_000) Known.Clear();
        Known[key] = (works, now + KeepFor);
        return works;
    }

    public static void Forget(string userId)
    {
        foreach (var key in Known.Keys)
            if (key.StartsWith(userId + "|", StringComparison.Ordinal)) Known.TryRemove(key, out _);
    }
}
