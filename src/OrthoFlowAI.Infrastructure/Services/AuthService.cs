using System.Buffers.Text;
using OrthoFlowAI.Infrastructure.Concurrency;
using OrthoFlowAI.Infrastructure.Data;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using OrthoFlowAI.Domain.Common;
using OrthoFlowAI.Domain.Entities;
using OrthoFlowAI.Domain.Enums;
using OrthoFlowAI.Domain.Interfaces;
using OrthoFlowAI.Infrastructure.Identity;
using OrthoFlowAI.Infrastructure.Settings;

namespace OrthoFlowAI.Infrastructure.Services;

public class AuthService : IAuthService
{
    private readonly ApplicationUserManager _userManager;
    private readonly IUnitOfWork _unitOfWork;
    private readonly JwtSettings _jwtSettings;
    private readonly ILogger<AuthService> _logger;
    private readonly ApplicationDbContext _db;
    private readonly IEmailService _email;
    private readonly IHostEnvironment _env;

    public AuthService(
        ApplicationUserManager userManager,
        IUnitOfWork unitOfWork,
        IOptions<JwtSettings> jwtSettings,
        ILogger<AuthService> logger,
        ApplicationDbContext db,
        IEmailService email,
        IHostEnvironment env)
    {
        _userManager = userManager;
        _unitOfWork = unitOfWork;
        _jwtSettings = jwtSettings.Value;
        _logger = logger;
        _db = db;
        _email = email;
        _env = env;
    }

    /// <summary>Same answer whether or not the email has an account, so nobody can check who is a customer.</summary>
    public static readonly string ResetLinkSentMessage = "If this email has an account, we sent it a link to choose a new password.";
    public static readonly string ResetLinkInvalidMessage = "This link is invalid or has expired. Ask for a new one.";

    /// <summary>Everything that reads and then changes the account of one email goes one at a time.</summary>
    private static Task<IDisposable> OneAtATimeFor(string? email) =>
        KeyedLock.EnterAsync("account:" + (email ?? string.Empty).Trim().ToUpperInvariant());

    public async Task<ApiResponse<AuthResult>> RegisterAsync(RegisterRequest request, string clinicId)
    {
        using var turn = await OneAtATimeFor(request.Email);
        return await RegisterInTurnAsync(request, clinicId);
    }

    private async Task<ApiResponse<AuthResult>> RegisterInTurnAsync(RegisterRequest request, string clinicId)
    {
        var existingUser = await _userManager.FindByEmailAsync(request.Email);
        if (existingUser is not null && !await FreeEmailOfDeletedAsync(existingUser, clinicId))
        {
            return ApiResponse<AuthResult>.FailResponse("A user with this email already exists.");
        }

        var identityUser = new ApplicationIdentityUser
        {
            UserName = request.Email,
            Email = request.Email,
            FirstName = request.FirstName,
            LastName = request.LastName,
            PhoneNumber = request.Phone,
            ClinicId = clinicId,
            Role = request.Role,
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
            EmailConfirmed = true
        };

        var result = await _userManager.CreateAsync(identityUser, request.Password);
        if (!result.Succeeded)
        {
            var errors = result.Errors.Select(e => e.Description).ToList();
            return ApiResponse<AuthResult>.FailResponse("Registration failed.", errors);
        }

        await _userManager.AddToRoleAsync(identityUser, request.Role);

        var domainUser = new ApplicationUser
        {
            Id = identityUser.Id,
            FirstName = request.FirstName,
            LastName = request.LastName,
            Phone = request.Phone,
            Role = Enum.Parse<UserRole>(request.Role),
            ClinicId = clinicId,
            IsActive = true,
            CreatedAt = DateTime.UtcNow
        };

        await _unitOfWork.ApplicationUsers.AddAsync(domainUser);
        await _unitOfWork.CommitAsync();

        var token = await GenerateJwtTokenAsync(identityUser);

        _logger.LogInformation("User registered: {Email} with role {Role}", request.Email, request.Role);

        return ApiResponse<AuthResult>.SuccessResponse(token, "Registration successful.");
    }

