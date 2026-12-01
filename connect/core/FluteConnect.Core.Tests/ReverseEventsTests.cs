using System.Net;
using System.Text;
using System.Text.Json;
using FluteConnect.Core.Config;
using FluteConnect.Core.Events;
using FluteConnect.Core.Host;
using FluteConnect.Core.Http;
using FluteConnect.Core.Protocol;

namespace FluteConnect.Core.Tests;

/// Event ids, the two-step link and sanctions reported back to the site, through the whole connector.
public class ReverseEventsTests
{
    private const ulong Neo = 76561198000000001;
    private const ulong Trinity = 76561198000000002;
    private const ulong Smith = 76561198000000003;

    /// `answer(path, nth request to that path)` → status and the envelope's `data`.
    private sealed class ScriptedSite(Func<string, int, (HttpStatusCode Status, string Data)> answer, bool sign = true) : HttpMessageHandler
    {
        private readonly Dictionary<string, int> _counts = [];
        public List<(string Path, JsonElement Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath.Replace("/api/v1/link/", "");
            var body = request.Content is null ? "{}" : await request.Content.ReadAsStringAsync(ct);
            (HttpStatusCode Status, string Data) reply;
            lock (Requests)
            {
                Requests.Add((path, JsonDocument.Parse(body).RootElement.Clone()));
                reply = answer(path, _counts[path] = _counts.GetValueOrDefault(path) + 1);
            }

            var errors = reply.Status == HttpStatusCode.OK ? "[]" : """[{"code":"bad_request","message":"no"}]""";
            var envelope = $$"""{"data":{{reply.Data}},"meta":{},"errors":{{errors}}}""";
            return sign ? SiteAnswer.Signed(request, reply.Status, envelope) : SiteAnswer.Json(reply.Status, envelope);
        }

        /// Every event the site was sent, from syncs and /events batches alike.
        public List<JsonElement> Events(string path = "")
        {
            lock (Requests)
                return Requests.Where(r => r.Path.StartsWith(path, StringComparison.Ordinal) && r.Body.TryGetProperty("events", out _))
                    .SelectMany(r => r.Body.GetProperty("events").EnumerateArray())
                    .ToList();
        }
    }

    private const string EmptySync = """{"server_id":7,"next_sync":60,"commands":[]}""";

    private static (FakeHost Host, FluteConnector Flute) Connector(ScriptedSite site)
    {
        var host = new FakeHost();
        var configDir = Path.Combine(host.DataDirectory, "cfg");
        ConfigStore.Save(configDir, new ConnectConfig { Url = "https://site.test", Token = "flute_srv_x" });
        return (host, new FluteConnector(host, configDir, "9.9.9", site));
    }

    private static async Task<bool> Until(Func<bool> condition, int ms = 8000)
    {
        for (var i = 0; i < ms / 50 && !condition(); i++) await Task.Delay(50);
        return condition();
    }

    [Fact]
    public void Buffer_gives_each_event_one_id_that_a_returned_batch_keeps()
    {
        var buffer = new EventBuffer();
        buffer.Add(new GameEvent { Type = "player.death" });
        buffer.Add(new GameEvent { Type = "player.death" });

        var first = buffer.Take();
        var ids = first.Select(e => e.Id).ToList();
        buffer.Return(first);

        Assert.Equal(ids, buffer.Take().Select(e => e.Id));
        Assert.Equal(2, ids.Distinct().Count());
        Assert.All(ids, id => Assert.Matches("^[0-9a-f]{12}-[0-9]+$", id));
        Assert.NotEqual(ids[0], Add(new EventBuffer()));

        static string? Add(EventBuffer other)
        {
            other.Add(new GameEvent { Type = "x" });
            return other.Take().Single().Id;
        }
    }

