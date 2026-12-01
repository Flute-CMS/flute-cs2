using System.Reflection;

namespace Demos.Core;

/// FluteCS2Connect, optional and found at run time: the bridge ships the only copy of FluteConnect.Api, so
/// this plugin has no build reference to it and reaches the interface by its type and member names.
public static class FluteConnectLookup
{
    public const string Capability = "flute:connect";
    public const string SharedInterface = "FluteConnect.Api.V1";
    private const string InterfaceName = "FluteConnect.Api.IFluteConnect";

    /// The first object `get` returns for one of the loaded IFluteConnect types; null when the bridge is absent.
    /// Each load context may hold its own copy of the type, and only the bridge's copy finds the registration.
    public static object? Find(Func<Type, object?> get)
    {
        var types = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => a.GetName().Name == "FluteConnect.Api")
            .Select(a => a.GetType(InterfaceName))
            .OfType<Type>();
        foreach (var type in types)
        {
            try
            {
                if (get(type) is { } api) return api;
            }
            catch (TargetInvocationException)
            {
                // the framework's lookup throws for a type nobody registered under: try the next copy
            }
        }
        return null;
    }

    /// IFluteConnect.Match.Id, the id sync.match carries; null without the bridge or before its first map.
    public static string? MatchId(object? api)
    {
        if (api?.GetType().GetInterface(InterfaceName)?.GetProperty("Match") is not { } property) return null;
        try
        {
            var match = property.GetValue(api);
            var id = match?.GetType().GetProperty("Id")?.GetValue(match) as string;
            return string.IsNullOrEmpty(id) ? null : id;
        }
        catch (TargetInvocationException)
        {
            return null;
        }
    }
}
