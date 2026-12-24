using Kalvato;
using Kalvato.AspNetCore;
using Kalvato.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Microsoft.Extensions.DependencyInjection
{
    /// <summary>Registers the sign-in pages.</summary>
    public static class KalvatoIdentityServiceCollectionExtensions
    {
        /// <summary>
        /// Adds sign-in pages on top of ASP.NET Core Identity. Call AddIdentity with your stores and AddDefaultTokenProviders as usual, then this,
        /// and MapKalvatoIdentity on the app.
        /// </summary>
        /// <typeparam name="TUser">Your user class.</typeparam>
        /// <param name="services">The service collection of the host app.</param>
        /// <param name="configure">Changes the settings.</param>
        public static IServiceCollection AddKalvatoIdentity<TUser>(this IServiceCollection services, Action<KalvatoIdentityOptions>? configure = null) where TUser : class
        {
            ArgumentNullException.ThrowIfNull(services);
            var options = new KalvatoIdentityOptions();
            configure?.Invoke(options);
            options.Path = "/" + options.Path.Trim('/');
            if (options.Path == "/" || options.Path.AsSpan().IndexOfAny("{}*?#") >= 0)
            {
                throw new KalvatoConfigurationException("The sign-in pages need a fixed path below the site root, for example \"/account\".");
            }

            services.AddAntiforgery();
            services.AddHttpContextAccessor();
            services.TryAddSingleton(options);
            services.TryAddSingleton<IPanelAccount, PanelAccount>();

            // Built when it is needed, so that a missing Identity setup is explained by our own check at startup.
            services.TryAddScoped<IKalvatoUserSource>(provider => ActivatorUtilities.CreateInstance<IdentityUsers<TUser>>(provider));
            services.TryAddSingleton<IIdentityPages, IdentityPages<TUser>>();
            services.AddSingleton<IPostConfigureOptions<CookieAuthenticationOptions>>(new CookieSetup(options));
            services.PostConfigure<SecurityStampValidatorOptions>(KeepSecondStep);
            return services;
        }

        /// <summary>ASP.NET Core Identity makes the user again from time to time and forgets how they signed in and who acts as them. This keeps it.</summary>
        private static void KeepSecondStep(SecurityStampValidatorOptions options)
        {
            var next = options.OnRefreshingPrincipal;
            options.OnRefreshingPrincipal = async context =>
            {
                if (context.NewPrincipal?.Identity is System.Security.Claims.ClaimsIdentity identity && context.CurrentPrincipal is { } current)
                {
                    var hasMethod = identity.HasClaim(claim => claim.Type == "amr");
                    identity.AddClaims(current.Claims.Where(claim => Actor.IsActorClaim(claim) || (claim.Type == "amr" && !hasMethod)).Select(claim => claim.Clone()).ToList());
                }

                if (next is not null)
                {
                    await next(context);
                }
            };
        }
    }
}

namespace Microsoft.AspNetCore.Builder
{
    /// <summary>Maps the sign-in pages.</summary>
    public static class KalvatoIdentityEndpointRouteBuilderExtensions
    {
        /// <summary>Serves the pages for sign-in, two-step sign-in and the password. Their path is set in AddKalvatoIdentity.</summary>
        /// <param name="endpoints">The route builder of the host app.</param>
        public static IEndpointConventionBuilder MapKalvatoIdentity(this IEndpointRouteBuilder endpoints)
        {
            ArgumentNullException.ThrowIfNull(endpoints);
            var options = endpoints.ServiceProvider.GetService<KalvatoIdentityOptions>()
                ?? throw new KalvatoConfigurationException("Call builder.Services.AddKalvatoIdentity<YourUser>() before app.MapKalvatoIdentity().");
            if (endpoints.ServiceProvider.GetRequiredService<IServiceProviderIsService>() is var known && !endpoints.ServiceProvider.GetRequiredService<IIdentityPages>().IsReady(known))
            {
                throw new KalvatoConfigurationException("The sign-in pages need ASP.NET Core Identity. Call builder.Services.AddIdentity<YourUser, YourRole>() with your stores and AddDefaultTokenProviders().");
            }

            if (options.AllowPasswordReset || options.AllowSignUp)
            {
                CheckEmail(endpoints.ServiceProvider, known, options);
            }

            var registry = endpoints.ServiceProvider.GetService<PanelRegistry>();
            if (registry?.Contains(options.Panel) != true)
            {
                throw new KalvatoConfigurationException($"There is no panel called '{options.Panel}'. The sign-in pages take their look from it. Set Panel in AddKalvatoIdentity.");
            }

            var group = endpoints.MapGroup(options.Path).ExcludeFromDescription();
            endpoints.ServiceProvider.GetRequiredService<IIdentityPages>().Map(group);
            return group;
        }

