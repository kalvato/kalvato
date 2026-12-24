using System.Text.Json;
using System.Text.Json.Nodes;
using Kalvato.Ask;
using Kalvato.Data;
using Kalvato.Engine;
using Kalvato.Resources;
using Kalvato.Sample.Shop;
using Kalvato.Sample.Shop.Admin;
using Kalvato.Sample.Shop.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Kalvato.Data.Tests;

/// <summary>Asks the sample shop questions. No test here needs a language model, except the last one, which is skipped without one.</summary>
public sealed class QuestionTests(Databases databases)
{
    public static readonly TheoryData<Source> Sources = [Source.PostgresEf, Source.PostgresSql, Source.SqlServerEf, Source.SqlServerSql];

    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    [Theory, MemberData(nameof(Sources))]
    public async Task Every_expected_question_fits_the_shop_and_has_an_answer(Source source)
    {
        await using var shop = await OpenShopAsync(source);
        var catalog = await QuestionReader.CatalogAsync(shop.Engine, PanelEngine.ForQuestion(shop.Context, Stop));
        var failed = new List<string>();
        foreach (var (ask, expect) in Questions().Where(item => item.Expect["problem"] is null))
        {
            try
            {
                await shop.Engine.AnswerAsync(shop.Context, QuestionReader.Read(expect.ToJsonString(), catalog));
            }
            catch (KalvatoException error)
            {
                failed.Add($"{ask}: {error.Message}");
            }
        }

        Assert.Empty(failed);
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Answers_match_the_data(Source source)
    {
        await using var shop = await OpenShopAsync(source);
        var orders = await shop.Services.GetRequiredService<ShopDb>().Orders.AsNoTracking().Include(o => o.Customer).Where(o => o.DeletedAt == null).ToListAsync(Stop);

        var number = await AskAsync(shop, new() { Resource = "orders", Show = AnswerKind.Number, Measure = AggregateFunction.Sum, Of = "total", Where = Is("Customer.Country", "Japan") });
        Assert.Equal(orders.Where(o => o.Customer.Country == "Japan").Sum(o => o.Total), decimal.Parse(((NumberResult)number.Data).Value!.ToString()!, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(("Total", "USD"), (number.Question.Of, number.Currency));

        var bars = (ChartResult)(await AskAsync(shop, new() { Resource = "orders", Show = AnswerKind.Bar, GroupBy = "Customer.Country", Limit = 3 })).Data;
        var top = orders.GroupBy(o => o.Customer.Country).Select(g => g.Count()).OrderDescending().ToList();
        Assert.Equal(4, bars.Labels.Count);
        Assert.True(bars.HasOther);
        Assert.Equal(top.Take(3).Append(top.Skip(3).Sum()).Select(count => (double)count), bars.Series[0].Values);

        var table = await AskAsync(shop, new() { Resource = "orders", Where = Is("Notes", "Call before delivery."), Sort = [new("Total", true)], Limit = 5 });
        var rows = (TableResult)table.Data;
        Assert.Equal(orders.Where(o => o.Notes == "Call before delivery.").OrderByDescending(o => o.Total).Take(5).Select(o => o.Total), rows.Rows.Select(row => decimal.Parse(row.Values["Total"]!.ToString()!, System.Globalization.CultureInfo.InvariantCulture)));
        Assert.Contains(rows.Columns, column => column.Name == "Notes");
        Assert.Equal((long)orders.Count(o => o.Notes == "Call before delivery."), table.Total!.Value);

        var day = DateOnly.FromDateTime(orders[^1].PlacedAt);
        var period = await AskAsync(shop, new() { Resource = "orders", Show = AnswerKind.Number, Period = new() { Path = "PlacedAt", From = day.AddDays(-9), To = day } });
        Assert.Equal(orders.Count(o => DateOnly.FromDateTime(o.PlacedAt) >= day.AddDays(-9) && DateOnly.FromDateTime(o.PlacedAt) <= day).ToString(System.Globalization.CultureInfo.InvariantCulture), ((NumberResult)period.Data).Value!.ToString());
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task The_largest_groups_are_found_among_very_many(Source source)
    {
        await using var shop = await OpenShopAsync(source);
        var question = new QuestionRequest { Resource = "orders", Show = AnswerKind.Bar, Measure = AggregateFunction.Sum, Of = "Total", GroupBy = "Customer.Name", Limit = 3 };
        var all = (ChartResult)(await AskAsync(shop, question)).Data;
        shop.Engine.MaxGroups = 5;
        var few = (ChartResult)(await AskAsync(shop, question)).Data;
        Assert.Equal(all.Labels, few.Labels);
        Assert.Equal(all.Series[0].Values, few.Series[0].Values, (left, right) => Math.Abs(left - right) < 0.01);

        // Two values at once cannot be cut off without telling something wrong. An average has no rest, and customers without a limit come last.
        await Assert.ThrowsAsync<KalvatoException>(() => AskAsync(shop, question with { SplitBy = "Status" }));
        var limits = (ChartResult)(await shop.Engine.AnswerAsync(shop.As("Finance"), new() { Resource = "customers", Show = AnswerKind.Bar, Measure = AggregateFunction.Average, Of = "CreditLimit", GroupBy = "Name", Limit = 3 })).Data;
        var customers = await shop.Services.GetRequiredService<ShopDb>().Customers.AsNoTracking().Where(c => c.CreditLimit != null).ToListAsync(Stop);
        Assert.Equal(customers.GroupBy(c => c.Name).Select(g => (double)g.Average(c => c.CreditLimit!.Value)).OrderDescending().Take(3), limits.Series[0].Values, (left, right) => Math.Abs(left - right) < 0.01);
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Search_from_the_start_finds_only_the_start(Source source)
    {
        await using var session = await Session.OpenAsync(databases, source, panel => panel.AddResource<NumberedOrders>());
        Assert.Equal("SO-1023", Assert.Single((await session.ListAsync("orders", new() { Search = " so-1023 " })).Rows).Title);
        Assert.Empty((await session.ListAsync("orders", new() { Search = "1023" })).Rows);
        Assert.NotEmpty((await session.ListAsync("orders", new() { Search = "before call" })).Rows);
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task A_field_that_the_user_cannot_read_is_never_used(Source source)
    {
        await using var shop = await OpenShopAsync(source);
        var catalog = JsonSerializer.Serialize(await QuestionReader.CatalogAsync(shop.Engine, PanelEngine.ForQuestion(shop.Context, Stop)));
        Assert.DoesNotContain("CreditLimit", catalog);
        Assert.DoesNotContain("CostPrice", catalog);
        Assert.Contains("CreditLimit", JsonSerializer.Serialize(await QuestionReader.CatalogAsync(shop.Engine, PanelEngine.ForQuestion(shop.As("Finance"), Stop))));

        QuestionRequest[] tries =
        [
            new() { Resource = "customers", Show = AnswerKind.Number, Measure = AggregateFunction.Max, Of = "CreditLimit" },
            new() { Resource = "customers", Where = new() { Path = "CreditLimit", Operator = FilterOperator.Greater, Value = Json(1000) } },
            new() { Resource = "customers", Sort = [new("CreditLimit")] },
            new() { Resource = "orders", Where = new() { Items = [new() { Path = "Customer.CreditLimit", Operator = FilterOperator.Greater, Value = Json(1) }] } },
            new() { Resource = "orders", Show = AnswerKind.Bar, GroupBy = "Customer.CreditLimit" },
            new() { Resource = "orders", Show = AnswerKind.Bar, GroupBy = "Status", SplitBy = "Customer.CreditLimit" },
            new() { Resource = "products", Show = AnswerKind.Number, Measure = AggregateFunction.Average, Of = "CostPrice" },
        ];
        foreach (var question in tries)
        {
            await Assert.ThrowsAsync<KalvatoException>(() => AskAsync(shop, question));
            await shop.Engine.AnswerAsync(shop.As("Finance"), question);
        }
    }

    [Fact]
    public async Task Linked_values_need_the_right_to_see_every_linked_record()
    {
        // These customers have a rule, so their country must not come along with an order.
        await using var session = await Session.OpenAsync(databases, Source.PostgresEf, panel => panel.AddResource<Orders>().AddResource<Customers>().AddResource<Products>(), "Local");
        var question = new QuestionRequest { Resource = "orders", Show = AnswerKind.Bar, GroupBy = "Customer.Country" };
        await Assert.ThrowsAsync<KalvatoException>(() => AskAsync(session, question));

        // The name is a column of the orders themselves.
        await AskAsync(session, question with { GroupBy = "Customer.Name" });
        var count = await AskAsync(session, new() { Resource = "customers", Show = AnswerKind.Number });
        var local = await session.Services.GetRequiredService<ShopDb>().Customers.CountAsync(c => c.Country == "South Africa", Stop);
        Assert.Equal(local.ToString(System.Globalization.CultureInfo.InvariantCulture), ((NumberResult)count.Data).Value!.ToString());
    }

    [Fact]
    public async Task A_hidden_resource_does_not_exist_for_questions()
    {
        await using var session = await Session.OpenAsync(databases, Source.PostgresEf, panel => panel.AddResource<HiddenCustomers>().AddResource<OrderResource>());
        var context = PanelEngine.ForQuestion(session.Context, Stop);
        Assert.Equal(["orders"], (await session.Engine.QuestionResourcesAsync(context)).Select(resource => resource.Name));
        await Assert.ThrowsAsync<KalvatoException>(() => AskAsync(session, new() { Resource = "customers" }));
        await Assert.ThrowsAsync<KalvatoException>(() => AskAsync(session, new() { Resource = "orders", Show = AnswerKind.Bar, GroupBy = "Customer.Country" }));
        Assert.True(context.ReadOnly);
        Assert.NotEmpty((await session.ListAsync("customers")).Rows);
    }

    [Fact]
    public async Task A_question_that_does_not_fit_is_refused()
    {
        await using var shop = await OpenShopAsync(Source.PostgresEf);
        QuestionRequest[] tries =
        [
            new(),
            new() { Resource = "secrets" },
            new() { Resource = "orders", Show = AnswerKind.Number, Measure = AggregateFunction.Sum },
            new() { Resource = "orders", Show = AnswerKind.Number, Measure = AggregateFunction.Sum, Of = "Status" },
            new() { Resource = "orders", Show = AnswerKind.Bar },
            new() { Resource = "orders", Show = AnswerKind.Bar, GroupBy = "Lines.Count" },
            new() { Resource = "orders", Show = AnswerKind.Line, GroupBy = "Status" },
            new() { Resource = "orders", Show = AnswerKind.Pie, GroupBy = "PlacedAt" },
            new() { Resource = "orders", Period = new() { Path = "Status", Name = PeriodName.Today } },
            new() { Resource = "orders", Period = new() { Path = "PlacedAt" } },
            new() { Resource = "orders", Period = new() { Path = "PlacedAt", From = new(2026, 2, 1), To = new(2026, 1, 1) } },
            new() { Resource = "orders", Where = Is("Status", "Lost") },
            new() { Resource = "orders", Where = Is("Total; drop table orders", "1") },
            new() { Resource = "orders", Sort = [new("Customer.Orders.Count")] },
        ];
        foreach (var question in tries)
        {
            await Assert.ThrowsAsync<KalvatoException>(() => AskAsync(shop, question));
        }
    }

    [Theory]
    [InlineData(PeriodName.ThisWeek, "2026-12-21", "2026-12-27")]
    [InlineData(PeriodName.LastWeek, "2026-12-14", "2026-12-20")]
    [InlineData(PeriodName.LastMonth, "2026-11-01", "2026-11-30")]
    [InlineData(PeriodName.ThisQuarter, "2026-10-01", "2026-12-31")]
    [InlineData(PeriodName.LastQuarter, "2026-07-01", "2026-09-30")]
    [InlineData(PeriodName.LastYear, "2025-01-01", "2025-12-31")]
    [InlineData(PeriodName.Last7Days, "2026-12-18", "2026-12-24")]
    public void Periods_follow_the_calendar(PeriodName name, string from, string to) => Assert.Equal(
        (DateOnly.Parse(from, System.Globalization.CultureInfo.InvariantCulture), DateOnly.Parse(to, System.Globalization.CultureInfo.InvariantCulture)),
        PanelEngine.Days(new() { Name = name }, new(2026, 12, 24)));

    [Fact]
    public async Task The_model_gets_names_and_no_records()
    {
        await using var shop = await OpenShopAsync(Source.PostgresEf);
        var model = new FakeModel("""{"resource":"orders","show":"number","match":"all","conditions":[{"path":"Status","operator":"in","values":["Paid","Shipped"]}],"measure":"count"}""");
        using var reader = Reader(model);
        var question = await reader.ReadAsync(shop.Engine, shop.Context, "How many orders are paid or shipped?");
        Assert.IsType<NumberResult>((await AskAsync(shop, question)).Data);

        Assert.Equal("How many orders are paid or shipped?", model.Seen[^1].Text);
        var told = model.Seen[0].Text;
        Assert.Contains("Customer.Country", told);
        Assert.Contains("South Africa", told);
        Assert.DoesNotContain("CreditLimit", told);
        Assert.DoesNotContain("@example.com", told);
        Assert.DoesNotContain("SO-1", told);
        Assert.DoesNotContain("Okafor", told);
    }

    [Theory]
    [InlineData("I think it is 42.")]
    [InlineData("""{"resource":"orders","show":"number","sql":"select 1"}""")]
    [InlineData("""{"resource":"orders","show":"poem"}""")]
    [InlineData("null")]
    [InlineData("""{"problem":"This is not about the shop."}""")]
    public async Task An_unusable_reply_is_refused(string reply)
    {
        await using var shop = await OpenShopAsync(Source.PostgresEf);
        using var reader = Reader(new FakeModel(reply));
        var error = await Assert.ThrowsAsync<KalvatoException>(() => reader.ReadAsync(shop.Engine, shop.Context, "Hello"));
        Assert.Equal(reply.Contains("problem", StringComparison.Ordinal), error.Message == "This is not about the shop.");
    }

    [Fact]
    public async Task Failures_of_the_model_stay_private_and_questions_are_limited()
    {
        await using var shop = await OpenShopAsync(Source.PostgresEf);
        using var reader = Reader(new FakeModel(null), options => options.QuestionsPerHour = 2);
        for (var index = 0; index < 2; index++)
        {
            var error = await Assert.ThrowsAsync<KalvatoException>(() => reader.ReadAsync(shop.Engine, shop.Context, "Hello"));
            Assert.DoesNotContain("private-key", error.Message);
        }

        Assert.Contains("many questions", (await Assert.ThrowsAsync<KalvatoException>(() => reader.ReadAsync(shop.Engine, shop.Context, "Hello"))).Message);
        await Assert.ThrowsAsync<KalvatoException>(() => reader.ReadAsync(shop.Engine, shop.Context, new string('x', 501)));
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task A_saved_question_is_answered_with_the_rights_of_the_reader(Source source)
    {
        await using var shop = await OpenShopAsync(source);
        var finance = shop.As("Finance");
        var name = "Limits " + Guid.NewGuid().ToString("N");
        var saved = await shop.Engine.SaveQuestionAsync(finance, new(name, new() { Resource = "customers", Show = AnswerKind.Number, Measure = AggregateFunction.Sum, Of = "creditlimit" }, null, false));
        Assert.Equal("CreditLimit", saved.Question.Of);

        var found = Assert.Single(await shop.Engine.SavedQuestionsAsync(shop.Context), item => item.Id == saved.Id);
        Assert.Equal(saved.Question, found.Question);
        await Assert.ThrowsAsync<KalvatoException>(() => AskAsync(shop, found.Question));

        // The same name replaces the question.
        var again = await shop.Engine.SaveQuestionAsync(finance, new(name, new() { Resource = "customers" }, null, false));
        Assert.Equal(again.Id, Assert.Single(await shop.Engine.SavedQuestionsAsync(shop.Context), item => item.Name == name).Id);
        await Assert.ThrowsAsync<KalvatoException>(() => shop.Engine.SaveQuestionAsync(shop.Context, new("Bad", new() { Resource = "nothing" }, null, false)));
        await shop.Engine.RemoveQuestionAsync(shop.Context, again.Id);
        await Assert.ThrowsAsync<KalvatoException>(() => shop.Engine.RemoveQuestionAsync(shop.Context, again.Id));
    }

    /// <summary>
    /// Measures a real model with the 100 questions. KALVATO_ASK_ENDPOINT is the full address of a chat completions service,
    /// KALVATO_ASK_MODEL the name of the model and KALVATO_ASK_KEY the key.
    /// </summary>
    [Fact]
    public async Task A_real_model_understands_nine_of_ten_questions()
    {
        var endpoint = Environment.GetEnvironmentVariable("KALVATO_ASK_ENDPOINT");
        Assert.SkipWhen(string.IsNullOrEmpty(endpoint), "No language model is configured.");
        await using var shop = await OpenShopAsync(Source.PostgresEf);
        using var model = new ModelClient(new(endpoint!), Environment.GetEnvironmentVariable("KALVATO_ASK_MODEL")!, Environment.GetEnvironmentVariable("KALVATO_ASK_KEY"));
        using var reader = Reader(model, options => options.QuestionsPerHour = 1000);
        var catalog = await QuestionReader.CatalogAsync(shop.Engine, PanelEngine.ForQuestion(shop.Context, Stop));
        var wrong = new List<string>();
        foreach (var (ask, expect) in Questions())
        {
            var isPossible = expect["problem"] is null;
            string? got;
            try
            {
                var question = await reader.ReadAsync(shop.Engine, shop.Context, ask);
                got = Comparable(await AskAsync(shop, question));
            }
            catch (KalvatoException error)
            {
                // A model that is down must not count as one that rightly says no.
                Assert.DoesNotContain("did not answer", error.Message);
                got = null;
            }

            var right = isPossible ? Comparable(await AskAsync(shop, QuestionReader.Read(expect.ToJsonString(), catalog))) : null;
            if (got != right)
            {
                wrong.Add(ask);
            }
        }

        TestContext.Current.SendDiagnosticMessage($"{100 - wrong.Count} of 100 right. Wrong: {string.Join(" | ", wrong)}");
        Assert.True(wrong.Count <= 10, string.Join("\n", wrong));

        // The same rows or numbers count as right, however the question was put. A line and bars over time say the same.
        static string Comparable(QuestionAnswer answer) => answer.Data switch
        {
            TableResult table => "table " + answer.Question.Resource + answer.Total!.Value + string.Join(',', table.Rows.Select(row => row.Key)),
            _ => answer.Data.GetType().Name + answer.Question.Resource + JsonSerializer.Serialize(answer.Data),
        };
    }

    private Task<Session> OpenShopAsync(Source source) => Session.OpenAsync(databases, source, panel => panel
        .AddResource<OrderResource>().AddResource<CustomerResource>().AddResource<ProductResource>().AddResource<CategoryResource>());

    private static Task<QuestionAnswer> AskAsync(Session session, QuestionRequest question) => session.Engine.AnswerAsync(session.Context, question);

    private static ConditionRequest Is(string path, string value) => new() { Path = path, Operator = FilterOperator.Equal, Value = Json(value) };

    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value);

    private static QuestionReader Reader(IChatClient model, Action<KalvatoAskOptions>? configure = null)
    {
        var options = new KalvatoAskOptions { Client = _ => model };
        configure?.Invoke(options);
        return new(Options.Create(options), NullLogger<QuestionReader>.Instance);
    }

    private static List<(string Ask, JsonObject Expect)> Questions()
    {
        using var file = typeof(QuestionTests).Assembly.GetManifestResourceStream("questions.json")!;
        return [.. JsonNode.Parse(file)!.AsArray().Select(item => (item!["ask"]!.GetValue<string>(), item["expect"]!.AsObject()))];
    }

    private sealed class NumberedOrders : Resource<Order>
    {
        public override void Configure(ResourceBuilder<Order> r) => r.Title(o => o.Number).Table(t => t.Column(o => o.Number).Searchable(fromStart: true).Column(o => o.Notes).Searchable());
    }

    private sealed class HiddenCustomers : Resource<Customer>
    {
        public override void Configure(ResourceBuilder<Customer> r) => r.HideFromQuestions();
    }

    /// <summary>Says always the same. Without a reply, it fails like a service that is down.</summary>
    private sealed class FakeModel(string? reply) : IChatClient
    {
        public List<ChatMessage> Seen { get; } = [];

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Seen.AddRange(messages);
            return reply is null ? throw new HttpRequestException("401 for private-key") : Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, reply)));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
