using System.Security.Claims;
using OrthoFlowAI.Domain.Common;
using OrthoFlowAI.Infrastructure.Data;
using OrthoFlowAI.Infrastructure.Identity;

namespace OrthoFlowAI.Api.Middleware;

/// <summary>
/// Reads the clinic id from the authenticated user's JWT and scopes the request's
/// DbContext to it. Must be registered AFTER UseAuthentication(), otherwise
/// context.User is still anonymous and no tenant is ever applied.
/// </summary>
public class TenantMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<TenantMiddleware> _logger;

    public TenantMiddleware(RequestDelegate next, ILogger<TenantMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (context.User.Identity?.IsAuthenticated == true)
        {
            var clinicId = context.User.FindFirstValue("ClinicId")
                           ?? context.User.FindFirstValue("clinic_id")
                           ?? context.User.FindFirstValue("TenantId");

            // A login that was stopped ends now, not when its token runs out.
            var accountId = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!string.IsNullOrEmpty(accountId) && (AccountStatus.IsSignedOut(context.User.FindFirstValue("jti"))
                || !await AccountStatus.WorksAsync(context.RequestServices.GetRequiredService<ApplicationDbContext>(),
                    accountId, clinicId, context.User.FindFirstValue(AccountStatus.StampClaim), context.RequestAborted)))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(ApiResponse.FailResponse("Your session has ended. Please sign in again."));
                return;
            }

            if (!string.IsNullOrEmpty(clinicId))
            {
                context.Items["ClinicId"] = clinicId;

                // Must be the request-scoped DbContext (the same instance the
                // controllers/services receive), not one from a new scope.
                var dbContext = context.RequestServices.GetRequiredService<ApplicationDbContext>();
                dbContext.SetClinicId(clinicId);

                _logger.LogDebug("Tenant context set for ClinicId: {ClinicId}", clinicId);
            }

            // A doctor (who isn't also the owner) sees only their own patients.
            var signedInUser = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!string.IsNullOrEmpty(signedInUser) && context.User.IsInRole("Doctor")
                && !context.User.IsInRole("ClinicOwner") && !context.User.IsInRole("SuperAdmin"))
            {
                await context.RequestServices.GetRequiredService<ApplicationDbContext>()
                    .ApplyDoctorScopeAsync(signedInUser, context.RequestAborted);
            }

            // Changes saved during this request are written to the activity log under this user.
            var userId = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!string.IsNullOrEmpty(userId))
            {
                // The web app calls the API from the same server, so a loopback address says nothing.
                var ip = context.Connection.RemoteIpAddress;
                var shownIp = ip is null || System.Net.IPAddress.IsLoopback(ip) ? null : ip.ToString();
                context.RequestServices.GetRequiredService<ApplicationDbContext>()
                    .SetAuditActor(new AuditActor(userId, shownIp, context.Request.Headers.UserAgent.ToString()));
            }
        }

        await _next(context);
    }
}
