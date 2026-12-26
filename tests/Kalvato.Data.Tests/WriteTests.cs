using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Kalvato.Actions;
using Kalvato.Engine;
using Kalvato.Forms;
using Kalvato.Resources;
using Kalvato.Sample.Shop.Data;

namespace Kalvato.Data.Tests;

/// <summary>Adding, changing and deleting, on both databases and with both providers.</summary>
public sealed class WriteTests(Databases databases)
{
    public static readonly TheoryData<Source> Sources = Server.Sources();

    [Theory, MemberData(nameof(Sources))]
    public async Task Record_can_be_added_changed_and_deleted(Source source)
    {
        await using var session = await OpenAsync(source);
        var view = await session.ViewAsync("customers");
        var email = Unique() + "@example.com";

        var form = await session.Engine.FormAsync(session.Context, view, new());
        var key = await SaveAsync(session, view, null, new { Name = " Ada Byron ", Email = email });
        var added = await ValuesAsync(session, view, key);
        await SaveAsync(session, view, key, new { Country = "Norway", IsActive = false });
        var changed = await ValuesAsync(session, view, key);
        await session.Engine.ChangeAsync(session.Context, view, Ability.Delete, new() { Keys = [key] });

        Assert.DoesNotContain(form.Fields, field => field.Name is "Id" or "CreatedAt");
        Assert.True(form.Fields.Single(field => field.Name == "Email").Required);
        Assert.Equal(true, form.Values["IsActive"]);
        Assert.Equal("Ada Byron", added["Name"]);
        Assert.Equal(true, added["IsActive"]);
        Assert.StartsWith(DateTime.UtcNow.Year.ToString(System.Globalization.CultureInfo.InvariantCulture), (string)added["CreatedAt"]!);
        Assert.Equal(("Ada Byron", "Norway", false), (changed["Name"], changed["Country"], changed["IsActive"]));
        Assert.Equal(added["CreatedAt"], changed["CreatedAt"]);
        await Assert.ThrowsAsync<KalvatoException>(() => ValuesAsync(session, view, key));
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Wrong_values_are_explained_for_each_field(Source source)
    {
        await using var session = await OpenAsync(source);
        var view = await session.ViewAsync("customers");
        var taken = (string)(await ValuesAsync(session, view, "1"))["Email"]!;

        var empty = await FailAsync(() => SaveAsync(session, view, null, new { }));
        var wrong = await FailAsync(() => SaveAsync(session, view, null, new { Name = new string('x', 121), Email = "nothing", CreditLimit = -1, BirthDate = "soon" }));
        var twice = await FailAsync(() => SaveAsync(session, view, null, new { Name = "Copy", Email = taken }));
        var unknown = await FailAsync(() => SaveAsync(session, view, null, new { Name = "A", Id = 5 }));

        Assert.Equal(["Email", "Name"], empty.Errors!.Keys.Order());
        Assert.Equal(["BirthDate", "CreditLimit", "Email", "Name"], wrong.Errors!.Keys.Order());
        Assert.Equal(["Email"], twice.Errors!.Keys);
        Assert.Contains("Id", unknown.Message);
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Order_is_saved_with_its_lines_in_one_go(Source source)
    {
        await using var session = await OpenAsync(source);
        var view = await session.ViewAsync("orders");
        var products = (await session.ListAsync("products", new() { PageSize = 3 })).Rows;
        var number = Unique();

        var key = await SaveAsync(session, view, null, new
        {
            Number = number,
            Customer = "3",
            PlacedAt = "2026-03-01T10:00:00Z",
            Lines = new object[]
            {
                new { values = new { Product = products[0].Key, Quantity = 2, UnitPrice = "10.50" } },
                new { values = new { Product = products[1].Key, Quantity = 1, UnitPrice = "4" } },
            },
        });
        var form = await session.Engine.FormAsync(session.Context, view, new() { Key = key });
        var lines = JsonSerializer.SerializeToElement(form.Values["Lines"]).EnumerateArray().ToList();

        // One line changes, one goes and one is new.
        await SaveAsync(session, view, key, new
        {
            Lines = new object[]
            {
                new { key = lines[0].GetProperty("key").GetString(), values = new { Quantity = 5 } },
                new { values = new { Product = products[2].Key, Quantity = 1, UnitPrice = "1.25" } },
            },
        });
        var after = await session.Engine.FormAsync(session.Context, view, new() { Key = key });
        var changed = JsonSerializer.SerializeToElement(after.Values["Lines"]).EnumerateArray().ToList();
        var wrong = await FailAsync(() => SaveAsync(session, view, key, new { Lines = new object[] { new { values = new { Quantity = 0 } } } }));

        Assert.Equal(2, lines.Count);

        Assert.Equal(2, changed.Count);
        Assert.Equal(lines[0].GetProperty("key").GetString(), changed[0].GetProperty("key").GetString());
        Assert.Equal("5", changed[0].GetProperty("values").GetProperty("Quantity").ToString());
        Assert.Equal(products[0].Key, changed[0].GetProperty("values").GetProperty("Product").GetString());
        Assert.Equal(53.75m, decimal.Parse((string)(await ValuesAsync(session, view, key))["Total"]!, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Contains("Lines.0.Product", wrong.Errors!.Keys);
        Assert.Contains("Lines.0.Quantity", wrong.Errors!.Keys);
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Failed_hook_undoes_everything(Source source)
    {
        await using var session = await OpenAsync(source);
        var view = await session.ViewAsync("orders");
        var number = "FAIL-" + Unique()[..8];
        var product = (await session.ListAsync("products", new() { PageSize = 1 })).Rows[0].Key;

        var error = await FailAsync(() => SaveAsync(session, view, null, new
        {
            Number = number,
            Customer = "3",
            PlacedAt = "2026-03-01T10:00:00Z",
            Lines = new object[] { new { values = new { Product = product, Quantity = 1, UnitPrice = "1" } } },
        }));

        Assert.Equal("This order cannot be saved.", error.Message);
        Assert.Empty((await session.ListAsync("orders", new() { Search = number })).Rows);
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Many_to_many_links_are_added_and_removed(Source source)
    {
        await using var session = await OpenAsync(source);
        var view = await session.ViewAsync("products");
        var key = await SaveAsync(session, view, null, new { Name = "Test lamp", Sku = Unique()[..12], Price = "5", Stock = 1, Category = "3", Tags = new[] { "1", "2" } });
        await SaveAsync(session, view, key, new { Tags = new[] { "2", "3" } });
        var form = await session.Engine.FormAsync(session.Context, view, new() { Key = key });
        var tags = await session.Engine.OpenAsync(session.Context, "products", key, "Tags");
        await session.Engine.LinkAsync(session.Context, tags, ["4"], link: true);
        await session.Engine.LinkAsync(session.Context, tags, ["2"], link: false);
        var linked = await session.Engine.ListAsync(session.Context, tags, new());

        Assert.Equal(["2", "3"], ((IEnumerable<object?>)form.Values["Tags"]!).Cast<string>());
        Assert.Equal(["3", "4"], linked.Rows.Select(row => row.Key).Order());
        Assert.Equal(["Tags"], (await FailAsync(() => SaveAsync(session, view, key, new { Tags = new[] { "999" } }))).Errors!.Keys);
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Two_people_changing_the_same_field_are_told(Source source)
    {
        await using var session = await OpenAsync(source);
        var view = await session.ViewAsync("customers");
        var key = await SaveAsync(session, view, null, new { Name = "First", Email = Unique() + "@example.com", Country = "Italy" });
        await SaveAsync(session, view, key, new { Name = "Second" }, new { Name = "First" });

        var error = await FailAsync(() => SaveAsync(session, view, key, new { Name = "Third" }, new { Name = "First" }));
        await SaveAsync(session, view, key, new { Country = "Japan" }, new { Country = "Italy" });
        await SaveAsync(session, view, key, new { Name = "Second" }, new { Name = "First" });
        var values = await ValuesAsync(session, view, key);

        Assert.Equal(FailureReason.Conflict, error.Reason);
        Assert.Contains("Second", JsonSerializer.Serialize(error.Details));
        Assert.Equal(("Second", "Japan"), (values["Name"], values["Country"]));
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Deleted_order_can_be_restored_or_removed_for_good(Source source)
    {
        await using var session = await OpenAsync(source);
        var view = await session.ViewAsync("orders");
        var number = Unique();
        var key = await AddOrderAsync(session, view, number);

        await session.Engine.ChangeAsync(session.Context, view, Ability.Delete, new() { Keys = [key] });
        var hidden = await session.ListAsync("orders", new() { Search = number });
        var trash = await session.ListAsync("orders", new() { Search = number, Trashed = true });
        var form = await FailAsync(() => session.Engine.FormAsync(session.Context, view, new() { Key = key }));
        await session.Engine.ChangeAsync(session.Context, view, Ability.Restore, new() { Keys = [key] });
        var restored = await session.ListAsync("orders", new() { Search = number });
        var notDeleted = await FailAsync(() => session.Engine.ChangeAsync(session.Context, view, Ability.ForceDelete, new() { Keys = [key] }));
        await session.Engine.ChangeAsync(session.Context, view, Ability.Delete, new() { All = new() { Search = number } });
        await session.Engine.ChangeAsync(session.Context, view, Ability.ForceDelete, new() { Keys = [key] });
        var gone = await session.ListAsync("orders", new() { Search = number, Trashed = true });

        Assert.Empty(hidden.Rows);
        Assert.Equal(["restore", "forceDelete"], trash.Rows.Single().Abilities);
        Assert.Equal(FailureReason.NotFound, form.Reason);
        Assert.Contains("delete", restored.Rows.Single().Abilities);
        Assert.Equal(FailureReason.NotFound, notDeleted.Reason);
        Assert.Empty(gone.Rows);
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Action_runs_on_allowed_records_and_skips_the_rest(Source source)
    {
        await using var session = await OpenAsync(source);
        var view = await session.ViewAsync("orders");
        var number = Unique();
        var first = await AddOrderAsync(session, view, number + "a");
        var second = await AddOrderAsync(session, view, number + "b");

        var one = await session.Engine.RunActionAsync(session.Context, view, "mark-as-paid", new() { Keys = [first], Values = Json(new { Note = "Bank" }) });
        var both = await session.Engine.RunActionAsync(session.Context, view, "mark-as-paid", new() { All = new() { Search = number }, Values = Json(new { Note = "Cash" }) });
        var again = await FailAsync(() => session.Engine.RunActionAsync(session.Context, view, "mark-as-paid", new() { Keys = [first], Values = Json(new { Note = "Bank" }) }));
        var empty = await FailAsync(() => session.Engine.RunActionAsync(session.Context, view, "mark-as-paid", new() { Keys = [second], Values = Json(new { }) }));
        var rows = (await session.ListAsync("orders", new() { Search = number })).Rows;

        Assert.Equal((1, 0, "Paid by Bank"), (one.Changed, one.Skipped, one.Result!.Message));
        Assert.Equal((1, 1), (both.Changed, both.Skipped));
        Assert.Equal(FailureReason.NotFound, again.Reason);
        Assert.Equal(["Note"], empty.Errors!.Keys);
        Assert.All(rows, row => Assert.Equal("Paid", row.Values["Status"]));
        Assert.All(rows, row => Assert.DoesNotContain("action:mark-as-paid", row.Abilities));
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Rules_hold_for_every_way_of_writing(Source source)
    {
        await using var session = await OpenAsync(source);
        var customers = await session.ViewAsync("customers");
        var key = await SaveAsync(session, customers, null, new { Name = "Rules", Email = Unique() + "@example.com" });
        var guest = session.As("Guest");
        var restricted = await session.ViewAsync("customers", guest);

        var hidden = await FailAsync(() => SaveAsync(session, restricted, key, new { CreditLimit = 5 }, context: guest));
        var locked = await FailAsync(() => SaveAsync(session, restricted, key, new { IsActive = false }, context: guest));
        var form = await session.Engine.FormAsync(guest, restricted, new() { Key = key });
        var delete = await FailAsync(() => session.Engine.ChangeAsync(guest, restricted, Ability.Delete, new() { Keys = [key] }));

        // Tags are read only for everyone but the editor, and categories cannot be opened by a guest at all.
        var products = await session.ViewAsync("products", guest);
        var options = await FailAsync(() => session.Engine.FieldOptionsAsync(guest, products, new() { Field = "Category" }));

        Assert.Equal(FailureReason.Invalid, hidden.Reason);
        Assert.Equal(["IsActive"], locked.Errors!.Keys);
        Assert.DoesNotContain(form.Fields, field => field.Name == "CreditLimit");
        Assert.False(form.Values.ContainsKey("CreditLimit"));
        Assert.True(form.Fields.Single(field => field.Name == "IsActive").ReadOnly);
        Assert.Equal(FailureReason.Forbidden, delete.Reason);
        Assert.Equal(FailureReason.NotFound, options.Reason);
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Record_cannot_be_moved_out_of_reach(Source source)
    {
        await using var session = await Session.OpenAsync(databases, source, panel => panel.AddResource<NorwayOnly>());
        var view = await session.ViewAsync("customers");
        var email = Unique() + "@example.com";
        var key = await SaveAsync(session, view, null, new { Name = "Inside", Email = email, Country = "Norway" });

        var moved = await FailAsync(() => SaveAsync(session, view, key, new { Country = "Italy" }));
        var added = await FailAsync(() => SaveAsync(session, view, null, new { Name = "Outside", Email = "x" + email, Country = "Italy" }));

        Assert.Equal(FailureReason.Forbidden, moved.Reason);
        Assert.Equal(FailureReason.Forbidden, added.Reason);
        Assert.Equal("Norway", (await ValuesAsync(session, view, key))["Country"]);
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Form_reacts_to_what_is_filled_in(Source source)
    {
        await using var session = await OpenAsync(source);
        var view = await session.ViewAsync("orders");

        var first = await session.Engine.FormAsync(session.Context, view, new());
        var paid = await session.Engine.FormAsync(session.Context, view, new() { Values = Json(new { Status = "Paid" }), Changed = "Status" });
        var missing = await FailAsync(() => SaveAsync(session, view, null, new { Number = Unique(), Customer = "3", PlacedAt = "2026-03-01", Status = "Paid" }));

        Assert.Contains("Status", first.Live);
        Assert.DoesNotContain(first.Fields, field => field.Name == "PaidAt");
        Assert.True(paid.Fields.Single(field => field.Name == "PaidAt").Required);
        Assert.Equal("Thank you!", paid.Values["Notes"]);
        Assert.Equal(["PaidAt"], missing.Errors!.Keys);
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Linked_record_is_added_from_the_page_of_its_parent(Source source)
    {
        await using var session = await OpenAsync(source);
        var orders = await session.ViewAsync("orders");
        var key = await AddOrderAsync(session, orders, Unique());
        var product = (await session.ListAsync("products", new() { PageSize = 1 })).Rows[0].Key;
        var lines = await session.Engine.OpenAsync(session.Context, "orders", key, "Lines");

        var form = await session.Engine.FormAsync(session.Context, lines, new());
        var line = await SaveAsync(session, lines, null, new { Product = product, Quantity = 3, UnitPrice = "2" });
        var list = await session.Engine.ListAsync(session.Context, lines, new());

        Assert.DoesNotContain(form.Fields, field => field.Name == "Order");
        Assert.Equal(line, Assert.Single(list.Rows).Key);
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Record_in_use_is_kept_with_a_clear_message(Source source)
    {
        await using var session = await OpenAsync(source);
        var view = await session.ViewAsync("customers");
        var customer = (await session.ListAsync("orders", new() { PageSize = 1 })).Rows[0].Related!["Customer.Name"];

        var error = await FailAsync(() => session.Engine.ChangeAsync(session.Context, view, Ability.Delete, new() { Keys = [customer] }));

        Assert.Equal(FailureReason.Conflict, error.Reason);
        Assert.Contains("Other records depend on this one", error.Message);
    }

    private Task<Session> OpenAsync(Source source) => Session.OpenAsync(
        databases, source, panel => panel.AddResource<Orders>().AddResource<Customers>().AddResource<Products>().AddResource<Categories>(), "Editor");

    private static string Unique() => Guid.NewGuid().ToString("N")[..16];

    private static Dictionary<string, JsonElement> Json(object values) =>
        JsonSerializer.SerializeToElement(values).EnumerateObject().ToDictionary(item => item.Name, item => item.Value);

    private static Task<string> SaveAsync(Session session, ResourceView view, string? key, object values, object? original = null, KalvatoContext? context = null) =>
        session.Engine.SaveAsync(context ?? session.Context, view, key, new() { Values = Json(values), Original = original is null ? null : Json(original) });

    private static async Task<IReadOnlyDictionary<string, object?>> ValuesAsync(Session session, ResourceView view, string key, string? only = null)
    {
        _ = only;
        return (await session.Engine.GetAsync(session.Context, view, key)).Values;
    }

    private static Task<KalvatoException> FailAsync(Func<Task> run) => Assert.ThrowsAsync<KalvatoException>(run);

    private static Task<string> AddOrderAsync(Session session, ResourceView view, string number) =>
        SaveAsync(session, view, null, new { Number = number, Customer = "3", PlacedAt = "2026-03-01T10:00:00Z" });

    private sealed class Payment
    {
        [Required, MaxLength(50)]
        public string Note { get; set; } = "";
    }

    private sealed class Orders : Resource<Order>
    {
        public override void Configure(ResourceBuilder<Order> r)
        {
            r.SoftDelete(o => o.DeletedAt);
            r.Table(t => t.Column(o => o.Number).Searchable().Column(o => o.Customer.Name).Column(o => o.Status).Column(o => o.Total));
            r.Form(f => f
                .Field(o => o.Number).Field(o => o.Customer).Field(o => o.PlacedAt)
                .Field(o => o.Status).OnChange(form => form.Set(o => o.Notes, form.Get(o => o.Status) == OrderStatus.Paid ? "Thank you!" : null))
                .Field(o => o.PaidAt).VisibleWhen(form => form.Get(o => o.Status) == OrderStatus.Paid).RequiredWhen(form => form.Get(o => o.Status) == OrderStatus.Paid)
                .Field(o => o.Notes)
                .Repeater(o => o.Lines, line => line.Field(l => l.Product).Field(l => l.Quantity).Field(l => l.UnitPrice)));
            r.AfterSave(async change =>
            {
                if (MongoShop.Holds(change.Context.Get<ShopDb>()))
                {
                    await MongoShop.SumAsync(change.GetMongoSession(), int.Parse(change.Key!, System.Globalization.CultureInfo.InvariantCulture));
                    if (change.Get(o => o.Number)!.StartsWith("FAIL", StringComparison.Ordinal))
                    {
                        throw change.Refuse("This order cannot be saved.");
                    }

                    return;
                }

                await using var command = change.Connection.CreateCommand();
                command.Transaction = change.Transaction;
                command.CommandText = $"UPDATE orders SET total = (SELECT COALESCE(SUM(quantity * unit_price), 0) FROM order_lines WHERE order_id = {change.Key}) WHERE id = {change.Key}";
                if (change.Connection is Oracle.ManagedDataAccess.Client.OracleConnection)
                {
                    // Names in small letters need quotes there.
                    command.CommandText = System.Text.RegularExpressions.Regex.Replace(command.CommandText, "\\b[a-z_]+\\b", "\"$0\"");
                }

                await command.ExecuteNonQueryAsync();
                if (change.Get(o => o.Number)!.StartsWith("FAIL", StringComparison.Ordinal))
                {
                    throw change.Refuse("This order cannot be saved.");
                }
            });
            r.Action<Payment>("Mark as paid", a => a
                .When(_ => o => o.Status == OrderStatus.Pending)
                .Run(async (run, payment) =>
                {
                    foreach (var order in run.Records)
                    {
                        await order.UpdateAsync(o =>
                        {
                            o.Set(x => x.Status, OrderStatus.Paid);
                            o.Set(x => x.PaidAt, DateTime.UtcNow);
                        });
                    }

                    return ActionResult.Success("Paid by " + payment.Note);
                }));
        }
    }

    private sealed class Customers : Resource<Customer>
    {
        public override void Configure(ResourceBuilder<Customer> r)
        {
            r.Restrict(c => c.CreditLimit, "Editor");
            r.RestrictEdit(c => c.IsActive, "Editor");
            r.Policy(Ability.Delete, "Editor");
        }
    }

    private sealed class Products : Resource<Product>
    {
        public override void Configure(ResourceBuilder<Product> r)
        {
        }
    }

    private sealed class Categories : Resource<Category>
    {
        public override void Configure(ResourceBuilder<Category> r) => r.Policy(Ability.View, "Editor");
    }

    private sealed class NorwayOnly : Resource<Customer>
    {
        public override void Configure(ResourceBuilder<Customer> r) => r.Scope(_ => c => c.Country == "Norway");
    }
}