    /// <summary>Start of the address given to the login of a deleted patient or employee.</summary>
    public const string FreedEmailPrefix = "deleted-";

    /// <summary>
    /// A patient or employee who was deleted and then added again needs their email back. Only a stopped
    /// login of the same clinic whose owner is really deleted gives it up; its history stays.
    /// </summary>
    private async Task<bool> FreeEmailOfDeletedAsync(ApplicationIdentityUser old, string clinicId)
    {
        if (old.IsActive || string.IsNullOrEmpty(clinicId) || old.ClinicId != clinicId) return false;
        var deleted = await _db.Patients.IgnoreQueryFilters().AnyAsync(p => p.UserId == old.Id && p.IsDeleted)
                      || await _db.Staff.IgnoreQueryFilters().AnyAsync(s => s.UserId == old.Id && s.IsDeleted);
        var inUse = await _db.Patients.IgnoreQueryFilters().AnyAsync(p => p.UserId == old.Id && !p.IsDeleted)
                    || await _db.Staff.IgnoreQueryFilters().AnyAsync(s => s.UserId == old.Id && !s.IsDeleted)
                    || await _db.Doctors.IgnoreQueryFilters().AnyAsync(d => d.UserId == old.Id && !d.IsDeleted && d.IsAcceptingPatients);
        if (!deleted || inUse) return false;

        old.Email = old.UserName = $"{FreedEmailPrefix}{old.Id}@deleted.invalid";
        return (await _userManager.UpdateAsync(old)).Succeeded;
    }

    public const int TrialDays = 14;
    public const string ClinicStoppedMessage = "This clinic's account is stopped. Contact the administrator.";
    public const string SubscriptionEndedMessage = "The clinic's subscription has ended. Contact the administrator to renew it.";

    /// <summary>
    /// Each doctor who signs up gets a practice of their own: a new clinic (so no other
    /// clinic can see their patients), a main branch, a doctor profile and a free trial.
    /// The role is always ClinicOwner; nothing in the request can pick another role or clinic.
    /// </summary>
    public async Task<ApiResponse<AuthResult>> SignUpDoctorAsync(DoctorSignUp request)
    {
        var email = request.Email?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(request.FirstName) || string.IsNullOrWhiteSpace(request.Password))
            return ApiResponse<AuthResult>.FailResponse("Name, email and password are required.");

        // A clinic starts on the plan for a team, so its other doctors can be added during the trial.
        var kind = request.Kind == ClinicKinds.Clinic ? ClinicKinds.Clinic : ClinicKinds.Solo;
        if (kind == ClinicKinds.Clinic && string.IsNullOrWhiteSpace(request.ClinicName))
            return ApiResponse<AuthResult>.FailResponse("Enter the clinic's name.");
        var plan = kind == ClinicKinds.Clinic ? SubscriptionPlan.Professional : SubscriptionPlan.Starter;
        var limits = SubscriptionRules.LimitsOf(plan);

        // A double click on "create my account" must not open two clinics.
        using var turn = await OneAtATimeFor(email);

        if (await _userManager.FindByEmailAsync(email) is not null)
            return ApiResponse<AuthResult>.FailResponse("A user with this email already exists.");

        // Check the password before creating anything, so a weak one leaves no empty clinic behind.
        var probe = new ApplicationIdentityUser { UserName = email, Email = email };
        var passwordErrors = new List<string>();
        foreach (var validator in _userManager.PasswordValidators)
        {
            var r = await validator.ValidateAsync(_userManager, probe, request.Password);
            if (!r.Succeeded) passwordErrors.AddRange(r.Errors.Select(e => e.Description));
        }
        if (passwordErrors.Count > 0)
            return ApiResponse<AuthResult>.FailResponse("Registration failed.", passwordErrors);

