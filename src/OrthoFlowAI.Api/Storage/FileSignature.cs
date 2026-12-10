namespace OrthoFlowAI.Api.Storage;

/// <summary>
/// A file is what its first bytes say, not what its name says: a web page or a program renamed
/// "photo.png" is refused.
/// </summary>
public static class FileSignature
{
    public const string NotARealFileMessage = "This file isn't what its name says. Choose another file.";

    private static readonly byte[] Zip = [0x50, 0x4B, 0x03, 0x04];
    private static readonly byte[] OldOffice = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];

    private static readonly Dictionary<string, Func<byte[], bool>> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        [".jpg"] = b => Starts(b, [0xFF, 0xD8, 0xFF]),
        [".jpeg"] = b => Starts(b, [0xFF, 0xD8, 0xFF]),
        [".png"] = b => Starts(b, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]),
        [".gif"] = b => Starts(b, "GIF8"u8),
        [".webp"] = b => Starts(b, "RIFF"u8) && b.Length >= 12 && b.AsSpan(8, 4).SequenceEqual("WEBP"u8),
        [".pdf"] = b => Starts(b, "%PDF-"u8),
        [".docx"] = b => Starts(b, Zip),
        [".xlsx"] = b => Starts(b, Zip),
        [".doc"] = b => Starts(b, OldOffice),
        [".xls"] = b => Starts(b, OldOffice),
    };

    public static bool IsDocumentType(string? extension) => extension is not null && Known.ContainsKey(extension);

    /// <summary>True when the content really is of the type its extension names. Leaves the stream at its start.</summary>
    public static async Task<bool> MatchesAsync(Stream content, string extension, CancellationToken ct = default)
    {
        if (!Known.TryGetValue(extension, out var check)) return false;
        var head = new byte[16];
        var read = await content.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, ct);
        content.Position = 0;
        return check(head[..read]);
    }

    private static bool Starts(byte[] content, ReadOnlySpan<byte> with) => content.AsSpan().StartsWith(with);
}
