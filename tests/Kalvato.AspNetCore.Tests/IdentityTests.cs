using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Kalvato.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Kalvato.AspNetCore.Tests;

public partial class IdentityTests
{
    private const string Password = "Right-horse-1";

    [Fact]
    public async Task Password_opens_the_panel_and_sign_out_closes_it()
    {
        await using var app = await StartAsync();
        var browser = new Browser(app);

        var closed = await browser.GetAsync("/admin/orders?page=2");
        Assert.Equal(HttpStatusCode.Redirect, closed.StatusCode);
        Assert.Contains("/account/sign-in?ReturnUrl=%2Fadmin%2Forders%3Fpage%3D2", closed.Headers.Location!.ToString());

        var opened = await browser.SendFormAsync(closed.Headers.Location.PathAndQuery(), "/account/sign-in", ("name", "ada"), ("password", Password));
        Assert.Equal("/admin/orders?page=2", opened.Headers.Location?.ToString());
        var meta = await browser.GetAsync("/admin/api/meta");
        Assert.Equal(HttpStatusCode.OK, meta.StatusCode);
        Assert.Contains("\"signOut\":\"/account/sign-out\"", await meta.TextAsync());

        Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsync("/account/sign-out", isPanel: true)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/admin/api/meta", isPanel: true)).StatusCode);
    }

    [Fact]
    public async Task Email_works_as_a_name_and_wrong_answers_do_not_tell_who_exists()
    {
        await using var app = await StartAsync();
        var browser = new Browser(app);

        var unknown = await browser.SendFormAsync("/account/sign-in", "/account/sign-in", ("name", "nobody"), ("password", Password));
        var wrong = await browser.SendFormAsync("/account/sign-in", "/account/sign-in", ("name", "ada"), ("password", "no"));
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.Equal(Problem(await unknown.TextAsync()), Problem(await wrong.TextAsync()));

        Assert.Equal(HttpStatusCode.Redirect, (await browser.SendFormAsync("/account/sign-in", "/account/sign-in", ("name", "ada@example.com"), ("password", Password))).StatusCode);
    }

