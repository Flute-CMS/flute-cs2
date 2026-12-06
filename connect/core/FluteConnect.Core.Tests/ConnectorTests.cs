using System.Net;
using System.Text;
using System.Text.Json;
using FluteConnect.Core.Config;
using FluteConnect.Core.Host;
using FluteConnect.Core.Http;

namespace FluteConnect.Core.Tests;

/// A fake site in an HttpMessageHandler: the full loop — sync, execute on the "game thread", ack.
public class ConnectorTests
{
    private sealed class FakeSite : HttpMessageHandler
    {
        private int _syncs;
        public List<(string Path, string Body, HttpRequestMessage Request)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            lock (Requests) Requests.Add((request.RequestUri!.AbsolutePath, body, request));

            var data = request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/link/sync" when Interlocked.Increment(ref _syncs) == 1 => """
                    {"server_id":7,"next_sync":3,"menu_version":"v1","data":{"stats":{"revision":2},"other":1},"commands":[
                      {"id":41,"claim_token":"t41","kind":"raw","command":"say hello","require_online":false,"delay":0},
                      {"id":42,"claim_token":"t42","kind":"action","action":"teleport","args":{}}]}
                    """,
                "/api/v1/link/sync" => """{"server_id":7,"next_sync":3,"commands":[]}""",
                _ => """{"results":[]}""",
            };
            return SiteAnswer.Signed(request, HttpStatusCode.OK, $$"""{"data":{{data}},"meta":{},"errors":[]}""");
        }

        public List<JsonElement> Acks()
        {
            lock (Requests)
                return Requests.Where(r => r.Path == "/api/v1/link/commands/ack")
                    .SelectMany(r => JsonDocument.Parse(r.Body).RootElement.GetProperty("acks").EnumerateArray())
                    .ToList();
        }
    }

    [Fact]
    public async Task Setup_takes_the_site_without_a_scheme()
    {
        var host = new FakeHost();
        var configDir = Path.Combine(host.DataDirectory, "cfg");
        await using var flute = new FluteConnector(host, configDir, "9.9.9", new FakeSite());

        Assert.Contains("//", flute.Setup("https:", "flute_srv_x", _ => { }));
        Assert.StartsWith("Saved", flute.Setup("site.test/", "flute_srv_x", _ => { }));
        Assert.Equal("https://site.test", ConfigStore.Load(configDir, out _).Url);
    }

    [Fact]
    public async Task Syncs_executes_and_acks()
    {
        var host = new FakeHost();
        host.Players.Add(new OnlinePlayer(76561198000000001, 0, 5, "Neo", 25, 2, ["#vip"], Kills: 21, Deaths: 4, Assists: 3, Headshots: 15, Score: 47));
        var configDir = Path.Combine(host.DataDirectory, "cfg");
        ConfigStore.Save(configDir, new ConnectConfig { Url = "https://site.test", Token = "flute_srv_x", AllowRawCommands = true });
        var site = new FakeSite();
        await using var flute = new FluteConnector(host, configDir, "9.9.9", site);
        flute.Extensions.SetGroups("FluteCS2Privileges", () => ["vip:gold", "admin:moder"], _ => ["vip:gold"]);
        flute.Extensions.SetPlayerExtra("FluteCS2Stats", "flutecs2stats", _ => new Dictionary<string, object?> { ["rank"] = 7 });
        flute.Extensions.SetMetric("stats_revision", 3);
        JsonElement? pushed = null;
        flute.Extensions.OnSyncData("FluteCS2Stats", "stats", data => pushed = data);

        flute.Start();
        for (var i = 0; i < 100 && site.Acks().Count < 2; i++) await Task.Delay(50);

        Assert.Equal(["say hello"], host.Executed);
        var acks = site.Acks().ToDictionary(a => a.GetProperty("id").GetInt64());
        Assert.Equal("done", acks[41].GetProperty("status").GetString());
        Assert.Equal("t41", acks[41].GetProperty("claim_token").GetString());
        Assert.Equal("unsupported_action", acks[42].GetProperty("reason").GetString());
        Assert.Equal(7, flute.ServerId);

        var sync = JsonDocument.Parse(site.Requests.First(r => r.Path == "/api/v1/link/sync").Body).RootElement;
        Assert.True(sync.GetProperty("full").GetBoolean());
        Assert.Equal("FluteCS2Connect/9.9.9", sync.GetProperty("platform").GetProperty("plugin").GetString());
        var capabilities = sync.GetProperty("platform").GetProperty("capabilities");
        var actions = capabilities.GetProperty("actions").EnumerateArray().Select(c => c.GetString()).ToList();
        Assert.Contains("raw", actions);
        // Bans, groups and the rest belong to extension plugins: without them the site is not offered the action.
        Assert.DoesNotContain("ban.apply", actions);
        Assert.DoesNotContain("group.add", actions);
        Assert.Equal(["vip:gold", "admin:moder"], capabilities.GetProperty("groups").EnumerateArray().Select(g => g.GetString()));
        Assert.True(capabilities.GetProperty("link").GetBoolean());
        Assert.True(capabilities.GetProperty("menu").GetProperty("descriptions").GetBoolean());
        Assert.Equal(32, capabilities.GetProperty("menu").GetProperty("max_title_len").GetInt32());
        var player = sync.GetProperty("players")[0];
        Assert.Equal("76561198000000001", player.GetProperty("identity").GetProperty("value").GetString());
        Assert.Equal(5, player.GetProperty("extra").GetProperty("flutecs2").GetProperty("userid").GetInt32());
        Assert.Equal(7, player.GetProperty("extra").GetProperty("flutecs2stats").GetProperty("rank").GetInt32());
        Assert.Equal(["#vip", "vip:gold"], player.GetProperty("groups").EnumerateArray().Select(g => g.GetString()));
        // PROTOCOL.md §3: players[].stats and match, team keys shared between them.
        var stats = player.GetProperty("stats");
        Assert.Equal((21, 4, 3, 15, 47, "t"), (stats.GetProperty("kills").GetInt32(), stats.GetProperty("deaths").GetInt32(), stats.GetProperty("assists").GetInt32(),
            stats.GetProperty("headshots").GetInt32(), stats.GetProperty("score").GetInt32(), stats.GetProperty("team").GetString()));
        Assert.False(stats.TryGetProperty("connected_seconds", out _));   // the plugin did not see this player join
        var match = sync.GetProperty("match");
        Assert.Equal(("de_test", 14, 16), (match.GetProperty("map").GetString(), match.GetProperty("round").GetInt32(), match.GetProperty("id").GetString()!.Length));
        Assert.Equal(["ct:8", "t:5"], match.GetProperty("teams").EnumerateArray().Select(t => $"{t.GetProperty("key").GetString()}:{t.GetProperty("score").GetInt32()}"));
        Assert.Matches(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ$", match.GetProperty("started_at").GetString()!);
        var metrics = sync.GetProperty("metrics");
        Assert.Equal(("de_test", "Test server", 3), (metrics.GetProperty("map").GetString(), metrics.GetProperty("hostname").GetString(), metrics.GetProperty("stats_revision").GetInt32()));
        Assert.All(metrics.EnumerateObject(), m => Assert.NotEqual(JsonValueKind.Array, m.Value.ValueKind));
        Assert.Equal(2, pushed?.GetProperty("revision").GetInt32());
        Assert.Equal(match.GetProperty("id").GetString(), flute.Extensions.Match!.Id);

        // Every request carried a signature over exactly the target that was sent.
        Assert.All(site.Requests, r => Assert.StartsWith("sha256=", r.Request.Headers.GetValues(RequestSigner.SignatureHeader).Single(), StringComparison.Ordinal));
    }

    /// A tiny site queue for one require_online command (PROTOCOL.md §4): offered while its player is in the
    /// last reported list (the first sync offers it anyway — the player "left meanwhile"), `deferred` puts it
    /// back to pending, `done` finishes it, and the admin may cancel it.
    private sealed class QueueSite : HttpMessageHandler
    {
        private const string Sid = "76561198000000001";
        private int _claims;
        public string State { get; set; } = "pending";
        public bool FirstSync { get; private set; } = true;
        public List<JsonElement> Acks { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? "{}" : await request.Content.ReadAsStringAsync(ct);
            var root = JsonDocument.Parse(body).RootElement.Clone();
            string data;
            lock (this)
            {
                if (root.TryGetProperty("acks", out var acks))
                    foreach (var ack in acks.EnumerateArray())
                    {
                        Acks.Add(ack.Clone());
                        if (State != "claimed") continue;
                        State = ack.GetProperty("status").GetString() == "done" ? "done" : "pending";
                    }

                var online = root.TryGetProperty("players", out var players)
                    && players.EnumerateArray().Any(p => p.GetProperty("identity").GetProperty("value").GetString() == Sid);
                var offer = request.RequestUri!.AbsolutePath == "/api/v1/link/sync" && State == "pending" && (online || FirstSync);
                if (request.RequestUri!.AbsolutePath == "/api/v1/link/sync") FirstSync = false;
                if (offer) State = "claimed";
                var commands = offer
                    ? $$$"""[{"id":50,"claim_token":"t{{{++_claims}}}","kind":"raw","command":"sm_vip {{{Sid}}}","require_online":true,"delay":0,"player":{"identity":{"type":"steam","value":"{{{Sid}}}"},"name":"Neo"}}]"""
                    : "[]";
                data = request.RequestUri!.AbsolutePath == "/api/v1/link/sync"
                    ? $$"""{"server_id":7,"next_sync":60,"commands":{{commands}}}"""
                    : """{"results":[]}""";
            }
            return SiteAnswer.Signed(request, HttpStatusCode.OK, $$"""{"data":{{data}},"meta":{},"errors":[]}""");
        }
    }

    private static async Task<bool> Until(Func<bool> condition, int ms = 6000)
    {
        for (var i = 0; i < ms / 50 && !condition(); i++) await Task.Delay(50);
        return condition();
    }

    private static async Task<(FakeHost, QueueSite, FluteConnector)> StartWithAbsentPlayer()
    {
        var host = new FakeHost();
        var configDir = Path.Combine(host.DataDirectory, "cfg");
        ConfigStore.Save(configDir, new ConnectConfig { Url = "https://site.test", Token = "flute_srv_x", AllowRawCommands = true });
        var site = new QueueSite();
        var flute = new FluteConnector(host, configDir, "9.9.9", site);
        flute.Start();

        // Offline: acked deferred without retry_in (the site gates it by the player list) and nothing kept.
        Assert.True(await Until(() => { lock (site) return site.Acks.Count > 0; }));
        var deferred = Assert.Single(site.Acks);
        Assert.Equal("deferred", deferred.GetProperty("status").GetString());
        Assert.Equal("player_offline", deferred.GetProperty("reason").GetString());
        Assert.False(deferred.TryGetProperty("retry_in", out _));
        Assert.Empty(host.Executed);
        Assert.Equal("pending", site.State);
        return (host, site, flute);
    }

    [Fact]
    public async Task Offline_player_is_deferred_then_the_join_sync_delivers_it_once()
    {
        var (host, site, flute) = await StartWithAbsentPlayer();
        await using var _ = flute;

        var neo = new OnlinePlayer(76561198000000001, 0, 5, "Neo", 25, 2, []);
        host.Players.Add(neo);
        flute.OnPlayerJoined(neo);   // next_sync is 60 s: only the early sync can deliver it in time

        Assert.True(await Until(() => site.State == "done"));
        Assert.Equal(["sm_vip 76561198000000001"], host.Executed);
        Assert.Equal("t2", site.Acks.Last().GetProperty("claim_token").GetString());
    }

    [Fact]
    public async Task Command_cancelled_on_the_site_while_the_player_was_away_never_runs()
    {
        var (host, site, flute) = await StartWithAbsentPlayer();
        await using var _ = flute;
        lock (site) site.State = "cancelled";

        var neo = new OnlinePlayer(76561198000000001, 0, 5, "Neo", 25, 2, []);
        host.Players.Add(neo);
        flute.OnPlayerJoined(neo);
        await Task.Delay(3000);

        Assert.Empty(host.Executed);
    }

    [Fact]
    public async Task Menu_request_asks_for_the_site_locale_uk_when_the_language_is_ua()
    {
        var site = new FakeSite();
        using var client = new FluteApiClient(new ConnectConfig { Url = "https://site.test", Token = "flute_srv_x" }, "t", site, new RequestSigner(() => 5));

        await client.GetMenuAsync(Protocol.Identity.Steam(76561198000000001), "ua", null, CancellationToken.None);

        Assert.Equal("/api/v1/link/menu?identity=steam%3A76561198000000001&locale=uk", site.Requests.Single().Request.RequestUri!.PathAndQuery);
    }

    [Fact]
    public async Task Signed_menu_request_signs_the_escaped_query_as_sent()
    {
        var site = new FakeSite();
        var config = new ConnectConfig { Url = "https://site.test", Token = "flute_srv_x" };
        using var client = new FluteApiClient(config, "t", site, new RequestSigner(() => 5));

        await client.GetMenuAsync(Protocol.Identity.Steam(76561198000000001), "ru", null, CancellationToken.None);

        var request = site.Requests.Single().Request;
        Assert.Equal("/api/v1/link/menu?identity=steam%3A76561198000000001&locale=ru", request.RequestUri!.PathAndQuery);
        Assert.Equal(RequestSigner.Sign("flute_srv_x", 5, "GET", request.RequestUri.PathAndQuery, [], request.Headers.GetValues(RequestSigner.NonceHeader).Single()),
            request.Headers.GetValues(RequestSigner.SignatureHeader).Single());
    }

    [Fact]
    public void Broken_config_is_reported_not_overwritten()
    {
        var dir = Path.Combine(Path.GetTempPath(), "flute-cfg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, ConfigStore.FileName);
        File.WriteAllText(path, "{ \"url\": \"https://x\", // comment\n \"token\": }");

        var config = ConfigStore.Load(dir, out var error);

        Assert.NotNull(error);
        Assert.Contains("line 2", error, StringComparison.Ordinal);
        Assert.Equal("", config.Url);
        Assert.Equal("{ \"url\": \"https://x\", // comment\n \"token\": }", File.ReadAllText(path));

        File.WriteAllText(path, "{ \"url\": \"https://x\", /* ok */ \"token\": \"flute_srv_1\", }");
        config = ConfigStore.Load(dir, out error);
        Assert.Null(error);
        Assert.True(config.IsConfigured);
        Assert.Contains("map.start", config.Events);
    }
}
