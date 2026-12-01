using FluteConnect.Api;
using FluteConnect.Core.Config;
using FluteConnect.Core.Host;
using FluteExtensions.Tests;

namespace FluteConnect.Core.Tests;

/// A fake site against the bridge as it runs on a server, with one stand-in for the extension plugins: it takes
/// every action the bridge does not take itself and sends the events the extensions send, through the same local
/// API. The site sends every action of PROTOCOL.md §5 that a CS2 server can take. No game and no network.
/// Each real extension has the same test with its own logic, in its repository (tests/BridgeTests.cs).
public class EndToEndTests
{
    private const ulong Neo = 76561198000000001;
    private const ulong Smith = 76561198000000002;

    /// §5, minus what belongs to another game.
    private static readonly string[] Vocabulary =
    [
        "player.kick", "message.player", "message.broadcast", "message.title", "notify.player",
        "group.add", "group.remove", "economy.deposit", "economy.withdraw",
        "ban.apply", "ban.lift", "comms.gag", "comms.mute", "comms.unblock",
        "admin.reload", "vip.reload", "menu.refresh", "whitelist.enforce",
    ];

    /// Args as the table of §5 lists them.
    private static string Args(string action) => action switch
    {
        "player.kick" => """{"reason":"afk"}""",
        "message.player" or "message.broadcast" => """{"text":"hello"}""",
        "message.title" => """{"title":"VIP","subtitle":"thanks","stay":3}""",
        "notify.player" => """{"title":"VIP","text":"Thanks for the purchase!"}""",
        "group.add" => """{"group":"#css/vip","expires_at":"2030-09-24T12:00:00+00:00"}""",
        "group.remove" => """{"group":"#css/old"}""",
        "economy.deposit" or "economy.withdraw" => """{"amount":100,"currency":"credits"}""",
        "ban.apply" => """{"reason":"cheat","duration":3600,"admin":"Morpheus","ref":"41"}""",
        "ban.lift" => """{"admin":"Morpheus","ref":"41"}""",
        "comms.gag" or "comms.mute" => """{"reason":"spam","duration":0,"admin":"Morpheus","ref":"42"}""",
        "comms.unblock" => """{"type":"all","admin":"Morpheus","ref":"42"}""",
        "rust.item.give" => """{"item":"rifle.ak"}""",
        _ => "{}",
    };

    /// §5 without what the bridge takes itself: what FluteCS2Sanctions and FluteCS2Privileges register.
    private static readonly string[] Extension =
    [
        "group.add", "group.remove", "economy.deposit", "economy.withdraw",
        "ban.apply", "ban.lift", "comms.gag", "comms.mute", "comms.unblock",
        "admin.reload", "vip.reload",
    ];

