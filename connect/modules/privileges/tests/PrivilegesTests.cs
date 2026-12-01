using FluteConnect.Api;
using FluteConnect.Extensions;
using FlutePrivileges;

namespace FluteExtensions.Tests;

public class PrivilegesTests
{
    private const ulong Neo = 76561198000000001;

    private sealed class Server : IPrivilegesHost
    {
        public List<string> Executed { get; } = [];
        public HashSet<string> Installed { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<(ulong SteamId, string Group, bool Add)> Native { get; } = [];
        public List<string> Discovered { get; } = [];
        public void ExecuteServerCommand(string command) => Executed.Add(command);
        public bool IsPluginPresent(string name) => Installed.Contains(name);
        public void AddGroup(ulong steamId, string group) => Native.Add((steamId, group, true));
        public void RemoveGroup(ulong steamId, string group) => Native.Add((steamId, group, false));
        public IEnumerable<string> DiscoverGroups() => Discovered;
        public Dictionary<string, string[]> Flags { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Logged { get; } = [];
        public IEnumerable<string> GroupPermissions(string group) => Flags.GetValueOrDefault(group) ?? [];
        public void Log(string message) => Logged.Add(message);
    }

    private static (PrivilegesExtension Ext, FakeApi Api, Server Server) Make(PrivilegesConfig? config = null, params string[] plugins)
    {
        var (api, server) = (new FakeApi(), new Server());
        foreach (var p in plugins) server.Installed.Add(p);
        var ext = new PrivilegesExtension(api, server, config ?? new PrivilegesConfig(), BuiltInIntegrations.CounterStrikeSharp(), null);
        ext.Attach();
        return (ext, api, server);
    }

    [Fact]
    public void Groups_route_by_prefix_reload_the_plugin_and_a_missing_plugin_is_an_honest_failure()
    {
        var (ext, api, server) = Make(null, "VIPCore");

        Assert.Equal(ActionResult.Done, api.Run("group.add", Neo, new { group = "vip:gold", expires_at = DateTimeOffset.UtcNow.AddSeconds(100).ToString("O") }));
        Assert.Matches(@"^css_vip_adduser 76561198000000001 gold (99|100)$", server.Executed[0]);
        Assert.Equal("css_vip_reload", server.Executed[1]);

        // No admin plugin on this server: the site is told the action cannot be delivered here.
        Assert.Equal(ActionResult.Unsupported, api.Run("group.add", Neo, new { group = "admin:moder" }));

        Assert.Equal(ActionResult.Done, api.Run("group.add", Neo, new { group = "#css/donor" }, FakeApi.Player(Neo)));
        Assert.Equal([(Neo, "#css/donor", true)], server.Native);
        ext.OnPlayerJoined(Neo);
        Assert.Equal(2, server.Native.Count);   // framework groups are re-applied on every join, VIP ones are the VIP plugin's

        Assert.Equal(ActionResult.InvalidArgs, api.Run("group.add", Neo, new { group = "vip:" }));
        Assert.Equal(ActionResult.InvalidArgs, api.Run("group.add", Neo, new { group = "x", expires_at = "soon" }));
        Assert.Equal(ActionResult.InvalidArgs, api.Run("group.add", null, new { group = "x" }));
    }

    [Fact]
    public void Root_and_rcon_are_not_granted_by_default_and_a_vip_group_is()
    {
        var config = new PrivilegesConfig();
        var (ext, api, server) = Make(config, "VIPCore", "CS2-SimpleAdmin");
        server.Flags["#css/owner"] = ["@css/generic", "@CSS/ROOT"];

        foreach (var group in new[] { "@css/root", "@css/rcon", "admin:@css/root", "#css/owner", "@css/*", "vip:*" })
            Assert.Equal(ActionResult.InvalidArgs, api.Run("group.add", Neo, new { group }, FakeApi.Player(Neo)));
        Assert.Empty(server.Native);
        Assert.Empty(server.Executed);
        Assert.Contains(server.Logged, l => l.Contains("allow_privileged_groups", StringComparison.Ordinal));

        Assert.Equal(ActionResult.Done, api.Run("group.add", Neo, new { group = "vip:gold" }));
        Assert.Equal(ActionResult.Done, api.Run("group.add", Neo, new { group = "#css/vip" }, FakeApi.Player(Neo)));
        Assert.Equal(ActionResult.InvalidArgs, api.Run("group.add", Neo, new { group = "vip:gold 0; quit" }));

        // A grant kept from before the switch is not applied again on join; taking it away always works.
        config.AllowPrivilegedGroups = true;
        Assert.Equal(ActionResult.Done, api.Run("group.add", Neo, new { group = "@css/root" }, FakeApi.Player(Neo)));
        config.AllowPrivilegedGroups = false;
        server.Native.Clear();
        ext.OnPlayerJoined(Neo);
        Assert.Equal([(Neo, "#css/vip", true)], server.Native);
        Assert.Equal(ActionResult.Done, api.Run("group.remove", Neo, new { group = "@css/root" }, FakeApi.Player(Neo)));
    }

    /// PROTOCOL.md §3: capabilities.groups and players[].groups, spelled as group.add takes them.
    [Fact]
    public void Reports_what_can_be_granted_here_and_what_each_player_was_granted()
    {
        var (_, api, server) = Make(new PrivilegesConfig { Groups = ["vip:gold", "vip:premium"] }, "VIPCore");
        server.Discovered.AddRange(["#css/admin", "VIP:Gold"]);
        Assert.Equal(["vip:gold", "vip:premium", "#css/admin"], api.ServerGroups!());
        Assert.Empty(api.PlayerGroups!(Neo));

        api.Run("group.add", Neo, new { group = "vip:gold" });
        api.Run("group.add", Neo, new { group = "#css/donor", expires_at = DateTimeOffset.UtcNow.AddSeconds(-5).ToString("O") });
        Assert.Equal(["vip:gold"], api.PlayerGroups!(Neo));

        api.Run("group.remove", Neo, new { group = "vip:gold" });
        Assert.Empty(api.PlayerGroups!(Neo));
        Assert.Equal("css_vip_deleteuser 76561198000000001", server.Executed[^2]);
    }

    [Fact]
    public void Economy_is_offered_only_with_a_shop_and_takes_whole_amounts()
    {
        var (_, bare, _) = Make();
        Assert.DoesNotContain("economy.deposit", bare.Actions.Keys);
        Assert.Contains("group.add", bare.Actions.Keys);

        var (_, api, server) = Make(null, "Shop", "LevelsRanks");
        Assert.Equal(ActionResult.Done, api.Run("economy.deposit", Neo, new { amount = 100 }));
        Assert.Equal(ActionResult.Done, api.Run("economy.withdraw", Neo, new { amount = "5", currency = "exp" }));
        Assert.Equal(ActionResult.InvalidArgs, api.Run("economy.deposit", Neo, new { amount = 1.5 }));
        Assert.Equal(ActionResult.Unsupported, api.Run("economy.deposit", Neo, new { amount = 1, currency = "gems" }));
        Assert.Equal(["css_add_credits #76561198000000001 100", "css_lvl_giveexp 76561198000000001 -5"], server.Executed);
    }

    [Fact]
    public void Another_extension_holding_admin_reload_does_not_break_the_rest()
    {
        var (api, server) = (new FakeApi(), new Server());
        api.Taken.Add("admin.reload");
        new PrivilegesExtension(api, server, new PrivilegesConfig(), BuiltInIntegrations.CounterStrikeSharp(), null).Attach();
        Assert.Equal(["group.add", "group.remove", "vip.reload"], api.Actions.Keys.Order());
    }

    [Fact]
    public void Reads_group_names_from_a_json_file_and_shrugs_at_anything_else()
    {
        var path = Path.Combine(Path.GetTempPath(), $"flute-groups-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, """{ "Delay": 2, /* table */ "Groups": { "VIP1": {}, "Gold": {}, }, }""");
            Assert.Equal(["VIP1", "Gold"], PrivilegesExtension.JsonKeys(path, "Groups"));
            Assert.Equal(["Delay", "Groups"], PrivilegesExtension.JsonKeys(path));
            Assert.Empty(PrivilegesExtension.JsonKeys(path, "Delay"));
            File.WriteAllText(path, "not json");
            Assert.Empty(PrivilegesExtension.JsonKeys(path));
            Assert.Empty(PrivilegesExtension.JsonKeys(path + ".missing"));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
