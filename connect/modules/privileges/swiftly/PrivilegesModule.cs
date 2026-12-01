using FluteConnect.Api;
using FluteConnect.Extensions;
using FluteConnect.Swiftly;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Events;
using SwiftlyS2.Shared.GameEventDefinitions;
using SwiftlyS2.Shared.Misc;
using Microsoft.Extensions.Logging;

namespace FlutePrivileges.Swiftly;

/// SwiftlyS2 side of the privileges module. A "native" group here is a SwiftlyS2 permission.
internal sealed class PrivilegesModule : ISwiftlyModule, IPrivilegesHost
{
    private readonly ISwiftlyCore _core;
    private readonly PrivilegesExtension _flute;
    private readonly Guid _connectHook;
    private readonly EventDelegates.OnMapLoad _onMapLoad;

    public PrivilegesModule(ISwiftlyCore core, IFluteConnect api, PrivilegesConfig config, string statePath)
    {
        _core = core;
        _flute = new PrivilegesExtension(api, this, config, BuiltInIntegrations.Swiftly(), statePath);
        _connectHook = core.GameEvent.HookPost<EventPlayerConnectFull>(ev =>
        {
            if (ev.UserIdPlayer is { IsValid: true, IsFakeClient: false, IsAuthorized: true } p) _flute.OnPlayerJoined(p.SteamID);
            return HookResult.Continue;
        });
        _onMapLoad = _ => _flute.Attach();
        core.Event.OnMapLoad += _onMapLoad;
        _flute.Attach();
    }

    public void UseSharedInterface(IInterfaceManager interfaces) { }

    public void Unload()
    {
        _flute.Detach();
        _core.GameEvent.Unhook(_connectHook);
        _core.Event.OnMapLoad -= _onMapLoad;
    }

    public void ExecuteServerCommand(string command) => _core.Engine.ExecuteCommand(command);

    public bool IsPluginPresent(string name)
        => Directory.Exists(Path.Combine(Path.GetDirectoryName(_core.PluginPath.TrimEnd(Path.DirectorySeparatorChar))!, name));

    public void AddGroup(ulong steamId, string group) => _core.Permission.AddPermission(steamId, group);
    public void RemoveGroup(ulong steamId, string group) => _core.Permission.RemovePermission(steamId, group);

    /// No file here is a documented list of groups: the list comes from the section's `groups`.
    public IEnumerable<string> DiscoverGroups() => [];

    /// A SwiftlyS2 permission is granted as it is named: the group itself is all there is to check.
    public IEnumerable<string> GroupPermissions(string group) => [];

    public void Log(string message) => _core.Logger.LogInformation("{Message}", message);
}
