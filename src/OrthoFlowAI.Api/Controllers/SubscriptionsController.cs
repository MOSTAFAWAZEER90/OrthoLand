using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using OrthoFlowAI.Application.DTOs;
using OrthoFlowAI.Application.Services;
using OrthoFlowAI.Domain.Common;
using OrthoFlowAI.Infrastructure.Data;
using OrthoFlowAI.Infrastructure.Services;

namespace OrthoFlowAI.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class SubscriptionsController : ControllerBase
{
    private readonly ISubscriptionService _subscriptionService;
    private readonly ILogger<SubscriptionsController> _logger;
    private readonly ApplicationDbContext _db;
    private readonly IConfiguration _configuration;

    public SubscriptionsController(ISubscriptionService subscriptionService, ILogger<SubscriptionsController> logger,
        ApplicationDbContext db, IConfiguration configuration)
    {
        _subscriptionService = subscriptionService;
        _logger = logger;
        _db = db;
        _configuration = configuration;
    }

    /// <summary>
    /// The logged-in clinic's own subscription: plan, days left, usage, and who to contact to renew.
    /// </summary>
    [HttpGet("mine")]
    [Authorize(Roles = "ClinicOwner,Doctor,Receptionist,Assistant")]
    [ProducesResponseType(typeof(ApiResponse<MySubscriptionInfo>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMine()
    {
        var clinicId = HttpContext.Items["ClinicId"]?.ToString();
        if (string.IsNullOrEmpty(clinicId))
            return BadRequest(ApiResponse.FailResponse("Clinic context not found"));

        var clinic = await _db.Clinics.FirstOrDefaultAsync(c => c.Id == clinicId);
        if (clinic is null)
            return NotFound(ApiResponse.FailResponse("Clinic not found"));

        var sub = await _db.Subscriptions
            .Where(x => x.ClinicId == clinicId && !x.IsDeleted)
            .OrderByDescending(x => x.EndDate)
            .FirstOrDefaultAsync();
        var now = DateTime.UtcNow;

        var info = new MySubscriptionInfo
        {
            ClinicName = clinic.Name,
            Plan = sub?.Plan.ToString() ?? clinic.SubscriptionPlan ?? "",
            Status = clinic.SubscriptionStatus ?? sub?.Status.ToString() ?? "",
            StartDate = sub?.StartDate,
            EndDate = sub?.EndDate,
            DaysLeft = SubscriptionRules.DaysLeft(sub?.EndDate, now),
            GraceDays = SubscriptionRules.GraceDays,
            WarnDays = SubscriptionRules.WarnDays,
            Amount = sub?.Amount ?? 0,
            BillingPeriod = sub?.BillingPeriod.ToString() ?? "",
            MaxPatients = sub?.MaxPatients ?? -1,
            MaxStaff = sub?.MaxStaff ?? -1,
            MaxBranches = sub?.MaxBranches ?? -1,
            Patients = await _db.Patients.CountAsync(p => p.ClinicId == clinicId && !p.IsDeleted),
            Staff = await _db.Staff.CountAsync(x => x.ClinicId == clinicId && !x.IsDeleted),
            Branches = await _db.Branches.CountAsync(b => b.ClinicId == clinicId && !b.IsDeleted),
            SupportWhatsApp = NullIfEmpty(_configuration["Support:WhatsApp"]),
            SupportEmail = NullIfEmpty(_configuration["Support:Email"]),
        };
        return Ok(ApiResponse<MySubscriptionInfo>.SuccessResponse(info));
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>
    /// Get available subscription plans
    /// </summary>
    [HttpGet("plans")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(ApiResponse<List<SubscriptionPlanResponse>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetPlans()
    {
        var result = await _subscriptionService.GetAvailablePlansAsync();
        return Ok(result);
    }

    /// <summary>
    /// Get current clinic's subscription status
    /// </summary>
    [HttpGet("status")]
    [Authorize(Roles = "ClinicOwner")]
    [ProducesResponseType(typeof(ApiResponse<ClinicSubscriptionStatusResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetStatus()
    {
        var clinicId = HttpContext.Items["ClinicId"]?.ToString() ?? string.Empty;
        if (string.IsNullOrEmpty(clinicId))
        {
            return BadRequest(ApiResponse.FailResponse("Clinic context not found"));
        }

        _logger.LogInformation("Getting subscription status for clinic: {ClinicId}", clinicId);
        var result = await _subscriptionService.GetSubscriptionStatusAsync(clinicId);
        return Ok(result);
    }

    /// <summary>
    /// Create a Stripe checkout session for subscription upgrade
    /// </summary>
    [HttpPost("checkout")]
    [Authorize(Roles = "ClinicOwner")]
    [ProducesResponseType(typeof(ApiResponse<SubscriptionCheckoutResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> CreateCheckout([FromBody] CreateCheckoutRequest request)
    {
        var clinicId = HttpContext.Items["ClinicId"]?.ToString() ?? string.Empty;
        if (string.IsNullOrEmpty(clinicId))
        {
            return BadRequest(ApiResponse.FailResponse("Clinic context not found"));
        }

        _logger.LogInformation("Creating checkout session for clinic: {ClinicId}, plan: {PriceId}", clinicId, request.PriceId);

        var successUrl = request.SuccessUrl ?? $"{request.BaseUrl}/settings?subscription=success";
        var cancelUrl = request.CancelUrl ?? $"{request.BaseUrl}/settings?subscription=cancelled";

        var result = await _subscriptionService.CreateCheckoutSessionAsync(clinicId, request.PriceId, successUrl, cancelUrl);

        if (!result.Success)
        {
            return BadRequest(result);
        }

        return Ok(result);
    }

    /// <summary>
    /// Create a Stripe billing portal session
    /// </summary>
    [HttpPost("portal")]
    [Authorize(Roles = "ClinicOwner")]
    [ProducesResponseType(typeof(ApiResponse<SubscriptionPortalResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> CreatePortal([FromBody] CreatePortalRequest request)
    {
        var clinicId = HttpContext.Items["ClinicId"]?.ToString() ?? string.Empty;
        if (string.IsNullOrEmpty(clinicId))
        {
            return BadRequest(ApiResponse.FailResponse("Clinic context not found"));
        }

        _logger.LogInformation("Creating billing portal session for clinic: {ClinicId}", clinicId);

        var returnUrl = request.ReturnUrl ?? $"{request.BaseUrl}/settings";
        var result = await _subscriptionService.CreateBillingPortalSessionAsync(clinicId, returnUrl);

        if (!result.Success)
        {
            return BadRequest(result);
        }

        return Ok(result);
    }

    /// <summary>
    /// Stripe webhook endpoint
    /// </summary>
    [HttpPost("webhook")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Webhook()
    {
        using var reader = new StreamReader(Request.Body);
        var json = await reader.ReadToEndAsync();
        var signature = Request.Headers["Stripe-Signature"].ToString();

        _logger.LogInformation("Received Stripe webhook");

        var result = await _subscriptionService.HandleWebhookAsync(json, signature);

        if (!result.Success)
        {
            _logger.LogWarning("Webhook processing failed: {Message}", result.Message);
            return BadRequest(result);
        }

        return Ok(result);
    }
}

public class CreateCheckoutRequest
{
    public string PriceId { get; set; } = string.Empty;
    public string SuccessUrl { get; set; } = string.Empty;
    public string CancelUrl { get; set; } = string.Empty;
    public string BaseUrl { get; set; } = string.Empty;
}

public class CreatePortalRequest
{
    public string ReturnUrl { get; set; } = string.Empty;
    public string BaseUrl { get; set; } = string.Empty;
}