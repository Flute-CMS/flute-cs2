using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes;
using CounterStrikeSharp.API.Modules.Commands;
using Demos.Core;

namespace Demos.CSSharp;

/// CounterStrikeSharp adapter: forwards framework events and console commands to DemoRecorder.
/// Everything else lives in the platform-agnostic core.
[MinimumApiVersion(369)]
public sealed class DemosPlugin : BasePlugin
{
    public override string ModuleName => DemoRecorder.PluginName;
    public override string ModuleVersion => typeof(DemosPlugin).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    public override string ModuleAuthor => "FlamesONE";
    public override string ModuleDescription => "GOTV demo recorder + HTTP uploader";

    private CssHost _host = null!;
    private DemoRecorder _rec = null!;

    public override void Load(bool hotReload)
    {
        _host = new CssHost(this);
        // configs/plugins/Demos/Demos.json — where CounterStrikeSharp keeps plugin configs; survives updates.
        var configPath = Path.GetFullPath(Path.Combine(ModuleDirectory, "..", "..", "configs", "plugins", ModuleName, ModuleName + ".json"));
        _rec = new DemoRecorder(_host, DemoConfig.Load(configPath, _host), Path.Combine(Server.GameDirectory, "csgo"));
        _rec.Load();

        RegisterEventHandler<EventRoundStart>((_, _) => Safe("round_start", _rec.OnRoundStart));
        RegisterEventHandler<EventRoundEnd>((ev, _) =>
        {
            var winner = ev.Winner;
            return Safe("round_end", () => _rec.OnRoundEnd(winner, warmupEnd: false));
        });
        RegisterEventHandler<EventWarmupEnd>((_, _) => Safe("warmup_end", () => _rec.OnRoundEnd(0, warmupEnd: true)));
        RegisterEventHandler<EventCsWinPanelMatch>((_, _) => Safe("cs_win_panel_match", _rec.OnMatchEnd));
        RegisterEventHandler<EventPlayerDeath>((ev, _) =>
        {
            var death = new DeathInfo(
                CssHost.Ref(ev.Userid), CssHost.Ref(ev.Attacker), ev.Assister is { IsValid: true } a ? CssHost.Ref(a) : null,
                ev.Weapon, ev.Headshot, ev.Dominated, ev.Revenge, ev.Wipe, ev.Penetrated, ev.Noscope, ev.Thrusmoke,
                ev.Attackerblind, ev.Distance);
            return Safe("player_death", () => _rec.OnPlayerDeath(death));
        });
        RegisterEventHandler<EventPlayerConnectFull>((ev, _) =>
        {
            if (ev.Userid is { IsValid: true } p)
            {
                var slot = p.Slot;
                Safe("player_connect_full", () => _rec.OnPlayerSeen(slot));
            }
            return HookResult.Continue;
        });

        RegisterListener<Listeners.OnClientVoice>(slot => Safe("voice", () => _rec.OnPlayerSeen(slot)));
        RegisterListener<Listeners.OnMapEnd>(() => Safe("map end", _rec.OnMapChanging));

        AddCommandListener("tv_record", (caller, info) =>
        {
            var handled = false;
            if (caller is null) Safe("tv_record", () => handled = _rec.OnTvRecordCommand(info.ArgCount, info.ArgCount > 1 ? info.ArgByIndex(1) : null));
            return handled ? HookResult.Handled : HookResult.Continue;
        }, HookMode.Pre);
        AddCommandListener("tv_stoprecord", (caller, _) => caller is null ? Safe("tv_stoprecord", _rec.OnTvStopRecordCommand) : HookResult.Continue, HookMode.Pre);
        foreach (var cmd in (string[])["changelevel", "map", "host_workshop_map", "ds_workshop_changelevel"])
            AddCommandListener(cmd, (caller, _) => caller is null ? Safe(cmd, _rec.OnMapChanging) : HookResult.Continue, HookMode.Pre);

        AddCommandListener("say", (caller, info) => OnSay(caller, info, team: false), HookMode.Pre);
        AddCommandListener("say_team", (caller, info) => OnSay(caller, info, team: true), HookMode.Pre);

        AddCommand("demos_status", "Print Demos upload queue state.", (caller, info) =>
        {
            if (caller is not null) return; // server console / RCON only, like the Metamod build
            foreach (var line in _rec.Status()) info.ReplyToCommand(line);
        });
    }

    public override void Unload(bool hotReload) => _rec.Dispose();

    private HookResult OnSay(CCSPlayerController? caller, CommandInfo info, bool team)
    {
        if (!CssHost.IsReal(caller)) return HookResult.Continue;
        var (who, text) = (CssHost.Ref(caller), info.GetArg(1));
        return Safe("chat", () => _rec.OnChat(who, text, team));
    }

    /// An exception in our handler must never reach the framework and disturb other plugins.
    private HookResult Safe(string what, Action action)
    {
        try { action(); }
        catch (Exception ex) { _host.Error($"[Demos] unhandled error in {what}: {ex}"); }
        return HookResult.Continue;
    }
}
