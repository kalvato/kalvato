using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Kalvato.Engine;
using Kalvato.Resources;

namespace Kalvato.Data.Tests;

/// <summary>Settings pages and the message at the top.</summary>
public sealed class SettingsTests(Databases databases)
{
    public static readonly TheoryData<Source> Sources = [.. Enum.GetValues<Source>()];

    // The databases are shared, so each run has a page of its own.
    private static Task<Session> OpenAsync(Databases databases, Source source, string title, params string[] roles) => Session.OpenAsync(
        databases, source, panel => panel.AddSettings<Options>(title, s => s.Policy("Boss").Menu("System").Form(f => f
            .Field(x => x.Name).Field(x => x.Limit).Field(x => x.Color).Field(x => x.Since).Field(x => x.Note).Field(x => x.Closed)
            .Field(x => x.Key).Password(text => "kept:" + text).Field(x => x.Fixed).ReadOnly())), roles);

    private static Dictionary<string, JsonElement> Values(object values) => JsonSerializer.SerializeToElement(values).EnumerateObject().ToDictionary(item => item.Name, item => item.Value);

    [Theory, MemberData(nameof(Sources))]
    public async Task Settings_are_checked_saved_and_read_by_the_app(Source source)
    {
        await using var session = await OpenAsync(databases, source, $"Page {Guid.NewGuid():N}", "Boss");
        var (engine, boss) = (session.Engine, session.Context);
        var item = Assert.Single(await engine.MenuAsync(boss), item => item.Group == "System");
        var name = item.Name["-/settings/".Length..];
        var view = await engine.OpenSettingsAsync(boss, name);

        // Until somebody saves, the values are those of the class.
        var form = await engine.FormAsync(boss, view, new());
        Assert.Equal(("Shop", "Blue"), (form.Values["Name"], form.Values["Color"]?.ToString()));
        Assert.Equal(10, (await engine.ReadSettingsAsync<Options>(session.Services, null, TestContext.Current.CancellationToken)).Limit);
        Assert.Null((await engine.SettingsAsync(boss, view)).ChangedAt);

        var error = await Assert.ThrowsAsync<KalvatoException>(() => engine.SaveSettingsAsync(boss, view, new() { Values = Values(new { Name = "", Limit = 999 }) }));
        Assert.Equal(["Limit", "Name"], error.Errors!.Keys.Order());
        await Assert.ThrowsAsync<KalvatoException>(() => engine.SaveSettingsAsync(boss, view, new() { Values = Values(new { Nothing = 1 }) }));

        await engine.SaveSettingsAsync(boss, view, new() { Values = Values(new { Name = "Größe und فارسی", Limit = 20, Color = "Red", Since = "2026-05-01", Note = "x", Key = "secret" }) });
        await engine.SaveSettingsAsync(boss, view, new() { Values = Values(new { Note = (string?)null, Closed = true }) });
        var saved = await engine.ReadSettingsAsync<Options>(session.Services, null, TestContext.Current.CancellationToken);
        Assert.Equal(("Größe und فارسی", 20, Color.Red, new DateOnly(2026, 5, 1), null, true, "kept:secret"), (saved.Name, saved.Limit, saved.Color, saved.Since, saved.Note, saved.Closed, saved.Key));
        Assert.Equal("Test user", (await engine.SettingsAsync(boss, view)).ChangedBy);

        // A secret never goes back to the browser, and a locked value stays.
        Assert.DoesNotContain("secret", JsonSerializer.Serialize(await engine.FormAsync(boss, view, new())));
        await Assert.ThrowsAsync<KalvatoException>(() => engine.SaveSettingsAsync(boss, view, new() { Values = Values(new { Fixed = "changed" }) }));
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Only_the_policy_opens_settings_and_conflicts_are_found(Source source)
    {
        await using var session = await OpenAsync(databases, source, $"Page {Guid.NewGuid():N}", "Boss");
        var (engine, boss, clerk) = (session.Engine, session.Context, session.As("user:9"));
        var name = Assert.Single(await engine.MenuAsync(boss), item => item.Group == "System").Name["-/settings/".Length..];
        Assert.DoesNotContain(await engine.MenuAsync(clerk), item => item.Group == "System");
        await Assert.ThrowsAsync<KalvatoException>(() => engine.OpenSettingsAsync(clerk, name));
        var view = await engine.OpenSettingsAsync(boss, name);
        await Assert.ThrowsAsync<KalvatoException>(() => engine.SaveSettingsAsync(clerk, view, new() { Values = Values(new { Name = "Mine" }) }));
        await Assert.ThrowsAsync<KalvatoException>(() => engine.FormAsync(clerk, view, new()));

        await engine.SaveSettingsAsync(boss, view, new() { Values = Values(new { Name = "First" }), Original = Values(new { Name = "Shop" }) });
        var error = await Assert.ThrowsAsync<KalvatoException>(() => engine.SaveSettingsAsync(boss, view, new() { Values = Values(new { Name = "Second" }), Original = Values(new { Name = "Shop" }) }));
        Assert.Equal(FailureReason.Conflict, error.Reason);

        // Two people who change different values at the same time both win.
        await using var second = await Session.OpenAsync(databases, source, panel => panel.AddSettings<Options>(view.Resource.Label), "Boss");
        await Task.WhenAll(
            engine.SaveSettingsAsync(boss, view, new() { Values = Values(new { Limit = 33 }) }),
            second.Engine.SaveSettingsAsync(second.Context, await second.Engine.OpenSettingsAsync(second.Context, name), new() { Values = Values(new { Note = "both" }) }));
        var saved = await engine.ReadSettingsAsync<Options>(session.Services, null, TestContext.Current.CancellationToken);
        Assert.Equal(("First", 33, "both"), (saved.Name, saved.Limit, saved.Note));
    }

    [Fact]
    public async Task Banner_follows_the_user_and_has_a_safe_link()
    {
        await using var session = await Session.OpenAsync(databases, Source.PostgresEf, panel => panel.ShowBanner(context =>
            Task.FromResult(context.UserId == "9" ? null : new Banner("Closed on Friday", Tone.Warning, "javascript:alert(1)"))));
        Assert.Equal(new Banner("Closed on Friday", Tone.Warning), await session.Engine.BannerAsync(session.Context));
        Assert.Null(await session.Engine.BannerAsync(session.As("user:9")));
    }

    public enum Color
    {
        Blue,
        Red,
    }

    public sealed class Options
    {
        [Required, MaxLength(50)]
        public string Name { get; set; } = "Shop";

        [Range(1, 100)]
        public int Limit { get; set; } = 10;

        public Color Color { get; set; }

        public DateOnly? Since { get; set; }

        public string? Note { get; set; } = "Start";

        public bool Closed { get; set; }

        public string? Key { get; set; }

        public string? Fixed { get; set; } = "fixed";
    }
}
