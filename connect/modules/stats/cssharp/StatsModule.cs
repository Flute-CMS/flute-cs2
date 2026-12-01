using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using FluteConnect.Api;
using FluteConnect.CSSharp;

namespace FluteStats.CSSharp;

/// CounterStrikeSharp side of the statistics module.
internal sealed class StatsModule : ICssModule
{
    private readonly StatsExtension _flute;

    public StatsModule(BasePlugin plugin, IFluteConnect api)
    {
        _flute = new StatsExtension(api);
        plugin.RegisterEventHandler<EventPlayerDeath>((ev, _) =>
        {
            if (Human(ev.Userid) is { } victim)
            {
                var (attacker, assister) = (Human(ev.Attacker), Human(ev.Assister));
                _flute.OnDeath(new Kill(victim.Id, victim.Name, attacker?.Id, attacker?.Name, assister?.Id, ev.Weapon, ev.Headshot, ev.Hitgroup)
                {
                    NoScope = ev.Noscope, ThruSmoke = ev.Thrusmoke, Wallbang = ev.Penetrated > 0, Blind = ev.Attackerblind,
                    Domination = ev.Dominated > 0, Revenge = ev.Revenge > 0,
                });
            }

            return HookResult.Continue;
        });
        plugin.RegisterEventHandler<EventWeaponFire>((ev, _) =>
        {
            if (Human(ev.Userid) is { } shooter) _flute.OnShot(shooter.Id, ev.Weapon);
            return HookResult.Continue;
        });
        plugin.RegisterEventHandler<EventPlayerHurt>((ev, _) =>
        {
            if (Human(ev.Userid) is { } victim) _flute.OnHurt(Human(ev.Attacker)?.Id, victim.Id, ev.Weapon, ev.DmgHealth, ev.Health);
            return HookResult.Continue;
        });
        plugin.RegisterEventHandler<EventRoundMvp>((ev, _) => Count(ev.Userid, "mvp"));
        plugin.RegisterEventHandler<EventBombPlanted>((ev, _) => Count(ev.Userid, "bombs_planted"));
        plugin.RegisterEventHandler<EventBombDefused>((ev, _) => Count(ev.Userid, "bombs_defused"));
        plugin.RegisterEventHandler<EventBombExploded>((ev, _) => Count(ev.Userid, "bombs_exploded"));
        plugin.RegisterEventHandler<EventHostageRescued>((ev, _) => Count(ev.Userid, "hostages"));
        // The slot may already be free: the id comes from the event itself.
        plugin.RegisterEventHandler<EventPlayerDisconnect>((ev, _) => { if (ev.Xuid != 0) _flute.Flush(ev.Xuid); return HookResult.Continue; });
        plugin.RegisterListener<Listeners.OnMapEnd>(() => _flute.Flush());
        plugin.RegisterEventHandler<EventRoundStart>((_, _) => { _flute.OnRoundStart(); return HookResult.Continue; });
        plugin.RegisterEventHandler<EventRoundEnd>((ev, _) =>
        {
            var (winner, reason) = (ev.Winner, ev.Reason);
            Server.NextFrame(() => _flute.OnRoundEnd(winner, reason));
            return HookResult.Continue;
        });
        plugin.RegisterEventHandler<EventRoundAnnounceMatchStart>((_, _) => { _flute.OnMatchStart(); return HookResult.Continue; });
        plugin.RegisterEventHandler<EventCsWinPanelMatch>((_, _) => { _flute.OnMatchEnd(); return HookResult.Continue; });
    }

    public void AllPluginsLoaded() { }

    public void Unload() => _flute.Flush();

    private HookResult Count(CCSPlayerController? player, string counter)
    {
        if (Human(player) is { } p) _flute.Count(p.Id, counter);
        return HookResult.Continue;
    }

    private static (ulong Id, string Name)? Human(CCSPlayerController? p)
        => p is { IsValid: true, IsBot: false, IsHLTV: false, AuthorizedSteamID: { } sid } ? (sid.SteamId64, p.PlayerName) : null;
}
