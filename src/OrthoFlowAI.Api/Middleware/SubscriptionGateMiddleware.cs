using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using OrthoFlowAI.Domain.Common;
using OrthoFlowAI.Domain.Enums;
using OrthoFlowAI.Infrastructure.Data;
using OrthoFlowAI.Infrastructure.Services;

namespace OrthoFlowAI.Api.Middleware;

/// <summary>
/// Once a clinic's subscription has ended (or the clinic is stopped), its users can't keep working with a
/// token they already had. The owner may still reach "My subscription" and online payment, to renew.
/// Runs after TenantMiddleware.
/// </summary>
public class SubscriptionGateMiddleware
{
    /// <summary>Always reachable (sign in, sign out, refresh, password).</summary>
    private static readonly string[] OpenPaths = ["/api/auth"];

    /// <summary>What the owner of an ended clinic may still use: see the subscription and pay.</summary>
    private static readonly string[] RenewPaths = ["/api/subscriptions/mine", "/api/payments/options", "/api/payments/subscription", "/api/payments/mine"];

    private readonly RequestDelegate _next;

    public SubscriptionGateMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path.Value ?? "";
        var clinicId = context.Items["ClinicId"]?.ToString();
        if (string.IsNullOrEmpty(clinicId) || !path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase)
            || context.User.IsInRole(nameof(UserRole.SuperAdmin))
            || OpenPaths.Any(p => path.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
        {
            await _next(context);
            return;
        }

        var db = context.RequestServices.GetRequiredService<ApplicationDbContext>();
        var clinic = await db.Clinics.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.Id == clinicId)
            .Select(c => new
            {
                c.IsActive,
                c.IsDeleted,
                c.SubscriptionStatus,
                End = db.Subscriptions.IgnoreQueryFilters()
                    .Where(s => s.ClinicId == c.Id && !s.IsDeleted)
                    .Max(s => s.EndDate),
            })
            .FirstOrDefaultAsync(context.RequestAborted);

        if (clinic is null || clinic.IsDeleted || !clinic.IsActive)
        {
            await Refuse(context, StatusCodes.Status403Forbidden, AuthService.ClinicStoppedMessage);
            return;
        }

        var ended = Enum.TryParse<SubscriptionStatus>(clinic.SubscriptionStatus, out var status)
                    && SubscriptionRules.HasEnded(status, clinic.End, DateTime.UtcNow);
        var renewing = context.User.IsInRole(nameof(UserRole.ClinicOwner))
                       && RenewPaths.Any(p => path.StartsWith(p, StringComparison.OrdinalIgnoreCase));
        if (ended && !renewing)
        {
            await Refuse(context, StatusCodes.Status402PaymentRequired, AuthService.SubscriptionEndedMessage);
            return;
        }

        await _next(context);
    }

    private static Task Refuse(HttpContext context, int status, string message)
    {
        context.Response.StatusCode = status;
        return context.Response.WriteAsJsonAsync(ApiResponse.FailResponse(message));
    }
}
