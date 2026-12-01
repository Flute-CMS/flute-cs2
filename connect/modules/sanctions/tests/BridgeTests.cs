using System.Text.Json;
using FluteConnect.Core;
using FluteConnect.Core.Config;
using FluteConnect.Core.Host;
using FluteConnect.Core.Tests;
using FluteConnect.Extensions;
using FluteSanctions;

namespace FluteExtensions.Tests;

/// The extension on the real bridge (the core of FluteCS2Connect from bridge/) against a fake site: the site
/// sends every sanction action of PROTOCOL.md §5, the server reports a ban issued in the game. No game, no network.
public class BridgeTests
{
    private const ulong Neo = 76561198000000001;
    private const ulong Smith = 76561198000000002;

    [Fact]
    public async Task Every_sanction_action_is_taken_and_a_ban_issued_in_the_game_reaches_the_site()
    {
        var host = new FakeHost();
        host.Players.AddRange([
            new OnlinePlayer(Neo, 0, 5, "Neo", 25, 3, [], Kills: 3, Deaths: 1, Headshots: 2),
            new OnlinePlayer(Smith, 1, 6, "Smith", 40, 2, [], Kills: 21, Deaths: 4, Headshots: 15),
        ]);
        var configDir = Path.Combine(host.DataDirectory, "cfg");
        ConfigStore.Save(configDir, new ConnectConfig { Url = "https://site.test", Token = "flute_srv_x" });
        var site = new FakeSite(Neo,
            ("ban.apply", """{"reason":"cheat","duration":3600,"admin":"Morpheus","ref":"41"}"""),
            ("ban.lift", """{"admin":"Morpheus","ref":"41"}"""),
            ("comms.gag", """{"reason":"spam","duration":0,"admin":"Morpheus","ref":"42"}"""),
            ("comms.mute", """{"reason":"spam","duration":0,"admin":"Morpheus","ref":"42"}"""),
            ("comms.unblock", """{"type":"all","admin":"Morpheus","ref":"42"}"""));
        await using var flute = new FluteConnector(host, configDir, "9.9.9", site);

        var server = new FakeServer();
        var sanctions = new SanctionsExtension(flute.Extensions, server, new SanctionsConfig(), BuiltInIntegrations.CounterStrikeSharp(), null);
        sanctions.Attach();
        sanctions.Report(new SanctionReport(Smith, "ban", Lifted: false, "simpleadmin") { Reason = "wh", Seconds = 600, AdminSteamId = Neo, AdminName = "Neo" });

        flute.Start();
        await site.Wait();

        var sync = site.Syncs[0];
        var offered = sync.GetProperty("platform").GetProperty("capabilities").GetProperty("actions").EnumerateArray().Select(a => a.GetString()).ToList();
        Assert.All(new[] { "ban.apply", "ban.lift", "comms.gag", "comms.mute", "comms.unblock" }, action => Assert.Contains(action, offered));

        var acks = site.AcksById();
        Assert.Equal(5, acks.Count);
        Assert.All(acks, ack =>
        {
            Assert.True(ack.Value.GetProperty("status").GetString() == "done", ack.Value.GetRawText());
            Assert.Equal($"t{ack.Key}", ack.Value.GetProperty("claim_token").GetString());
        });
        // No admin plugin on this server: the extension keeps the ban and the blocks itself.
        Assert.Equal([(Neo, true), (Neo, false)], server.Mutes);
        Assert.Single(server.Kicks);
        Assert.Empty(server.Executed);

        var issued = Assert.Single(sync.GetProperty("events").EnumerateArray(), e => e.GetProperty("type").GetString() == "ban.issued");
        Assert.False(string.IsNullOrEmpty(issued.GetProperty("id").GetString()));
        Assert.Equal("Neo", issued.GetProperty("data").GetProperty("admin_name").GetString());
    }
}
