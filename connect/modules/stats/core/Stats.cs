using System.Globalization;
using FluteConnect.Api;

namespace FluteStats;

/// One kill as the game reports it. A SteamId is null for a bot or the world; the victim is always a human.
/// Hitgroup is the engine's number of where the fatal hit landed (0 = it does not say). The flags are the
/// event's own: noscope, thrusmoke, penetrated > 0, attackerblind, dominated > 0, revenge > 0.
public sealed record Kill(ulong Victim, string VictimName, ulong? Attacker, string? AttackerName, ulong? Assister, string Weapon, bool Headshot, int Hitgroup = 0)
{
    public bool NoScope { get; init; }
    public bool ThruSmoke { get; init; }
    public bool Wallbang { get; init; }
    public bool Blind { get; init; }
    public bool Domination { get; init; }
    public bool Revenge { get; init; }
}

/// The facts the site's statistics are built from, in the canonical payloads of PROTOCOL.md §6:
/// player.death (with its tags), round.end, match.start, match.end and player.stats. Counting, points and
/// ranks are the site's; so are the scoreboard numbers of the sync, which the bridge reads itself. Nothing
/// is sent during warmup, and nothing is counted for a bot.
public sealed class StatsExtension(IFluteConnect api)
{
    public const string Name = "FluteCS2Stats";

    /// The engine's round-end reason codes that mean something to a reader; any other goes as its number.
    private static readonly Dictionary<int, string> Reasons = new()
    {
        [1] = "target_bombed", [7] = "bomb_defused", [8] = "ct_win", [9] = "t_win", [10] = "draw",
        [11] = "hostages_rescued", [12] = "target_saved", [13] = "hostages_not_rescued",
        [17] = "t_surrender", [18] = "ct_surrender",
    };

    /// The engine's hit groups the protocol has a name for; generic, gear and anything else are not sent.
    private static readonly Dictionary<int, string> Hitgroups = new()
    {
        [1] = "head", [2] = "chest", [3] = "stomach", [4] = "left_arm", [5] = "right_arm",
        [6] = "left_leg", [7] = "right_leg", [8] = "neck",
    };

    /// What a weapon_fire or a hit with it says nothing about aim with: melee, grenades and their fire, the bomb.
    private static readonly HashSet<string> NotShots =
        ["hegrenade", "flashbang", "smokegrenade", "molotov", "incgrenade", "decoy", "inferno", "c4", "healthshot", "bayonet"];

    private int _round;
    private bool _bloodDrawn;
    private readonly Dictionary<ulong, Dictionary<string, int>> _counters = [];
    /// The match as the last counted fact saw it. Counters are sent with it: at map end, on shutdown and on a
    /// late disconnect the game's entities may already be freed, and reading them then crashes the server.
    private MatchInfo? _match;
    /// Health a hit left each player with this round: a killing blow is credited only up to it.
    private readonly Dictionary<ulong, int> _health = [];

    /// Engine team number → the key of sync.match.teams and players[].stats.team.
    public static string? TeamKey(int team) => team switch { 3 => "ct", 2 => "t", _ => null };

    /// [game thread] The round number is taken here: by round_end the engine may already count the next one.
    public void OnRoundStart()
    {
        _round = api.Match?.Round ?? 0;
        _bloodDrawn = false;
        _health.Clear();
    }

    /// [game thread]
    public void OnDeath(Kill kill)
    {
        if (api.Match is not { Warmup: false } match) return;
        var data = new Dictionary<string, object?> { ["weapon"] = kill.Weapon, ["headshot"] = kill.Headshot };
        if (Hitgroups.TryGetValue(kill.Hitgroup, out var hitgroup)) data["hitgroup"] = hitgroup;
        // A suicide or the world has no attacker: the site counts the death and nobody's kill.
        if (kill.Attacker is { } attacker && attacker != kill.Victim)
        {
            data["attacker"] = Identity(attacker);
            if (kill.AttackerName is { Length: > 0 } name) data["attacker_name"] = name;
            // The site skips a teamkill by the teams of the sync; it is counted here instead.
            if (Teams(attacker, kill.Victim) is ({ } team, { } other) && team == other) Add(attacker, "teamkills", 1);
            else if (Tags(kill) is { Count: > 0 } tags) data["tags"] = tags;
        }
        else if (kill.Attacker == kill.Victim)
        {
            Add(kill.Victim, "suicides", 1);
        }

        if (kill.Assister is { } assister && assister != kill.Victim) data["assister"] = Identity(assister);
        data["match_id"] = match.Id;
        data["round"] = Round(match);
        api.SendEvent("player.death", kill.Victim, kill.VictimName, data);
    }

    /// [game thread] Call it a frame after round_end, so that the bridge already sees the new score.
    public void OnRoundEnd(int winnerTeam, int reason)
    {
        if (api.Match is not { Warmup: false } match) return;
        // "Game commencing" restarts the round that never counted.
        if (reason == 16) return;
        api.SendEvent("round.end", null, null, new Dictionary<string, object?>
        {
            // Nobody won: an empty winner is what the site skips, any other word would read as "both teams lost".
            ["winner"] = TeamKey(winnerTeam) ?? "",
            ["reason"] = Reasons.TryGetValue(reason, out var text) ? text : reason.ToString(CultureInfo.InvariantCulture),
            ["scores"] = Scores(match),
            ["match_id"] = match.Id,
            ["round"] = Round(match),
            ["map"] = match.Map,
        });
        Flush();
    }

