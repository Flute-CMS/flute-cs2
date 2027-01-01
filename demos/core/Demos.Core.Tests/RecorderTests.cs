using System.Text.Json.Nodes;

namespace Demos.Core.Tests;

public sealed class RecorderTests : IDisposable
{
    private readonly TempDir _csgo = new();
    private readonly FakeHost _host = new();
    private string DemoDir => Path.Combine(_csgo.Path, "addons", "data", "demos");

    public void Dispose() => _csgo.Dispose();

    private DemoRecorder Make(bool voice = true, string site = "https://x.example/u.php")
    {
        var config = DemoConfig.From(site, "secret", voice);
        // worker never started: queued jobs stay visible to the test
        var uploader = new Uploader(config, DemoDir, _host, new FakeHandler(), (_, _) => Task.CompletedTask);
        return new DemoRecorder(_host, config, _csgo.Path, uploader);
    }

    private static readonly PlayerRef Flames = new("Flames 👾", 76561197960287930);
    private static readonly PlayerRef Bob = new("Боб", 76561198000000002);

    private JsonObject ReadMeta(ulong uuid) => (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(DemoDir, uuid + ".json")))!;

    [Fact]
    public async Task The_match_id_is_taken_at_start_and_kept_when_the_bridge_moves_on()
    {
        _host.Players.Add(FakeHost.Player(3, Flames.SteamId, Flames.Name));
        _host.MatchId = "c1f0a2";
        using var rec = Make();

        rec.OnRoundStart();
        var uuid = rec.CurrentUuid!.Value;
        Assert.Equal("c1f0a2", (string?)ReadMeta(uuid)["match_id"]); // crash-recovery snapshot

        _host.MatchId = "next-map";
        rec.OnRoundStart();
        Assert.Equal("c1f0a2", (string?)ReadMeta(uuid)["match_id"]);
        File.WriteAllBytes(Path.Combine(DemoDir, uuid + ".dem"), new byte[100]);
        rec.OnMapChanging();

        Assert.Equal("c1f0a2", (string?)ReadMeta(uuid)["match_id"]);
        for (var i = 0; i < 100 && rec.Uploader.Jobs.Count == 0; i++) await Task.Delay(10);
        Assert.Equal("c1f0a2", (string?)JsonNode.Parse(Assert.Single(rec.Uploader.Jobs).Payload)!["match_id"]);
    }

    [Fact]
    public async Task A_match_produces_the_metamod_schema_and_queues_the_upload()
    {
        _host.Players.Add(FakeHost.Player(3, Flames.SteamId, Flames.Name));
        _host.Players.Add(FakeHost.Player(4, Bob.SteamId, Bob.Name, team: 2));
        using var rec = Make();

        rec.OnRoundStart(); // not recording yet → starts on the next frame
        var uuid = rec.CurrentUuid!.Value;
        Assert.Equal(["tv_enable_dynamic 1", "tv_enable 1", "tv_relayvoice 1", "tv_transmitall 1", $"tv_record \"addons/data/demos/{uuid}.dem\""], _host.Commands);
        Assert.True(File.Exists(Path.Combine(DemoDir, uuid + ".json"))); // provisional snapshot
        Assert.Contains(3, _host.Heard);

        rec.OnPlayerDeath(new DeathInfo(Bob, Flames, null, "ak47", true, 0, 0, 0, 1, false, false, false, 12.5));
        rec.OnChat(Flames, "ez win", team: false);
        rec.OnChat(Flames, "!rtv", team: false);
        rec.OnRoundEnd(winnerTeam: 3, warmupEnd: false);
        rec.OnRoundStart();                  // flushes round 1
        rec.OnChat(Bob, "gg", team: true);   // round 2 in progress
        File.WriteAllBytes(Path.Combine(DemoDir, uuid + ".dem"), new byte[100]);
        rec.OnMatchEnd();

        Assert.False(rec.IsRecording);
        Assert.Equal("tv_stoprecord", _host.Commands[^1]);

        var meta = ReadMeta(uuid);
        Assert.Equal(["ct_score", "demo_uuid", "end_time", "map", "rounds", "start_time", "t_score", "voice"], meta.Select(p => p.Key));
        Assert.Equal(uuid, meta["demo_uuid"]!.GetValue<ulong>());
        Assert.Equal("de_dust2", (string?)meta["map"]);
        Assert.Equal(13, (int)meta["ct_score"]!);
        Assert.Equal(11, (int)meta["t_score"]!);

        var rounds = meta["rounds"]!.AsArray();
        Assert.Equal(2, rounds.Count);
        var r1 = rounds[0]!;
        Assert.Equal("CT", (string?)r1["winner"]);
        Assert.False((bool)r1["warmup"]!);
        Assert.Equal(1, (int)r1["round_num"]!);
        var kill = r1["events"]![0]!;
        Assert.Equal("player_death", (string?)kill["event"]);
        Assert.Equal("76561197960287930", (string?)kill["data"]!["attacker"]!["steamid64"]);
        Assert.Null(kill["data"]!["assister"]);
        Assert.Equal(12.5, (double)kill["data"]!["distance"]!);
        Assert.Single(r1["chat"]!.AsArray()); // "!rtv" filtered
        Assert.Equal("Flames 👾", (string?)r1["chat"]![0]!["name"]);
        var p = r1["players"]![1]!;
        Assert.Equal("T", (string?)p["team"]);
        Assert.Equal(4700, (int)p["data"]!["equipment_value"]!);
        Assert.Equal(13, p["data"]!.AsObject().Count);
        Assert.True((bool)rounds[1]!["chat"]![0]!["team"]!);
        Assert.Null(rounds[1]!["winner"]); // stopped mid-round

        var voice = meta["voice"]!;
        Assert.True((bool)voice["enabled"]!);
        Assert.Equal(["76561197960287930", "76561198000000002"], voice["participants"]!.AsArray().Select(x => (string?)x!["steamid64"]));
        Assert.Equal(3, (int)voice["participants"]![0]!["slot"]!);

        await Task.Delay(50); // settle runs on the thread pool with an instant delay
        for (var i = 0; i < 100 && rec.Uploader.Jobs.Count == 0; i++) await Task.Delay(10);
        var job = Assert.Single(rec.Uploader.Jobs);
        Assert.Equal($"{uuid}", job.Uuid);
        Assert.Equal(File.ReadAllText(Path.Combine(DemoDir, uuid + ".json")), job.Payload);
    }

    [Fact]
    public void A_map_end_closes_the_recording_with_what_was_seen_last_and_reads_nothing_from_the_game()
    {
        _host.Players.Add(FakeHost.Player(3, Flames.SteamId, Flames.Name));
        using var rec = Make();
        rec.OnRoundStart();
        var uuid = rec.CurrentUuid!.Value;
        rec.OnRoundEnd(winnerTeam: 3, warmupEnd: false);

        _host.MapGone = true;
        rec.OnMapEnd();

        var meta = ReadMeta(uuid);
        Assert.False(rec.IsRecording);
        Assert.Equal(13, (int)meta["ct_score"]!);
        Assert.Equal(11, (int)meta["t_score"]!);
        Assert.Single((JsonArray)Assert.Single((JsonArray)meta["rounds"]!)!["players"]!);
    }

    [Fact]
    public async Task A_recording_nobody_joined_is_discarded()
    {
        using var rec = Make();
        rec.OnRoundStart();
        var uuid = rec.CurrentUuid!.Value;
        var dem = Path.Combine(DemoDir, uuid + ".dem");
        File.WriteAllBytes(dem, new byte[10]);

        rec.OnMapChanging();

        Assert.False(File.Exists(Path.Combine(DemoDir, uuid + ".json")));
        for (var i = 0; i < 100 && File.Exists(dem); i++) await Task.Delay(10);
        Assert.False(File.Exists(dem));
        Assert.Empty(rec.Uploader.Jobs);
    }

    [Fact]
    public void Without_voice_capture_an_empty_recording_is_kept_and_voice_is_marked_disabled()
    {
        using var rec = Make(voice: false, site: "");
        rec.OnRoundStart();
        var uuid = rec.CurrentUuid!.Value;
        Assert.Contains("tv_enable 1", _host.Commands); // no recording without SourceTV
        Assert.DoesNotContain("tv_relayvoice 1", _host.Commands);
        rec.OnTvStopRecordCommand();

        var voice = ReadMeta(uuid)["voice"]!;
        Assert.False((bool)voice["enabled"]!);
        Assert.Equal("disabled_by_config", (string?)voice["reason"]);
        Assert.Contains(_host.Logs, l => l.Contains("upload skipped (URL not configured)"));
    }

    [Fact]
    public void Tv_record_with_arguments_is_left_to_the_engine()
    {
        using var rec = Make();
        Assert.True(rec.OnTvRecordCommand(argCount: 1));
        Assert.True(rec.IsRecording);
        Assert.False(rec.OnTvRecordCommand(argCount: 2, $"addons/data/demos/{rec.CurrentUuid}.dem")); // our own, reaching the engine
        Assert.True(rec.IsRecording);
        Assert.False(rec.OnTvRecordCommand(argCount: 1)); // second bare tv_record: left to whoever else hooks it
        Assert.True(rec.IsRecording);
        Assert.Contains(_host.Logs, l => l.Contains("already in progress"));
    }

    [Fact]
    public void Another_recorder_is_neither_overwritten_nor_stopped()
    {
        using var rec = Make(site: "");
        Assert.True(rec.OnTvRecordCommand(argCount: 1));
        _host.Commands.Clear();

        Assert.False(rec.OnTvRecordCommand(argCount: 2, "addons/data/demos/theirs.dem"));
        Assert.False(rec.IsRecording); // GOTV writes their file now: ours ends there
        Assert.DoesNotContain("tv_stoprecord", _host.Commands); // and theirs is not stopped

        Assert.True(rec.OnTvRecordCommand(argCount: 1));
        Assert.False(rec.IsRecording); // no tv_record over theirs
        Assert.DoesNotContain(_host.Commands, c => c.StartsWith("tv_record", StringComparison.Ordinal));

        rec.OnTvStopRecordCommand(); // theirs stopped: GOTV is free again
        Assert.True(rec.OnTvRecordCommand(argCount: 1));
        Assert.True(rec.IsRecording);
    }

    [Fact]
    public void Warmup_end_is_a_round_with_an_empty_winner()
    {
        _host.Players.Add(FakeHost.Player(1, Flames.SteamId, Flames.Name));
        using var rec = Make(site: "");
        rec.OnRoundStart();
        var uuid = rec.CurrentUuid!.Value;
        rec.OnRoundEnd(winnerTeam: 0, warmupEnd: true);
        rec.OnTvStopRecordCommand();

        var round = ReadMeta(uuid)["rounds"]![0]!;
        Assert.Equal("", (string?)round["winner"]);
        Assert.True((bool)round["warmup"]!);
    }

    [Fact]
    public void Voice_participants_are_refreshed_at_most_every_two_seconds()
    {
        _host.Players.Add(FakeHost.Player(5, Flames.SteamId, Flames.Name));
        using var rec = Make();
        rec.OnRoundStart();
        _host.Heard.Clear();
        rec.OnPlayerSeen(5);
        rec.OnPlayerSeen(5);
        rec.OnPlayerSeen(6); // unknown slot
        Assert.Equal([5], _host.Heard);
    }

    [Fact]
    public void Unload_closes_the_running_recording()
    {
        _host.Players.Add(FakeHost.Player(1, Flames.SteamId, Flames.Name));
        var rec = Make(site: "");
        rec.OnRoundStart();
        var uuid = rec.CurrentUuid!.Value;
        rec.Dispose();

        Assert.Contains("tv_stoprecord", _host.Commands);
        Assert.NotNull(ReadMeta(uuid)["end_time"]);
    }

    [Fact]
    public void Uuids_are_time_times_a_million_plus_a_counter()
    {
        var a = DemoRecorder.GenerateUuid();
        var b = DemoRecorder.GenerateUuid();
        Assert.True(b > a);
        Assert.InRange((long)(a / 1_000_000UL), DemoRecorder.Now() - 5, DemoRecorder.Now());
    }
}
