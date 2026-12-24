using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Kalvato.Data;
using Kalvato.Forms;
using Kalvato.Transfer;

namespace Kalvato.Core.Tests;

public class TransferTests
{
    private static List<IReadOnlyList<string>> Read(string text) => [.. Csv.Read(Csv.Open(Encoding.UTF8.GetBytes(text)), Csv.Delimiter(Encoding.UTF8.GetBytes(text)))];

    [Fact]
    public void Csv_reads_quotes_line_breaks_and_empty_values()
    {
        var rows = Read("a,b,c\r\n1,\"x, \"\"y\"\"\nz\",\r\n\n,\"\",last");

        Assert.Equal(["a", "b", "c"], rows[0]);
        Assert.Equal(["1", "x, \"y\"\nz", ""], rows[1]);
        Assert.Equal(["", "", "last"], rows[2]);
        Assert.Equal(3, rows.Count);
    }

    [Theory]
    [InlineData("a;b\n1,5;2", ';')]
    [InlineData("a\tb\n1\t2", '\t')]
    [InlineData("\"a;b\",c\n", ',')]
    [InlineData("one\n1", ',')]
    public void Csv_finds_the_separator(string text, char expected) => Assert.Equal(expected, Csv.Delimiter(Encoding.UTF8.GetBytes(text)));

    [Fact]
    public void Csv_understands_common_encodings()
    {
        foreach (var bytes in new[] { Encoding.UTF8.GetBytes("Café"), [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes("Café")], [.. Encoding.Unicode.Preamble, .. Encoding.Unicode.GetBytes("Café")], Encoding.Latin1.GetBytes("Café") })
        {
            using var reader = Csv.Open(bytes);
            Assert.Equal("Café", reader.ReadToEnd());
        }
    }

    [Fact]
    public async Task Csv_text_cannot_become_a_formula_and_comes_back_the_same()
    {
        using var file = new MemoryStream();
        await using (var writer = new CsvWriter(file))
        {
            writer.Write(["=1+1", -5, "a\"b", new DateTime(2026, 12, 31, 8, 30, 0), 1.50m, true, null]);
        }

        var text = Encoding.UTF8.GetString(file.ToArray());
        Assert.Equal("\uFEFF'=1+1,-5,\"a\"\"b\",2026-12-31 08:30:00,1.50,True,\r\n", text);
        Assert.Equal("=1+1", Csv.Unprotect(Csv.Protect("=1+1")));
        Assert.Equal("'tis", Csv.Unprotect(Csv.Protect("'tis")));
    }

    [Fact]
    public async Task Excel_file_keeps_types()
    {
        using var file = new MemoryStream();
        await using (var writer = new ExcelWriter(file, "Orders: [2026]", 5))
        {
            writer.Write(["Name", "Total", "Day", "Paid", "Big"]);
            writer.Write(["=A1 <b>\u0001😀", 12.5m, new DateOnly(2026, 12, 31), true, 1234567890123456789L]);
        }

        using var zip = new ZipArchive(new MemoryStream(file.ToArray()));
        var sheet = XDocument.Load(zip.GetEntry("xl/worksheets/sheet1.xml")!.Open());
        var cells = sheet.Descendants().Where(node => node.Name.LocalName == "c").Skip(5).ToList();
        Assert.Equal("=A1 <b>😀", cells[0].Value);
        Assert.Equal("12.5", cells[1].Value);
        Assert.Equal(("46387", "2"), (cells[2].Value, cells[2].Attribute("s")!.Value));
        Assert.Equal("b", cells[3].Attribute("t")!.Value);
        Assert.Equal(("1234567890123456789", "inlineStr"), (cells[4].Value, cells[4].Attribute("t")!.Value));
        Assert.Contains("Orders 2026", XDocument.Load(zip.GetEntry("xl/workbook.xml")!.Open()).ToString());
        Assert.All(zip.Entries, entry => XDocument.Load(entry.Open()));
    }

    [Theory]
    [InlineData(typeof(decimal), "1,234.50", false, "1234.50")]
    [InlineData(typeof(decimal), "$ 1,234.50", false, "1234.50")]
    [InlineData(typeof(decimal), "EUR 12", false, "12")]
    [InlineData(typeof(decimal), "1.234,50", true, "1234.50")]
    [InlineData(typeof(decimal), "-3,5", true, "-3.5")]
    [InlineData(typeof(decimal), "1,5", false, null)]
    [InlineData(typeof(decimal), "1.5", true, null)]
    [InlineData(typeof(int), "12 boxes", false, null)]
    [InlineData(typeof(bool), "Yes", false, "true")]
    [InlineData(typeof(bool), "maybe", false, null)]
    public void Numbers_are_read_the_way_people_write_them(Type type, string text, bool comma, string? expected) =>
        Assert.Equal(expected, Value(type, text, new CellReader(DateOrder.YearFirst, comma, TimeZoneInfo.Utc)));

    [Theory]
    [InlineData("2026-03-04", DateOrder.YearFirst, "2026-03-04")]
    [InlineData("04/03/2026", DateOrder.DayFirst, "2026-03-04")]
    [InlineData("3/4/26", DateOrder.MonthFirst, "2026-03-04")]
    [InlineData("04.03.2026", DateOrder.DayFirst, "2026-03-04")]
    [InlineData("04/03/2026", DateOrder.YearFirst, null)]
    [InlineData("31/02/2026", DateOrder.DayFirst, null)]
    [InlineData("soon", DateOrder.YearFirst, null)]
    public void Dates_never_swap_day_and_month(string text, DateOrder order, string? expected) =>
        Assert.Equal(expected, Value(typeof(DateOnly), text, new CellReader(order, false, TimeZoneInfo.Utc)));

    [Theory]
    [InlineData("2026-03-04 10:00", "2026-03-04T08:00:00Z")]
    [InlineData("2026-03-04T10:00:00Z", "2026-03-04T10:00:00Z")]
    [InlineData("2026-03-04 10:00 +05:00", "2026-03-04T05:00:00Z")]
    public void Times_belong_to_the_zone_of_the_user(string text, string expected) =>
        Assert.Equal(expected, Value(typeof(DateTimeOffset), text, new CellReader(DateOrder.YearFirst, false, TimeZoneInfo.FindSystemTimeZoneById("Africa/Johannesburg"))));

    [Fact]
    public void Date_order_is_guessed_only_when_it_is_certain()
    {
        Assert.Equal(DateOrder.DayFirst, CellReader.Guess(["01/02/2026", "13/02/2026"]));
        Assert.Equal(DateOrder.MonthFirst, CellReader.Guess(["01/02/2026", "02/13/2026"]));
        Assert.Null(CellReader.Guess(["01/02/2026", "2026-01-01"]));
    }

    private static string? Value(Type type, string text, CellReader reader)
    {
        var field = new FieldDefinition { Name = "Value", Label = "Value", Kind = FieldKind.Text, Property = new PropertyModel { Name = "Value", Type = type } };
        var (error, json) = reader.Read(field, text);
        return error is null && FieldCodec.Read(field, json, out var value) is null && value is not null ? value is bool flag ? (flag ? "true" : "false") : ValueCodec.ToJson(value)?.ToString() : null;
    }
}
