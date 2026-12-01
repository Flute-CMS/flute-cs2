using FluteReports;

namespace FluteExtensions.Tests;

public class ReportsTests
{
    private const ulong Neo = 76561198000000001;
    private const ulong Smith = 76561198000000002;
    private const ulong Cypher = 76561198000000003;

    private static (ReportsExtension Ext, FakeApi Api, Func<DateTimeOffset, DateTimeOffset> Clock) Make(ReportsConfig? config = null)
    {
        var api = new FakeApi();
        api.Online.AddRange([FakeApi.Player(Neo), FakeApi.Player(Smith, "Smith", "t", kills: 21, deaths: 4, headshots: 15), FakeApi.Player(Cypher, "Cypher", "t")]);
        var now = new DateTimeOffset(2026, 10, 9, 12, 14, 0, TimeSpan.Zero);
        var ext = new ReportsExtension(api, config ?? new ReportsConfig(), () => 182340, () => now);
        return (ext, api, set => now = set);
    }

    /// The payload of layer 02 §4.7, key for key as the site's intake reads it.
    [Fact]
    public void Report_is_the_canonical_chat_report_event()
    {
        var (ext, api, clock) = Make();
        ext.OnChat(Neo, "not about the suspect", false);
        ext.OnChat(Smith, "  ez noobs  ", false);
        clock(new DateTimeOffset(2026, 10, 9, 12, 14, 2, TimeSpan.Zero));
        ext.OnChat(Smith, new string('x', 300), true);

        ext.Command(Neo);
        Assert.Equal(["Cypher", "Smith"], api.Menu!.Value.Options.Select(o => o.Value));
        api.Menu.Value.Select($"{Smith}");
        Assert.Equal(["cheat", "abuse", "grief", "other"], api.Menu!.Value.Options.Select(o => o.Key));
        Assert.Contains("Smith", api.Menu.Value.Title, StringComparison.Ordinal);
        api.Menu.Value.Select("cheat");

        var (type, reporter, name, data) = Assert.Single(api.Events);
        Assert.Equal(("chat.report", Neo, "Neo"), (type, reporter!.Value, name));
        Assert.Equal("""{"type":"steam","value":"76561198000000002"}""", data.GetProperty("target").GetRawText());
        Assert.Equal(("Smith", "cheat", "de_mirage", "c1f0c1f0c1f0c1f0", 14, 182340), (data.GetProperty("target_name").GetString(), data.GetProperty("reason").GetString(),
            data.GetProperty("map").GetString(), data.GetProperty("match_id").GetString(), data.GetProperty("round").GetInt32(), data.GetProperty("tick").GetInt32()));
        Assert.Equal("""{"kills":21,"deaths":4,"headshots":15}""", data.GetProperty("target_stats").GetRawText());
        var chat = data.GetProperty("recent_chat").EnumerateArray().ToList();
        Assert.Equal(2, chat.Count);   // the suspect's lines only, oldest first
        Assert.Equal("""{"at":"2026-10-09T12:14:00Z","text":"ez noobs","team":false}""", chat[0].GetRawText());
        Assert.Equal((200, true), (chat[1].GetProperty("text").GetString()!.Length, chat[1].GetProperty("team").GetBoolean()));
        Assert.False(data.TryGetProperty("message", out _));
        Assert.Contains("Smith", api.Replies[^1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Keeps_only_the_last_twenty_lines_of_a_player()
    {
        var (ext, api, _) = Make();
        for (var i = 1; i <= 25; i++) ext.OnChat(Smith, $"line {i}", false);
        Assert.True(ext.Submit(Neo, Smith, "abuse", "says things"));
        var data = api.Events[0].Data;
        Assert.Equal(20, data.GetProperty("recent_chat").GetArrayLength());
        Assert.Equal("line 6", data.GetProperty("recent_chat")[0].GetProperty("text").GetString());
        Assert.Equal("says things", data.GetProperty("message").GetString());

        ext.OnMapStart();
        Assert.True(ext.Submit(Neo, Cypher, "abuse"));
        Assert.Equal(0, api.Events[1].Data.GetProperty("recent_chat").GetArrayLength());
    }

    [Fact]
    public void One_report_per_target_in_five_minutes_and_three_in_ten()
    {
        var (ext, api, clock) = Make();
        var t0 = new DateTimeOffset(2026, 10, 9, 12, 14, 0, TimeSpan.Zero);
        api.Online.AddRange([FakeApi.Player(11, "A"), FakeApi.Player(12, "B"), FakeApi.Player(13, "C")]);

        Assert.True(ext.Submit(Neo, Smith, "cheat"));
        clock(t0.AddSeconds(299));
        Assert.False(ext.Submit(Neo, Smith, "grief"));
        Assert.Contains("1", api.Replies[^1].Text, StringComparison.Ordinal);
        Assert.True(ext.Submit(Neo, 11, "cheat"));
        Assert.True(ext.Submit(Neo, 12, "cheat"));
        Assert.False(ext.Submit(Neo, 13, "cheat"));       // the fourth in ten minutes
        Assert.True(ext.Submit(Smith, 13, "cheat"));      // the limit is per reporter

        clock(t0.AddSeconds(600));
        Assert.True(ext.Submit(Neo, Smith, "cheat"));     // the first one left the window
        Assert.Equal(5, api.Events.Count);
    }

    [Fact]
    public void Refuses_oneself_an_unknown_reason_and_a_player_who_left()
    {
        var (ext, api, _) = Make();
        Assert.False(ext.Submit(Neo, Neo, "cheat"));
        Assert.False(ext.Submit(Neo, Smith, "because"));
        Assert.False(ext.Submit(Neo, 42, "cheat"));
        Assert.Empty(api.Events);

        api.Online.RemoveAll(p => p.SteamId != Neo);
        ext.Command(Neo);
        Assert.Null(api.Menu);
    }
}
