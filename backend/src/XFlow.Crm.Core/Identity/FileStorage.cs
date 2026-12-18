namespace XFlow.Crm.Core.Identity;

/// <summary>Binary storage for uploaded files. Implementations: local disk (default); S3/Azure Blob can be plugged in.</summary>
public interface IFileStorage
{
    /// <summary>Stores the content under the given (application-generated) key. Returns the number of bytes written.</summary>
    Task<long> SaveAsync(string storageKey, Stream content, CancellationToken ct = default);
    Task<Stream> OpenReadAsync(string storageKey, CancellationToken ct = default);
    Task DeleteAsync(string storageKey, CancellationToken ct = default);
    Task<bool> ExistsAsync(string storageKey, CancellationToken ct = default);
}

public enum ScanVerdict { Clean, Infected, Error, Skipped }

public sealed record ScanResult(ScanVerdict Verdict, string? Signature = null, string? Error = null)
{
    public string Status => Verdict switch
    {
        ScanVerdict.Clean => "CLEAN", ScanVerdict.Infected => "INFECTED", ScanVerdict.Error => "ERROR", _ => "SKIPPED"
    };
}

/// <summary>Antivirus scanner (ClamAV over TCP when configured).</summary>
public interface IFileScanner
{
    bool IsEnabled { get; }
    Task<ScanResult> ScanAsync(Stream content, CancellationToken ct = default);
}

/// <summary>Upload allowlist: extension → accepted content types, plus magic-byte signatures for binary formats.</summary>
public static class FileTypePolicy
{
    private static readonly Dictionary<string, string[]> Allowed = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = new[] { "application/pdf" },
        [".doc"] = new[] { "application/msword" },
        [".docx"] = new[] { "application/vnd.openxmlformats-officedocument.wordprocessingml.document" },
        [".xls"] = new[] { "application/vnd.ms-excel" },
        [".xlsx"] = new[] { "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" },
        [".csv"] = new[] { "text/csv", "application/csv", "text/plain", "application/vnd.ms-excel" },
        [".ppt"] = new[] { "application/vnd.ms-powerpoint" },
        [".pptx"] = new[] { "application/vnd.openxmlformats-officedocument.presentationml.presentation" },
        [".png"] = new[] { "image/png" },
        [".jpg"] = new[] { "image/jpeg", "image/pjpeg" },
        [".jpeg"] = new[] { "image/jpeg", "image/pjpeg" },
        [".gif"] = new[] { "image/gif" },
        [".webp"] = new[] { "image/webp" },
        [".mp4"] = new[] { "video/mp4" },
        [".zip"] = new[] { "application/zip", "application/x-zip-compressed" },
        [".txt"] = new[] { "text/plain" },
    };

    public static IReadOnlyCollection<string> Extensions => Allowed.Keys;

    /// <summary>Returns the canonical content type to store, or null when the extension/content type pair is not allowed.
    /// A generic "application/octet-stream" from the browser is accepted and replaced by the canonical type.</summary>
    public static string? Resolve(string fileName, string? contentType)
    {
        var ext = Path.GetExtension(fileName ?? "");
        if (string.IsNullOrEmpty(ext) || !Allowed.TryGetValue(ext, out var types)) return null;
        var ctype = (contentType ?? "").Split(';')[0].Trim().ToLowerInvariant();
        if (ctype is "" or "application/octet-stream") return types[0];
        return types.Contains(ctype, StringComparer.OrdinalIgnoreCase) ? ctype : null;
    }

    /// <summary>Checks the leading bytes against the declared extension (prevents e.g. an executable renamed to .pdf).</summary>
    public static bool MatchesSignature(string fileName, ReadOnlySpan<byte> head)
    {
        var ext = Path.GetExtension(fileName ?? "").ToLowerInvariant();
        static bool StartsWith(ReadOnlySpan<byte> h, params byte[] sig) => h.Length >= sig.Length && h[..sig.Length].SequenceEqual(sig);
        return ext switch
        {
            ".pdf" => StartsWith(head, 0x25, 0x50, 0x44, 0x46),                      // %PDF
            ".png" => StartsWith(head, 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A),
            ".jpg" or ".jpeg" => StartsWith(head, 0xFF, 0xD8, 0xFF),
            ".gif" => StartsWith(head, 0x47, 0x49, 0x46, 0x38),                      // GIF8
            ".webp" => StartsWith(head, 0x52, 0x49, 0x46, 0x46) && head.Length >= 12 && head[8..12].SequenceEqual("WEBP"u8),
            ".docx" or ".xlsx" or ".pptx" or ".zip" => StartsWith(head, 0x50, 0x4B, 0x03, 0x04) || StartsWith(head, 0x50, 0x4B, 0x05, 0x06),
            ".doc" or ".xls" or ".ppt" => StartsWith(head, 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1),
            ".mp4" => head.Length >= 8 && head[4..8].SequenceEqual("ftyp"u8),
            ".txt" or ".csv" => !head.Contains((byte)0),                              // text: no NUL bytes
            _ => false
        };
    }
}
