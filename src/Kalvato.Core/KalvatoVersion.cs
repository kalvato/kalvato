using System.Reflection;

namespace Kalvato;

/// <summary>The version of Kalvato that is running.</summary>
public static class KalvatoVersion
{
    /// <summary>The package version, without build metadata.</summary>
    public static string Current { get; } =
        typeof(KalvatoVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
            .InformationalVersion.Split('+')[0];
}
