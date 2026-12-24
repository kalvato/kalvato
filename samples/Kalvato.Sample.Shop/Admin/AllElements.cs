using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;
using Kalvato.Forms;
using Kalvato.Resources;

namespace Kalvato.Sample.Shop.Admin;

/// <summary>
/// Every field in one place, to look at and to try. It is a settings page, so it needs no table of its own.
/// Repeating rows, linked records and every kind of column are on the pages of orders, products and suppliers.
/// </summary>
public sealed class AllElements
{
    [Required, MaxLength(80)]
    public string Text { get; set; } = "A line of text";

    public string? LongText { get; set; } = "Several lines\nof text";

    public string? Email { get; set; } = "someone@example.com";

    public string? Phone { get; set; } = "+27 11 555 0100";

    public string? Website { get; set; } = "https://example.com";

    public string? Password { get; set; }

    public string? Code { get; set; } = "ab-1234-56";

    public string? City { get; set; } = "Porto";

    public int Number { get; set; } = 12;

    public decimal Money { get; set; } = 49.5m;

    public int Slider { get; set; } = 60;

    public int Rating { get; set; } = 4;

    public bool Switch { get; set; } = true;

    public bool Checkbox { get; set; } = true;

    public string? List { get; set; } = "medium";

    public string? Radio { get; set; } = "small";

    public string? Buttons { get; set; } = "large";

    public string? Several { get; set; } = "[\"small\",\"large\"]";

    public string? Checkboxes { get; set; } = "[\"medium\"]";

    public string? Tags { get; set; } = "[\"new\",\"sale\"]";

    public DateOnly? Date { get; set; } = new(2026, 5, 1);

    public DateTime? DateAndTime { get; set; } = new(2026, 5, 1, 9, 30, 0, DateTimeKind.Utc);

    public TimeOnly? Time { get; set; } = new(9, 30);

    public DateOnly? Month { get; set; } = new(2026, 5, 1);

    public DateOnly? From { get; set; } = new(2026, 5, 1);

    public DateOnly? To { get; set; } = new(2026, 5, 14);

    public string? RichText { get; set; } = "<p>Text with <strong>bold</strong> words and a <a href=\"https://example.com\">link</a>.</p>";

    public string? Markdown { get; set; } = "## A heading\n\n- One\n- Two";

    public string? Json { get; set; } = "{\n  \"size\": 3\n}";

    public string? KeysAndValues { get; set; } = "{\"Material\":\"Oak\",\"Width\":\"80 cm\"}";

    public string? Color { get; set; } = "#7c3aed";

    public string? File { get; set; }

    public string? Files { get; set; }

    public string? Image { get; set; }

    public string? Images { get; set; }

    public string? Blocks { get; set; }

    /// <summary>Adds the page.</summary>
    public static void Configure(PanelBuilder panel)
    {
        Choice[] sizes = [new("small", "Small"), new("medium", "Medium"), new("large", "Large")];
        panel.AddSettings<AllElements>("All elements", s => s.Icon("layout-grid").Menu("Settings", 20).Form(f => f.Tabs(tabs => tabs
            .Add("Text", t => t
                .Field(x => x.Text).Help("A help text below the field.")
                .Field(x => x.City).Suggestions("Berlin", "Cape Town", "Oslo", "Porto")
                .Field(x => x.Email).Email().Copyable()
                .Field(x => x.Phone).Phone()
                .Field(x => x.Website).Url()
                .Field(x => x.Password).Password(text => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))))
                .Field(x => x.Code).Mask("aa-9999-99")
                .Field(x => x.LongText).LongText())
            .Add("Numbers", t => t
                .Field(x => x.Number).Range(0, 100).Suffix("kg")
                .Field(x => x.Money).Money("USD")
                .Field(x => x.Slider).Slider().Suffix("%")
                .Field(x => x.Rating).Rating())
            .Add("Choices", t => t
                .Field(x => x.Switch).Toggle()
                .Field(x => x.Checkbox).Checkbox()
                .Field(x => x.List).Select(sizes)
                .Field(x => x.Several).Select(sizes).Multiple()
                .Field(x => x.Radio).Select(sizes).Radio()
                .Field(x => x.Buttons).Select(sizes).Buttons()
                .Field(x => x.Checkboxes).CheckboxList(sizes)
                .Field(x => x.Tags).Tags())
            .Add("Dates", t => t
                .Field(x => x.Date)
                .Field(x => x.DateAndTime)
                .Field(x => x.Time)
                .Field(x => x.Month).Month()
                .DateRange(x => x.From, x => x.To, "Date range"))
            .Add("Rich content", t => t
                .Field(x => x.RichText).RichText()
                .Field(x => x.Markdown).Markdown()
                .Field(x => x.Json).Label("JSON").Code()
                .Field(x => x.KeysAndValues).KeyValue()
                .Field(x => x.Color).Color()
                .Field(x => x.Blocks).Blocks(b => b
                    .Add<TitleBlock>("Title", "heading", x => x.Field(y => y.Title).FullWidth())
                    .Add<QuoteBlock>("Quote", "quote", x => x.Field(y => y.Text).Field(y => y.Name))))
            .Add("Files", t => t
                .Field(x => x.File).File(10, null, ".pdf", ".txt")
                .Field(x => x.Image).Image()
                .Field(x => x.Files).Files(10, null, ".pdf", ".txt")
                .Field(x => x.Images).Images())
            .Add("Layout", t => t
                .Text("Text between the fields.")
                .Callout("A highlighted message.", Tone.Info, "Good to know")
                .Callout("Something to look out for.", Tone.Warning)
                .Divider()
                .Fieldset("A group of fields", g => g.Text("Sections, columns, tabs, steps and groups can hold any field."))))));
    }

    private sealed class TitleBlock
    {
        [Required]
        public string Title { get; set; } = "";
    }

    private sealed class QuoteBlock
    {
        [Required]
        public string Text { get; set; } = "";

        public string? Name { get; set; }
    }
}