        var now = DateTime.UtcNow;
        var fullName = $"{request.FirstName.Trim()} {request.LastName?.Trim()}".Trim();
        var clinic = new Clinic
        {
            Name = string.IsNullOrWhiteSpace(request.ClinicName) ? $"Dr. {fullName}" : request.ClinicName.Trim(),
            Email = email,
            Phone = request.Phone,
            City = request.City,
            Country = "Egypt",
            Language = "Arabic",
            PrimaryColor = "#0e7490",
            SecondaryColor = "#14b8a6",
            SubscriptionPlan = plan.ToString(),
            SubscriptionStatus = nameof(SubscriptionStatus.Trial),
            IsActive = true,
            Kind = kind,
            CreatedAt = now,
            CreatedBy = "self-signup"
        };
        _db.Clinics.Add(clinic);
        var branch = new Branch { ClinicId = clinic.Id, Name = clinic.Name, Phone = request.Phone, Email = email, IsMainBranch = true, CreatedAt = now };
        _db.Branches.Add(branch);
        _db.Subscriptions.Add(new Subscription
        {
            ClinicId = clinic.Id,
            Plan = plan,
            Status = SubscriptionStatus.Trial,
            BillingPeriod = BillingPeriod.Monthly,
            Amount = plan == SubscriptionPlan.Professional ? 299 : 99,
            StartDate = now,
            TrialEndsAt = now.AddDays(TrialDays),
            EndDate = now.AddDays(TrialDays),
            MaxPatients = limits.Patients,
            MaxStaff = limits.Staff,
            MaxBranches = limits.Branches,
            CreatedAt = now,
            CreatedBy = "self-signup"
        });
        await _db.SaveChangesAsync();

        var registered = await RegisterInTurnAsync(new RegisterRequest
        {
            Email = email,
            Password = request.Password,
            FirstName = request.FirstName.Trim(),
            LastName = request.LastName?.Trim() ?? string.Empty,
            Phone = request.Phone,
            Role = nameof(UserRole.ClinicOwner)
        }, clinic.Id);

        if (!registered.Success || registered.Data is null)
        {
            // Don't leave an empty practice behind.
            _db.Remove(branch);
            _db.Remove(clinic);
            _db.Subscriptions.RemoveRange(_db.Subscriptions.IgnoreQueryFilters().Where(x => x.ClinicId == clinic.Id));
            await _db.SaveChangesAsync();
            return registered;
        }

        var userId = registered.Data.User.Id;
        var identityUser = await _userManager.FindByIdAsync(userId);
        if (identityUser is not null)
        {
            identityUser.BranchId = branch.Id;
            await _userManager.UpdateAsync(identityUser);
        }
        _db.Doctors.Add(new Doctor { ClinicId = clinic.Id, UserId = userId, IsAcceptingPatients = true, CreatedAt = now, CreatedBy = userId });
        await _db.SaveChangesAsync();

