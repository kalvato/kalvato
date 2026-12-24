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

        // Questions are a package of their own. Without it, there is nothing to call.
        Assert.False(meta.GetProperty("hasQuestions").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync("/admin/api/ask/answer", new { resource = "orders" }, TestContext.Current.CancellationToken)).StatusCode);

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
    public async Task Upload_is_checked_saved_and_served_safely()
    {
        await using var app = await StartAsync();
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Kalvato", "1");
        byte[] picture = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];

        var fake = await UploadAsync(client, "page.png", "<script>alert(1)</script>"u8.ToArray());
        var page = await UploadAsync(client, "page.html", "<p>"u8.ToArray());
        var good = await UploadAsync(client, "My photo.png", picture);
        var value = (await good.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("value").GetString();
        var product = new Dictionary<string, object?>
        {
            ["Name"] = "With photo",
            ["Sku"] = Guid.NewGuid().ToString("N")[..12],
            ["Price"] = "5",
            ["Stock"] = 1,
            ["Category"] = "3",
            ["Photo"] = value,
        };
        var key = (await PostAsync(client, "resources/products/records", new { values = product })).GetProperty("key").GetString();
        var file = await client.GetAsync($"/admin/api/resources/products/records/{key}/files/Photo", TestContext.Current.CancellationToken);
        product["Photo"] = "../../appsettings.json";
        product["Sku"] = "other";
        var forged = await client.PostAsJsonAsync("/admin/api/resources/products/records", new { values = product }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, fake.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, page.StatusCode);
        Assert.Equal(picture, await file.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        Assert.Equal("image/png", file.Content.Headers.ContentType!.MediaType);
        Assert.Contains("sandbox", file.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Contains("my-photo.png", file.Content.Headers.ContentDisposition!.ToString());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, forged.StatusCode);
    }

    [Theory]
    [InlineData("Hello **you**", "<strong>you</strong>", null)]
    [InlineData("<script>alert(1)</script>", null, "<script")]
    [InlineData("[x](javascript:alert(1))", null, "javascript:")]
    public async Task Markdown_becomes_safe_html(string text, string? contains, string? without)
    {
        await using var app = await StartAsync();
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Kalvato", "1");

        var html = (await PostAsync(client, "markdown", new { text })).GetProperty("html").GetString()!;

        Assert.Contains(contains ?? "", html);
        Assert.True(without is null || !html.Contains(without, StringComparison.OrdinalIgnoreCase), html);
    }

    [Fact]
    public async Task Files_go_out_and_come_back_in_the_background()
    {
        await using var app = await StartAsync();
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Kalvato", "1");
        var stop = TestContext.Current.CancellationToken;

        var export = await WaitAsync(client, await PostAsync(client, "resources/products/export", new { format = "excel", columns = new[] { "Name", "Sku" } }));
        var file = await client.GetAsync($"/admin/api/jobs/{export.GetProperty("id").GetString()}/file", stop);
        Assert.Equal("done", export.GetProperty("state").GetString());
        Assert.Equal("PK"u8.ToArray(), (await file.Content.ReadAsByteArrayAsync(stop))[..2]);
        Assert.Contains(".xlsx", file.Content.Headers.ContentDisposition!.ToString());

        var id = Guid.NewGuid().ToString("N")[..8];
        var content = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes($"Name,Sku,Price,Stock,Category\nGood,{id},5,1,3\nBad,{id}-2,x,1,3\n"));
        var uploaded = await client.PostAsync("/admin/api/resources/products/import/plan", content, stop);
        var plan = await uploaded.Content.ReadFromJsonAsync<JsonElement>(stop);
        Assert.Equal(2, plan.GetProperty("plan").GetProperty("rows").GetInt32());
        var body = new { file = plan.GetProperty("file").GetString(), mapping = plan.GetProperty("plan").GetProperty("mapping") };
        var import = await WaitAsync(client, await PostAsync(client, "resources/products/import", body));
        Assert.Equal((1, 1), (import.GetProperty("done").GetInt32(), import.GetProperty("failed").GetInt32()));
        Assert.Contains("Enter a number.", await client.GetStringAsync($"/admin/api/jobs/{import.GetProperty("id").GetString()}/file?problems", stop));

        // The upload is used up, and a name that was not signed is refused.
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/admin/api/resources/products/import", body, stop)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/admin/api/resources/products/import", new { file = "../x", body.mapping }, stop)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/admin/api/jobs/{Guid.NewGuid()}/file", stop)).StatusCode);
    }

    [Fact]
    public async Task Address_names_the_tenant_and_every_request_checks_it()
    {
        await using var app = await StartAsync();
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Kalvato", "1");
        var stop = TestContext.Current.CancellationToken;

        // Without a tenant, the page leads to one and the API stays closed.
        var start = await client.GetAsync("/portal/orders?page=2", stop);
        Assert.Matches("^/portal/~[12]/orders\\?page=2$", start.Headers.Location!.ToString());
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/portal/api/meta", stop)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/portal/api/resources/orders/list", new { }, stop)).StatusCode);

        Assert.Contains("<base href=\"/portal/~2/\"", await client.GetStringAsync("/portal/~2/orders", stop));
        var meta = await client.GetFromJsonAsync<JsonElement>("/portal/~2/api/meta", stop);
        Assert.Equal("2", meta.GetProperty("tenant").GetProperty("key").GetString());
        Assert.True(meta.GetProperty("hasOtherTenants").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/portal/~2/api/resources/orders/list", new { }, stop)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync("/portal/~3/api/resources/orders/list", new { }, stop)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/portal/~3/api/meta", stop)).StatusCode);

        // Work in the background stays in the tenant.
        using var db = app.Services.CreateScope();
        var orders = db.ServiceProvider.GetRequiredService<ShopDb>().Orders;
        var response = await client.PostAsJsonAsync("/portal/~2/api/resources/orders/export", new { format = "csv", columns = new[] { "Number" } }, stop);
        var job = await WaitAsync(client, await response.Content.ReadFromJsonAsync<JsonElement>(stop), "/portal/~2/api/jobs/");
        Assert.Equal(("done", await orders.CountAsync(o => o.CustomerId == 2, stop)), (job.GetProperty("state").GetString(), job.GetProperty("done").GetInt32()));

        // The first panel does not know tenants.
        Assert.False((await client.GetFromJsonAsync<JsonElement>("/admin/api/meta", stop)).TryGetProperty("tenant", out _));
    }

    [Theory]
    [InlineData(null, "en")]
    [InlineData("fa-IR,en;q=0.5", "fa")]
    [InlineData("de,fa;q=0.3,en;q=0.8", "en")]
    [InlineData("en", "fa", "fa")]
    [InlineData("fa", "fa", "xx")]
    public async Task Page_opens_in_the_language_of_the_person(string? browser, string expected, string? picked = null)
    {
        await using var app = await StartAsync();
        using var client = app.GetTestClient();
        if (browser is not null)
        {
            client.DefaultRequestHeaders.Add("Accept-Language", browser);
        }

        if (picked is not null)
        {
            client.DefaultRequestHeaders.Add("Cookie", $"kalvato-language={picked}");
        }

        var page = await client.GetStringAsync("/admin", TestContext.Current.CancellationToken);

        Assert.Contains(expected == "fa" ? "<html lang=\"fa\" dir=\"rtl\">" : "<html lang=\"en\" dir=\"ltr\">", page);
        Assert.Equal(expected == "fa", page.Contains("kalvato-words", StringComparison.Ordinal));
        Assert.DoesNotContain("</script><b>", page);
    }

    [Fact]
    public async Task Labels_and_messages_are_translated_but_data_is_not()
    {
        await using var app = await StartAsync();
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Kalvato", "1");
        client.DefaultRequestHeaders.Add("Accept-Language", "fa");
        var stop = TestContext.Current.CancellationToken;

        var schema = await client.GetFromJsonAsync<JsonElement>("/admin/api/resources/orders", stop);
        var status = schema.GetProperty("columns").EnumerateArray().Single(column => column.GetProperty("name").GetString() == "Status");
        Assert.Equal(("سفارش‌ها", "وضعیت"), (schema.GetProperty("pluralLabel").GetString(), status.GetProperty("label").GetString()));
        Assert.Contains(status.GetProperty("choices").EnumerateArray(), choice => choice.GetProperty("label").GetString() == "پرداخت شده" && choice.GetProperty("value").GetString() == "Paid");

        var list = await PostAsync(client, "resources/orders/list", new { filters = new { Status = new[] { "Paid" } } });
        Assert.All(list.GetProperty("rows").EnumerateArray(), row => Assert.Equal("Paid", row.GetProperty("values").GetProperty("Status").GetString()));

        var wrong = await client.PostAsJsonAsync("/admin/api/resources/orders/list", new { filters = new { Nothing = 1 } }, stop);
        Assert.Equal("فیلتر «nothing» نیست.", (await wrong.Content.ReadFromJsonAsync<JsonElement>(stop)).GetProperty("title").GetString());

        // A file is written in the background, after the request has ended.
        var export = await WaitAsync(client, await PostAsync(client, "resources/orders/export", new { format = "csv", columns = new[] { "Number", "Status" }, list = new { filters = new { Status = new[] { "Paid" } } } }));
        Assert.Equal("خروجی سفارش‌ها", export.GetProperty("title").GetString());
        var lines = (await client.GetStringAsync($"/admin/api/jobs/{export.GetProperty("id").GetString()}/file", stop)).TrimStart('\ufeff').Split('\n');
        Assert.Equal("شماره,وضعیت", lines[0].TrimEnd('\r'));
        Assert.EndsWith(",پرداخت شده", lines[1].TrimEnd('\r'));
    }

    private static async Task<JsonElement> WaitAsync(HttpClient client, JsonElement job, string jobs = "/admin/api/jobs/")
    {
        for (var tries = 0; job.GetProperty("state").GetString() is "waiting" or "running" && tries < 100; tries++)
        {
            await Task.Delay(100, TestContext.Current.CancellationToken);
            job = await client.GetFromJsonAsync<JsonElement>(jobs + job.GetProperty("id").GetString(), TestContext.Current.CancellationToken);
        }

        return job;
    }

    private static Task<HttpResponseMessage> UploadAsync(HttpClient client, string name, byte[] content)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/admin/api/resources/products/uploads?field=Photo") { Content = new ByteArrayContent(content) };
        request.Headers.Add("X-File-Name", Uri.EscapeDataString(name));
        return client.SendAsync(request, TestContext.Current.CancellationToken);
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
        builder.Services.AddSingleton<Files.IFileStore>(new Files.LocalFileStore(Path.Combine(Path.GetTempPath(), "kalvato-test-files")));
        builder.Services.AddKalvato(panel => panel.AddEntityFramework<ShopDb>().AddResource<Orders>().AddResource<Products>()
            .AddLanguage("fa", "فارسی", new Dictionary<string, string>
            {
                ["Orders"] = "سفارش‌ها",
                ["Paid"] = "پرداخت شده",
                ["Number"] = "شماره",
                ["</script><b>"] = "</script><b>",
                ["Export of {name}"] = "خروجی {name}",
                ["There is no filter called '{name}'."] = "فیلتر «{name}» نیست.",
            })
            .AddLanguage("fa", "فارسی", new Dictionary<string, string> { ["Status"] = "وضعیت" }));
        builder.Services.AddKalvatoPanel("portal", panel => panel.AddEntityFramework<ShopDb>().AddResource<Orders>()
            .UseTenants<Customer>(_ => c => c.Id <= 2, t => t.Share<Product>().Share<Category>().Share<Tag>()));
        var app = builder.Build();
        app.MapKalvato();
        app.MapKalvato("/portal", "portal");
        await app.StartAsync(TestContext.Current.CancellationToken);
        return app;
    }
}
