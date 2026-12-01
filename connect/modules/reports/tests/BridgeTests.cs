using System.Text.Json;
using FluteConnect.Core;
using FluteConnect.Core.Config;
using FluteConnect.Core.Host;
using FluteConnect.Core.Tests;
using FluteConnect.Extensions;
using FluteReports;

namespace FluteExtensions.Tests;

/// The extension on the real bridge (the core of FluteCS2Connect from bridge/) against a fake site: a report
/// made in the game arrives in the sync as chat.report. No game, no network.
public class BridgeTests
{
    private const ulong Neo = 76561198000000001;
    private const ulong Smith = 76561198000000002;

    [Fact]
    public async Task A_report_reaches_the_site_with_the_match_and_the_chat_of_the_reported_player()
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

        var reports = new ReportsExtension(flute.Extensions, new ReportsConfig(), () => 182340);
        flute.OnMapStart("de_test");
        reports.OnChat(Smith, "ez", false);
        Assert.True(reports.Submit(Neo, Smith, "cheat"));

        flute.Start();
        await site.Wait();

        var sync = site.Syncs[0];
        var report = Assert.Single(sync.GetProperty("events").EnumerateArray(), e => e.GetProperty("type").GetString() == "chat.report");
        Assert.False(string.IsNullOrEmpty(report.GetProperty("id").GetString()));
        var data = report.GetProperty("data");
        Assert.Equal(sync.GetProperty("match").GetProperty("id").GetString(), data.GetProperty("match_id").GetString());
        Assert.Equal("cheat", data.GetProperty("reason").GetString());
        Assert.Equal("ez", data.GetProperty("recent_chat")[0].GetProperty("text").GetString());
        Assert.Equal(21, data.GetProperty("target_stats").GetProperty("kills").GetInt32());
    }
}
