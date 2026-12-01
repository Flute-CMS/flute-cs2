using System.Reflection;

namespace FluteConnect.Core.Host;

public static class VersionInfo
{
    /// "1.2.3" from the assembly's informational version (MSBuild <Version>), minus the "+commit" suffix.
    public static string Of(Assembly assembly)
    {
        var v = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                ?? assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        var plus = v.IndexOf('+', StringComparison.Ordinal);
        return plus >= 0 ? v[..plus] : v;
    }
}
