using FluteConnect.Api;
using FluteConnect.Swiftly;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Events;
using SwiftlyS2.Shared.GameEventDefinitions;
using SwiftlyS2.Shared.Misc;
using SwiftlyS2.Shared.Players;

namespace FluteStats.Swiftly;

/// SwiftlyS2 side of the statistics module.
internal sealed class StatsModule : ISwiftlyModule
{
    private readonly ISwiftlyCore _core;
    private readonly StatsExtension _flute;
    private readonly List<Guid> _hooks = [];
    private readonly EventDelegates.OnMapUnload _onMapUnload;

    public StatsModule(ISwiftlyCore core, IFluteConnect api)
    {
        (_core, _flute) = (core, new StatsExtension(api));
        _hooks.Add(core.GameEvent.HookPost<EventPlayerDeath>(ev =>
        {
            if (Human(ev.UserIdPlayer) is { } victim)
            {
                var (attacker, assister) = (Human(ev.AttackerPlayer), Human(ev.AssisterPlayer));
                _flute.OnDeath(new Kill(victim.Id, victim.Name, attacker?.Id, attacker?.Name, assister?.Id, ev.Weapon, ev.Headshot, (int)ev.ActualHitGroup)
                {
                    NoScope = ev.NoScope, ThruSmoke = ev.ThruSmoke, Wallbang = ev.Penetrated > 0, Blind = ev.AttackerBlind,
                    Domination = ev.Dominated > 0, Revenge = ev.Revenge > 0,
                });
            }

            return HookResult.Continue;
        }));
        _hooks.Add(core.GameEvent.HookPost<EventWeaponFire>(ev =>
        {
            if (Human(ev.UserIdPlayer) is { } shooter) _flute.OnShot(shooter.Id, ev.Weapon);
            return HookResult.Continue;
        }));
        _hooks.Add(core.GameEvent.HookPost<EventPlayerHurt>(ev =>
        {
            if (Human(ev.UserIdPlayer) is { } victim) _flute.OnHurt(Human(ev.AttackerPlayer)?.Id, victim.Id, ev.Weapon, ev.ActualDmgHealth, ev.ActualHealth);
            return HookResult.Continue;
        }));
        _hooks.Add(core.GameEvent.HookPost<EventRoundMvp>(ev => Count(ev.UserIdPlayer, "mvp")));
        _hooks.Add(core.GameEvent.HookPost<EventBombPlanted>(ev => Count(ev.UserIdPlayer, "bombs_planted")));
        _hooks.Add(core.GameEvent.HookPost<EventBombDefused>(ev => Count(ev.UserIdPlayer, "bombs_defused")));
        _hooks.Add(core.GameEvent.HookPost<EventBombExploded>(ev => Count(ev.UserIdPlayer, "bombs_exploded")));
        _hooks.Add(core.GameEvent.HookPost<EventHostageRescued>(ev => Count(ev.UserIdPlayer, "hostages")));
        // The slot may already be free: the id comes from the event itself.
        _hooks.Add(core.GameEvent.HookPost<EventPlayerDisconnect>(ev => { if (ev.XuID != 0) _flute.Flush(ev.XuID); return HookResult.Continue; }));
        _onMapUnload = _ => _flute.Flush();
        core.Event.OnMapUnload += _onMapUnload;
        _hooks.Add(core.GameEvent.HookPost<EventRoundStart>(_ => { _flute.OnRoundStart(); return HookResult.Continue; }));
        _hooks.Add(core.GameEvent.HookPost<EventRoundEnd>(ev =>
        {
            var (winner, reason) = ((int)ev.Winner, (int)ev.Reason);
            core.Scheduler.NextTick(() => _flute.OnRoundEnd(winner, reason));
            return HookResult.Continue;
        }));
        _hooks.Add(core.GameEvent.HookPost<EventRoundAnnounceMatchStart>(_ => { _flute.OnMatchStart(); return HookResult.Continue; }));
        _hooks.Add(core.GameEvent.HookPost<EventCsWinPanelMatch>(_ => { _flute.OnMatchEnd(); return HookResult.Continue; }));
    }

    public void UseSharedInterface(IInterfaceManager interfaces) { }

    public void Unload()
    {
        foreach (var id in _hooks) _core.GameEvent.Unhook(id);
        _core.Event.OnMapUnload -= _onMapUnload;
        _flute.Flush();
    }

    private HookResult Count(IPlayer? player, string counter)
    {
        if (Human(player) is { } p) _flute.Count(p.Id, counter);
        return HookResult.Continue;
    }

    private static (ulong Id, string Name)? Human(IPlayer? p)
        => p is { IsValid: true, IsFakeClient: false, IsAuthorized: true, SteamID: not 0 } ? (p.SteamID, p.Name) : null;
}
