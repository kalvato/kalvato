using System.Collections.Concurrent;
using Microsoft.AspNetCore.Routing;

namespace Kalvato.AspNetCore;

/// <summary>Remembers where panels were mapped, so that their access rules can be checked when the app starts.</summary>
internal sealed class PanelRegistry
{
    public ConcurrentBag<IEndpointRouteBuilder> RouteBuilders { get; } = [];
}

/// <summary>Marks every endpoint that belongs to a panel.</summary>
internal sealed record PanelMetadata(string Path);
