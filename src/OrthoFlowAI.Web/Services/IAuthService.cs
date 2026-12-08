using OrthoFlowAI.Application.DTOs;

namespace OrthoFlowAI.Web.Services;

public interface IAuthService
{
    Task<AuthResponse?> LoginAsync(LoginRequest request);
    /// <summary>Why the last login or sign-up failed, as the server said it (English key).</summary>
    string? LastError { get; }
    /// <summary>A doctor opens their own practice account; null when it worked, else the reason.</summary>
    Task<string?> SignUpAsync(RegisterRequest request);
    /// <summary>Asks for a password reset email; null when the request went through, else the reason.</summary>
    Task<string?> ForgotPasswordAsync(string email);
    /// <summary>Sets a new password with the emailed link; null when it worked, else the reason(s), one per line.</summary>
    Task<string?> ResetPasswordAsync(ResetPasswordRequest request);
    Task LogoutAsync();
    Task<AuthUserInfo?> GetCurrentUserAsync();
    Task<bool> IsAuthenticatedAsync();
    Task<string?> GetTokenAsync();
}
