using System.Text.Json;
using FluteConnect.Core;
using FluteConnect.Core.Config;
using FluteConnect.Core.Host;
using FluteConnect.Core.Tests;
using FluteConnect.Extensions;
using FluteStats;

namespace FluteExtensions.Tests;

/// The extension on the real bridge (the core of FluteCS2Connect from bridge/) against a fake site: a match
/// played on the server arrives in the sync as the canonical events, each with the id the bridge gave it. No game, no network.
public class BridgeTests
{
    private const ulong Neo = 76561198000000001;
    private const ulong Smith = 76561198000000002;

    [Fact]
    public async Task A_match_reaches_the_site_as_canonical_events_of_the_current_match()
    {
        var host = new FakeHost();
        host.Players.AddRange([
            new OnlinePlayer(Neo, 0, 5, "Neo", 25, 3, [], Kills: 3, Deaths: 1, Headshots: 2),
            new OnlinePlayer(Smith, 1, 6, "Smith", 40, 2, [], Kills: 21, Deaths: 4, Headshots: 15),
        ]);
        var configDir = Path.Combine(host.DataDirectory, "cfg");
        ConfigStore.Save(configDir, new ConnectConfig { Url = "https://site.test", Token = "flute_srv_x" });
        var site = new FakeSite(Neo);
        await using var flute = new FluteConnector(host, configDir, "9.9.9", site);

        var stats = new StatsExtension(flute.Extensions);
        flute.OnMapStart("de_test");
        stats.OnMatchStart();
        stats.OnRoundStart();
        stats.OnDeath(new Kill(Neo, "Neo", Smith, "Smith", null, "ak47", Headshot: true));
        stats.Count(Smith, "mvp");
        stats.OnRoundEnd(2, 9);
        stats.OnRoundStart();
        stats.Count(Smith, "mvp");
        stats.OnRoundEnd(3, 8);
        stats.OnMatchEnd();

        flute.Start();
        await site.Wait();

        var sync = site.Syncs[0];
        var events = sync.GetProperty("events").EnumerateArray().Where(e => e.GetProperty("type").GetString() != "map.start").ToList();
        Assert.Equal(["match.start", "player.death", "round.end", "player.stats", "round.end", "player.stats", "match.end"], events.Select(e => e.GetProperty("type").GetString()));
        Assert.Equal(events.Count, events.Select(e => e.GetProperty("id").GetString()).Distinct().Count());
        var matchId = sync.GetProperty("match").GetProperty("id").GetString();
        Assert.All(events, e => Assert.Equal(matchId, e.GetProperty("data").GetProperty("match_id").GetString()));
        Assert.Equal("ak47", events[1].GetProperty("data").GetProperty("weapon").GetString());
        Assert.Equal("t", events[2].GetProperty("data").GetProperty("winner").GetString());
        Assert.Equal("""{"type":"steam","value":"76561198000000002"}""", events[3].GetProperty("identity").GetRawText());
        Assert.Equal("""{"mvp":1}""", events[3].GetProperty("data").GetProperty("counters").GetRawText());    }
}
