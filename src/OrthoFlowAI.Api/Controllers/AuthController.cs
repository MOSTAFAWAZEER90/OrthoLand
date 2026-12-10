using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using ResetPasswordRequest = OrthoFlowAI.Application.DTOs.ResetPasswordRequest;
using OrthoFlowAI.Api.Hubs;
using OrthoFlowAI.Application.DTOs;
using OrthoFlowAI.Domain.Common;
using OrthoFlowAI.Infrastructure.Services;
using AuthRegisterRequest = OrthoFlowAI.Application.DTOs.RegisterRequest;
using AuthLoginRequest = OrthoFlowAI.Application.DTOs.LoginRequest;
using InfraLoginRequest = OrthoFlowAI.Infrastructure.Services.LoginRequest;

namespace OrthoFlowAI.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class AuthController : ControllerBase
{
    private readonly IAuthService _authService;
    private readonly IEmailService _emailService;
    private readonly ILogger<AuthController> _logger;
    private readonly IConfiguration _configuration;
    private readonly IWebHostEnvironment _environment;

    public AuthController(
        IAuthService authService,
        IEmailService emailService,
        ILogger<AuthController> logger,
        IConfiguration configuration,
        IWebHostEnvironment environment)
    {
        _authService = authService;
        _emailService = emailService;
        _logger = logger;
        _configuration = configuration;
        _environment = environment;
    }

    /// <summary>
    /// A doctor signs up: opens their own practice (new clinic) with a free trial.
    /// </summary>
    [HttpPost("register")]
    [EnableRateLimiting("signup")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(ApiResponse<AuthResult>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Register([FromBody] AuthRegisterRequest request)
    {
        _logger.LogInformation("Doctor sign-up attempt for email: {Email}", request.Email);

        var result = await _authService.SignUpDoctorAsync(new DoctorSignUp
        {
            Email = request.Email,
            Password = request.Password,
            FirstName = request.FirstName,
            LastName = request.LastName,
            Phone = request.Phone,
            ClinicName = request.ClinicName,
            Kind = request.Kind,
            City = request.City
        });

        if (!result.Success)
        {
            return BadRequest(result);
        }

        return CreatedAtAction(nameof(Register), new { id = result.Data!.User.Id }, result);
    }

    /// <summary>
    /// Authenticate user and return JWT token
    /// </summary>
    [HttpPost("login")]
    [EnableRateLimiting("login")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(ApiResponse<AuthResult>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Login([FromBody] AuthLoginRequest request)
    {
        _logger.LogInformation("Login attempt for email: {Email}", request.Email);

        var infraRequest = new InfraLoginRequest
        {
            Email = request.Email,
            Password = request.Password
        };

        var result = await _authService.LoginAsync(infraRequest);

        if (!result.Success)
        {
            return Unauthorized(result);
        }

        _logger.LogInformation("User logged in successfully: {Email}", request.Email);
        return Ok(result);
    }

    /// <summary>
    /// Refresh an expired JWT token
    /// </summary>
    [HttpPost("refresh")]
    [EnableRateLimiting("refresh")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(ApiResponse<AuthResult>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Refresh([FromBody] RefreshTokenRequest request)
    {
        _logger.LogInformation("Token refresh attempt");

        var result = await _authService.RefreshTokenAsync(request.RefreshToken);

        if (!result.Success)
        {
            return Unauthorized(result);
        }

        return Ok(result);
    }

    /// <summary>
    /// Logout current user and invalidate tokens
    /// </summary>
    [HttpPost("logout")]
    [Authorize]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Logout([FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] LogoutRequest? request = null)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userId))
        {
            return Unauthorized(ApiResponse.FailResponse("User not identified"));
        }

        _logger.LogInformation("User logout: {UserId}", userId);

        var expires = long.TryParse(User.FindFirstValue("exp"), out var exp)
            ? DateTimeOffset.FromUnixTimeSeconds(exp).UtcDateTime : DateTime.UtcNow.AddHours(1);
        Infrastructure.Identity.AccountStatus.SignOut(User.FindFirstValue("jti"), expires.AddMinutes(10));

        var result = await _authService.LogoutAsync(userId, request?.RefreshToken);
        return Ok(result);
    }

    /// <summary>
    /// Change current user's password
    /// </summary>
    [HttpPost("change-password")]
    [Authorize]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordRequest request)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userId))
        {
            return Unauthorized(ApiResponse.FailResponse("User not identified"));
        }

        if (request.NewPassword != request.ConfirmNewPassword)
        {
            return BadRequest(ApiResponse.FailResponse("New password and confirmation do not match"));
        }

        var result = await _authService.ChangePasswordAsync(userId, request.CurrentPassword, request.NewPassword);
        if (!result.Success)
        {
            return BadRequest(result);
        }

        _logger.LogInformation("Password changed successfully for user: {UserId}", userId);
        return Ok(ApiResponse.SuccessResponse("Password changed successfully"));
    }

    /// <summary>
    /// Emails a one-time link to choose a new password (same answer whether or not the account exists).
    /// </summary>
    [HttpPost("forgot-password")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> ForgotPassword([FromBody] ForgotPasswordRequest request)
    {
        // The link points at the site's configured public address, never at the request's
        // Host header (a forged Host would send the secret link to someone else's site).
        var site = _configuration["ApiSettings:BaseUrl"];
        if (string.IsNullOrWhiteSpace(site))
        {
            if (!_environment.IsDevelopment())
            {
                _logger.LogError("ApiSettings:BaseUrl is not set, so no password reset link can be made.");
                return Ok(ApiResponse.SuccessResponse(Infrastructure.Services.AuthService.ResetLinkSentMessage));
            }
            site = $"{Request.Scheme}://{Request.Host}/";
        }

        var result = await _authService.ForgotPasswordAsync(request.Email.Trim(), site.TrimEnd('/') + "/reset-password");
        return Ok(result);
    }

    /// <summary>
    /// Sets a new password with the link from the email.
    /// </summary>
    [HttpPost("reset-password")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ResetPassword([FromBody] ResetPasswordRequest request)
    {
        var result = await _authService.ResetPasswordAsync(new Infrastructure.Services.ResetPasswordRequest
        {
            Email = request.Email.Trim(),
            Token = request.Token,
            NewPassword = request.NewPassword,
        });
        return result.Success ? Ok(result) : BadRequest(result);
    }
}

public class RefreshTokenRequest
{
    public string RefreshToken { get; set; } = string.Empty;
}

public class LogoutRequest
{
    /// <summary>The session to end. Empty = every session of this account.</summary>
    public string? RefreshToken { get; set; }
}
