using FluteConnect.Api;
using FluteStats;

namespace FluteExtensions.Tests;

/// The payloads of PROTOCOL.md §6, as its example and its table spell them.
public class StatsTests
{
    private const ulong Victim = 76561198000000001;
    private const ulong Killer = 76561198000000002;
    private const ulong Helper = 76561198000000003;

    [Fact]
    public void Death_is_the_canonical_player_death()
    {
        var api = new FakeApi();
        var stats = new StatsExtension(api);
        stats.OnRoundStart();

        stats.OnDeath(new Kill(Victim, "Victim", Killer, "Killer", Helper, "ak47", Headshot: true));

        var (type, steamId, name, data) = Assert.Single(api.Events);
        Assert.Equal(("player.death", Victim, "Victim"), (type, steamId!.Value, name));
        Assert.Equal("""{"weapon":"ak47","headshot":true,"attacker":{"type":"steam","value":"76561198000000002"},"attacker_name":"Killer","tags":["first_blood"],"assister":{"type":"steam","value":"76561198000000003"},"match_id":"c1f0c1f0c1f0c1f0","round":14}""",
            data.GetRawText());
    }

    [Fact]
    public void Where_the_fatal_hit_landed_is_named_when_the_engine_says_and_left_out_when_it_does_not()
    {
        var api = new FakeApi();
        var stats = new StatsExtension(api);
        stats.OnRoundStart();

        stats.OnDeath(new Kill(Victim, "Victim", Killer, "Killer", null, "ak47", true, Hitgroup: 1));
        stats.OnDeath(new Kill(Victim, "Victim", Killer, "Killer", null, "ak47", false, Hitgroup: 6));
        stats.OnDeath(new Kill(Victim, "Victim", Killer, "Killer", null, "hegrenade", false, Hitgroup: 0));
        stats.OnDeath(new Kill(Victim, "Victim", Killer, "Killer", null, "ak47", false, Hitgroup: 10));

        Assert.Equal("head", api.Events[0].Data.GetProperty("hitgroup").GetString());
        Assert.Equal("left_leg", api.Events[1].Data.GetProperty("hitgroup").GetString());
        Assert.False(api.Events[2].Data.TryGetProperty("hitgroup", out _));
        Assert.False(api.Events[3].Data.TryGetProperty("hitgroup", out _));
    }

    [Fact]
    public void A_suicide_a_bot_and_the_world_have_no_attacker_and_warmup_counts_for_nothing()
    {
        var api = new FakeApi();
        var stats = new StatsExtension(api);

        stats.OnDeath(new Kill(Victim, "Victim", Victim, "Victim", null, "hegrenade", false));
        stats.OnDeath(new Kill(Victim, "Victim", null, null, null, "", false));
        Assert.All(api.Events, e => Assert.False(e.Data.TryGetProperty("attacker", out _) || e.Data.TryGetProperty("assister", out _)));
        Assert.Equal("", api.Events[1].Data.GetProperty("weapon").GetString());

        api.Match = api.Match! with { Warmup = true };
        stats.OnDeath(new Kill(Victim, "Victim", Killer, "Killer", null, "ak47", true));
        stats.OnRoundEnd(3, 8);
        api.Match = null;
        stats.OnDeath(new Kill(Victim, "Victim", Killer, "Killer", null, "ak47", true));
        Assert.Equal(2, api.Events.Count);
    }

    [Fact]
    public void Round_end_names_the_winner_by_team_key_with_the_score_and_the_round_that_ended()
    {
        var api = new FakeApi();
        var stats = new StatsExtension(api);
        stats.OnRoundStart();   // round 14 begins at 8:5
        // By the time the adapter calls us the bridge already shows the next round and the new score.
        api.Match = new MatchInfo("c1f0c1f0c1f0c1f0", "de_mirage", 15, [new("ct", "Counter-Terrorists", 9), new("t", "Terrorists", 5)]);

        stats.OnRoundEnd(3, 7);
        stats.OnRoundEnd(2, 99);
        stats.OnRoundEnd(1, 10);
        stats.OnRoundEnd(0, 16);   // "game commencing" is not a round

        Assert.Equal(3, api.Events.Count);
        Assert.Equal("""{"winner":"ct","reason":"bomb_defused","scores":{"ct":9,"t":5},"match_id":"c1f0c1f0c1f0c1f0","round":14,"map":"de_mirage"}""",
            api.Events[0].Data.GetRawText());
        Assert.Equal(("t", "99"), (api.Events[1].Data.GetProperty("winner").GetString(), api.Events[1].Data.GetProperty("reason").GetString()));
        Assert.Equal("", api.Events[2].Data.GetProperty("winner").GetString());
        Assert.All(api.Events, e => Assert.Null(e.SteamId));
    }

    [Fact]
    public void Match_start_and_end_carry_the_match_id_of_the_sync()
    {
        var api = new FakeApi();
        var stats = new StatsExtension(api);

        stats.OnMatchStart();
        stats.OnMatchEnd();
        api.Match = api.Match! with { Teams = [new("ct", "Counter-Terrorists", 12), new("t", "Terrorists", 12)] };
        stats.OnMatchEnd();

        Assert.Equal(["match.start", "match.end", "match.end"], api.Events.Select(e => e.Type));
        Assert.Equal("""{"match_id":"c1f0c1f0c1f0c1f0","map":"de_mirage","teams":[{"key":"ct","name":"Counter-Terrorists","score":8},{"key":"t","name":"Terrorists","score":5}]}""",
            api.Events[0].Data.GetRawText());
        Assert.Equal("""{"match_id":"c1f0c1f0c1f0c1f0","scores":{"ct":8,"t":5},"winner":"ct"}""", api.Events[1].Data.GetRawText());
        Assert.False(api.Events[2].Data.TryGetProperty("winner", out _));   // a draw has no winner
    }

