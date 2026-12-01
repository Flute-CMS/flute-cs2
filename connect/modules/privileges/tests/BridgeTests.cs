using System.Text.Json;
using FluteConnect.Core;
using FluteConnect.Core.Config;
using FluteConnect.Core.Host;
using FluteConnect.Core.Tests;
using FluteConnect.Extensions;
using FlutePrivileges;

namespace FluteExtensions.Tests;

/// The extension on the real bridge (the core of FluteCS2Connect from bridge/) against a fake site: the site
/// sends every group and economy action of PROTOCOL.md §5 and reads the group lists of the sync. No game, no network.
public class BridgeTests
{
    private const ulong Neo = 76561198000000001;
    private const ulong Smith = 76561198000000002;

    private sealed class Server : IPrivilegesHost
    {
        public List<string> Executed { get; } = [];
        public List<string> Calls { get; } = [];
        public void ExecuteServerCommand(string command) => Executed.Add(command);
        public bool IsPluginPresent(string name) => name == "Shop";
        public void AddGroup(ulong steamId, string group) => Calls.Add("+" + group);
        public void RemoveGroup(ulong steamId, string group) => Calls.Add("-" + group);
        public IEnumerable<string> DiscoverGroups() => ["#css/vip", "#css/old"];
        public IEnumerable<string> GroupPermissions(string group) => [];
        public void Log(string message) { }
    }

    [Fact]
    public async Task Every_group_and_economy_action_is_taken_and_the_sync_carries_the_group_lists()
    {
        var host = new FakeHost();
        host.Players.AddRange([
            new OnlinePlayer(Neo, 0, 5, "Neo", 25, 3, [], Kills: 3, Deaths: 1, Headshots: 2),
            new OnlinePlayer(Smith, 1, 6, "Smith", 40, 2, [], Kills: 21, Deaths: 4, Headshots: 15),
        ]);
        var configDir = Path.Combine(host.DataDirectory, "cfg");
        ConfigStore.Save(configDir, new ConnectConfig { Url = "https://site.test", Token = "flute_srv_x" });
        var site = new FakeSite(Neo,
            ("group.add", """{"group":"#css/vip","expires_at":"2030-09-24T12:00:00+00:00"}"""),
            ("group.remove", """{"group":"#css/old"}"""),
            ("economy.deposit", """{"amount":100,"currency":"credits"}"""),
            ("economy.withdraw", """{"amount":100,"currency":"credits"}"""),
            ("admin.reload", "{}"),
            ("vip.reload", "{}"));
        await using var flute = new FluteConnector(host, configDir, "9.9.9", site);

        var server = new Server();
        new PrivilegesExtension(flute.Extensions, server, new PrivilegesConfig(), BuiltInIntegrations.CounterStrikeSharp(), null).Attach();

        flute.Start();
        await site.Wait(syncs: 2);

        var capabilities = site.Syncs[0].GetProperty("platform").GetProperty("capabilities");
        var offered = capabilities.GetProperty("actions").EnumerateArray().Select(a => a.GetString()).ToList();
        Assert.All(new[] { "group.add", "group.remove", "economy.deposit", "economy.withdraw", "admin.reload", "vip.reload" }, action => Assert.Contains(action, offered));
        Assert.Equal(["#css/vip", "#css/old"], capabilities.GetProperty("groups").EnumerateArray().Select(g => g.GetString()));

        var acks = site.AcksById();
        Assert.Equal(6, acks.Count);
        Assert.All(acks, ack =>
        {
            Assert.True(ack.Value.GetProperty("status").GetString() == "done", ack.Value.GetRawText());
            Assert.Equal($"t{ack.Key}", ack.Value.GetProperty("claim_token").GetString());
        });
        Assert.Equal(["css_add_credits #76561198000000001 100", "css_take_credits #76561198000000001 100"], server.Executed);
        Assert.Equal(["+#css/vip", "-#css/old"], server.Calls);

        // After the grant, the next sync reports the player's groups: the list the site compares with.
        Assert.Equal(["#css/vip"], site.Syncs[1].GetProperty("players")[0].GetProperty("groups").EnumerateArray().Select(g => g.GetString()));
    }
}