    [Fact]
    public async Task Every_action_of_the_protocol_is_taken_and_every_event_the_modules_read_is_sent()
    {
        var host = new FakeHost();
        host.Players.AddRange([
            new OnlinePlayer(Neo, 0, 5, "Neo", 25, 3, [], Kills: 3, Deaths: 1, Headshots: 2),
            new OnlinePlayer(Smith, 1, 6, "Smith", 40, 2, [], Kills: 21, Deaths: 4, Headshots: 15),
        ]);
        var configDir = Path.Combine(host.DataDirectory, "cfg");
        ConfigStore.Save(configDir, new ConnectConfig { Url = "https://site.test", Token = "flute_srv_x" });
        var site = new FakeSite(Neo, [.. Vocabulary.Append("rust.item.give").Select(action => (action, Args(action)))]);
        await using var flute = new FluteConnector(host, configDir, "9.9.9", site);

        // What an extension plugin does when it finds the bridge.
        var api = flute.Extensions;
        var taken = new List<ActionCall>();
        foreach (var action in Extension)
        {
            Assert.True(api.RegisterAction("FakeExtension", action, call =>
            {
                lock (taken) taken.Add(call);
                return ActionResult.Done;
            }));
        }

        Assert.False(api.RegisterAction("Another", "ban.apply", _ => ActionResult.Done));
        var granted = new List<string>();
        api.SetGroups("FakeExtension", () => ["#css/vip", "#css/old"], steamId => steamId == Neo ? granted : []);
        void Send(string type, ulong steamId, string name, Dictionary<string, object?> data)
            => api.SendEvent(type, steamId, name, new Dictionary<string, object?>(data) { ["match_id"] = api.Match!.Id });

        // A minute on the server.
        flute.OnMapStart("de_test");
        flute.OnPlayerJoined(host.Players[0]);
        Send("match.start", Neo, "Neo", []);
        Send("player.death", Smith, "Smith", new() { ["weapon"] = "ak47" });
        Send("round.end", Neo, "Neo", new() { ["winner"] = "t" });
        Send("chat.report", Neo, "Neo", new() { ["reason"] = "cheat" });
        api.SendEvent("ban.issued", Smith, "Smith", new Dictionary<string, object?> { ["admin_name"] = "Neo" });
        Send("match.end", Neo, "Neo", []);
        flute.OnPlayerLeft(Neo, "Neo", "2");
        granted.Add("#css/vip");

        flute.Start();
        await site.Wait(syncs: 2);

        // --- what the site was told the server can do: the vocabulary and nothing it cannot deliver; raw is off by default.
        var sync = site.Syncs[0];
        var capabilities = sync.GetProperty("platform").GetProperty("capabilities");
        Assert.Equal(Vocabulary.Order(), capabilities.GetProperty("actions").EnumerateArray().Select(a => a.GetString()).Order());
        Assert.Equal(["#css/vip", "#css/old"], capabilities.GetProperty("groups").EnumerateArray().Select(g => g.GetString()));

        // --- every action came back with an answer; only the foreign one is refused, and terminally.
        var acks = site.AcksById();
        Assert.Equal(Vocabulary.Length + 1, acks.Count);
        for (var i = 0; i < Vocabulary.Length; i++)
        {
            Assert.True(acks[i + 1].GetProperty("status").GetString() == "done", $"{Vocabulary[i]} → {acks[i + 1].GetRawText()}");
            Assert.Equal($"t{i + 1}", acks[i + 1].GetProperty("claim_token").GetString());
        }

        Assert.Equal(("failed", "unsupported_action"), (acks[Vocabulary.Length + 1].GetProperty("status").GetString(), acks[Vocabulary.Length + 1].GetProperty("reason").GetString()));
        // The stand-in got each of its actions once, with the player and the args the site sent.
        Assert.Equal(Extension.Order(), taken.Select(call => call.Name).Order());
        Assert.All(taken, call => Assert.Equal(Neo, call.SteamId));
        Assert.Equal("41", taken.Single(call => call.Name == "ban.apply").Arg("ref"));
        Assert.Single(host.Kicks);

        // --- the events of one sync: ids on all of them, canonical types, in the order they happened.
        var events = sync.GetProperty("events").EnumerateArray().ToList();
        Assert.Equal(["map.start", "player.join", "match.start", "player.death", "round.end", "chat.report", "ban.issued", "match.end", "player.quit"],
            events.Select(e => e.GetProperty("type").GetString()));
        Assert.Equal(events.Count, events.Select(e => e.GetProperty("id").GetString()).Distinct().Count());
        var matchId = sync.GetProperty("match").GetProperty("id").GetString();
        Assert.All(new[] { 0, 2, 3, 4, 5, 7 }, i => Assert.Equal(matchId, events[i].GetProperty("data").GetProperty("match_id").GetString()));
        Assert.Equal("t", events[4].GetProperty("data").GetProperty("winner").GetString());
        Assert.Equal("cheat", events[5].GetProperty("data").GetProperty("reason").GetString());
        Assert.Equal("Neo", events[6].GetProperty("data").GetProperty("admin_name").GetString());

        // --- the next sync reports the player's groups as the extension lists them: what the site compares with.
        Assert.Equal(["#css/vip"], site.Syncs[1].GetProperty("players")[0].GetProperty("groups").EnumerateArray().Select(g => g.GetString()));
    }
}
