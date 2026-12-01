using Demos.Core;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Events;
using SwiftlyS2.Shared.GameEventDefinitions;
using SwiftlyS2.Shared.Misc;
using SwiftlyS2.Shared.Plugins;

namespace Demos.Swiftly;

/// SwiftlyS2 adapter: forwards framework events and console commands to DemoRecorder.
///
/// SwiftlyS2 is its own loader (gameinfo.gi), not a Metamod addon. demos_status is registered raw,
/// so it keeps its Metamod name instead of getting the sw_ prefix.
[PluginMetadata(
    Id = DemoRecorder.PluginName,
    Name = DemoRecorder.PluginName,
    Version = Generated.Version,
    Author = "FlamesONE",
    Description = "GOTV demo recorder + HTTP uploader",
    Website = "https://github.com/Flute-CMS/cs2-demos",
    MinimumAPIVersion = Generated.SwiftlyApi)]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "SwiftlyS2 drives the lifecycle through Unload(), not IDisposable.")]
public sealed class DemosPlugin(ISwiftlyCore core) : BasePlugin(core)
{
    private static readonly string[] MapCommands = ["changelevel", "map", "host_workshop_map", "ds_workshop_changelevel"];

    private SwiftlyHost _host = null!;
    private DemoRecorder _rec = null!;
    private object? _flute;
    private readonly List<Guid> _hooks = [];
    private Guid? _command;
    private Guid? _chat;
    private EventDelegates.OnMapUnload? _onMapUnload;
    private EventDelegates.OnClientVoice? _onVoice;
    private EventDelegates.OnCommandExecuteHook? _onCommand;

    public override void Load(bool hotReload)
    {
        _host = new SwiftlyHost(Core, () => _flute);
        // Configuration.BasePath = configs/plugins/Demos (survives plugin updates).
        var config = DemoConfig.Load(Path.Combine(Core.Configuration.BasePath, "config.json"), _host);
        // GameFilesDirectory = game/csgo (CSGODirectory is its obsolete name).
        _rec = new DemoRecorder(_host, config, Core.GameFilesDirectory);
        _rec.Load();

        _hooks.Add(Core.GameEvent.HookPost<EventRoundStart>(_ => Safe("round_start", _rec.OnRoundStart)));
        _hooks.Add(Core.GameEvent.HookPost<EventRoundEnd>(ev =>
        {
            var winner = ev.Winner;
            return Safe("round_end", () => _rec.OnRoundEnd(winner, warmupEnd: false));
        }));
        _hooks.Add(Core.GameEvent.HookPost<EventWarmupEnd>(_ => Safe("warmup_end", () => _rec.OnRoundEnd(0, warmupEnd: true))));
        _hooks.Add(Core.GameEvent.HookPost<EventCsWinPanelMatch>(_ => Safe("cs_win_panel_match", _rec.OnMatchEnd)));
        _hooks.Add(Core.GameEvent.HookPost<EventPlayerDeath>(ev =>
        {
            var death = new DeathInfo(
                SwiftlyHost.Ref(ev.UserIdPlayer), SwiftlyHost.Ref(ev.AttackerPlayer),
                ev.AssisterPlayer is { IsValid: true } a ? SwiftlyHost.Ref(a) : null,
                ev.Weapon, ev.Headshot, ev.Dominated, ev.Revenge, ev.Wipe, ev.Penetrated, ev.NoScope, ev.ThruSmoke,
                ev.AttackerBlind, ev.Distance);
            return Safe("player_death", () => _rec.OnPlayerDeath(death));
        }));
        _hooks.Add(Core.GameEvent.HookPost<EventPlayerConnectFull>(ev =>
        {
            if (ev.UserIdPlayer is { IsValid: true } p)
            {
                var slot = p.Slot;
                Safe("player_connect_full", () => _rec.OnPlayerSeen(slot));
            }
            return HookResult.Continue;
        }));

        _onVoice = ev => Safe("voice", () => _rec.OnPlayerSeen(ev.PlayerId));
        Core.Event.OnClientVoice += _onVoice;
        _onMapUnload = _ => Safe("map unload", _rec.OnMapChanging);
        Core.Event.OnMapUnload += _onMapUnload;
        _onCommand = OnServerCommand;
        Core.Event.OnCommandExecuteHook += _onCommand;

        _chat = Core.Command.HookClientChat((playerId, text, teamOnly) =>
        {
            var p = Core.PlayerManager.GetPlayer(playerId);
            if (!SwiftlyHost.IsReal(p)) return HookResult.Continue;
            var who = SwiftlyHost.Ref(p);
            return Safe("chat", () => _rec.OnChat(who, text, teamOnly));
        });

        _command = Core.Command.RegisterCommand("demos_status", ctx =>
        {
            if (ctx.IsSentByPlayer) return; // server console / RCON only, like the Metamod build
            foreach (var line in _rec.Status()) ctx.Reply(line);
        }, registerRaw: true, permission: "", helpText: "Print Demos upload queue state.");
    }

    /// SwiftlyS2 calls this again whenever a plugin loads or unloads: FluteCS2Connect may have come, gone or been replaced.
    public override void UseSharedInterface(IInterfaceManager interfaceManager)
    {
        var get = typeof(IInterfaceManager).GetMethod(nameof(IInterfaceManager.GetSharedInterface))!;
        _flute = interfaceManager.HasSharedInterface(FluteConnectLookup.SharedInterface)
            ? FluteConnectLookup.Find(type => get.MakeGenericMethod(type).Invoke(interfaceManager, [FluteConnectLookup.SharedInterface]))
            : null;
    }

    public override void Unload()
    {
        foreach (var id in _hooks) Core.GameEvent.Unhook(id);
        if (_command is { } cmd) Core.Command.UnregisterCommand(cmd);
        if (_chat is { } chat) Core.Command.UnhookClientChat(chat);
        if (_onVoice is not null) Core.Event.OnClientVoice -= _onVoice;
        if (_onMapUnload is not null) Core.Event.OnMapUnload -= _onMapUnload;
        if (_onCommand is not null) Core.Event.OnCommandExecuteHook -= _onCommand;
        _rec.Dispose();
    }

    /// tv_record / tv_stoprecord / map changes, the way the Metamod build hooks them. Pre only: the
    /// recording must be closed before the engine unloads the map.
    private void OnServerCommand(IOnCommandExecuteHookEvent ev)
    {
        if (ev.HookMode != HookMode.Pre) return;
        var name = ev.Command.Arg(0) ?? "";
        var argc = ev.Command.ArgC;

        if (name == "tv_record")
        {
            var handled = false;
            Safe("tv_record", () => handled = _rec.OnTvRecordCommand(argc, argc > 1 ? ev.Command.Arg(1) : null));
            if (handled) ev.Result = HookResult.Stop;
        }
        else if (name == "tv_stoprecord")
        {
            Safe("tv_stoprecord", _rec.OnTvStopRecordCommand);
        }
        else if (MapCommands.Contains(name))
        {
            Safe(name, _rec.OnMapChanging);
        }
    }

    /// An exception in our handler must never reach the framework and disturb other plugins.
    private HookResult Safe(string what, Action action)
    {
        try { action(); }
        catch (Exception ex) { _host.Error($"[Demos] unhandled error in {what}: {ex}"); }
        return HookResult.Continue;
    }
}
