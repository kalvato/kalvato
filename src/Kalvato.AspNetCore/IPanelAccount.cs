using Microsoft.AspNetCore.Http;

namespace Kalvato.AspNetCore;

/// <summary>Sign-in pages that belong to the panels. A package adds them.</summary>
internal interface IPanelAccount
{
    /// <summary>Returns an answer when this user may not open a panel yet, or null to go on.</summary>
    IResult? Check(HttpContext http);

    /// <summary>The links in the menu below the name of the user.</summary>
    AccountLinks Links(HttpContext http);
}

/// <summary>Where a user changes the password and signs out.</summary>
/// <param name="Address">The page of the account.</param>
/// <param name="SignOut">Ends the sign-in.</param>
/// <param name="ActBack">Ends acting as another user. Null when the user is there in person.</param>
internal sealed record AccountLinks(string Address, string SignOut, string? ActBack = null);
