namespace Kalvato.Mcp;

/// <summary>Settings for agents.</summary>
public sealed class KalvatoMcpOptions
{
    /// <summary>
    /// The authentication scheme of the host app that reads its own bearer tokens, for example "Bearer". Null uses the default scheme.
    /// Personal tokens from the panel work in any case.
    /// </summary>
    public string? AuthenticationScheme { get; set; }

    /// <summary>More to tell every agent, for example how your company names its orders.</summary>
    public string? Instructions { get; set; }
}
