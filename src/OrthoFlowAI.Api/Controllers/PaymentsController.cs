using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OrthoFlowAI.Application.DTOs;
using OrthoFlowAI.Domain.Common;
using OrthoFlowAI.Domain.Entities;
using OrthoFlowAI.Infrastructure.Services;

namespace OrthoFlowAI.Api.Controllers;

/// <summary>
/// Online subscription renewal through Paymob. The owner starts a payment here and pays on Paymob's page;
/// Paymob then tells us the result (signed). Card details never touch this site.
/// </summary>
[ApiController]
[Route("api/payments")]
public class PaymentsController : ControllerBase
{
    private readonly SubscriptionPaymentService _payments;
    private readonly PaymobClient _paymob;
    private readonly IConfiguration _configuration;
    private readonly IWebHostEnvironment _env;
    private readonly ILogger<PaymentsController> _logger;

    public PaymentsController(SubscriptionPaymentService payments, PaymobClient paymob, IConfiguration configuration,
        IWebHostEnvironment env, ILogger<PaymentsController> logger)
    {
        _payments = payments;
        _paymob = paymob;
        _configuration = configuration;
        _env = env;
        _logger = logger;
    }

    private string? ClinicId => HttpContext.Items["ClinicId"]?.ToString();

    /// <summary>The site's public address, for Paymob's callback and return links.</summary>
    private string? SiteUrl()
    {
        var site = _configuration["ApiSettings:BaseUrl"];
        if (!string.IsNullOrWhiteSpace(site)) return site.TrimEnd('/');
        return _env.IsDevelopment() ? $"{Request.Scheme}://{Request.Host}" : null;
    }

    [HttpGet("options")]
    [Authorize(Roles = "ClinicOwner")]
    [ProducesResponseType(typeof(ApiResponse<SubscriptionPaymentOptions>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Options(CancellationToken ct)
    {
        if (string.IsNullOrEmpty(ClinicId)) return BadRequest(ApiResponse.FailResponse("Clinic context not found"));
        return Ok(ApiResponse<SubscriptionPaymentOptions>.SuccessResponse(await _payments.GetOptionsAsync(ClinicId, ct)));
    }

    [HttpPost("subscription")]
    [Authorize(Roles = "ClinicOwner")]
    [ProducesResponseType(typeof(ApiResponse<StartSubscriptionPaymentResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Start([FromBody] StartSubscriptionPaymentRequest request, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(ClinicId)) return BadRequest(ApiResponse.FailResponse("Clinic context not found"));
        var site = SiteUrl();
        if (site is null)
        {
            _logger.LogError("ApiSettings:BaseUrl is not set, so Paymob can't be told where to send the result.");
            return BadRequest(ApiResponse.FailResponse("Online payment isn't available yet. Contact us to renew."));
        }

        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";
        var (started, error) = await _payments.StartAsync(ClinicId, userId, request.Months, site, ct);
        return started is null
            ? BadRequest(ApiResponse.FailResponse(error ?? "Something went wrong. Try again."))
            : Ok(ApiResponse<StartSubscriptionPaymentResponse>.SuccessResponse(started));
    }

    [HttpGet("mine")]
    [Authorize(Roles = "ClinicOwner")]
    [ProducesResponseType(typeof(ApiResponse<List<SubscriptionPaymentInfo>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Mine(CancellationToken ct)
    {
        if (string.IsNullOrEmpty(ClinicId)) return BadRequest(ApiResponse.FailResponse("Clinic context not found"));
        return Ok(ApiResponse<List<SubscriptionPaymentInfo>>.SuccessResponse(await _payments.HistoryAsync(ClinicId, 50, ct)));
    }

    /// <summary>Every clinic's online payments, newest first.</summary>
    [HttpGet]
    [Authorize(Roles = "SuperAdmin")]
    [ProducesResponseType(typeof(ApiResponse<List<SubscriptionPaymentInfo>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> All([FromQuery] int take = 100, CancellationToken ct = default) =>
        Ok(ApiResponse<List<SubscriptionPaymentInfo>>.SuccessResponse(await _payments.HistoryAsync(null, take, ct)));

    /// <summary>Paymob's server-to-server "transaction processed" callback. Trusted only with a valid HMAC.</summary>
    [HttpPost("paymob/callback")]
    [AllowAnonymous]
    public async Task<IActionResult> PaymobCallback([FromQuery] string? hmac, CancellationToken ct)
    {
        using var reader = new StreamReader(Request.Body);
        var body = await reader.ReadToEndAsync(ct);
        var result = _paymob.ReadCallback(body, hmac);
        if (result is null) return BadRequest();

        await _payments.ApplyAsync(result, ct);
        return Ok(); // Paymob retries until it gets a 200
    }

    /// <summary>The owner's browser coming back from Paymob: apply the (signed) result and show it on "My subscription".</summary>
    [HttpGet("paymob/return")]
    [AllowAnonymous]
    public async Task<IActionResult> PaymobReturn(CancellationToken ct)
    {
        var query = Request.Query.ToDictionary(q => q.Key, q => (string?)q.Value.ToString());
        var result = _paymob.ReadReturn(query);

        var outcome = "unknown";
        if (result is not null && await _payments.ApplyAsync(result, ct) is { } payment)
        {
            outcome = payment.Status switch
            {
                SubscriptionPaymentStatus.Paid => "paid",
                SubscriptionPaymentStatus.Failed => "failed",
                _ => "pending",
            };
        }
        return Redirect($"/subscription?payment={outcome}");
    }
}
