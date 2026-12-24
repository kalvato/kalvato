using System.Security.Claims;
using Kalvato.Engine;

namespace Kalvato.History;

/// <summary>Finds a panel for code that runs outside of it, such as a change that the host app saves itself.</summary>
internal interface IPanelSource
{
    /// <summary>The signed-in user of the current request, or null outside of a request.</summary>
    ClaimsPrincipal? User { get; }

    /// <summary>Returns the engine of a panel.</summary>
    ValueTask<PanelEngine> FindAsync(string panel, CancellationToken cancellationToken);
}