        _logger.LogInformation("Doctor signed up: {Email}, new clinic {ClinicId}", email, clinic.Id);
        return registered;
    }

    /// <summary>
    /// Null when the user's clinic may be used; otherwise the reason it can't. A trial
    /// or unpaid period whose end date passed is marked Expired here.
    /// </summary>
    private async Task<string?> ClinicAccessProblemAsync(ApplicationIdentityUser user)
    {
        if (user.Role == nameof(UserRole.SuperAdmin) || string.IsNullOrEmpty(user.ClinicId))
            return null;

        var clinic = await _db.Clinics.IgnoreQueryFilters().FirstOrDefaultAsync(c => c.Id == user.ClinicId);
        if (clinic is null || clinic.IsDeleted || !clinic.IsActive)
            return ClinicStoppedMessage;

        if (!Enum.TryParse<SubscriptionStatus>(clinic.SubscriptionStatus, out var status))
            return null; // no subscription set up (older clinics): let them in

        // The owner can still sign in after the end, to renew (the API then only lets them reach
        // "My subscription" and online payment); everyone else waits for the renewal.
        var isOwner = user.Role == nameof(UserRole.ClinicOwner);

        if (SubscriptionRules.HasEnded(status, null, DateTime.UtcNow))
            return isOwner ? null : SubscriptionEndedMessage;

        // Trial, paid (Active) and PastDue all stop at the end date (a paid month gets a few days' grace).
        var latest = await _db.Subscriptions.IgnoreQueryFilters()
            .Where(x => x.ClinicId == clinic.Id && !x.IsDeleted)
            .OrderByDescending(x => x.EndDate)
            .FirstOrDefaultAsync();
        if (latest is not null && SubscriptionRules.HasEnded(status, latest.EndDate, DateTime.UtcNow))
        {
            clinic.SubscriptionStatus = nameof(SubscriptionStatus.Expired);
            latest.Status = SubscriptionStatus.Expired;
            await _db.SaveChangesAsync();
            return isOwner ? null : SubscriptionEndedMessage;
        }

        return null;
    }

    public async Task<ApiResponse<AuthResult>> LoginAsync(LoginRequest request)
    {
        // One try at a time for each account: wrong passwords sent all at once used to be counted as one,
        // so guessing in parallel never reached the lockout.
        using var turn = await OneAtATimeFor(request.Email);
        var validationResult = await _userManager.ValidateAndSignInAsync(request.Email, request.Password);
        if (!validationResult.Succeeded)
        {
            return ApiResponse<AuthResult>.FailResponse(
                validationResult.IdentityResult.Errors.FirstOrDefault()?.Description ?? "Invalid credentials.");
        }

        var problem = await ClinicAccessProblemAsync(validationResult.User);
        if (problem is not null)
            return ApiResponse<AuthResult>.FailResponse(problem);

        var token = await GenerateJwtTokenAsync(validationResult.User);

        _logger.LogInformation("User logged in: {Email}", request.Email);

        return ApiResponse<AuthResult>.SuccessResponse(token, "Login successful.");
    }

    /// <summary>
    /// Exchanges a stored, unexpired, unused refresh token for a new access + refresh token
    /// (rotation). Presenting a token that was already used is treated as theft: all of
    /// the user's sessions are revoked.
    /// </summary>
    public async Task<ApiResponse<AuthResult>> RefreshTokenAsync(string refreshToken)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
            return ApiResponse<AuthResult>.FailResponse("Invalid refresh token.");

        var now = DateTime.UtcNow;
        var hash = HashToken(refreshToken);
        using var turn = await KeyedLock.EnterAsync("refresh:" + hash);
        var stored = await _db.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == hash);
        if (stored is null)
            return ApiResponse<AuthResult>.FailResponse("Invalid refresh token.");

        if (stored.RevokedAt is not null)
        {
            // The same page asking twice in the same moment isn't a thief: refuse, but leave its new session alone.
            if (stored.ReplacedByHash is not null && now - stored.RevokedAt < SamePageRetry)
                return ApiResponse<AuthResult>.FailResponse("Invalid refresh token.");

            _logger.LogWarning("Reuse of a revoked refresh token for user {UserId}; revoking all sessions", stored.UserId);
            await RevokeAllAsync(stored.UserId, now);
            return ApiResponse<AuthResult>.FailResponse("Invalid refresh token.");
        }

        if (stored.ExpiresAt <= now)
            return ApiResponse<AuthResult>.FailResponse("Refresh token expired. Please log in again.");

        var user = await _userManager.FindByIdAsync(stored.UserId);
        if (user is null || !user.IsActive)
            return ApiResponse<AuthResult>.FailResponse("User not found or deactivated.");

        var problem = await ClinicAccessProblemAsync(user);
        if (problem is not null)
            return ApiResponse<AuthResult>.FailResponse(problem);

        var result = await GenerateJwtTokenAsync(user);
        stored.RevokedAt = now;
        stored.ReplacedByHash = HashToken(result.RefreshToken);
        await _db.SaveChangesAsync();

        return ApiResponse<AuthResult>.SuccessResponse(result, "Token refreshed successfully.");
    }

    private static readonly TimeSpan SamePageRetry = TimeSpan.FromSeconds(10);

    private async Task RevokeAllAsync(string userId, DateTime now)
    {
        AccountStatus.Forget(userId);
        var active = await _db.RefreshTokens.Where(t => t.UserId == userId && t.RevokedAt == null).ToListAsync();
        foreach (var t in active) t.RevokedAt = now;
        await _db.SaveChangesAsync();
    }

    internal static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    public Task DeactivateUserAsync(string userId) => SetUserActiveAsync(userId, false);

    public async Task SetUserActiveAsync(string userId, bool active)
    {
        var user = await _userManager.FindByIdAsync(userId);
        if (user is null || user.IsActive == active) return;
        // Never reach into another clinic, whatever id was passed.
        if (_db.CurrentClinicId is { } clinic && user.ClinicId != clinic) return;

        user.IsActive = active;
        await _userManager.UpdateAsync(user);
        if (!active)
        {
            await _userManager.UpdateSecurityStampAsync(user);
            await RevokeAllAsync(userId, DateTime.UtcNow);
        }
        AccountStatus.Forget(userId);
        _logger.LogInformation("Login {UserId} is now {State}", userId, active ? "active" : "stopped");
    }

    public async Task<ApiResponse> LogoutAsync(string userId, string? refreshToken = null)
    {
        // Signing out at the clinic must not throw out the same doctor's phone: only this session ends
        // when it is named, otherwise all of them.
        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            await RevokeAllAsync(userId, DateTime.UtcNow);
        }
        else
        {
            var hash = HashToken(refreshToken);
            var stored = await _db.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == hash && t.UserId == userId && t.RevokedAt == null);
            if (stored is not null)
            {
                stored.RevokedAt = DateTime.UtcNow;
                await _db.SaveChangesAsync();
            }
        }

        var user = await _userManager.FindByIdAsync(userId);
        if (user is not null)
        {
            user.LastLoginAt = DateTime.UtcNow;
            await _userManager.UpdateAsync(user);
        }

        return ApiResponse.SuccessResponse("Logged out successfully.");
    }

    public async Task<ApiResponse> ForgotPasswordAsync(string email, string resetPageUrl)
    {
        var user = await _userManager.FindByEmailAsync(email);
        if (user is null || !user.IsActive)
        {
            return ApiResponse.SuccessResponse(ResetLinkSentMessage);
        }

        // Demo logins sit on demo.com, a real domain of strangers: a reset link sent there would hand them the account.
        if (!_env.IsDevelopment() && user.Email!.EndsWith("@demo.com", StringComparison.OrdinalIgnoreCase))
            return ApiResponse.SuccessResponse(ResetLinkSentMessage);

        // One email a minute for an account: nobody can fill someone's inbox from here.
        if (!MayEmailNow(user.Id)) return ApiResponse.SuccessResponse(ResetLinkSentMessage);

        var token = await _userManager.GeneratePasswordResetTokenAsync(user);
        var link = $"{resetPageUrl}?email={Uri.EscapeDataString(user.Email!)}&token={Base64Url.EncodeToString(Encoding.UTF8.GetBytes(token))}";
        // Not waited for: an answer that takes longer would tell that the account exists.
        _ = SendResetEmailAsync(user.Email!, ResetEmailHtml(user.FirstName, link), link);

        return ApiResponse.SuccessResponse(ResetLinkSentMessage);
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> LastResetEmail = new();

    private static bool MayEmailNow(string userId)
    {
        var now = DateTime.UtcNow;
        if (LastResetEmail.Count > 5_000) LastResetEmail.Clear();
        if (LastResetEmail.TryGetValue(userId, out var last) && now - last < TimeSpan.FromMinutes(1)) return false;
        LastResetEmail[userId] = now;
        return true;
    }

    private async Task SendResetEmailAsync(string to, string html, string link)
    {
        await Task.Yield();
        try
        {
            if (await _email.SendEmailAsync(to, "OrthoFlowAI - اختيار كلمة سر جديدة / Choose a new password", html)) return;
            if (_env.IsDevelopment())
                _logger.LogWarning("Email isn't set up; development reset link for {Email}: {Link}", to, link);
            else
                _logger.LogError("Password reset email to {Email} could not be sent. Set SendGrid:ApiKey or the Smtp section.", to);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Password reset email to {Email} could not be sent.", to);
        }
    }

    private static string ResetEmailHtml(string firstName, string link)
    {
        var name = System.Net.WebUtility.HtmlEncode(firstName);
        var href = System.Net.WebUtility.HtmlEncode(link);
        return $"""
            <div style="font-family:Arial,sans-serif;max-width:520px;margin:auto;line-height:1.7">
              <div dir="rtl" style="text-align:right">
                <p>أهلًا {name}،</p>
                <p>حد طلب كلمة سر جديدة لحسابك على OrthoFlowAI. اضغط على الزرار ده واختار كلمة سر جديدة. اللينك شغال لمدة ساعة واحدة ومرة واحدة بس.</p>
                <p><a href="{href}" style="background:#0e7490;color:#fff;padding:10px 22px;border-radius:8px;text-decoration:none;display:inline-block">اختار كلمة سر جديدة</a></p>
                <p style="color:#666">لو مش انت اللي طلبت، تجاهل الرسالة دي وكلمة السر بتاعتك مش هتتغير.</p>
              </div>
              <hr style="border:none;border-top:1px solid #ddd">
              <div dir="ltr">
                <p>Hello {name},</p>
                <p>Someone asked for a new password for your OrthoFlowAI account. Use the button below to choose one. The link works once, for one hour.</p>
                <p><a href="{href}" style="background:#0e7490;color:#fff;padding:10px 22px;border-radius:8px;text-decoration:none;display:inline-block">Choose a new password</a></p>
                <p style="color:#666">If you didn't ask for this, ignore this email; your password stays the same.</p>
              </div>
            </div>
            """;
    }

    public async Task<ApiResponse> ResetPasswordAsync(ResetPasswordRequest request)
    {
        var user = await _userManager.FindByEmailAsync(request.Email);
        string token;
        try
        {
            token = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(request.Token));
        }
        catch (FormatException)
        {
            token = string.Empty;
        }

        if (user is null || !user.IsActive || token.Length == 0)
        {
            return ApiResponse.FailResponse(ResetLinkInvalidMessage);
        }

        var result = await _userManager.ResetPasswordAsync(user, token, request.NewPassword);
        if (!result.Succeeded)
        {
            if (result.Errors.Any(e => e.Code == "InvalidToken"))
                return ApiResponse.FailResponse(ResetLinkInvalidMessage);
            var errors = result.Errors.Select(e => e.Description).ToList();
            return ApiResponse.FailResponse("Password not accepted.", errors);
        }

        // The owner proved they read the email: open a lockout and end every old session.
        await _userManager.SetLockoutEndDateAsync(user, null);
        await _userManager.ResetAccessFailedCountAsync(user);
        await RevokeAllAsync(user.Id, DateTime.UtcNow);
        _logger.LogInformation("Password reset by email link for user {UserId}", user.Id);

        return ApiResponse.SuccessResponse("Your password was changed. Sign in with the new one.");
    }

    public async Task<ApiResponse> ChangePasswordAsync(string userId, string currentPassword, string newPassword)
    {
        var user = await _userManager.FindByIdAsync(userId);
        if (user is null || !user.IsActive)
        {
            return ApiResponse.FailResponse("User not found.");
        }

        // Someone at a computer left open must not be able to guess the password here without limit either.
        using var turn = await OneAtATimeFor(user.Email);
        await _db.Entry(user).ReloadAsync();
        if (await _userManager.IsLockedOutAsync(user))
            return ApiResponse.FailResponse("Too many wrong passwords. Try again in 15 minutes.");

        var result = await _userManager.ChangePasswordAsync(user, currentPassword, newPassword);
        if (!result.Succeeded)
        {
            if (result.Errors.Any(e => e.Code == "PasswordMismatch"))
            {
                await _userManager.AccessFailedAsync(user);
                return ApiResponse.FailResponse("Current password is incorrect.");
            }
            return ApiResponse.FailResponse("Password not accepted.", result.Errors.Select(e => e.Description).ToList());
        }

        // Whoever else was signed in with the old password (a lost phone, a former employee) is out.
        await RevokeAllAsync(user.Id, DateTime.UtcNow);

        return ApiResponse.SuccessResponse("Password changed successfully.");
    }

    public async Task<ApiResponse<UserInfo>> GetCurrentUserAsync(string userId)
    {
        var user = await _userManager.FindByIdAsync(userId);
        if (user is null)
        {
            return ApiResponse<UserInfo>.FailResponse("User not found.");
        }

        var roles = await _userManager.GetRolesAsync(user);

        var info = new UserInfo
        {
            Id = user.Id,
            Email = user.Email ?? string.Empty,
            FirstName = user.FirstName,
            LastName = user.LastName,
            Role = roles.FirstOrDefault() ?? user.Role,
            ClinicId = user.ClinicId,
            ProfileImage = user.ProfileImage
        };

        return ApiResponse<UserInfo>.SuccessResponse(info);
    }

    public async Task<ApiResponse<List<string>>> GetUserRolesAsync(string userId)
    {
        var user = await _userManager.FindByIdAsync(userId);
        if (user is null)
        {
            return ApiResponse<List<string>>.FailResponse("User not found.");
        }

        var roles = await _userManager.GetRolesAsync(user);
        return ApiResponse<List<string>>.SuccessResponse(roles.ToList());
    }

    private async Task<AuthResult> GenerateJwtTokenAsync(ApplicationIdentityUser user)
    {
        var roles = await _userManager.GetRolesAsync(user);

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id),
            new(ClaimTypes.Email, user.Email ?? string.Empty),
            new(ClaimTypes.Name, $"{user.FirstName} {user.LastName}"),
            new("clinic_id", user.ClinicId ?? string.Empty),
            new("branch_id", user.BranchId ?? string.Empty),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
            new(AccountStatus.StampClaim, AccountStatus.StampOf(user.SecurityStamp))
        };

        foreach (var role in roles)
        {
            claims.Add(new Claim(ClaimTypes.Role, role));
        }

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_jwtSettings.SecretKey));
        var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var expires = DateTime.UtcNow.AddMinutes(_jwtSettings.ExpirationInMinutes);

        var token = new JwtSecurityToken(
            issuer: _jwtSettings.Issuer,
            audience: _jwtSettings.Audience,
            claims: claims,
            expires: expires,
            signingCredentials: credentials);

        var tokenString = new JwtSecurityTokenHandler().WriteToken(token);

        // Old sessions that ran out serve nothing: don't let the table grow for ever.
        var now = DateTime.UtcNow;
        _db.RefreshTokens.RemoveRange(await _db.RefreshTokens.Where(t => t.UserId == user.Id && t.ExpiresAt < now).ToListAsync());

        var refreshToken = GenerateRefreshToken();
        _db.RefreshTokens.Add(new RefreshToken
        {
            UserId = user.Id,
            TokenHash = HashToken(refreshToken),
            ExpiresAt = DateTime.UtcNow.AddDays(_jwtSettings.RefreshExpirationInDays > 0 ? _jwtSettings.RefreshExpirationInDays : 7),
        });
        await _db.SaveChangesAsync();

        return new AuthResult
        {
            AccessToken = tokenString,
            RefreshToken = refreshToken,
            ExpiresAt = expires,
            User = new UserInfo
            {
                Id = user.Id,
                Email = user.Email ?? string.Empty,
                FirstName = user.FirstName,
                LastName = user.LastName,
                Role = roles.FirstOrDefault() ?? user.Role,
                ClinicId = user.ClinicId,
                ProfileImage = user.ProfileImage
            }
        };
    }

    private static string GenerateRefreshToken()
    {
        var randomBytes = new byte[64];
        using var rng = RandomNumberGenerator.Create();
        rng.GetBytes(randomBytes);
        return Convert.ToBase64String(randomBytes);
    }

}
