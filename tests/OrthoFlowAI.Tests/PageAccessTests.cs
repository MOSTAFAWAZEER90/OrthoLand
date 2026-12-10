using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;

namespace OrthoFlowAI.Tests;

/// <summary>Which account may open which page. A new page must be put in one of these lists.</summary>
public class PageAccessTests
{
    private static readonly string[] Public =
        ["/", "/login", "/register", "/forgot-password", "/reset-password", "/error", "/not-found"];

    private static Dictionary<string, string?> Pages() =>
        typeof(OrthoFlowAI.Web.Components.Routes).Assembly.GetTypes()
            .SelectMany(t => t.GetCustomAttributes<RouteAttribute>(false)
                .Select(r => (r.Template, t.GetCustomAttribute<AuthorizeAttribute>()?.Roles)))
            .ToDictionary(x => x.Template.ToLowerInvariant(), x => x.Roles);

    [Fact]
    public void Every_page_that_isnt_public_names_its_roles() =>
        Assert.Empty(Pages().Where(p => string.IsNullOrEmpty(p.Value) && !Public.Contains(p.Key)).Select(p => p.Key));

    [Fact]
    public void A_patient_opens_only_the_portal() =>
        Assert.Equal(["/portal"], Pages().Where(p => p.Value?.Split(',').Contains("Patient") == true).Select(p => p.Key));

    [Theory]
    [InlineData("/activity", "ClinicOwner")]
    [InlineData("/subscription", "ClinicOwner")]
    [InlineData("/super-admin", "SuperAdmin")]
    [InlineData("/super-admin/activity", "SuperAdmin")]
    [InlineData("/super-admin/clinics/{id}", "SuperAdmin")]
    [InlineData("/file-requests", "ClinicOwner,Doctor")]
    public void Sensitive_pages_keep_their_roles(string page, string roles) => Assert.Equal(roles, Pages()[page]);

    [Fact]
    public void The_system_administrator_has_no_page_with_patient_files() =>
        Assert.Equal(["/settings", "/super-admin", "/super-admin/activity", "/super-admin/clinics/{id}"], Pages().Where(p => p.Value?.Split(',').Contains("SuperAdmin") == true).Select(p => p.Key).Order());
}