    [Fact]
    public async Task Too_many_wrong_passwords_lock_the_account()
    {
        await using var app = await StartAsync();
        var browser = new Browser(app);
        for (var attempt = 0; attempt < 5; attempt++)
        {
            await browser.SendFormAsync("/account/sign-in", "/account/sign-in", ("name", "ada"), ("password", "no"));
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await browser.SendFormAsync("/account/sign-in", "/account/sign-in", ("name", "ada"), ("password", Password))).StatusCode);
    }

    [Theory]
    [InlineData("https://evil.example/")]
    [InlineData("//evil.example/")]
    [InlineData("/\\evil.example/")]
    [InlineData("javascript:alert(1)")]
    public async Task Sign_in_never_leads_to_another_site(string address)
    {
        await using var app = await StartAsync();
        var response = await new Browser(app).SendFormAsync(
            "/account/sign-in", "/account/sign-in", ("name", "ada"), ("password", Password), ("returnUrl", address));

        Assert.Equal("/admin", response.Headers.Location?.ToString());
    }

    [Fact]
    public async Task Forms_without_the_token_of_this_site_do_nothing()
    {
        await using var app = await StartAsync();
        var browser = new Browser(app);
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.PostAsync("/account/sign-in", ("name", "ada"), ("password", Password))).StatusCode);

        await browser.SignInAsync();
        await browser.PostAsync("/account/password", ("password", Password), ("new", "Other-horse-2"));
        await browser.PostAsync("/account/sign-out");
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/admin/api/meta")).StatusCode);
        await new Browser(app).SignInAsync();
    }

    [Fact]
    public async Task Required_two_step_sign_in_goes_from_setup_to_code_to_recovery()
    {
        await using var app = await StartAsync(options => options.RequireTwoFactor = true);
        var browser = new Browser(app);
        await browser.SignInAsync();

        // The password alone opens neither the page nor the data.
        Assert.Equal("/account?returnUrl=%2Fadmin%2Forders", (await browser.GetAsync("/admin/orders")).Headers.Location?.ToString());
        Assert.Equal(HttpStatusCode.Forbidden, (await browser.GetAsync("/admin/api/meta", isPanel: true)).StatusCode);

        var setup = await (await browser.GetAsync("/account/")).TextAsync();
        var key = KeyText().Match(setup).Groups[1].Value.Replace(" ", "", StringComparison.Ordinal);
        Assert.Contains("class=\"qr\"", setup);
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.SendFormAsync("/account/", "/account/two-step", ("code", "000000"))).StatusCode);

        var done = await browser.SendFormAsync("/account/", "/account/two-step", ("code", Code(key)));
        var codes = CodeText().Matches(await done.TextAsync()).Select(match => match.Groups[1].Value).ToList();
        Assert.Equal(10, codes.Count);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/admin/api/meta")).StatusCode);

        // The next sign-in asks for the code, and only then opens the panel.
        var second = new Browser(app);
        Assert.StartsWith("/account/code?", (await second.SignInAsync()).Headers.Location?.ToString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await second.GetAsync("/admin/api/meta", isPanel: true)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await second.SendFormAsync("/account/code", "/account/code", ("code", "000000"))).StatusCode);
        Assert.Equal("/admin", (await second.SendFormAsync("/account/code", "/account/code", ("code", Code(key)))).Headers.Location?.ToString());
        Assert.Equal(HttpStatusCode.OK, (await second.GetAsync("/admin/api/meta")).StatusCode);

        // A recovery code works once.
        var third = new Browser(app);
        await third.SignInAsync();
        Assert.Equal(HttpStatusCode.Redirect, (await third.SendFormAsync("/account/recovery", "/account/recovery", ("code", codes[0]))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await third.GetAsync("/admin/api/meta")).StatusCode);
        var fourth = new Browser(app);
        await fourth.SignInAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await fourth.SendFormAsync("/account/recovery", "/account/recovery", ("code", codes[0]))).StatusCode);
    }

    [Fact]
    public async Task Second_step_is_remembered_when_the_cookie_is_renewed()
    {
        await using var app = await StartAsync(
            options => options.RequireTwoFactor = true,
            services => services.Configure<SecurityStampValidatorOptions>(options => options.ValidationInterval = TimeSpan.Zero));
        var browser = new Browser(app);
        await browser.TurnOnTwoStepAsync();

        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/admin/api/meta")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/admin/api/meta")).StatusCode);
    }

    [Fact]
    public async Task Turning_two_step_off_needs_the_password_and_makes_the_old_phone_useless()
    {
        await using var app = await StartAsync();
        var browser = new Browser(app);
        var key = await browser.TurnOnTwoStepAsync();

        Assert.Equal(HttpStatusCode.BadRequest, (await browser.SendFormAsync("/account/", "/account/two-step/off", ("confirm", "no"))).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await browser.SendFormAsync("/account/", "/account/two-step/off", ("confirm", Password))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.SendFormAsync("/account/", "/account/two-step", ("code", Code(key)))).StatusCode);
    }

    [Fact]
    public async Task New_password_replaces_the_old_one()
    {
        await using var app = await StartAsync();
        var browser = new Browser(app);
        await browser.SignInAsync();

        Assert.Equal(HttpStatusCode.BadRequest, (await browser.SendFormAsync("/account/", "/account/password", ("password", Password), ("new", "x"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await browser.SendFormAsync("/account/", "/account/password", ("password", Password), ("new", "Other-horse-2"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/admin/api/meta")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await new Browser(app).SignInAsync()).StatusCode);
    }

    [Fact]
    public async Task Text_from_the_visitor_is_encoded_and_the_page_cannot_be_framed()
    {
        await using var app = await StartAsync();
        var response = await new Browser(app).SendFormAsync("/account/sign-in", "/account/sign-in", ("name", "\"><script>x</script>"), ("password", "no"));

        Assert.DoesNotContain("<script", await response.TextAsync());
        Assert.Contains("frame-ancestors 'none'", response.Headers.GetValues("Content-Security-Policy").Single());
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Owner_of_a_token_is_found_only_while_the_account_may_sign_in(bool requireTwoFactor)
    {
        var stop = TestContext.Current.CancellationToken;
        await using var app = await StartAsync(options => options.RequireTwoFactor = requireTwoFactor);
        await using var scope = app.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        var source = scope.ServiceProvider.GetRequiredService<IKalvatoUserSource>();
        var ada = (await users.FindByNameAsync("ada"))!;

        Assert.Null(await source.FindAsync("nobody", stop));
        if (requireTwoFactor)
        {
            Assert.Null(await source.FindAsync(ada.Id, stop));
            await users.SetTwoFactorEnabledAsync(ada, true);
        }

        Assert.Equal("ada", (await source.FindAsync(ada.Id, stop))?.Identity?.Name);
        await users.SetLockoutEndDateAsync(ada, DateTimeOffset.UtcNow.AddHours(1));
        Assert.Null(await source.FindAsync(ada.Id, stop));
    }

    [Fact]
    public async Task Missing_setup_is_explained_at_startup()
    {
        var error = await Assert.ThrowsAsync<KalvatoConfigurationException>(() => TestApp.StartAsync(app => app.MapKalvatoIdentity()));
        Assert.Contains("AddKalvatoIdentity", error.Message);

        error = await Assert.ThrowsAsync<KalvatoConfigurationException>(() =>
            TestApp.StartAsync(app => app.MapKalvatoIdentity(), services: services => services.AddKalvatoIdentity<IdentityUser>()));
        Assert.Contains("AddIdentity", error.Message);
    }

    [Fact]
    public async Task Forgotten_password_is_replaced_with_a_link_that_works_once()
    {
        var outbox = new Outbox();
        await using var app = await StartAsync(options => options.AllowPasswordReset = true, outbox: outbox);
        var browser = new Browser(app);

        var known = await browser.SendFormAsync("/account/forgot-password", "/account/forgot-password", ("email", "ada@example.com"));
        var link = await outbox.NextAsync();
        var unknown = await browser.SendFormAsync("/account/forgot-password", "/account/forgot-password", ("email", "nobody@example.com"));
        Assert.Equal(await known.TextAsync(), await unknown.TextAsync());
        Assert.Equal("ada@example.com", link.Email);

        // Another request soon after sends nothing, and the link never takes the host name of a visitor.
        await browser.SendFormAsync("/account/forgot-password", "/account/forgot-password", ("email", "ada@example.com"));
        await outbox.StaysEmptyAsync();
        Assert.StartsWith("https://panel.example/account/reset-password?user=", link.Address);

        var (page, fields) = Open(link.Address);
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.SendFormAsync(page, "/account/reset-password", [.. fields, ("new", "x")])).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await new Browser(app).SignInAsync()).StatusCode);
        var done = await browser.SendFormAsync(page, "/account/reset-password", [.. fields, ("new", "Other-horse-2")]);
        Assert.Equal("/account/sign-in?done=password", done.Headers.Location?.ToString());

        Assert.Equal(HttpStatusCode.BadRequest, (await new Browser(app).SignInAsync()).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await browser.SendFormAsync("/account/sign-in", "/account/sign-in", ("name", "ada"), ("password", "Other-horse-2"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.GetAsync(page)).StatusCode);
    }

    [Fact]
    public async Task Person_of_another_sign_in_service_gets_no_password()
    {
        var outbox = new Outbox();
        await using var app = await StartAsync(options => options.AllowPasswordReset = true, outbox: outbox);
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            var bob = new IdentityUser("bob") { Email = "bob@example.com" };
            await users.CreateAsync(bob);
            await users.AddLoginAsync(bob, new UserLoginInfo("Company", "1", null));
        }

        await new Browser(app).SendFormAsync("/account/forgot-password", "/account/forgot-password", ("email", "bob@example.com"));
        await outbox.StaysEmptyAsync();
    }

    [Fact]
    public async Task Sign_up_makes_an_account_only_for_the_owner_of_the_address()
    {
        var outbox = new Outbox();
        await using var app = await StartAsync(options => options.AllowSignUp = true, outbox: outbox);
        var browser = new Browser(app);

        var fresh = await browser.SendFormAsync("/account/sign-up", "/account/sign-up", ("email", "eve@example.com"));
        var link = await outbox.NextAsync();
        var taken = await browser.SendFormAsync("/account/sign-up", "/account/sign-up", ("email", "ada@example.com"));
        Assert.Equal(await fresh.TextAsync(), await taken.TextAsync());
        await outbox.StaysEmptyAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.SendFormAsync("/account/sign-up", "/account/sign-up", ("email", "eve"))).StatusCode);

        // Nothing is stored before the link is used, and a changed link does nothing.
        Assert.False(await ExistsAsync());
        var (page, fields) = Open(link.Address);
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.GetAsync(page + "x")).StatusCode);
        var done = await browser.SendFormAsync(page, "/account/new-account", [.. fields, ("new", Password)]);
        Assert.Equal("/account/sign-in?done=account", done.Headers.Location?.ToString());
        Assert.True(await ExistsAsync());
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.GetAsync(page)).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await browser.SendFormAsync("/account/sign-in", "/account/sign-in", ("name", "eve@example.com"), ("password", Password))).StatusCode);

        async Task<bool> ExistsAsync()
        {
            await using var scope = app.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>().FindByEmailAsync("eve@example.com") is { EmailConfirmed: true };
        }
    }

    [Fact]
    public async Task Pages_that_send_email_are_off_until_the_app_turns_them_on()
    {
        await using var app = await StartAsync();
        var browser = new Browser(app);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync("/account/sign-up")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync("/account/forgot-password")).StatusCode);
        Assert.DoesNotContain("<a ", await (await browser.GetAsync("/account/sign-in")).TextAsync());

        var error = await Assert.ThrowsAsync<KalvatoConfigurationException>(() => StartAsync(options => options.AllowPasswordReset = true));
        Assert.Contains("IEmailSender", error.Message);
        error = await Assert.ThrowsAsync<KalvatoConfigurationException>(() => StartAsync(options => (options.AllowSignUp, options.SiteUrl) = (true, null), outbox: new Outbox()));
        Assert.Contains("SiteUrl", error.Message);
    }

    /// <summary>Splits a link of an email into the page and its hidden fields.</summary>
    private static (string Page, (string Name, string Value)[] Fields) Open(string link)
    {
        var address = new Uri(link);
        return (address.PathAndQuery, [.. address.Query.TrimStart('?').Split('&').Select(part => part.Split('=', 2)).Select(part => (part[0], Uri.UnescapeDataString(part[1])))]);
    }

    /// <summary>Stands in for the email service of an app.</summary>
    private sealed class Outbox : IEmailSender<IdentityUser>
    {
        private readonly Channel<(string Email, string Address)> _sent = Channel.CreateUnbounded<(string, string)>();

        public Task SendConfirmationLinkAsync(IdentityUser user, string email, string confirmationLink) => _sent.Writer.WriteAsync((email, confirmationLink)).AsTask();

        public Task SendPasswordResetLinkAsync(IdentityUser user, string email, string resetLink) => _sent.Writer.WriteAsync((email, resetLink)).AsTask();

        public Task SendPasswordResetCodeAsync(IdentityUser user, string email, string resetCode) => throw new NotSupportedException();

        public Task<(string Email, string Address)> NextAsync() => _sent.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(TimeSpan.FromSeconds(20));

        public async Task StaysEmptyAsync()
        {
            await Task.Delay(500, TestContext.Current.CancellationToken);
            Assert.False(_sent.Reader.TryRead(out _));
        }
    }

    [Theory]
    [InlineData(1, 21)]
    [InlineData(14, 21)]
    [InlineData(15, 25)]
    [InlineData(106, 41)]
    [InlineData(666, 97)]
    public void Qr_code_has_the_smallest_size_that_fits(int length, int size) => Assert.Equal(size, QrCode.Create(new byte[length]).GetLength(0));

    private static string Problem(string html) => ProblemText().Match(html).Value;

    /// <summary>Makes the code an authenticator app shows now, as in RFC 6238.</summary>
    private static string Code(string key)
    {
        var bits = string.Concat(key.Select(letter => Convert.ToString("ABCDEFGHIJKLMNOPQRSTUVWXYZ234567".IndexOf(letter, StringComparison.Ordinal), 2).PadLeft(5, '0')));
        var secret = Enumerable.Range(0, bits.Length / 8).Select(index => Convert.ToByte(bits.Substring(index * 8, 8), 2)).ToArray();
        var step = new byte[8];
        BinaryPrimitives.WriteInt64BigEndian(step, DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30);
#pragma warning disable CA5350 // Authenticator apps use SHA-1.
        var hash = HMACSHA1.HashData(secret, step);
#pragma warning restore CA5350
        return ((BinaryPrimitives.ReadInt32BigEndian(hash.AsSpan(hash[^1] & 15)) & 0x7FFFFFFF) % 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<WebApplication> StartAsync(Action<KalvatoIdentityOptions>? configure = null, Action<IServiceCollection>? services = null, Outbox? outbox = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.Logging.ClearProviders();
        builder.WebHost.UseTestServer();
        var name = Guid.NewGuid().ToString();
        builder.Services.AddDbContext<Accounts>(options => options.UseInMemoryDatabase(name));
        builder.Services.AddIdentity<IdentityUser, IdentityRole>(options => options.User.RequireUniqueEmail = true).AddEntityFrameworkStores<Accounts>().AddDefaultTokenProviders();
        builder.Services.AddKalvatoIdentity<IdentityUser>(options =>
        {
            options.SiteUrl = "https://panel.example/";
            configure?.Invoke(options);
        });
        if (outbox is not null)
        {
            builder.Services.AddSingleton<IEmailSender<IdentityUser>>(outbox);
        }

        builder.Services.AddKalvato();
        services?.Invoke(builder.Services);

        var app = builder.Build();
        app.MapKalvatoIdentity();
        app.MapKalvato("/admin").RequireAuthorization();
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var result = await scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>().CreateAsync(new IdentityUser("ada") { Email = "ada@example.com" }, Password);
            Assert.True(result.Succeeded);
        }

        await app.StartAsync(TestContext.Current.CancellationToken);
        return app;
    }

    [GeneratedRegex("<code dir=\"ltr\">([A-Z2-7 ]+)</code>")]
    private static partial Regex KeyText();

    [GeneratedRegex("<li><code>([^<]+)</code>")]
    private static partial Regex CodeText();

    [GeneratedRegex("<p class=\"problem\"[^>]*>[^<]+")]
    private static partial Regex ProblemText();

    [GeneratedRegex("name=\"(__RequestVerificationToken)\" value=\"([^\"]+)\"")]
    private static partial Regex TokenText();

    private sealed class Accounts(DbContextOptions<Accounts> options) : IdentityDbContext<IdentityUser>(options);

    /// <summary>Keeps cookies between requests and does not follow redirects.</summary>
    private sealed class Browser(WebApplication app)
    {
        private readonly CookieContainer _cookies = new();
        private readonly HttpClient _client = app.GetTestClient();

        public Task<HttpResponseMessage> GetAsync(string path, bool isPanel = false) => SendAsync(new(HttpMethod.Get, path), isPanel);

        public Task<HttpResponseMessage> PostAsync(string path, bool isPanel) => SendAsync(new(HttpMethod.Post, path), isPanel);

        public Task<HttpResponseMessage> PostAsync(string path, params (string Name, string Value)[] fields) =>
            SendAsync(new(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(fields.ToDictionary(field => field.Name, field => field.Value)) }, false);

        /// <summary>Opens a page and sends one of its forms, with the hidden token.</summary>
        public async Task<HttpResponseMessage> SendFormAsync(string page, string action, params (string Name, string Value)[] fields)
        {
            var response = await GetAsync(page);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var html = await response.TextAsync();
            var token = TokenText().Match(html);
            var back = Regex.Match(html, "name=\"returnUrl\" value=\"([^\"]*)\"");
            var all = fields.ToList();
            all.Add((token.Groups[1].Value, WebUtility.HtmlDecode(token.Groups[2].Value)));
            if (back.Success && all.All(field => field.Name != "returnUrl"))
            {
                all.Add(("returnUrl", WebUtility.HtmlDecode(back.Groups[1].Value)));
            }

            return await PostAsync(action, [.. all]);
        }

        public Task<HttpResponseMessage> SignInAsync() => SendFormAsync("/account/sign-in", "/account/sign-in", ("name", "ada"), ("password", Password));

        public async Task<string> TurnOnTwoStepAsync()
        {
            await SignInAsync();
            var key = KeyText().Match(await (await GetAsync("/account/")).TextAsync()).Groups[1].Value.Replace(" ", "", StringComparison.Ordinal);
            Assert.Equal(HttpStatusCode.OK, (await SendFormAsync("/account/", "/account/two-step", ("code", Code(key)))).StatusCode);
            return key;
        }

        private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, bool isPanel)
        {
            var site = new Uri("https://localhost");
            request.RequestUri = new Uri(site, request.RequestUri!);
            if (isPanel)
            {
                request.Headers.Add("X-Kalvato", "1");
            }

            if (_cookies.GetCookieHeader(site) is { Length: > 0 } cookies)
            {
                request.Headers.Add("Cookie", cookies);
            }

            var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);
            foreach (var cookie in response.Headers.TryGetValues("Set-Cookie", out var set) ? set : [])
            {
                _cookies.SetCookies(site, cookie);
            }

            return response;
        }
    }
}

internal static class UriExtensions
{
    public static string PathAndQuery(this Uri address) => address.IsAbsoluteUri ? address.PathAndQuery : address.ToString();
}
