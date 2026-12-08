namespace OrthoFlowAI.Infrastructure.Settings;

/// <summary>
/// Mail server used to send emails (password reset links …) when no SendGrid key is set.
/// For Gmail: Host smtp.gmail.com, Port 587, Username = the Gmail address,
/// Password = an "app password" from the Google account (not the normal password).
/// </summary>
public sealed class SmtpSettings
{
    public const string SectionName = "Smtp";
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 587;
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public bool EnableSsl { get; set; } = true;
    /// <summary>Sender address; empty = Username (most mail servers only allow that one).</summary>
    public string FromEmail { get; set; } = string.Empty;
}
