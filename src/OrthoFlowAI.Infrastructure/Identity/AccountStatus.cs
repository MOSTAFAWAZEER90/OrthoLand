using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using OrthoFlowAI.Infrastructure.Data;

namespace OrthoFlowAI.Infrastructure.Identity;

/// <summary>
/// An access token stays valid for up to an hour, so a login that was stopped (staff who left, a
/// closed patient portal, a stopped clinic), signed out, or had its password changed would keep
/// working until it runs out. Every request asks here whether the session still works. The answer is
/// kept for a few seconds so it costs next to nothing, and is forgotten at once when something about
/// the account changes on this server.
/// </summary>
public static class AccountStatus
{
    /// <summary>Token claim: which password era the token belongs to.</summary>
    public const string StampClaim = "ses";

    private static readonly TimeSpan KeepFor = TimeSpan.FromSeconds(20);
    private static readonly ConcurrentDictionary<string, (bool Works, DateTime Until)> Known = new();
    private static readonly ConcurrentDictionary<string, DateTime> SignedOut = new();

    /// <summary>A fingerprint of the account's security stamp (the stamp itself stays on the server).</summary>
    public static string StampOf(string? securityStamp) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("session:" + securityStamp)))[..24];

    /// <summary>
    /// The login exists, is active, still belongs to the clinic written in its token, and its password
    /// hasn't changed since the token was issued.
    /// </summary>
    public static async Task<bool> WorksAsync(ApplicationDbContext db, string userId, string? tokenClinicId, string? tokenStamp, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var key = $"{userId}|{tokenClinicId}|{tokenStamp}";
        if (Known.TryGetValue(key, out var known) && known.Until > now) return known.Works;

        var user = await db.Users.AsNoTracking().Where(u => u.Id == userId)
            .Select(u => new { u.IsActive, u.ClinicId, u.SecurityStamp }).FirstOrDefaultAsync(ct);
        var works = user is { IsActive: true }
                    && (user.ClinicId ?? "") == (tokenClinicId ?? "")
                    && StampOf(user.SecurityStamp) == tokenStamp;

        if (Known.Count > 20_000) Known.Clear();
        Known[key] = (works, now + KeepFor);
        return works;
    }

    public static void Forget(string userId)
    {
        foreach (var key in Known.Keys)
            if (key.StartsWith(userId + "|", StringComparison.Ordinal)) Known.TryRemove(key, out _);
    }

    /// <summary>This one token was signed out: refuse it until it would have run out anyway.</summary>
    public static void SignOut(string? tokenId, DateTime expiresUtc)
    {
        if (string.IsNullOrEmpty(tokenId)) return;
        var now = DateTime.UtcNow;
        foreach (var old in SignedOut.Where(t => t.Value < now).Select(t => t.Key).ToList()) SignedOut.TryRemove(old, out _);
        SignedOut[tokenId] = expiresUtc;
    }

    public static bool IsSignedOut(string? tokenId) => !string.IsNullOrEmpty(tokenId) && SignedOut.ContainsKey(tokenId);
}
