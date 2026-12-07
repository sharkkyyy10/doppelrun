using System.Reflection;

namespace Doppelrun.Twin;

/// <summary>Identity of this Twin build. The host refuses to load a Twin whose version differs from its own.</summary>
public static class TwinAssembly
{
    /// <summary>The informational version of Doppelrun.Twin.</summary>
    public static string Version { get; } =
        typeof(TwinAssembly).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
}
