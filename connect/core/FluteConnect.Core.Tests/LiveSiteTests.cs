using FluteConnect.Core.Config;
using FluteConnect.Core.Host;
using FluteConnect.Core.Http;
using FluteConnect.Core.Protocol;

namespace FluteConnect.Core.Tests;

/// Skipped unless FLUTE_LIVE_URL / FLUTE_LIVE_TOKEN are set — then it talks to a real Flute site.
/// The site must have queued for this server: a raw `say live {userid} {steam2}` and a require_online
/// notify.player for steam:76561198000000001, plus one unknown action; FLUTE_LIVE_CODE = a fresh link code.
public sealed class LiveFactAttribute : FactAttribute
{
    public LiveFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("FLUTE_LIVE_TOKEN")))
            Skip = "set FLUTE_LIVE_URL, FLUTE_LIVE_TOKEN (and FLUTE_LIVE_CODE) to run against a real site";
    }
}

public class LiveSiteTests
{
    private const ulong Sid = 76561198000000001;
    private static readonly string Url = Environment.GetEnvironmentVariable("FLUTE_LIVE_URL") ?? "http://127.0.0.1:8095";
    private static readonly string Token = Environment.GetEnvironmentVariable("FLUTE_LIVE_TOKEN") ?? "";

    [LiveFact]
    public async Task Full_round_trip_against_a_real_site_with_signatures()
    {
        var host = new FakeHost();
        host.Players.Add(new OnlinePlayer(Sid, 0, 5, "Neo", 25, 2, []));
        var configDir = Path.Combine(host.DataDirectory, "cfg");
        ConfigStore.Save(configDir, new ConnectConfig { Url = Url, Token = Token, AllowInsecureHttp = true });
        await using var flute = new FluteConnector(host, configDir, "0.0.0-live");

        flute.Start();
        for (var i = 0; i < 200 && (host.Executed.Count == 0 || host.Chats.Count == 0); i++) await Task.Delay(100);

        Assert.Null(flute.LastError);
        Assert.NotNull(flute.ServerId);
        Assert.Contains("say live 5 STEAM_1:1:19867136", host.Executed);
        Assert.Contains(host.Chats, c => c.SteamId == Sid && c.Text.Contains("Thanks", StringComparison.Ordinal));

        var client = new FluteApiClient(flute.Config, "live-test");
        var steam = Identity.Steam(Sid);

        if (Environment.GetEnvironmentVariable("FLUTE_LIVE_CODE") is { Length: > 0 } code)
        {
            var linked = await client.LinkAccountAsync(new LinkAccountRequest { Identity = steam, Name = "Neo", Code = code }, CancellationToken.None);
            Assert.True(linked.Linked);
        }

        var bad = await Assert.ThrowsAsync<FluteApiException>(() => client.LinkAccountAsync(
            new LinkAccountRequest { Identity = steam, Name = "Neo", Code = "ZZZZZZZZ" }, CancellationToken.None));
        Assert.True(bad.Code is "link_code_invalid" or "already_linked", bad.Code);

        var card = await client.GetPlayerAsync(steam, CancellationToken.None);
        Assert.True(card.Linked);

        var login = await client.LoginUrlAsync(steam, CancellationToken.None);
        Assert.Contains("/link/login/", login.Url, StringComparison.Ordinal);

        var menu = await client.GetMenuAsync(steam, "ru", "Neo", CancellationToken.None);
        Assert.True(menu.Enabled);
        Assert.NotNull(menu.Root);
        Assert.NotNull(menu.Find("core.profile"));

        var forged = await Assert.ThrowsAsync<FluteApiException>(() => client.MenuActionAsync(
            new MenuActionRequest { Identity = steam, ItemId = "forged.item", Payload = { ["request_id"] = Guid.NewGuid().ToString("N") } }, CancellationToken.None));
        Assert.Equal("unknown_menu_item", forged.Code);
    }
}
