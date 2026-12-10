using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using OrthoFlowAI.Domain.Common;

namespace OrthoFlowAI.Api.Security;

/// <summary>
/// Patients log in with the same JWT as staff and carry their clinic's id, so the tenant
/// filter alone let a patient call /api/patients, /api/invoices … and read every patient
/// of the clinic. Patients may only use their portal (and login/refresh, and signed
/// photo links); everything else returns 403.
/// The system's own administrator runs clinics and subscriptions and never sees medical files:
/// a clinic's patients are the clinic's, and one stolen password must not open all of them.
/// </summary>
public sealed class PatientAccessFilter : IAuthorizationFilter
{
    private static readonly HashSet<string> AllowedForPatients = new(StringComparer.OrdinalIgnoreCase)
    {
        "PatientPortal",
        "Auth",
    };

    private static readonly HashSet<string> AllowedForSuperAdmin = new(StringComparer.OrdinalIgnoreCase)
    {
        "SuperAdminClinics",
        "SuperAdminOverview",
        "Clinics",
        "Subscriptions",
        "Payments",
        "Notifications",
        "Auth",
    };

    public void OnAuthorization(AuthorizationFilterContext context)
    {
        var user = context.HttpContext.User;
        if (user.Identity?.IsAuthenticated != true || context.ActionDescriptor is not ControllerActionDescriptor action)
            return;

        if (user.IsInRole("SuperAdmin"))
        {
            if (!AllowedForSuperAdmin.Contains(action.ControllerName) && !(action.ControllerName == "Photos" && action.ActionName == "GetFile"))
                context.Result = Refused("Patient files belong to their clinic. The system administrator can't open them.");
            return;
        }

        if (!user.IsInRole("Patient"))
            return;

        // Signed photo files are anonymous by design (the signature is the permission).
        if (action.ControllerName == "Photos" && action.ActionName == "GetFile")
            return;

        // Their own notifications: read and mark as read only (creating one targets any user).
        if (action.ControllerName == "Notifications"
            && (HttpMethods.IsGet(context.HttpContext.Request.Method) || HttpMethods.IsPut(context.HttpContext.Request.Method)))
            return;

        if (!AllowedForPatients.Contains(action.ControllerName))
        {
            context.Result = Refused("Not available for patient accounts.");
        }
    }

    private static ObjectResult Refused(string why) =>
        new(ApiResponse.FailResponse(why)) { StatusCode = StatusCodes.Status403Forbidden };
}
