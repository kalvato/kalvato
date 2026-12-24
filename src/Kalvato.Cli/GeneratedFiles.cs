using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Kalvato.Cli;

/// <summary>Writes files again only while the developer has not touched them.</summary>
internal static class GeneratedFiles
{
    /// <summary>Remembers what was written. It belongs in source control, next to the files.</summary>
    public const string ListName = "kalvato.generated.json";

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public sealed record Result(IReadOnlyList<string> Written, int Same, IReadOnlyList<string> Kept);

    public static async Task<Result> WriteAsync(string folder, IReadOnlyDictionary<string, string> files, CancellationToken cancellationToken)
    {
        var list = Path.Combine(folder, ListName);
        var known = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (File.Exists(list))
        {
            try
            {
                foreach (var (name, hash) in JsonSerializer.Deserialize<Dictionary<string, string>>(await File.ReadAllTextAsync(list, cancellationToken)) ?? [])
                {
                    known[name] = hash;
                }
            }
            catch (JsonException)
            {
                throw new CommandException($"{list} is damaged. Restore it from source control, or delete it to keep every existing file as it is.");
            }
        }

        var written = new List<string>();
        var kept = new List<string>();
        var same = 0;
        foreach (var (name, text) in files.OrderBy(file => file.Key, StringComparer.Ordinal))
        {
            var path = Path.Combine(folder, name);
            var current = File.Exists(path) ? Hash(await File.ReadAllTextAsync(path, cancellationToken)) : null;
            var next = Hash(text);
            if (current == next)
            {
                known[name] = next;
                same++;
            }
            else if (current == known.GetValueOrDefault(name))
            {
                // Either a new file, or one that nobody changed since the last run.
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllTextAsync(path, text.ReplaceLineEndings(), cancellationToken);
                known[name] = next;
                written.Add(name);
            }
            else
            {
                kept.Add(name);
            }
        }

        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(list, JsonSerializer.Serialize(known, Indented) + Environment.NewLine, cancellationToken);
        return new(written, same, kept);
    }

    /// <summary>Git may change line endings, which does not count as a change.</summary>
    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ReplaceLineEndings("\n"))));
}
