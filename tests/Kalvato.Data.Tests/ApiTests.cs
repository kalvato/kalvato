using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kalvato.Sample.Shop.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Kalvato.Data.Tests;

/// <summary>Sends real requests to a panel in a small host app.</summary>
public sealed class ApiTests(Databases databases)
{
    [Fact]
    public async Task Lists_and_records_come_back_as_json()
    {
        await using var app = await StartAsync();
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Kalvato", "1");

        var meta = await client.GetFromJsonAsync<JsonElement>("/admin/api/meta", TestContext.Current.CancellationToken);
        Assert.Contains(meta.GetProperty("resources").EnumerateArray(), item => item.GetProperty("name").GetString() == "orders");

        var schema = await client.GetFromJsonAsync<JsonElement>("/admin/api/resources/orders", TestContext.Current.CancellationToken);
        Assert.Equal("badge", schema.GetProperty("columns").EnumerateArray().Single(column => column.GetProperty("name").GetString() == "Status").GetProperty("kind").GetString());

        var list = await PostAsync(client, "resources/orders/list", new { pageSize = 5, filters = new { Status = new[] { "Paid" } } });
        var rows = list.GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal(5, rows.Count);
        Assert.All(rows, row => Assert.Equal("Paid", row.GetProperty("values").GetProperty("Status").GetString()));

        // Decimals travel as text, because a browser would round large ones.
        Assert.Equal(JsonValueKind.String, rows[0].GetProperty("values").GetProperty("Total").ValueKind);

        var key = rows[0].GetProperty("key").GetString();
        var record = await client.GetFromJsonAsync<JsonElement>($"/admin/api/resources/orders/records/{key}", TestContext.Current.CancellationToken);
        Assert.Equal(rows[0].GetProperty("title").GetString(), record.GetProperty("title").GetString());

        var lines = await PostAsync(client, $"resources/orders/records/{key}/relations/lines/list", new { });
        Assert.NotEqual(0, lines.GetProperty("rows").GetArrayLength());

        var options = await PostAsync(client, "resources/orders/options/Customer", new { search = "a" });
        Assert.NotEqual(0, options.GetArrayLength());
    }

    [Theory]
    [InlineData("resources/nothing/list", "{}", HttpStatusCode.NotFound)]
    [InlineData("resources/orders/records/999999/relations/lines/list", "{}", HttpStatusCode.NotFound)]
    [InlineData("resources/orders/options/Lines", "{}", HttpStatusCode.NotFound)]
    [InlineData("resources/orders/list", "{", HttpStatusCode.BadRequest)]
    [InlineData("resources/orders/list", """{"sort":[{"path":"Id; DROP TABLE x"}]}""", HttpStatusCode.BadRequest)]
    [InlineData("resources/orders/list", """{"filters":{"Status":"Nothing"}}""", HttpStatusCode.BadRequest)]
    public async Task Wrong_requests_get_a_clear_answer(string address, string body, HttpStatusCode expected)
    {
        await using var app = await StartAsync();
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Kalvato", "1");

        var response = await client.PostAsync("/admin/api/" + address, new StringContent(body, System.Text.Encoding.UTF8, "application/json"), TestContext.Current.CancellationToken);

        Assert.Equal(expected, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Request_from_another_site_is_refused()
    {
        await using var app = await StartAsync();
        using var client = app.GetTestClient();

        var response = await client.PostAsJsonAsync("/admin/api/resources/orders/list", new { }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private static async Task<JsonElement> PostAsync(HttpClient client, string address, object body)
    {
        var response = await client.PostAsJsonAsync("/admin/api/" + address, body, TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
    }

    private async Task<WebApplication> StartAsync()
    {
        var connection = databases.ConnectionString(Source.PostgresEf);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development });
        builder.Logging.ClearProviders();
        builder.WebHost.UseTestServer();
        builder.Services.AddDbContext<ShopDb>(options => options.UseNpgsql(connection));
        builder.Services.AddAuthorization();
        builder.Services.AddKalvato(panel => panel.AddEntityFramework<ShopDb>().AddResource<Orders>().AddResource<Products>());
        var app = builder.Build();
        app.MapKalvato();
        await app.StartAsync(TestContext.Current.CancellationToken);
        return app;
    }
}