    /// [game thread] weapon_fire of a human; the name may carry the weapon_ prefix.
    public void OnShot(ulong shooter, string weapon)
    {
        if (IsShot(weapon)) Add(shooter, "shots", 1);
    }

    /// [game thread] player_hurt of a human victim. Attacker is null for a bot or the world; health is what is left.
    public void OnHurt(ulong? attacker, ulong victim, string weapon, int damage, int health)
    {
        // The engine reports the whole blow even when it kills: credit no more than the victim had.
        // ponytail: a victim not hurt yet this round is taken at 100; a healthshot or a custom spawn health is not seen.
        var dealt = health > 0 ? damage : Math.Min(damage, _health.GetValueOrDefault(victim, 100));
        if (health > 0) _health[victim] = health;
        else _health.Remove(victim);
        if (attacker is not { } a || Teams(a, victim) is not ({ } team, { } other) || team == other) return;
        if (IsShot(weapon)) Add(a, "hits", 1);
        Add(a, "damage", dealt);
    }

    /// [game thread] One more of a word of player.stats (mvp, bombs_planted, …) for a human.
    public void Count(ulong player, string counter) => Add(player, counter, 1);

    /// [game thread] player.stats of everybody whose counters moved: at the end of a round, before a map
    /// change and on unload. The bridge gives each event its id once, so a batch sent again adds once.
    /// Reads nothing from the game.
    public void Flush()
    {
        foreach (var player in _counters.Keys.ToList()) Flush(player);
    }

    /// [game thread] The player leaves: their counters go now.
    public void Flush(ulong player)
    {
        if (!_counters.Remove(player, out var counters) || _match is not { } match) return;
        api.SendEvent("player.stats", player, null, new Dictionary<string, object?>
        {
            ["counters"] = counters,
            ["match_id"] = match.Id,
            ["round"] = Round(match),
        });
    }

    /// [game thread] The match went live (warmup is over).
    public void OnMatchStart()
    {
        if (api.Match is not { } match) return;
        _round = 1;
        api.SendEvent("match.start", null, null, new Dictionary<string, object?>
        {
            ["match_id"] = match.Id,
            ["map"] = match.Map,
            ["teams"] = match.Teams.Select(t => new Dictionary<string, object?> { ["key"] = t.Key, ["name"] = t.Name, ["score"] = t.Score }).ToList(),
        });
    }

    /// [game thread] The final scoreboard is on screen.
    public void OnMatchEnd()
    {
        if (api.Match is not { } match) return;
        var data = new Dictionary<string, object?> { ["match_id"] = match.Id, ["scores"] = Scores(match) };
        var top = match.Teams.OrderByDescending(t => t.Score).ToList();
        if (top.Count > 0 && (top.Count == 1 || top[0].Score > top[1].Score)) data["winner"] = top[0].Key;
        api.SendEvent("match.end", null, null, data);
    }

    private void Add(ulong player, string counter, int amount)
    {
        if (amount <= 0 || api.Match is not { Warmup: false } match) return;
        _match = match;
        if (!_counters.TryGetValue(player, out var counters)) _counters[player] = counters = [];
        counters[counter] = counters.GetValueOrDefault(counter) + amount;
    }

    private List<string> Tags(Kill kill)
    {
        var tags = new List<string>();
        if (!_bloodDrawn) tags.Add("first_blood");
        _bloodDrawn = true;
        if (kill.NoScope) tags.Add("no_scope");
        if (kill.ThruSmoke) tags.Add("thru_smoke");
        if (kill.Wallbang) tags.Add("wallbang");
        if (kill.Blind) tags.Add("blind");
        if (kill.Domination) tags.Add("domination");
        if (kill.Revenge) tags.Add("revenge");
        return tags;
    }

    private static bool IsShot(string weapon)
    {
        var name = weapon.StartsWith("weapon_", StringComparison.Ordinal) ? weapon[7..] : weapon;
        return name.Length > 0 && !name.Contains("knife", StringComparison.Ordinal) && !NotShots.Contains(name);
    }

    /// "ct" or "t" of two humans in the bridge's player list, read once: the bridge builds the list on every call.
    private (string? A, string? B) Teams(ulong a, ulong b)
    {
        var players = api.Players;
        return (Of(a), Of(b));

        string? Of(ulong steamId) => players.FirstOrDefault(p => p.SteamId == steamId)?.Team is ("ct" or "t") and var team ? team : null;
    }

    private int Round(MatchInfo match) => _round > 0 ? _round : match.Round;

    private static Dictionary<string, object?> Scores(MatchInfo match) => match.Teams.ToDictionary(t => t.Key, t => (object?)t.Score);

    private static Dictionary<string, object?> Identity(ulong steamId)
        => new() { ["type"] = "steam", ["value"] = steamId.ToString(CultureInfo.InvariantCulture) };
}
