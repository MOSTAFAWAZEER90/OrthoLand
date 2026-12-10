using System.Security.Claims;
using OrthoFlowAI.Domain.Common;

namespace OrthoFlowAI.Infrastructure.Services;

public interface IAuthService
{
    Task<ApiResponse<AuthResult>> RegisterAsync(RegisterRequest request, string clinicId);
    Task<ApiResponse<AuthResult>> SignUpDoctorAsync(DoctorSignUp request);
    Task<ApiResponse<AuthResult>> LoginAsync(LoginRequest request);
    Task<ApiResponse<AuthResult>> RefreshTokenAsync(string refreshToken);
    Task<ApiResponse> LogoutAsync(string userId, string? refreshToken = null);
    /// <summary>Stops a login for good: no new sign-in, and every open session ends now.</summary>
    Task DeactivateUserAsync(string userId);
    /// <summary>Starts a stopped login again, or stops it. Only for logins of the caller's own clinic.</summary>
    Task SetUserActiveAsync(string userId, bool active);
    /// <summary>Emails a one-hour, one-time link to resetPageUrl (the site's /reset-password page).</summary>
    Task<ApiResponse> ForgotPasswordAsync(string email, string resetPageUrl);
    Task<ApiResponse> ResetPasswordAsync(ResetPasswordRequest request);
    Task<ApiResponse> ChangePasswordAsync(string userId, string currentPassword, string newPassword);
    Task<ApiResponse<UserInfo>> GetCurrentUserAsync(string userId);
    Task<ApiResponse<List<string>>> GetUserRolesAsync(string userId);
}

public class AuthResult
{
    public string AccessToken { get; set; } = string.Empty;
    public string RefreshToken { get; set; } = string.Empty;
    public DateTime ExpiresAt { get; set; }
    public UserInfo User { get; set; } = null!;
}

public class UserInfo
{
    public string Id { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string FirstName { get; set; } = string.Empty;
    public string LastName { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public string? ClinicId { get; set; }
    public string? ProfileImage { get; set; }
}

public class RegisterRequest
{
    public string Email { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public string FirstName { get; set; } = string.Empty;
    public string LastName { get; set; } = string.Empty;
    public string? Phone { get; set; }
    public string Role { get; set; } = Domain.Enums.UserRole.Patient.ToString();
}

/// <summary>A doctor opening their own practice account (own clinic, free trial).</summary>
public class DoctorSignUp
{
    /// <summary>See <see cref="Domain.Entities.ClinicKinds"/>: a clinic of several doctors, or one doctor alone.</summary>
    public string? Kind { get; set; }
    public string Email { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public string FirstName { get; set; } = string.Empty;
    public string LastName { get; set; } = string.Empty;
    public string? Phone { get; set; }
    public string? ClinicName { get; set; }
    public string? City { get; set; }
}

public class LoginRequest
{
    public string Email { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
}

public class ResetPasswordRequest
{
    public string Email { get; set; } = string.Empty;
    public string Token { get; set; } = string.Empty;
    public string NewPassword { get; set; } = string.Empty;
}
