using System.Text;

namespace Kalvato.Transfer;

/// <summary>Writes the rows of a table to a file.</summary>
internal interface ITableWriter : IAsyncDisposable
{
    /// <summary>Adds a row. A value is text, a number, a date, a time, a flag or null.</summary>
    void Write(IReadOnlyList<object?> cells);
}

/// <summary>Reads and writes text files with separated values.</summary>
internal static class Csv
{
    private const string Risky = "=+-@\t\r";

    /// <summary>Opens a file. Most programs write UTF-8. Older ones use the Western European set.</summary>
    public static TextReader Open(byte[] content)
    {
        var encoding = content switch
        {
            [0xFF, 0xFE, ..] => Encoding.Unicode,
            [0xFE, 0xFF, ..] => Encoding.BigEndianUnicode,
            _ => IsUtf8(content) ? Encoding.UTF8 : Encoding.Latin1,
        };
        return new StreamReader(new MemoryStream(content, writable: false), encoding, detectEncodingFromByteOrderMarks: true);
    }

    /// <summary>Finds the character between the values by looking at the first line.</summary>
    public static char Delimiter(byte[] content)
    {
        using var reader = Open(content);
        var counts = new Dictionary<char, int> { [','] = 0, [';'] = 0, ['\t'] = 0, ['|'] = 0 };
        var quoted = false;
        for (var letter = reader.Read(); letter >= 0 && (quoted || letter is not ('\n' or '\r')); letter = reader.Read())
        {
            quoted ^= letter == '"';
            if (!quoted && counts.TryGetValue((char)letter, out var count))
            {
                counts[(char)letter] = count + 1;
            }
        }

        return counts.MaxBy(item => item.Value).Key;
    }

    /// <summary>Reads rows. A value in quotes can hold separators, line breaks and doubled quotes.</summary>
    public static IEnumerable<IReadOnlyList<string>> Read(TextReader reader, char delimiter)
    {
        var row = new List<string>();
        var cell = new StringBuilder();
        var (quoted, started) = (false, false);
        while (reader.Read() is var next and >= 0)
        {
            var letter = (char)next;
            if (quoted)
            {
                if (letter != '"')
                {
                    cell.Append(letter);
                }
                else if (reader.Peek() == '"')
                {
                    cell.Append((char)reader.Read());
                }
                else
                {
                    quoted = false;
                }
            }
            else if (letter == '"' && cell.Length == 0)
            {
                (quoted, started) = (true, true);
            }
            else if (letter == delimiter)
            {
                row.Add(Take(cell));
                started = true;
            }
            else if (letter is '\n' or '\r')
            {
                if (letter == '\r' && reader.Peek() == '\n')
                {
                    reader.Read();
                }

                if (started || cell.Length > 0)
                {
                    row.Add(Take(cell));
                    yield return row;
                    row = [];
                }

                started = false;
            }
            else
            {
                cell.Append(letter);
            }
        }

        if (started || cell.Length > 0)
        {
            row.Add(Take(cell));
            yield return row;
        }
    }

    /// <summary>
    /// A spreadsheet runs text that starts like a formula, and somebody else may have typed that text.
    /// A quote in front turns it into plain text. <see cref="Unprotect"/> takes it away again.
    /// </summary>
    public static string Protect(string text) => text.Length > 0 && Risky.Contains(text[0], StringComparison.Ordinal) ? "'" + text : text;

    /// <summary>Removes the quote that <see cref="Protect"/> added.</summary>
    public static string Unprotect(string text) => text.Length > 1 && text[0] == '\'' && Risky.Contains(text[1], StringComparison.Ordinal) ? text[1..] : text;

    private static string Take(StringBuilder cell)
    {
        var text = cell.ToString();
        cell.Clear();
        return text;
    }

    private static bool IsUtf8(byte[] content)
    {
        try
        {
            _ = new UTF8Encoding(false, throwOnInvalidBytes: true).GetCharCount(content);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }
}

/// <summary>Writes a file with values separated by commas.</summary>
internal sealed class CsvWriter(Stream output) : ITableWriter
{
    // The mark at the start tells spreadsheets that the text is UTF-8.
    private readonly StreamWriter _writer = new(output, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), 65536, leaveOpen: true) { NewLine = "\r\n" };

    public void Write(IReadOnlyList<object?> cells)
    {
        for (var index = 0; index < cells.Count; index++)
        {
            if (index > 0)
            {
                _writer.Write(',');
            }

            var text = cells[index] switch
            {
                null => "",
                string value => Csv.Protect(value),
                DateTime time => time.ToString(time.TimeOfDay.Ticks % TimeSpan.TicksPerSecond == 0 ? "yyyy-MM-dd HH:mm:ss" : "yyyy-MM-dd HH:mm:ss.FFFFFFF", System.Globalization.CultureInfo.InvariantCulture),
                var other => Data.ValueCodec.ToJson(other)?.ToString() ?? "",
            };
            _writer.Write(text.AsSpan().IndexOfAny(",\"\r\n") >= 0 || (text.Length > 0 && (text[0] == ' ' || text[^1] == ' ')) ? $"\"{text.Replace("\"", "\"\"", StringComparison.Ordinal)}\"" : text);
        }

        _writer.WriteLine();
    }

    public ValueTask DisposeAsync() => _writer.DisposeAsync();
}
