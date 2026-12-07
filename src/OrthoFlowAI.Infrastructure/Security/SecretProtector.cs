using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;

namespace OrthoFlowAI.Infrastructure.Security;

/// <summary>Encrypts secrets (such as a clinic's WhatsApp token) before they are stored in the database.</summary>
public interface ISecretProtector
{
    bool IsConfigured { get; }
    string Protect(string plaintext);
    /// <summary>Returns null when the value cannot be decrypted (wrong key or tampered).</summary>
    string? Unprotect(string protectedValue);
}

/// <summary>
/// AES-256-GCM with a key from configuration (Security:EncryptionKey), so a copy of the
/// database alone does not reveal the secrets. Changing the key makes stored secrets
/// unreadable; clinics then re-enter them.
/// </summary>
public sealed class AesGcmSecretProtector : ISecretProtector
{
    public const string ConfigKey = "Security:EncryptionKey";
    private const string Prefix = "v1:";
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private readonly byte[]? _key;

    public AesGcmSecretProtector(IConfiguration configuration) : this(configuration[ConfigKey]) { }

    public AesGcmSecretProtector(string? secret)
    {
        // Missing key: nothing can be stored or read, but the rest of the app keeps working.
        // (StartupSecurityValidator requires the key outside Development.)
        _key = string.IsNullOrWhiteSpace(secret) ? null : SHA256.HashData(Encoding.UTF8.GetBytes(secret));
    }

    public bool IsConfigured => _key != null;

    public string Protect(string plaintext)
    {
        if (_key is null) throw new InvalidOperationException($"{ConfigKey} is not set, so secrets cannot be stored.");
        var data = Encoding.UTF8.GetBytes(plaintext);
        var output = new byte[NonceSize + TagSize + data.Length];
        var nonce = output.AsSpan(0, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(_key, TagSize);
        aes.Encrypt(nonce, data, output.AsSpan(NonceSize + TagSize), output.AsSpan(NonceSize, TagSize));
        return Prefix + Convert.ToBase64String(output);
    }

    public string? Unprotect(string protectedValue)
    {
        if (_key is null || !protectedValue.StartsWith(Prefix, StringComparison.Ordinal)) return null;
        try
        {
            var input = Convert.FromBase64String(protectedValue[Prefix.Length..]);
            if (input.Length < NonceSize + TagSize) return null;
            var plain = new byte[input.Length - NonceSize - TagSize];
            using var aes = new AesGcm(_key, TagSize);
            aes.Decrypt(input.AsSpan(0, NonceSize), input.AsSpan(NonceSize + TagSize), input.AsSpan(NonceSize, TagSize), plain);
            return Encoding.UTF8.GetString(plain);
        }
        catch (Exception e) when (e is FormatException or CryptographicException)
        {
            return null;
        }
    }
}