    [Fact]
    public async Task Events_of_a_failed_sync_are_sent_again_under_the_same_id()
    {
        var site = new ScriptedSite((path, n) => path == "sync" && n == 1 ? (HttpStatusCode.BadRequest, "null") : (HttpStatusCode.OK, EmptySync));
        var (_, flute) = Connector(site);
        await using var _ = flute;
        flute.OnPlayerJoined(new OnlinePlayer(Neo, 0, 5, "Neo", 25, 2, []));

        flute.Start();

        Assert.True(await Until(() => site.Events("sync").Count == 2));
        var sent = site.Events("sync");
        Assert.False(string.IsNullOrEmpty(sent[0].GetProperty("id").GetString()));
        Assert.Equal(sent[0].GetProperty("id").GetString(), sent[1].GetProperty("id").GetString());
    }

    [Fact]
    public async Task The_bridge_reports_sessions_and_the_map_and_carries_an_extension_event_with_its_own_id()
    {
        var site = new ScriptedSite((_, _) => (HttpStatusCode.OK, EmptySync));
        var (_, flute) = Connector(site);
        await using var _ = flute;
        flute.OnMapStart("de_mirage");
        flute.OnPlayerJoined(new OnlinePlayer(Neo, 0, 5, "Neo", 25, 2, []));
        flute.OnPlayerLeft(Neo, "Neo", "2");
        // §6: the canonical player.death of the protocol, as a statistics extension sends it.
        flute.Extensions.SendEvent("player.death", Neo, "Neo", new Dictionary<string, object?>
        {
            ["attacker"] = new Dictionary<string, object?> { ["type"] = "steam", ["value"] = $"{Trinity}" },
            ["weapon"] = "ak47", ["headshot"] = true, ["round"] = 14,
        });

        flute.Start();

        Assert.True(await Until(() => site.Events("sync").Count == 4));
        var sent = site.Events("sync");
        Assert.Equal(["map.start", "player.join", "player.quit", "player.death"], sent.Select(e => e.GetProperty("type").GetString()));
        Assert.Equal(4, sent.Select(e => e.GetProperty("id").GetString()).Distinct().Count());
        Assert.Equal(16, sent[0].GetProperty("data").GetProperty("match_id").GetString()!.Length);
        Assert.Equal(("2", 0), (sent[2].GetProperty("data").GetProperty("reason").GetString(), sent[2].GetProperty("data").GetProperty("seconds").GetInt32()));
        Assert.Equal(("steam", $"{Neo}"), (sent[3].GetProperty("identity").GetProperty("type").GetString(), sent[3].GetProperty("identity").GetProperty("value").GetString()));
        Assert.Equal($"{Trinity}", sent[3].GetProperty("data").GetProperty("attacker").GetProperty("value").GetString());
        Assert.True(sent[3].GetProperty("data").GetProperty("headshot").GetBoolean());
    }

    [Fact]
    public async Task A_player_joins_once_per_connection()
    {
        var site = new ScriptedSite((_, _) => (HttpStatusCode.OK, EmptySync));
        var (_, flute) = Connector(site);
        await using var _ = flute;
        var neo = new OnlinePlayer(Neo, 0, 5, "Neo", 25, 2, []);
        flute.OnPlayerJoined(neo);
        flute.OnPlayerJoined(neo);
        flute.OnPlayerLeft(Neo, "Neo", "2");
        flute.OnPlayerJoined(neo);

        flute.Start();

        Assert.True(await Until(() => site.Events("sync").Count >= 3));
        Assert.Equal(["player.join", "player.quit", "player.join"], site.Events("sync").Select(e => e.GetProperty("type").GetString()));
    }

