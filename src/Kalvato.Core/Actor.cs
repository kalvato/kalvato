using System.Globalization;
using System.Security.Claims;

namespace Kalvato;

/// <summary>The person behind the screen while the panel is used as another user. It is part of the sign-in, so nobody can add it to a request.</summary>
internal static class Actor
{
    public const string IdClaim = "kalvato:actor";
    public const string NameClaim = "kalvato:actor-name";
    public const string EndClaim = "kalvato:actor-end";

    public static bool IsActorClaim(Claim claim) => claim.Type is IdClaim or NameClaim or EndClaim;

    /// <summary>The identifier of the person, or null when the user is there in person.</summary>
    public static string? Of(ClaimsPrincipal user) => user.FindFirst(IdClaim)?.Value;

    public static string? NameOf(ClaimsPrincipal user) => Of(user) is { } id ? user.FindFirst(NameClaim)?.Value ?? id : null;

    public static Claim End(DateTimeOffset end) => new(EndClaim, end.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));

    /// <summary>True when the time is up. The cookie itself can be renewed, so this is checked with every request.</summary>
    public static bool IsOver(ClaimsPrincipal user) => Of(user) is not null
        && !(long.TryParse(user.FindFirst(EndClaim)?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var end) && DateTimeOffset.UtcNow.ToUnixTimeSeconds() < end);
}
