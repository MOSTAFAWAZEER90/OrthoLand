using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OrthoFlowAI.Infrastructure.Settings;

namespace OrthoFlowAI.Infrastructure.Services;

/// <summary>What Paymob says happened to a payment (from its server callback or the customer's return).</summary>
public sealed record PaymobResult(
    string TransactionId,
    string? OrderId,
    string? MerchantReference,
    bool Success,
    bool Pending,
    long AmountCents,
    string? Currency,
    string? PaidWith,
    bool IsReversal = false); // a refund/void of an earlier payment, never a new payment

public sealed record PaymobCheckout(string CheckoutUrl, string? IntentionId, string? OrderId);

public sealed record PaymobCustomer(string FirstName, string LastName, string Email, string Phone);

/// <summary>
/// Paymob "Intention" API: creates a checkout for an amount and sends the customer to Paymob's own page
/// (cards and wallets are entered there, never on our site). Results are trusted only with a valid HMAC.
/// </summary>
public class PaymobClient
{
    private readonly HttpClient _http;
    private readonly PaymobSettings _settings;
    private readonly ILogger<PaymobClient> _logger;

    public PaymobClient(HttpClient http, IOptions<PaymobSettings> settings, ILogger<PaymobClient> logger)
    {
        _http = http;
        _settings = settings.Value;
        _logger = logger;
    }

    public bool IsConfigured => _settings.IsConfigured;

    public async Task<PaymobCheckout?> CreateCheckoutAsync(long amountCents, string reference, string itemName,
        PaymobCustomer customer, string notificationUrl, string redirectionUrl, CancellationToken ct = default)
    {
        var body = new
        {
            amount = amountCents,
            currency = _settings.Currency,
            payment_methods = _settings.IntegrationIds,
            items = new[] { new { name = itemName, amount = amountCents, description = itemName, quantity = 1 } },
            billing_data = new
            {
                first_name = OrNa(customer.FirstName), last_name = OrNa(customer.LastName),
                email = OrNa(customer.Email), phone_number = OrNa(customer.Phone),
                apartment = "NA", floor = "NA", street = "NA", building = "NA",
                city = "NA", state = "NA", country = "EG", postal_code = "NA", shipping_method = "NA",
            },
            special_reference = reference,
            notification_url = notificationUrl,
            redirection_url = redirectionUrl,
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{_settings.BaseUrl.TrimEnd('/')}/v1/intention/")
        {
            Content = JsonContent(body),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Token", _settings.SecretKey);

        try
        {
            using var response = await _http.SendAsync(request, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Paymob intention failed: {Status} {Body}", (int)response.StatusCode, Trim(text));
                return null;
            }

            var json = JsonNode.Parse(text);
            var clientSecret = json?["client_secret"]?.GetValue<string>();
            if (string.IsNullOrEmpty(clientSecret))
            {
                _logger.LogWarning("Paymob intention had no client_secret: {Body}", Trim(text));
                return null;
            }

            var url = $"{_settings.BaseUrl.TrimEnd('/')}/unifiedcheckout/?publicKey={Uri.EscapeDataString(_settings.PublicKey)}&clientSecret={Uri.EscapeDataString(clientSecret)}";
            return new PaymobCheckout(url, json?["id"]?.ToString(), json?["intention_order_id"]?.ToString());
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            _logger.LogWarning(ex, "Paymob could not be reached");
            return null;
        }
    }

    /// <summary>The fields Paymob signs, in its order. "order.id" is "order" in the return-URL query.</summary>
    public static readonly string[] HmacFields =
    [
        "amount_cents", "created_at", "currency", "error_occured", "has_parent_transaction", "id", "integration_id",
        "is_3d_secure", "is_auth", "is_capture", "is_refunded", "is_standalone_payment", "is_voided", "order.id",
        "owner", "pending", "source_data.pan", "source_data.sub_type", "source_data.type", "success",
    ];

    public static string ComputeHmac(Func<string, string?> value, string secret)
    {
        var text = string.Concat(HmacFields.Select(f => value(f) ?? ""));
        using var hmac = new HMACSHA512(Encoding.UTF8.GetBytes(secret));
        return Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    }

    private bool HmacMatches(Func<string, string?> value, string? received)
    {
        if (string.IsNullOrEmpty(received) || string.IsNullOrEmpty(_settings.HmacSecret)) return false;
        var expected = ComputeHmac(value, _settings.HmacSecret);
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(received.ToLowerInvariant()));
    }

    /// <summary>Paymob's server-to-server "transaction processed" callback (JSON body, hmac in the query).</summary>
    public PaymobResult? ReadCallback(string body, string? hmac)
    {
        JsonObject? obj;
        try { obj = (JsonNode.Parse(body) as JsonObject)?["obj"] as JsonObject; }
        catch (JsonException) { return null; }
        if (obj is null) return null;

        string? Get(string path)
        {
            JsonNode? node = obj;
            foreach (var part in path.Split('.')) node = (node as JsonObject)?[part];
            return node switch
            {
                null => null,
                JsonValue v when v.TryGetValue<bool>(out var b) => b ? "true" : "false",
                JsonValue v => v.ToJsonString().Trim('"'),
                _ => node.ToJsonString(),
            };
        }

        if (!HmacMatches(Get, hmac))
        {
            _logger.LogWarning("Paymob callback with a wrong HMAC was ignored");
            return null;
        }

        return new PaymobResult(
            Get("id") ?? "", Get("order.id"), Get("order.merchant_order_id") ?? Get("special_reference"),
            Get("success") == "true", Get("pending") == "true",
            long.TryParse(Get("amount_cents"), out var cents) ? cents : 0,
            Get("currency"), Get("source_data.type"), IsReversal(Get));
    }

    private static bool IsReversal(Func<string, string?> get) =>
        get("is_refunded") == "true" || get("is_voided") == "true" || get("has_parent_transaction") == "true";

    /// <summary>The customer's browser coming back from Paymob (query string, hmac included).</summary>
    public PaymobResult? ReadReturn(IReadOnlyDictionary<string, string?> query)
    {
        string? Get(string field) => query.GetValueOrDefault(field == "order.id" ? "order" : field);
        if (!HmacMatches(Get, query.GetValueOrDefault("hmac")))
        {
            _logger.LogWarning("Paymob return with a wrong HMAC was ignored");
            return null;
        }

        return new PaymobResult(
            Get("id") ?? "", Get("order"), query.GetValueOrDefault("merchant_order_id") ?? query.GetValueOrDefault("special_reference"),
            Get("success") == "true", Get("pending") == "true",
            long.TryParse(Get("amount_cents"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var cents) ? cents : 0,
            Get("currency"), Get("source_data.type"), IsReversal(Get));
    }

    private static string OrNa(string? value) => string.IsNullOrWhiteSpace(value) ? "NA" : value.Trim();
    private static string Trim(string text) => text.Length > 500 ? text[..500] : text;

    private static StringContent JsonContent(object body) =>
        new(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
}
