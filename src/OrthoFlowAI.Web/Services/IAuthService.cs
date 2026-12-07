using OrthoFlowAI.Application.DTOs;

namespace OrthoFlowAI.Web.Services;

public interface IAuthService
{
    Task<AuthResponse?> LoginAsync(LoginRequest request);
    /// <summary>Why the last login or sign-up failed, as the server said it (English key).</summary>
    string? LastError { get; }
    /// <summary>A doctor opens their own practice account; null when it worked, else the reason.</summary>
    Task<string?> SignUpAsync(RegisterRequest request);
    Task LogoutAsync();
    Task<AuthUserInfo?> GetCurrentUserAsync();
    Task<bool> IsAuthenticatedAsync();
    Task<string?> GetTokenAsync();
}