    [Fact]
    public void Tags_say_how_the_kill_was_made_and_first_blood_goes_to_the_first_enemy_kill_of_the_round()
    {
        var api = new FakeApi();
        api.Online.AddRange([FakeApi.Player(Victim, team: "t"), FakeApi.Player(Killer, team: "ct"), FakeApi.Player(Helper, team: "t")]);
        var stats = new StatsExtension(api);
        stats.OnRoundStart();

        stats.OnDeath(new Kill(Victim, "Victim", Helper, "Helper", null, "ak47", false));   // a teamkill draws no blood
        stats.OnDeath(new Kill(Victim, "Victim", Killer, "Killer", null, "awp", true)
        {
            NoScope = true, ThruSmoke = true, Wallbang = true, Blind = true, Domination = true, Revenge = true,
        });
        stats.OnDeath(new Kill(Victim, "Victim", Killer, "Killer", null, "ak47", false));
        stats.OnDeath(new Kill(Victim, "Victim", null, null, null, "world", false));
        stats.OnRoundStart();
        stats.OnDeath(new Kill(Victim, "Victim", Killer, "Killer", null, "ak47", false));

        Assert.False(api.Events[0].Data.TryGetProperty("tags", out _));
        Assert.Equal("""{"weapon":"awp","headshot":true,"attacker":{"type":"steam","value":"76561198000000002"},"attacker_name":"Killer","tags":["first_blood","no_scope","thru_smoke","wallbang","blind","domination","revenge"],"match_id":"c1f0c1f0c1f0c1f0","round":14}""",
            api.Events[1].Data.GetRawText());
        Assert.False(api.Events[2].Data.TryGetProperty("tags", out _));
        Assert.False(api.Events[3].Data.TryGetProperty("tags", out _));
        Assert.Equal("""["first_blood"]""", api.Events[4].Data.GetProperty("tags").GetRawText());
    }

    [Fact]
    public void Player_stats_carry_what_each_player_did_since_the_last_one_and_only_for_who_did_something()
    {
        var api = new FakeApi();
        api.Online.AddRange([FakeApi.Player(Victim, team: "t"), FakeApi.Player(Killer, team: "ct"), FakeApi.Player(Helper, team: "t")]);
        var stats = new StatsExtension(api);
        stats.OnRoundStart();

        stats.OnShot(Killer, "weapon_ak47");
        stats.OnShot(Killer, "weapon_ak47");
        stats.OnShot(Killer, "weapon_knife_t");
        stats.OnShot(Killer, "weapon_hegrenade");
        stats.OnHurt(Killer, Victim, "ak47", 27, 73);
        stats.OnHurt(Killer, Victim, "hegrenade", 40, 33);
        stats.OnHurt(Helper, Victim, "ak47", 30, 3);          // a teammate's damage is not credited
        stats.OnHurt(null, Victim, "world", 1, 2);            // nor the world's
        stats.OnHurt(Killer, Victim, "ak47", 111, 0);         // the killing blow counts up to the 2 left
        stats.Count(Killer, "mvp");
        stats.OnDeath(new Kill(Helper, "Helper", Helper, "Helper", null, "hegrenade", false));
        stats.OnDeath(new Kill(Victim, "Victim", Helper, "Helper", null, "ak47", false));
        stats.OnRoundEnd(3, 8);

        var sent = api.Events.Where(e => e.Type == "player.stats").ToList();
        Assert.Equal([Killer, Helper], sent.Select(e => e.SteamId!.Value));
        Assert.Equal("""{"counters":{"shots":2,"hits":2,"damage":69,"mvp":1},"match_id":"c1f0c1f0c1f0c1f0","round":14}""", sent[0].Data.GetRawText());
        Assert.Equal("""{"counters":{"suicides":1,"teamkills":1},"match_id":"c1f0c1f0c1f0c1f0","round":14}""", sent[1].Data.GetRawText());
        Assert.Equal("round.end", api.Events[^3].Type);   // the round first, then what was done in it

        stats.Flush();
        stats.OnRoundEnd(2, 9);
        Assert.Equal(2, api.Events.Count(e => e.Type == "player.stats"));   // nothing moved, nothing sent
    }

    [Fact]
    public void Player_stats_go_when_the_player_leaves_and_before_the_map_changes_and_never_for_warmup()
    {
        var api = new FakeApi();
        var stats = new StatsExtension(api);
        stats.OnRoundStart();

        stats.OnShot(Killer, "weapon_deagle");
        stats.Count(Helper, "bombs_planted");
        stats.Flush(Killer);
        stats.Flush(Killer);
        stats.Flush();

        Assert.Equal([(Killer, """{"shots":1}"""), (Helper, """{"bombs_planted":1}""")],
            api.Events.Select(e => (e.SteamId!.Value, e.Data.GetProperty("counters").GetRawText())));

        api.Match = api.Match! with { Warmup = true };
        stats.OnShot(Killer, "weapon_deagle");
        stats.Count(Killer, "mvp");
        api.Match = api.Match with { Warmup = false };
        stats.Flush();
        Assert.Equal(2, api.Events.Count);
    }

    [Fact]
    public void A_flush_at_map_end_sends_with_the_match_seen_last_and_reads_nothing_from_the_game()
    {
        var api = new FakeApi();
        var stats = new StatsExtension(api);
        stats.OnRoundStart();
        stats.OnShot(Killer, "weapon_deagle");

        api.Match = null;   // the map is unloading: reading the game's entities now would crash the server
        stats.Flush();

        var sent = Assert.Single(api.Events);
        Assert.Equal("""{"counters":{"shots":1},"match_id":"c1f0c1f0c1f0c1f0","round":14}""", sent.Data.GetRawText());
    }
}
