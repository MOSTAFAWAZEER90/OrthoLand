using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using OrthoFlowAI.Api.Security;

namespace OrthoFlowAI.Tests;

public class PatientAccessFilterTests
{
    private static AuthorizationFilterContext Run(string role, string controller, string action = "Get", string method = "GET")
    {
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Role, role) }, "Test")),
        };
        http.Request.Method = method;
        var descriptor = new ControllerActionDescriptor { ControllerName = controller, ActionName = action };
        var context = new AuthorizationFilterContext(
            new ActionContext(http, new RouteData(), descriptor), new List<IFilterMetadata>());
        new PatientAccessFilter().OnAuthorization(context);
        return context;
    }

    [Theory]
    [InlineData("Patients")]
    [InlineData("Invoices")]
    [InlineData("Appointments")]
    [InlineData("Lookups")]
    public void Patients_cannot_call_staff_endpoints(string controller)
    {
        var result = Assert.IsType<ObjectResult>(Run("Patient", controller).Result);
        Assert.Equal(StatusCodes.Status403Forbidden, result.StatusCode);
    }

    [Theory]
    [InlineData("PatientPortal", "Get")]
    [InlineData("Auth", "Refresh")]
    [InlineData("Photos", "GetFile")]
    public void Patients_can_use_their_portal(string controller, string action)
    {
        Assert.Null(Run("Patient", controller, action).Result);
    }

    [Fact]
    public void Staff_are_not_affected()
    {
        Assert.Null(Run("ClinicOwner", "Patients").Result);
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("PUT")]
    public void Patients_can_read_their_notifications(string method)
    {
        Assert.Null(Run("Patient", "Notifications", "GetAll", method).Result);
    }

    [Fact]
    public void Patients_cannot_create_notifications()
    {
        var result = Assert.IsType<ObjectResult>(Run("Patient", "Notifications", "Create", "POST").Result);
        Assert.Equal(StatusCodes.Status403Forbidden, result.StatusCode);
    }

    /// <summary>Any controller added later is closed to the system administrator until it is allowed by name.</summary>
    [Fact]
    public void The_system_administrator_opens_clinic_management_only()
    {
        var open = typeof(PatientAccessFilter).Assembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract)
            .Select(t => t.Name.Replace("Controller", ""))
            .Where(name => Run("SuperAdmin", name).Result is null)
            .Order();
        Assert.Equal(["Auth", "Clinics", "Notifications", "Payments", "Subscriptions", "SuperAdminClinics", "SuperAdminOverview"], open);
    }
}
