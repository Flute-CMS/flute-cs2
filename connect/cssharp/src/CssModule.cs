using CounterStrikeSharp.API.Core;

namespace FluteConnect.CSSharp;

/// A built-in module (modules/*/cssharp): takes its hooks from the plugin in its constructor, gets these calls
/// from the plugin's lifecycle.
internal interface ICssModule
{
    /// The other plugins (admin, VIP) registered their APIs by now; also after a hot reload and on every map.
    void AllPluginsLoaded();

    void Unload();
}

internal static class CssModuleHost
{
    /// A CounterStrikeSharp plugin lives in plugins/<Name>/: the directory next to ours.
    public static string PluginsDirectory(BasePlugin plugin) => Path.GetDirectoryName(plugin.ModuleDirectory.TrimEnd(Path.DirectorySeparatorChar))!;
}
