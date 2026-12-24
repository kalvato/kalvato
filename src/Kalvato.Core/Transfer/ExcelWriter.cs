using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace Kalvato.Transfer;

/// <summary>Writes a workbook with one sheet, row by row, so that a large table does not have to fit in memory.</summary>
internal sealed class ExcelWriter : ITableWriter
{
    /// <summary>The most rows that a sheet can hold, with the heading.</summary>
    public const int MaxRows = 1_048_576;

    private const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string Relations = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string Header = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>";
    private const int MaxText = 32_767;

    private static readonly DateTime Start = new(1899, 12, 30);

    private readonly ZipArchive _archive;
    private readonly XmlWriter _sheet;
    private int _row;

    public ExcelWriter(Stream output, string title, int columns)
    {
        _archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        Add("[Content_Types].xml",
            "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
            "<Default Extension=\"xml\" ContentType=\"application/xml\"/><Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>" +
            "<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>" +
            "<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/></Types>");
        Add("_rels/.rels",
            $"<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"{Relations}/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>");
        Add("xl/workbook.xml",
            $"<workbook xmlns=\"{Main}\" xmlns:r=\"{Relations}\"><sheets><sheet name=\"{System.Security.SecurityElement.Escape(SheetName(title))}\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
        Add("xl/_rels/workbook.xml.rels",
            $"<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"{Relations}/worksheet\" Target=\"worksheets/sheet1.xml\"/>" +
            $"<Relationship Id=\"rId2\" Type=\"{Relations}/styles\" Target=\"styles.xml\"/></Relationships>");

        // The styles, by position: normal, heading, date, date with time, time.
        Add("xl/styles.xml",
            $"<styleSheet xmlns=\"{Main}\"><numFmts count=\"3\"><numFmt numFmtId=\"164\" formatCode=\"yyyy\\-mm\\-dd\"/><numFmt numFmtId=\"165\" formatCode=\"yyyy\\-mm\\-dd\\ hh:mm:ss\"/><numFmt numFmtId=\"166\" formatCode=\"hh:mm:ss\"/></numFmts>" +
            "<fonts count=\"2\"><font><sz val=\"11\"/><name val=\"Calibri\"/></font><font><b/><sz val=\"11\"/><name val=\"Calibri\"/></font></fonts>" +
            "<fills count=\"2\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill></fills><borders count=\"1\"><border/></borders>" +
            "<cellStyleXfs count=\"1\"><xf/></cellStyleXfs><cellXfs count=\"5\"><xf/><xf fontId=\"1\" applyFont=\"1\"/><xf numFmtId=\"164\" applyNumberFormat=\"1\"/><xf numFmtId=\"165\" applyNumberFormat=\"1\"/><xf numFmtId=\"166\" applyNumberFormat=\"1\"/></cellXfs></styleSheet>");

        _sheet = XmlWriter.Create(_archive.CreateEntry("xl/worksheets/sheet1.xml", CompressionLevel.Fastest).Open(), new XmlWriterSettings { Encoding = new UTF8Encoding(false), CloseOutput = true });
        _sheet.WriteStartDocument(standalone: true);
        _sheet.WriteStartElement("worksheet", Main);
        _sheet.WriteRaw("<sheetViews><sheetView workbookViewId=\"0\"><pane ySplit=\"1\" topLeftCell=\"A2\" activePane=\"bottomLeft\" state=\"frozen\"/></sheetView></sheetViews>");
        _sheet.WriteRaw($"<cols><col min=\"1\" max=\"{Math.Max(1, columns).ToString(CultureInfo.InvariantCulture)}\" width=\"20\" customWidth=\"1\"/></cols>");
        _sheet.WriteStartElement("sheetData", Main);
    }

    public void Write(IReadOnlyList<object?> cells)
    {
        _row++;
        _sheet.WriteStartElement("row", Main);
        foreach (var cell in cells)
        {
            Write(cell);
        }

        _sheet.WriteEndElement();
    }

    public ValueTask DisposeAsync()
    {
        _sheet.WriteEndDocument();
        _sheet.Dispose();
        _archive.Dispose();
        return ValueTask.CompletedTask;
    }

    private static string SheetName(string title)
    {
        var name = string.Concat(title.Where(letter => !"[]:*?/\\'".Contains(letter, StringComparison.Ordinal) && XmlConvert.IsXmlChar(letter))).Trim();
        return name.Length == 0 ? "Sheet1" : name[..Math.Min(name.Length, 31)];
    }

    private void Write(object? value)
    {
        _sheet.WriteStartElement("c", Main);
        switch (value)
        {
            case null:
                break;
            case bool flag:
                Value(flag ? "1" : "0", type: "b");
                break;
            case DateOnly date when date.Year >= 1900:
                Value((date.ToDateTime(default) - Start).TotalDays.ToString(CultureInfo.InvariantCulture), 2);
                break;
            case DateTime time when time.Year >= 1900:
                Value((time - Start).TotalDays.ToString("R", CultureInfo.InvariantCulture), 3);
                break;
            case TimeOnly time:
                Value(time.ToTimeSpan().TotalDays.ToString("R", CultureInfo.InvariantCulture), 4);
                break;

            // A sheet keeps 15 digits. A longer number, such as a large identifier, would change.
            case IConvertible and not string and not Enum and not DateTime and not char when Number(value) is { } number:
                Value(number);
                break;
            default:
                var text = Data.ValueCodec.ToJson(value)?.ToString() ?? "";
                _sheet.WriteAttributeString("t", "inlineStr");
                if (_row == 1)
                {
                    _sheet.WriteAttributeString("s", "1");
                }

                _sheet.WriteStartElement("is", Main);
                _sheet.WriteStartElement("t", Main);
                _sheet.WriteAttributeString("xml", "space", null, "preserve");
                _sheet.WriteString(Clean(text));
                _sheet.WriteEndElement();
                _sheet.WriteEndElement();
                break;
        }

        _sheet.WriteEndElement();
    }

    private void Value(string number, int style = 0, string? type = null)
    {
        if (type is not null)
        {
            _sheet.WriteAttributeString("t", type);
        }

        if (style > 0)
        {
            _sheet.WriteAttributeString("s", style.ToString(CultureInfo.InvariantCulture));
        }

        _sheet.WriteElementString("v", Main, number);
    }

    private static string? Number(object value)
    {
        if (value is double or float)
        {
            var real = Convert.ToDouble(value, CultureInfo.InvariantCulture);
            return double.IsFinite(real) ? real.ToString("R", CultureInfo.InvariantCulture) : null;
        }

        var text = Convert.ToDecimal(value, CultureInfo.InvariantCulture).ToString("0.############################", CultureInfo.InvariantCulture);
        return text.Count(char.IsAsciiDigit) <= 15 ? text : null;
    }

    private static string Clean(string text)
    {
        text = text.Length > MaxText ? text[..MaxText] : text;
        for (var index = 0; index < text.Length; index++)
        {
            if (char.IsSurrogatePair(text, index < text.Length - 1 ? index : Math.Max(0, index - 1)))
            {
                index++;
            }
            else if (!XmlConvert.IsXmlChar(text[index]))
            {
                return string.Concat(text.EnumerateRunes().Where(rune => rune.Value > 0xFFFF || XmlConvert.IsXmlChar((char)rune.Value)));
            }
        }

        return text;
    }

    private void Add(string name, string content)
    {
        using var writer = new StreamWriter(_archive.CreateEntry(name).Open(), new UTF8Encoding(false));
        writer.Write(Header + content);
    }
}