    [Fact]
    public async Task An_unsigned_sync_runs_nothing_and_keeps_the_events()
    {
        var site = new ScriptedSite((_, _) => (HttpStatusCode.OK, """{"server_id":7,"commands":[{"id":1,"claim_token":"t","kind":"raw","command":"quit"}]}"""), sign: false);
        var host = new FakeHost();
        var configDir = Path.Combine(host.DataDirectory, "cfg");
        ConfigStore.Save(configDir, new ConnectConfig { Url = "https://site.test", Token = "flute_srv_x", AllowRawCommands = true });
        await using var flute = new FluteConnector(host, configDir, "9.9.9", site);
        flute.OnPlayerJoined(new OnlinePlayer(Neo, 0, 5, "Neo", 25, 2, []));

        flute.Start();

        Assert.True(await Until(() => site.Events("sync").Count == 2));
        Assert.Empty(host.Executed);
        Assert.Null(flute.ServerId);
        Assert.StartsWith("unsigned_answer", flute.LastError, StringComparison.Ordinal);
        Assert.Single(site.Events("sync").Select(e => e.GetProperty("id").GetString()).Distinct());
    }

    private sealed class SignedRefusal(HttpStatusCode status) : HttpMessageHandler
    {
        public List<JsonElement> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var sent = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct)).RootElement.Clone();
            lock (Bodies) Bodies.Add(sent);
            var body = """{"data":null,"meta":{},"errors":[{"code":"unauthorized","message":"x"}]}""";
            var nonce = request.Headers.GetValues(RequestSigner.NonceHeader).Single();
            var signed = JsonSerializer.Serialize(new { signed = body, signature = RequestSigner.SignAnswer("flute_srv_x", nonce, (int)status, body) });
            return new HttpResponseMessage(status) { Content = new StringContent(signed, Encoding.UTF8, "application/json") };
        }
    }

    // Anybody can get the site to sign a 401 or 429 for the plugin's nonce: neither may cost the plugin its queue or config.
    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task A_signed_401_or_429_keeps_the_events_and_the_config(HttpStatusCode status)
    {
        var site = new SignedRefusal(status);
        var host = new FakeHost();
        var configDir = Path.Combine(host.DataDirectory, "cfg");
        ConfigStore.Save(configDir, new ConnectConfig { Url = "https://site.test", Token = "flute_srv_x" });
        var saved = File.ReadAllText(Path.Combine(configDir, ConfigStore.FileName));
        await using var flute = new FluteConnector(host, configDir, "9.9.9", site);
        flute.OnPlayerJoined(new OnlinePlayer(Neo, 0, 5, "Neo", 25, 2, []));

        flute.Start();

        Assert.True(await Until(() => { lock (site.Bodies) return site.Bodies.Count >= 2; }));
        lock (site.Bodies)
            Assert.Single(site.Bodies.Select(b => b.GetProperty("events")[0].GetProperty("id").GetString()).Distinct());
        Assert.Equal(saved, File.ReadAllText(Path.Combine(configDir, ConfigStore.FileName)));
        Assert.True(flute.Config.IsConfigured);
    }

    [Theory]
    [InlineData("""{"user_id":5,"name":"Neo","linked":false,"pending":true,"message":"Confirm it on the website."}""", "Confirm it on the website.", false)]
    [InlineData("""{"user_id":5,"name":"Neo","linked":false,"pending":true}""", "confirm the link", false)]
    [InlineData("""{"user_id":5,"name":"Neo","linked":true,"pending":false}""", "Account linked", true)]
    public async Task Link_says_linked_only_when_the_site_says_linked(string reply, string expected, bool linked)
    {
        var site = new ScriptedSite((path, _) => (HttpStatusCode.OK, path == "accounts/link" ? reply : EmptySync));
        var (host, flute) = Connector(site);
        await using var _ = flute;
        flute.Start();

        flute.LinkCommand(new OnlinePlayer(Neo, 0, 5, "Neo", 25, 2, []), "K7Q2M9XP");

        Assert.True(await Until(() => host.Chats.Count > 0));
        var chat = Assert.Single(host.Chats).Text;
        Assert.Contains(expected, chat, StringComparison.Ordinal);
        Assert.Equal(linked, chat.Contains("linked", StringComparison.OrdinalIgnoreCase));
    }
}
