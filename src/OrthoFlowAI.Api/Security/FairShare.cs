using System.Net;
using System.Security.Claims;
using System.Threading.RateLimiting;

namespace OrthoFlowAI.Api.Security;

/// <summary>
/// Each account gets a share of the server far above what a person can use, and no more: one account
/// that floods the site (a script, a stolen login) slows itself down, not the other clinics.
/// </summary>
public static class FairShare
{
    public const string SlowDownMessage = "Too many requests at once. Wait a moment and try again.";

    /// <summary>Requests of one account that run at the same time; the next ones queue.</summary>
    public const int AtOnce = 8;
    public const int Queue = 60;
    /// <summary>A burst, and what comes back every second.</summary>
    public const int Burst = 300;
    public const int PerSecond = 15;
    /// <summary>Per address. High: a whole clinic shares one, and each photo of a gallery is a request of its own.</summary>
    private const int AnonymousPerMinute = 3000;

    public static PartitionedRateLimiter<HttpContext> Create() => PartitionedRateLimiter.CreateChained(
        PartitionedRateLimiter.Create<HttpContext, string>(context => Who(context) switch
        {
            null => RateLimitPartition.GetNoLimiter("free"),
            { } who when who.StartsWith("ip:", StringComparison.Ordinal) => RateLimitPartition.GetFixedWindowLimiter(who,
                _ => new FixedWindowRateLimiterOptions { PermitLimit = AnonymousPerMinute, Window = TimeSpan.FromMinutes(1) }),
            { } who => RateLimitPartition.GetTokenBucketLimiter(who, _ => new TokenBucketRateLimiterOptions
            {
                TokenLimit = Burst, TokensPerPeriod = PerSecond, ReplenishmentPeriod = TimeSpan.FromSeconds(1), AutoReplenishment = true,
            }),
        }),
        PartitionedRateLimiter.Create<HttpContext, string>(context => Who(context) is { } who && !who.StartsWith("ip:", StringComparison.Ordinal)
            ? RateLimitPartition.GetConcurrencyLimiter(who, _ => new ConcurrencyLimiterOptions
            {
                PermitLimit = AtOnce, QueueLimit = Queue, QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            })
            : RateLimitPartition.GetNoLimiter("free")));

    /// <summary>The account, else the address; null for pages, live connections and this server itself.</summary>
    internal static string? Who(HttpContext context)
    {
        if (!context.Request.Path.StartsWithSegments("/api")) return null;
        if (context.User.FindFirstValue(ClaimTypes.NameIdentifier) is { Length: > 0 } userId) return "user:" + userId;
        var ip = context.Connection.RemoteIpAddress;
        return ip is null || IPAddress.IsLoopback(ip) ? null : "ip:" + ip;
    }
}
