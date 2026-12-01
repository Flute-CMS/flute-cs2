using System.Net;
using System.Text.Json;
using FluteConnect.Core.Access;
using FluteConnect.Core.Host;
using FluteConnect.Core.Http;

namespace FluteConnect.Core.Tests;

public class WhitelistTests
{
    private const ulong Steam = 76561198000000001;

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private static OnlinePlayer Online(ulong id) => new(id, 1, 2, "P", 10, 2, []);

    private sealed class Site
    {
        public int Asked;
        public Func<ulong, JsonElement>? Card;
        public bool Down;

        public Task<JsonElement> Fetch(ulong id)
        {
            Asked++;
            if (Down) throw new FluteApiException(HttpStatusCode.BadGateway, "server_error", "down");
            return Task.FromResult(Card!(id));
        }
    }

    private static (WhitelistGate Gate, FakeHost Host, Site Site) Make(string state = """{"revision": 1, "mode": "rules", "on_site_down": "cached"}""", string? file = null)
    {
        var host = new FakeHost();
        var site = new Site { Card = _ => Json("""{"linked": true, "whitelist": {"allowed": true}}""") };
        var gate = new WhitelistGate(host, site.Fetch, () => "en", file);
        gate.OnState(Json(state));
        host.Players.Add(Online(Steam));
        return (gate, host, site);
    }

    [Fact]
    public async Task Off_asks_nothing_and_lets_everyone_in()
    {
        var (gate, host, site) = Make("""{"revision": 1, "mode": "off", "on_site_down": "deny"}""");
        gate.OnJoin(Steam);
        await Task.Delay(50);
        Assert.Equal(0, site.Asked);
        Assert.Empty(host.Kicks);
    }

    [Fact]
    public async Task A_refused_player_is_shown_out_with_the_sites_message()
    {
        var (gate, host, site) = Make();
        site.Card = _ => Json("""{"whitelist": {"allowed": false, "message": "Apply on the site"}}""");
        gate.OnJoin(Steam);
        await Until(() => host.Kicks.Count > 0);
        Assert.Equal([(Steam, "Apply on the site")], host.Kicks);
    }

    [Fact]
    public async Task A_card_without_the_key_is_not_a_refusal()
    {
        var (_, _, site) = Make();
        site.Card = _ => Json("""{"linked": false}""");
        var (allowed, _) = await Make().Gate.DecideAsync(Steam);
        Assert.True(allowed);
    }

    [Fact]
    public async Task Answers_are_kept_until_the_revision_grows()
    {
        var (gate, host, site) = Make();
        await gate.DecideAsync(Steam);
        gate.OnJoin(Steam);
        Assert.Equal(1, site.Asked);

        site.Card = _ => Json("""{"whitelist": {"allowed": false}}""");
        gate.OnState(Json("""{"revision": 2, "mode": "rules", "on_site_down": "cached"}"""));
        gate.OnJoin(Steam);
        await Until(() => host.Kicks.Count > 0);
        Assert.Equal(2, site.Asked);
        Assert.Single(host.Kicks);
        Assert.Equal("This server lets in whitelisted players only.", host.Kicks[0].Reason);
    }

    [Fact]
    public async Task Enforce_checks_everyone_online_anew()
    {
        var (gate, host, site) = Make();
        await gate.DecideAsync(Steam);
        site.Card = _ => Json("""{"whitelist": {"allowed": false}}""");
        gate.Enforce();
        await Until(() => host.Kicks.Count > 0);
        Assert.Equal(2, site.Asked);
        Assert.Single(host.Kicks);
    }

    [Fact]
    public async Task Enforce_never_shows_out_a_player_for_want_of_an_answer()
    {
        var (gate, host, site) = Make("""{"revision": 1, "mode": "rules", "on_site_down": "deny"}""");
        site.Down = true;
        gate.Enforce();
        await Task.Delay(150);
        Assert.Equal(1, site.Asked);
        Assert.Empty(host.Kicks);
    }

    [Fact]
    public async Task Site_down_cached_lets_in_the_known_and_nobody_unknown()
    {
        var (gate, _, site) = Make();
        await gate.DecideAsync(Steam);
        site.Down = true;
        Assert.True((await gate.DecideAsync(Steam)).Allowed);
        Assert.False((await gate.DecideAsync(Steam + 1)).Allowed);
    }

    [Fact]
    public async Task Site_down_deny_lets_nobody_in()
    {
        var (gate, _, site) = Make("""{"revision": 1, "mode": "rules", "on_site_down": "deny"}""");
        await gate.DecideAsync(Steam);
        site.Down = true;
        var (allowed, message) = await gate.DecideAsync(Steam);
        Assert.False(allowed);
        Assert.NotNull(message);
    }

    [Fact]
    public async Task The_state_and_the_known_survive_a_restart()
    {
        var file = Path.Combine(Path.GetTempPath(), $"flute-wl-{Guid.NewGuid():N}.json");
        try
        {
            var (gate, _, _) = Make(file: file);
            await gate.DecideAsync(Steam);

            var site = new Site { Down = true };
            var again = new WhitelistGate(new FakeHost(), site.Fetch, () => "en", file);
            Assert.True(again.Active);
            Assert.Equal(1, again.Revision);
            Assert.True((await again.DecideAsync(Steam)).Allowed);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void The_bridge_reports_and_runs_whitelist_enforce()
    {
        Assert.Contains(WhitelistGate.EnforceAction, FluteConnect.Core.Commands.CommandExecutor.BuiltIn);
    }

    // The gate answers on a background task; a fixed sleep raced busy CI runners.
    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 100 && !done(); i++) await Task.Delay(50);
    }
}
