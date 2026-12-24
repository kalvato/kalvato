using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Kalvato.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Kalvato.AspNetCore.Tests;

/// <summary>Sign-in with another service, and acting as another user.</summary>
public partial class IdentityTests
{
    [Fact]
    public async Task Another_service_opens_only_an_account_that_was_connected()
    {
        var person = new Person("1", "ada@example.com");
        await using var app = await StartAsync(services: person.Add);
        var browser = new Browser(app);

        // The address is the same, but nobody has said that this service may be trusted with it.
        Assert.Equal(HttpStatusCode.BadRequest, (await ComeInAsync(browser)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/admin/api/meta", isPanel: true)).StatusCode);

        var owner = new Browser(app);
        await owner.SignInAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.SendFormAsync("/account/", "/account/external/connect", ("service", "Company"), ("confirm", "no"))).StatusCode);
        var away = await owner.SendFormAsync("/account/", "/account/external/connect", ("service", "Company"), ("confirm", Password));
        Assert.Equal("/account/", (await owner.GetAsync(away.Headers.Location!.PathAndQuery())).Headers.Location?.ToString());
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync("/admin/api/meta")).StatusCode);

        Assert.Equal("/admin", (await ComeInAsync(browser)).Headers.Location?.ToString());
        Assert.Contains("ada", await (await browser.GetAsync("/admin/api/meta")).TextAsync());

        Assert.Equal(HttpStatusCode.Redirect, (await owner.SendFormAsync("/account/", "/account/external/remove", ("service", "Company"), ("confirm", Password))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await ComeInAsync(new Browser(app))).StatusCode);
    }

    [Fact]
    public async Task Another_service_does_not_replace_the_second_step()
    {
        var person = new Person("1", "ada@example.com");
        await using var app = await StartAsync(services: person.Add);
        await ChangeAsync(app, "ada", (users, ada) => users.AddLoginAsync(ada, new UserLoginInfo("Company", "1", null)));
        await new Browser(app).TurnOnTwoStepAsync();

        var browser = new Browser(app);
        Assert.StartsWith("/account/code?", (await ComeInAsync(browser)).Headers.Location?.ToString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/admin/api/meta", isPanel: true)).StatusCode);
    }

    [Fact]
    public async Task Trusted_address_connects_only_to_a_confirmed_one()
    {
        var person = new Person("1", "ada@example.com");
        await using var app = await StartAsync(options => options.TrustEmailFrom.Add("Company"), person.Add);

        // Somebody could have made this account before the owner of the address came.
        Assert.Equal(HttpStatusCode.BadRequest, (await ComeInAsync(new Browser(app))).StatusCode);
        await ChangeAsync(app, "ada", async (users, ada) => await users.ConfirmEmailAsync(ada, await users.GenerateEmailConfirmationTokenAsync(ada)));
        Assert.Equal("/admin", (await ComeInAsync(new Browser(app))).Headers.Location?.ToString());

        // New people need AllowSignUp.
        (person.Id, person.Email) = ("2", "eve@example.com");
        Assert.Equal(HttpStatusCode.BadRequest, (await ComeInAsync(new Browser(app))).StatusCode);
    }

    [Fact]
    public async Task Trusted_service_makes_a_new_account_when_sign_up_is_open()
    {
        var person = new Person("2", "eve@example.com");
        await using var app = await StartAsync(options => (options.AllowSignUp, _) = (true, Trust(options)), person.Add, new Outbox());
        var browser = new Browser(app);
        Assert.Equal("/admin", (await ComeInAsync(browser)).Headers.Location?.ToString());

        // The only way in cannot be removed.
        await browser.SendFormAsync("/account/", "/account/external/remove", ("service", "Company"));
        Assert.Equal("/admin", (await ComeInAsync(new Browser(app))).Headers.Location?.ToString());

        static bool Trust(KalvatoIdentityOptions options)
        {
            options.TrustEmailFrom.Add("Company");
            return true;
        }
    }

    [Fact]
    public async Task Services_that_the_app_does_not_have_and_forms_of_other_sites_lead_nowhere()
    {
        await using var app = await StartAsync(services: new Person("1", "ada@example.com").Add);
        var browser = new Browser(app);
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.SendFormAsync("/account/sign-in", "/account/external", ("service", "Identity.Application"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.PostAsync("/account/external", ("service", "Company"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.GetAsync("/account/external/done")).StatusCode);
    }

    [Fact]
    public async Task Acting_as_a_user_is_visible_and_ends()
    {
        await using var app = await StartAsync(
            options => options.AllowActingAs = true, services => services.Configure<SecurityStampValidatorOptions>(options => options.ValidationInterval = TimeSpan.Zero));
        var (ada, ben) = (await IdAsync(app, "ada"), await AddAsync(app, "ben"));
        var browser = new Browser(app);
        await browser.SignInAsync();
        Assert.Equal("/admin", (await browser.GetAsync(Link(app, ada, ben))).Headers.Location?.ToString());

        // The bar comes from here, also after the cookie was renewed.
        for (var time = 0; time < 2; time++)
        {
            var meta = await (await browser.GetAsync("/admin/api/meta")).TextAsync();
            Assert.Contains("\"user\":\"ben\"", meta);
            Assert.Contains("\"actBack\":\"/account/act-back\"", meta);
        }

        // Nothing here gives a lasting way into the account.
        var page = await (await browser.GetAsync("/account/")).TextAsync();
        Assert.Contains("You are acting as ben", page);
        Assert.DoesNotContain("password", page, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.Forbidden, (await browser.GetAsync(Link(app, ben, ada))).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsync("/account/act-back", isPanel: true)).StatusCode);
        var back = await (await browser.GetAsync("/admin/api/meta")).TextAsync();
        Assert.Contains("\"user\":\"ada\"", back);
        Assert.DoesNotContain("actBack\":\"", back);
    }

    [Fact]
    public async Task Link_to_act_works_only_for_the_person_who_asked()
    {
        await using var app = await StartAsync(options => options.AllowActingAs = true);
        var (ada, ben) = (await IdAsync(app, "ada"), await AddAsync(app, "ben"));
        var browser = new Browser(app);
        await browser.SignInAsync();

        Assert.Equal(HttpStatusCode.Forbidden, (await browser.GetAsync(Link(app, ben, ada))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await browser.GetAsync(Link(app, ada, ben) + "x")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await browser.GetAsync("/account/act-as")).StatusCode);
        await ChangeAsync(app, "ben", (users, user) => users.SetLockoutEndDateAsync(user, DateTimeOffset.UtcNow.AddDays(1)));
        Assert.Equal(HttpStatusCode.Forbidden, (await browser.GetAsync(Link(app, ada, ben))).StatusCode);

        await using var closed = await StartAsync();
        var other = new Browser(closed);
        await other.SignInAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(Link(closed, await IdAsync(closed, "ada"), await AddAsync(closed, "ben")))).StatusCode);
    }

    [Theory]
    [InlineData(60, false)]
    [InlineData(-1, true)]
    [InlineData(null, true)]
    public void Time_as_another_user_is_part_of_the_sign_in(int? seconds, bool isOver)
    {
        List<Claim> claims = [new(Actor.IdClaim, "1")];
        if (seconds is { } left)
        {
            claims.Add(Actor.End(DateTimeOffset.UtcNow.AddSeconds(left)));
        }

        Assert.Equal(isOver, Actor.IsOver(new ClaimsPrincipal(new ClaimsIdentity(claims))));
        Assert.False(Actor.IsOver(new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "1")]))));
    }

    private static string Link(WebApplication app, string actor, string target) => "/account/act-as?link=" + Uri.EscapeDataString(ActingLink.Create(app.Services, actor, target));

    /// <summary>Goes to the service and back, as a browser does.</summary>
    private static async Task<HttpResponseMessage> ComeInAsync(Browser browser)
    {
        var away = await browser.SendFormAsync("/account/sign-in", "/account/external", ("service", "Company"));
        return await browser.GetAsync(away.Headers.Location!.PathAndQuery());
    }

    private static async Task<string> AddAsync(WebApplication app, string name)
    {
        await using var scope = app.Services.CreateAsyncScope();
        Assert.True((await scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>().CreateAsync(new IdentityUser(name) { Email = name + "@example.com" }, Password)).Succeeded);
        return await IdAsync(app, name);
    }

    private static async Task<string> IdAsync(WebApplication app, string name)
    {
        await using var scope = app.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>().FindByNameAsync(name))!.Id;
    }

    private static async Task ChangeAsync(WebApplication app, string name, Func<UserManager<IdentityUser>, IdentityUser, Task<IdentityResult>> change)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        Assert.True((await change(users, (await users.FindByNameAsync(name))!)).Succeeded);
    }

    /// <summary>Who sits at the sign-in service.</summary>
    private sealed class Person(string id, string email)
    {
        public string Id { get; set; } = id;

        public string Email { get; set; } = email;

        public void Add(IServiceCollection services) => services.AddSingleton(this).AddAuthentication().AddScheme<AuthenticationSchemeOptions, Company>("Company", "Company", _ => { });
    }

    /// <summary>Stands in for a service such as Google. It knows the person at once.</summary>
    private sealed class Company(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, Person person) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.NoResult());

        protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
        {
            var identity = new ClaimsIdentity([new(ClaimTypes.NameIdentifier, person.Id), new(ClaimTypes.Email, person.Email)], "Company");
            await Context.SignInAsync(IdentityConstants.ExternalScheme, new ClaimsPrincipal(identity), properties);
            Response.Redirect(properties.RedirectUri!);
        }
    }
}
