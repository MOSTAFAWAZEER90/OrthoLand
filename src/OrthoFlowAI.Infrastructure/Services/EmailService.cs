using System.Net;
using System.Net.Mail;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OrthoFlowAI.Infrastructure.Settings;

namespace OrthoFlowAI.Infrastructure.Services;

public class EmailService : IEmailService
{
    private readonly SendGridSettings _settings;
    private readonly SmtpSettings _smtp;
    private readonly ILogger<EmailService> _logger;

    public EmailService(IOptions<SendGridSettings> settings, IOptions<SmtpSettings> smtp, ILogger<EmailService> logger)
    {
        _settings = settings.Value;
        _smtp = smtp.Value;
        _logger = logger;
    }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_settings.ApiKey) || !string.IsNullOrWhiteSpace(_smtp.Host);

    public async Task<bool> SendEmailAsync(string to, string subject, string htmlBody)
    {
        return await SendEmailAsync(to, subject, htmlBody, _settings.FromEmail, _settings.FromName);
    }

    public async Task<bool> SendEmailAsync(string to, string subject, string htmlBody, string fromEmail, string fromName)
    {
        if (!string.IsNullOrWhiteSpace(_settings.ApiKey))
        {
            var sent = await SendViaSendGridAsync(to, subject, htmlBody, fromEmail, fromName);
            if (sent) return true;

            _logger.LogWarning("SendGrid delivery failed. Falling back to SMTP.");
        }

        if (string.IsNullOrWhiteSpace(_smtp.Host))
        {
            _logger.LogWarning("Email to {To} not sent: no SendGrid:ApiKey or Smtp:Host is set.", to);
            return false;
        }

        return await SendViaSmtpAsync(to, subject, htmlBody, fromEmail, fromName);
    }

    public async Task<bool> SendBulkEmailAsync(List<string> recipients, string subject, string htmlBody)
    {
        var results = new List<bool>();
        foreach (var recipient in recipients)
        {
            results.Add(await SendEmailAsync(recipient, subject, htmlBody));
        }
        return results.All(r => r);
    }

    private async Task<bool> SendViaSendGridAsync(string to, string subject, string htmlBody, string? fromEmail, string? fromName)
    {
        try
        {
            using var client = new System.Net.Http.HttpClient();
            client.DefaultRequestHeaders.Authorization =
                new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _settings.ApiKey);

            var payload = new
            {
                personalizations = new[]
                {
                    new { to = new[] { new { email = to } } }
                },
                from = new { email = fromEmail ?? _settings.FromEmail, name = fromName ?? _settings.FromName },
                subject = subject,
                content = new[] { new { type = "text/html", value = htmlBody } }
            };

            var json = System.Text.Json.JsonSerializer.Serialize(payload);
            var content = new System.Net.Http.StringContent(json, System.Text.Encoding.UTF8, "application/json");
            var response = await client.PostAsync("https://api.sendgrid.com/v3/mail/send", content);

            if (response.IsSuccessStatusCode)
            {
                _logger.LogInformation("Email sent to {To} via SendGrid", to);
                return true;
            }

            var errorBody = await response.Content.ReadAsStringAsync();
            _logger.LogError("SendGrid returned {StatusCode}: {Body}", response.StatusCode, errorBody);
            return false;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error sending email via SendGrid to {To}", to);
            return false;
        }
    }

    private async Task<bool> SendViaSmtpAsync(string to, string subject, string htmlBody, string? fromEmail, string? fromName)
    {
        try
        {
            using var message = new MailMessage();
            // Most mail servers only send from the signed-in address.
            var from = !string.IsNullOrWhiteSpace(_smtp.FromEmail) ? _smtp.FromEmail
                : !string.IsNullOrWhiteSpace(_smtp.Username) ? _smtp.Username
                : fromEmail ?? _settings.FromEmail;
            message.From = new MailAddress(from, fromName ?? _settings.FromName);
            message.To.Add(to);
            message.Subject = subject;
            message.Body = htmlBody;
            message.IsBodyHtml = true;

            using var client = new SmtpClient(_smtp.Host, _smtp.Port)
            {
                EnableSsl = _smtp.EnableSsl,
                UseDefaultCredentials = false,
                DeliveryMethod = SmtpDeliveryMethod.Network,
                Timeout = 20000,
            };
            if (!string.IsNullOrWhiteSpace(_smtp.Username))
                client.Credentials = new NetworkCredential(_smtp.Username, _smtp.Password);

            await client.SendMailAsync(message);
            _logger.LogInformation("Email sent to {To} via SMTP", to);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error sending email via SMTP to {To}", to);
            return false;
        }
    }
}
