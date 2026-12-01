using FluteConnect.Api;
using FluteConnect.Swiftly;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Events;
using SwiftlyS2.Shared.Misc;

namespace FluteReports.Swiftly;

/// SwiftlyS2 side of the reports module.
internal sealed class ReportsModule : ISwiftlyModule
{
    private readonly ISwiftlyCore _core;
    private readonly ReportsExtension _flute;
    private readonly Guid _command;
    private readonly Guid _chatHook;
    private readonly EventDelegates.OnMapLoad _onMapLoad;

    public ReportsModule(ISwiftlyCore core, IFluteConnect api, ReportsConfig config)
    {
        _core = core;
        _flute = new ReportsExtension(api, config, () => core.Engine.GlobalVars.TickCount);
        _command = core.Command.RegisterCommand(config.Command, ctx =>
        {
            if (ctx.IsSentByPlayer && ctx.Sender is { IsValid: true, IsFakeClient: false, IsAuthorized: true } p) _flute.Command(p.SteamID);
        }, registerRaw: false, permission: "", helpText: "Report a player to the moderators");
        _chatHook = core.Command.HookClientChat((playerId, text, teamOnly) =>
        {
            if (core.PlayerManager.GetPlayer(playerId) is { IsValid: true, IsFakeClient: false, IsAuthorized: true } p) _flute.OnChat(p.SteamID, text, teamOnly);
            return HookResult.Continue;
        });
        _onMapLoad = _ => _flute.OnMapStart();
        core.Event.OnMapLoad += _onMapLoad;
    }

    public void UseSharedInterface(IInterfaceManager interfaces) { }

    public void Unload()
    {
        _core.Command.UnregisterCommand(_command);
        _core.Command.UnhookClientChat(_chatHook);
        _core.Event.OnMapLoad -= _onMapLoad;
    }
}