        private static void CheckEmail(IServiceProvider services, IServiceProviderIsService known, KalvatoIdentityOptions options)
        {
            if (!services.GetRequiredService<IIdentityPages>().CanSend(known))
            {
                throw new KalvatoConfigurationException("AllowPasswordReset and AllowSignUp send links by email. Register your sender with builder.Services.AddTransient<IEmailSender<YourUser>, YourSender>().");
            }

            if (!services.GetRequiredService<IOptions<IdentityOptions>>().Value.User.RequireUniqueEmail)
            {
                throw new KalvatoConfigurationException("AllowPasswordReset and AllowSignUp need one account per email address. Set options.User.RequireUniqueEmail = true in AddIdentity.");
            }

            if (options.SiteUrl is null ? !services.GetRequiredService<IHostEnvironment>().IsDevelopment()
                : !Uri.TryCreate(options.SiteUrl, UriKind.Absolute, out var site) || site.Scheme is not ("https" or "http"))
            {
                throw new KalvatoConfigurationException("Links in emails need the address of your site. Set SiteUrl in AddKalvatoIdentity, for example \"https://admin.example.com\".");
            }
        }
    }
}

namespace Kalvato.Identity
{
    /// <summary>Maps pages without knowing the user class.</summary>
    internal interface IIdentityPages
    {
        void Map(RouteGroupBuilder group);

        /// <summary>True when the app has registered ASP.NET Core Identity for the user class.</summary>
        bool IsReady(IServiceProviderIsService services);

        /// <summary>True when the app can send emails to its users.</summary>
        bool CanSend(IServiceProviderIsService services);
    }

    /// <summary>Keeps panels closed until a user has signed in with everything that is needed.</summary>
    internal sealed class PanelAccount(KalvatoIdentityOptions options) : IPanelAccount
    {
        public IResult? Check(HttpContext http)
        {
            if (http.User.Identity?.IsAuthenticated != true)
            {
                return Results.Challenge();
            }

            if (Actor.IsOver(http.User))
            {
                return CookieSetup.IsPanelRequest(http.Request)
                    ? Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: Kalvato.Languages.Text.Get("Your time as this user is over. Load the page again."))
                    : Results.LocalRedirect(Links(http).Address);
            }

            if (!options.RequireTwoFactor || options.HasTwoFactor(http.User))
            {
                return null;
            }

            return CookieSetup.IsPanelRequest(http.Request)
                ? Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Set up two-step sign-in first.")
                : Results.LocalRedirect(Links(http).Address + "?returnUrl=" + Uri.EscapeDataString(http.Request.PathBase.ToUriComponent() + http.Request.Path.ToUriComponent() + http.Request.QueryString));
        }

        public AccountLinks Links(HttpContext http)
        {
            var path = http.Request.PathBase.ToUriComponent() + options.Path;
            return new(path, path + "/sign-out", Actor.Of(http.User) is null ? null : path + "/act-back");
        }
    }

    /// <summary>Points the sign-in cookie of ASP.NET Core Identity to the pages.</summary>
    internal sealed class CookieSetup(KalvatoIdentityOptions pages) : IPostConfigureOptions<CookieAuthenticationOptions>
    {
        /// <summary>The panel asks in the background with this header. It needs a status, not a page.</summary>
        public static bool IsPanelRequest(HttpRequest request) => request.Headers.ContainsKey("X-Kalvato");

        public void PostConfigure(string? name, CookieAuthenticationOptions options)
        {
            if (name != IdentityConstants.ApplicationScheme)
            {
                return;
            }

            // An address that the app picked itself stays.
            options.LoginPath = options.LoginPath is { HasValue: true, Value: not "/Account/Login" } ? options.LoginPath : pages.Path + "/sign-in";
            options.AccessDeniedPath = options.AccessDeniedPath is { HasValue: true, Value: not "/Account/AccessDenied" } ? options.AccessDeniedPath : pages.Path + "/denied";

            var (login, denied) = (options.Events.OnRedirectToLogin, options.Events.OnRedirectToAccessDenied);
            options.Events.OnRedirectToLogin = context => Answer(context, login, StatusCodes.Status401Unauthorized);
            options.Events.OnRedirectToAccessDenied = context => Answer(context, denied, StatusCodes.Status403Forbidden);
        }

        private static Task Answer(RedirectContext<CookieAuthenticationOptions> context, Func<RedirectContext<CookieAuthenticationOptions>, Task> next, int status)
        {
            if (!IsPanelRequest(context.Request))
            {
                return next(context);
            }

            context.Response.StatusCode = status;
            return Task.CompletedTask;
        }
    }
}
