namespace Kalvato.Files;

/// <summary>Recognizes files by their content, because a name can say anything.</summary>
internal static class FileTypes
{
    private static readonly Dictionary<string, (string Type, bool IsImage, Func<byte[], bool> Matches)> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = ("image/png", true, head => Starts(head, 0x89, 0x50, 0x4E, 0x47)),
        [".jpg"] = ("image/jpeg", true, head => Starts(head, 0xFF, 0xD8, 0xFF)),
        [".jpeg"] = ("image/jpeg", true, head => Starts(head, 0xFF, 0xD8, 0xFF)),
        [".gif"] = ("image/gif", true, head => Has(head, 0, "GIF8")),
        [".webp"] = ("image/webp", true, head => Has(head, 0, "RIFF") && Has(head, 8, "WEBP")),
        [".avif"] = ("image/avif", true, head => Has(head, 4, "ftypavif") || Has(head, 4, "ftypavis")),
        [".pdf"] = ("application/pdf", false, head => Has(head, 0, "%PDF-")),
        [".zip"] = ("application/zip", false, IsZip),
        [".docx"] = ("application/vnd.openxmlformats-officedocument.wordprocessingml.document", false, IsZip),
        [".xlsx"] = ("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", false, IsZip),
        [".pptx"] = ("application/vnd.openxmlformats-officedocument.presentationml.presentation", false, IsZip),
        [".mp4"] = ("video/mp4", false, head => Has(head, 4, "ftyp")),
        [".mp3"] = ("audio/mpeg", false, head => Has(head, 0, "ID3") || (head.Length > 1 && head[0] == 0xFF && (head[1] & 0xE0) == 0xE0)),
        [".txt"] = ("text/plain", false, IsText),
        [".csv"] = ("text/csv", false, IsText),
        [".md"] = ("text/markdown", false, IsText),
        [".json"] = ("application/json", false, IsText),
    };

    /// <summary>Extensions that a file field accepts when the developer has not said.</summary>
    public static IReadOnlyList<string> Documents { get; } = [.. Known.Keys];

    /// <summary>Extensions that a picture field accepts.</summary>
    public static IReadOnlyList<string> Images { get; } = [.. Known.Where(item => item.Value.IsImage).Select(item => item.Key)];

    /// <summary>True when the first bytes fit the extension. An extension that Kalvato does not know passes, and is only ever sent as a download.</summary>
    public static bool Fits(string extension, byte[] head) => !Known.TryGetValue(extension, out var known) || known.Matches(head);

    public static string ContentType(string name) => Known.TryGetValue(Path.GetExtension(name), out var known) ? known.Type : "application/octet-stream";

    /// <summary>True when a browser can show the file without any risk that it runs as a page.</summary>
    public static bool CanShow(string name) => Known.TryGetValue(Path.GetExtension(name), out var known) && (known.IsImage || known.Type is "application/pdf" or "video/mp4" or "audio/mpeg");

    private static bool Starts(byte[] head, params byte[] bytes) => head.AsSpan().StartsWith(bytes);

    private static bool Has(byte[] head, int offset, string text) =>
        head.Length >= offset + text.Length && head.AsSpan(offset, text.Length).SequenceEqual(System.Text.Encoding.ASCII.GetBytes(text));

    private static bool IsZip(byte[] head) => Starts(head, 0x50, 0x4B, 0x03, 0x04) || Starts(head, 0x50, 0x4B, 0x05, 0x06);

    private static bool IsText(byte[] head) => !head.Contains((byte)0);
}
