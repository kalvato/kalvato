using System.Text.Json;
using Kalvato.Data;
using Kalvato.Engine;
using Kalvato.Resources;
using Kalvato.Sample.Shop.Data;

namespace Kalvato.Data.Tests;

public sealed class AccessTests(Databases databases)
{
    public static readonly TheoryData<Source> Sources = Server.Sources(onlyReads: true);

    [Theory, MemberData(nameof(Sources))]
    public async Task Second_line_of_a_column_follows_the_same_rules(Source source)
    {
        await using var session = await Session.OpenAsync(databases, source, panel => panel.AddResource<PeopleWithEmail>().AddResource<OrdersByPerson>());

        var hidden = JsonSerializer.Serialize(await session.ListAsync("customers"))
            + JsonSerializer.Serialize(await session.ListAsync("orders"))
            + JsonSerializer.Serialize(await session.Engine.DescribeAsync(session.Context, await session.ViewAsync("customers")));
        var shown = JsonSerializer.Serialize(await session.ListAsync("orders", null, session.As("Support")));

        Assert.DoesNotContain("Email", hidden);
        Assert.DoesNotContain("@", hidden);
        Assert.Contains("Customer.Email", shown);
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Filter_on_a_closed_resource_is_refused(Source source)
    {
        await using var session = await Session.OpenAsync(databases, source, panel => panel.AddResource<ClosedCustomers>().AddResource<Orders>());
        var request = new ListRequest { Filters = new Dictionary<string, JsonElement> { ["Customer"] = JsonSerializer.SerializeToElement("1") } };

        await Assert.ThrowsAsync<KalvatoException>(() => session.ListAsync("orders", request));
        await Assert.ThrowsAsync<KalvatoException>(() => session.ViewAsync("customers"));
        Assert.NotEmpty((await session.ListAsync("orders", request, session.As("Support"))).Rows);
    }

    [Theory]
    [InlineData(Source.PostgresSql)]
    [InlineData(Source.SqlServerSql)]
    public async Task Own_query_can_be_searched_sorted_and_opened(Source source)
    {
        await using var session = await Session.OpenAsync(databases, source, panel => panel.AddResource<CountryReport>());

        var list = await session.ListAsync("countries", new() { Sort = [new("People", Descending: true)] });
        var first = list.Rows[0];
        var found = await session.ListAsync("countries", new() { Search = first.Title });
        var record = await session.Engine.GetAsync(session.Context, await session.ViewAsync("countries"), first.Key);

        Assert.True(list.Rows.Count > 1);
        Assert.Contains(found.Rows, row => row.Key == first.Key);
        Assert.Equal(first.Title, record.Title);
        Assert.Empty(record.Abilities);
    }

    private sealed class PeopleWithEmail : Resource<Customer>
    {
        public override void Configure(ResourceBuilder<Customer> r)
        {
            r.Restrict(c => c.Email, "Support");
            r.Table(t => t.Column(c => c.Name).Description(c => c.Email));
        }
    }

    private sealed class OrdersByPerson : Resource<Order>
    {
        public override void Configure(ResourceBuilder<Order> r) => r.Table(t => t.Column(o => o.Customer.Name).Description(o => o.Customer.Email));
    }

    private sealed class ClosedCustomers : Resource<Customer>
    {
        public override void Configure(ResourceBuilder<Customer> r) => r.Policy(Ability.View, "Support");
    }

    private sealed class Country
    {
        public string Name { get; set; } = "";

        public int People { get; set; }
    }

    private sealed class CountryReport : Resource<Country>
    {
        public override string? SourceQuery => """SELECT country AS "Name", COUNT(*) AS "People" FROM customers WHERE country IS NOT NULL GROUP BY country""";

        public override string SourceKey => "Name";

        public override void Configure(ResourceBuilder<Country> r) => r.Table(t => t.Column(c => c.Name).Searchable().Sortable().Column(c => c.People).Sortable());
    }
}
