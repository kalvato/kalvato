using Kalvato.Identity;
using Microsoft.AspNetCore.Identity;

namespace Kalvato;

/// <summary>Adds ready pages for the users and roles of ASP.NET Core Identity.</summary>
public static class UserPagesExtensions
{
    /// <summary>
    /// Adds pages to invite people, give them roles, lock accounts and send links for a new password. Whoever meets the policy can give anyone every role,
    /// so treat it as the highest right in your app. Add the database with the users to the panel as well, and call AddKalvatoIdentity.
    /// </summary>
    /// <typeparam name="TUser">Your user class. It derives from IdentityUser.</typeparam>
    /// <typeparam name="TRole">Your role class. It derives from IdentityRole.</typeparam>
    /// <param name="panel">The panel.</param>
    /// <param name="policy">The policy of your app that people need for these pages.</param>
    /// <param name="configure">Changes the settings.</param>
    /// <example><c>panel.AddUsers&lt;AppUser, IdentityRole&gt;("ManageUsers")</c></example>
    public static PanelBuilder AddUsers<TUser, TRole>(this PanelBuilder panel, string policy, Action<UserPagesOptions<TUser>>? configure = null)
        where TUser : class, new() where TRole : class, new()
    {
        ArgumentNullException.ThrowIfNull(panel);
        ArgumentException.ThrowIfNullOrWhiteSpace(policy);
        var options = new UserPagesOptions<TUser>();
        configure?.Invoke(options);
        if (KeyOf(typeof(TUser), typeof(IdentityUser<>)) is not { } key || KeyOf(typeof(TRole), typeof(IdentityRole<>)) != key)
        {
            throw new KalvatoConfigurationException($"AddUsers needs a user class that derives from IdentityUser and a role class that derives from IdentityRole, with the same type of key. It got {typeof(TUser).Name} and {typeof(TRole).Name}.");
        }

        Type[] types = [typeof(TUser), typeof(TRole), key];
        return panel
            .AddResource((Resource)Activator.CreateInstance(typeof(UserPages<,,>).MakeGenericType(types), policy, options)!)
            .AddResource((Resource)Activator.CreateInstance(typeof(RolePages<,,>).MakeGenericType(types), policy, options.Group)!);
    }

    private static Type? KeyOf(Type? type, Type parent)
    {
        while (type is not null && !(type.IsGenericType && type.GetGenericTypeDefinition() == parent))
        {
            type = type.BaseType;
        }

        return type?.GetGenericArguments()[0];
    }
}
