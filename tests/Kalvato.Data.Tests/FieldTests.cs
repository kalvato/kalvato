using System.Text.Json;
using Kalvato.Engine;
using Kalvato.Resources;
using Kalvato.Sample.Shop.Data;
using Microsoft.Extensions.DependencyInjection;

namespace Kalvato.Data.Tests;

/// <summary>Every kind of field that has rules of its own, on both databases and with both providers.</summary>
public sealed class FieldTests(Databases databases)
{
    public static readonly TheoryData<Source> Sources = [.. Enum.GetValues<Source>()];

    [Theory, MemberData(nameof(Sources))]
    public async Task Values_are_stored_and_come_back(Source source)
    {
        await using var session = await OpenAsync(source);
        var view = await session.ViewAsync("suppliers");

        var key = await SaveAsync(session, view, null, new
        {
            Name = "North",
            Email = " a@example.com ",
            Phone = "+27 21 555",
            Website = "https://example.com",
            TaxNumber = "NL-1234-56",
            Rating = 4,
            OnTime = 85,
            Channels = new[] { "phone", "email" },
            DeliveryDays = new[] { "monday" },
            ReviewMonth = "2027-03",
            ContractFrom = "2026-01-01",
            ContractTo = "2026-12-31",
        });
        var form = (await session.Engine.FormAsync(session.Context, view, new() { Key = key })).Values;
        var shown = (await session.Engine.GetAsync(session.Context, view, key)).Values;

        Assert.Equal("a@example.com", form["Email"]);
        Assert.Equal(["phone", "email"], Texts(form["Channels"]));
        Assert.Equal(["phone", "email"], Texts(shown["Channels"]));
        Assert.Equal("2027-03-01", form["ReviewMonth"]);
        Assert.Equal((4, 85), (form["Rating"], form["OnTime"]));
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Wrong_shapes_are_refused(Source source)
    {
        await using var session = await OpenAsync(source);
        var view = await session.ViewAsync("suppliers");

        var wrong = await Assert.ThrowsAsync<KalvatoException>(() => SaveAsync(session, view, null, new
        {
            Name = "N",
            Email = "nobody",
            Phone = "call me",
            Website = "javascript:alert(1)",
            TaxNumber = "1234",
            Rating = 9,
            OnTime = 83,
            Channels = new[] { "pigeon" },
            DeliveryDays = new[] { "monday", "sunday" },
            ReviewMonth = "2027-13",
            ContractFrom = "2026-12-31",
            ContractTo = "2026-01-01",
        }));

        Assert.Equal(
            ["Channels", "ContractTo", "DeliveryDays", "Email", "Name", "OnTime", "Phone", "Rating", "ReviewMonth", "TaxNumber", "Website"],
            wrong.Errors!.Keys.Order(StringComparer.Ordinal));
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Password_never_leaves_the_server(Source source)
    {
        await using var session = await OpenAsync(source);
        var view = await session.ViewAsync("suppliers");

        var key = await SaveAsync(session, view, null, new { Name = "Secret", AccessKey = "abcdefgh" });
        var form = await session.Engine.FormAsync(session.Context, view, new() { Key = key });
        var first = await StoredAsync(session, key);
        await SaveAsync(session, view, key, new { Name = "Renamed", AccessKey = "" });
        var kept = await StoredAsync(session, key);
        var again = await Assert.ThrowsAsync<KalvatoException>(() => SaveAsync(session, view, key, new { AccessKey = "short" }));
        await SaveAsync(session, view, key, new { AccessKey = "12345678" });
        var changed = await StoredAsync(session, key);
        var record = await session.Engine.GetAsync(session.Context, view, key);
        var history = await session.Engine.ListHistoryAsync(session.Context, view, new());

        Assert.Equal("hgfedcba", first);
        Assert.Equal(first, kept);
        Assert.Equal("87654321", changed);
        Assert.Null(form.Values["AccessKey"]);
        Assert.True(form.Fields.Single(field => field.Name == "AccessKey").Saved);
        Assert.Equal(["AccessKey"], again.Errors!.Keys);
        Assert.DoesNotContain("AccessKey", record.Values.Keys);
        var text = JsonSerializer.Serialize(history);
        Assert.DoesNotContain("87654321", text);
        Assert.DoesNotContain("12345678", text);
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Blocks_follow_the_rules_of_their_own_form(Source source)
    {
        await using var session = await OpenAsync(source);
        var view = await session.ViewAsync("suppliers");

        var key = await SaveAsync(session, view, null, new
        {
            Name = "Blocks",
            Page = new object[]
            {
                new { type = "quote", values = new { Text = "Hello", Stars = 3 } },
                new { type = "note", values = new { Text = "World" } },
            },
        });
        var form = await session.Engine.FormAsync(session.Context, view, new() { Key = key });
        var stored = JsonSerializer.SerializeToElement(form.Values["Page"]);
        var shown = JsonSerializer.SerializeToElement((await session.Engine.GetAsync(session.Context, view, key)).Values["Page"]);
        var wrong = await Assert.ThrowsAsync<KalvatoException>(() => SaveAsync(session, view, key, new
        {
            Page = new object[] { new { type = "note", values = new { Text = "Fine" } }, new { type = "quote", values = new { Text = "", Stars = 9 } } },
        }));
        await Assert.ThrowsAsync<KalvatoException>(() => SaveAsync(session, view, key, new { Page = new object[] { new { type = "script", values = new { } } } }));
        await Assert.ThrowsAsync<KalvatoException>(() => SaveAsync(session, view, key, new { Page = new object[] { new { type = "note", values = new { Other = 1 } } } }));

        Assert.Equal(["quote", "note"], form.Fields.Single(field => field.Name == "Page").Blocks!.Select(block => block.Name));
        Assert.Equal("Hello", stored[0].GetProperty("values").GetProperty("Text").GetString());
        Assert.Equal("Quote", shown[0].GetProperty("label").GetString());
        Assert.Equal(["Page.1.Stars", "Page.1.Text"], wrong.Errors!.Keys.Order(StringComparer.Ordinal));
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Rows_keep_the_order_the_user_gave_them(Source source)
    {
        await using var session = await OpenAsync(source);
        var view = await session.ViewAsync("suppliers");

        var key = await SaveAsync(session, view, null, new { Name = "Order", Contacts = new object[] { new { values = new { Name = "One" } }, new { values = new { Name = "Two" } }, new { values = new { Name = "Three" } } } });
        var rows = await RowsAsync();
        await SaveAsync(session, view, key, new { Contacts = new[] { rows[2], rows[0], rows[1] }.Select(row => new { key = row.Key, values = new { row.Name } }) });

        Assert.Equal(["One", "Two", "Three"], rows.Select(row => row.Name));
        Assert.Equal(["Three", "One", "Two"], (await RowsAsync()).Select(row => row.Name));

        async Task<List<(string Key, string Name)>> RowsAsync()
        {
            var form = await session.Engine.FormAsync(session.Context, view, new() { Key = key });
            return [.. JsonSerializer.SerializeToElement(form.Values["Contacts"]).EnumerateArray()
                .Select(row => (row.GetProperty("key").GetString()!, row.GetProperty("values").GetProperty("Name").GetString()!))];
        }
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Rows_get_a_color_and_links_lead_somewhere(Source source)
    {
        await using var session = await OpenAsync(source);
        var view = await session.ViewAsync("suppliers");
        var key = await SaveAsync(session, view, null, new { Name = "Late", OnTime = 5, Email = "late@example.com", Phone = "+27 (21) 555", Website = "https://example.com" });

        var record = (await session.Engine.ListAsync(session.Context, view, new() { PageSize = 200 })).Rows.Single(row => row.Key == key);

        Assert.Equal(Tone.Danger, record.Tone);
        Assert.Equal(("mailto:late@example.com", "tel:+2721555", "https://example.com"), (record.Links!["Email"], record.Links["Phone"], record.Links["Website"]));
    }

    private Task<Session> OpenAsync(Source source) => Session.OpenAsync(databases, source, panel => panel.AddResource<Suppliers>(), "Editor");

    private static string[] Texts(object? value) => [.. JsonSerializer.SerializeToElement(value).EnumerateArray().Select(item => item.GetString()!)];

    private static Task<string> SaveAsync(Session session, ResourceView view, string? key, object values) => session.Engine.SaveAsync(
        session.Context, view, key, new() { Values = JsonSerializer.SerializeToElement(values).EnumerateObject().ToDictionary(item => item.Name, item => item.Value) });

    private static async Task<string?> StoredAsync(Session session, string key)
    {
        var id = int.Parse(key, System.Globalization.CultureInfo.InvariantCulture);
        return await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.SingleAsync(
            session.Services.GetRequiredService<ShopDb>().Suppliers.Where(s => s.Id == id).Select(s => s.AccessKey), TestContext.Current.CancellationToken);
    }

    private sealed class Quote
    {
        [System.ComponentModel.DataAnnotations.Required]
        public string Text { get; set; } = "";

        public int? Stars { get; set; }
    }

    private sealed class Note
    {
        public string? Text { get; set; }
    }

    private sealed class Suppliers : Resource<Supplier>
    {
        public override void Configure(ResourceBuilder<Supplier> r)
        {
            r.Table(t => t
                .Column(s => s.Name).Column(s => s.Email).Column(s => s.Phone).Column(s => s.Website).Column(s => s.OnTime).Progress()
                .RowTone(row => row.Get<int>("OnTime") is > 0 and < 10 ? Tone.Danger : null, s => s.OnTime));
            r.Form(f => f
                .Field(s => s.Name).MinLength(2)
                .Field(s => s.Email)
                .Field(s => s.Phone)
                .Field(s => s.Website)
                .Field(s => s.TaxNumber).Mask("aa-9999-99")
                .Field(s => s.AccessKey).MinLength(8).Password(text => string.Concat(text.Reverse()))
                .Field(s => s.Rating).Rating()
                .Field(s => s.OnTime).Slider(0, 100, 5)
                .Field(s => s.Channels).Select(new Choice("email", "Email"), new Choice("phone", "Phone")).Multiple()
                .Field(s => s.DeliveryDays).CheckboxList(new("monday", "Monday"), new("friday", "Friday"))
                .Field(s => s.ReviewMonth).Month()
                .DateRange(s => s.ContractFrom, s => s.ContractTo, "Contract")
                .Field(s => s.Page).Blocks(b => b.Add<Quote>("Quote", "quote", q => q.Field(x => x.Text).Field(x => x.Stars).Rating()).Add<Note>("Note"))
                .Repeater(s => s.Contacts, c => c.Field(x => x.Name), orderBy: c => c.Position));
        }
    }
}
