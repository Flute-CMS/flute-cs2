using FluteConnect.Api;
using FluteConnect.Core.Text;
using FluteConnect.Extensions;
using FluteConnect.Swiftly;
using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Events;
using SwiftlyS2.Shared.GameEventDefinitions;
using SwiftlyS2.Shared.Misc;
using SwiftlyS2.Shared.Players;

namespace FluteSanctions.Swiftly;

/// SwiftlyS2 side of the sanctions module.
internal sealed class SanctionsModule : ISwiftlyModule, ISanctionsHost
{
    private readonly ISwiftlyCore _core;
    private readonly SanctionsExtension _flute;
    private readonly SwiftlySanctionSources _sources;
    private readonly Guid _connectHook;
    private readonly Guid _chatHook;
    private readonly EventDelegates.OnMapLoad _onMapLoad;

    public SanctionsModule(ISwiftlyCore core, IFluteConnect api, SanctionsConfig config, string statePath)
    {
        _core = core;
        _flute = new SanctionsExtension(api, this, config, BuiltInIntegrations.Swiftly(), statePath);
        _sources = new SwiftlySanctionSources(_flute, Log);
        _connectHook = core.GameEvent.HookPost<EventPlayerConnectFull>(ev =>
        {
            if (ev.UserIdPlayer is { IsValid: true, IsFakeClient: false, IsAuthorized: true } p
                && _flute.OnPlayerJoined(p.SteamID) is { } reason) Kick(p.SteamID, reason);
            return HookResult.Continue;
        });
        _chatHook = core.Command.HookClientChat((playerId, _, _) =>
            core.PlayerManager.GetPlayer(playerId) is { IsValid: true, IsFakeClient: false } p && _flute.OnChat(p.SteamID)
                ? HookResult.Stop
                : HookResult.Continue);
        _onMapLoad = _ => _flute.Attach();
        core.Event.OnMapLoad += _onMapLoad;
        _flute.Attach();
    }

    public void UseSharedInterface(IInterfaceManager interfaces)
    {
        _sources.Detach();
        _sources.Attach(interfaces);
    }

    public void Unload()
    {
        _sources.Detach();
        _flute.Detach();
        _core.GameEvent.Unhook(_connectHook);
        _core.Command.UnhookClientChat(_chatHook);
        _core.Event.OnMapLoad -= _onMapLoad;
    }

    private IPlayer? Find(ulong steamId) => _core.PlayerManager.GetPlayerFromSteamId(steamId, allowUnauthorized: false);

    public void ExecuteServerCommand(string command) => _core.Engine.ExecuteCommand(command);

    /// SwiftlyS2 plugins live in addons/swiftlys2/plugins/<Name>/.
    public bool IsPluginPresent(string name)
        => Directory.Exists(Path.Combine(Path.GetDirectoryName(_core.PluginPath.TrimEnd(Path.DirectorySeparatorChar))!, name));

    public void Kick(ulong steamId, string reason)
    {
        if (Find(steamId) is { } p) _core.Engine.ExecuteCommand($"kickid {p.UserID} \"{Placeholders.SanitizeArg(reason)}\"");
    }

    public void SetVoiceMuted(ulong steamId, bool muted)
    {
        if (Find(steamId) is { } p) p.VoiceFlags = muted ? VoiceFlagValue.Muted : VoiceFlagValue.Normal;
    }

    public void Log(string message) => _core.Logger.LogInformation("{Message}", message);
}
