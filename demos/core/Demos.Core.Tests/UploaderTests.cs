using System.Text;
using System.Text.Json;
using System.Web;
using FluteConnect.Core.Http;

namespace Demos.Core.Tests;

public sealed class UploaderTests : IDisposable
{
    private const string Site = "https://demos.example/upload.php";
    private readonly TempDir _dir = new();
    private readonly FakeHost _host = new();
    private readonly List<TimeSpan> _delays = [];

    public void Dispose() => _dir.Dispose();

    private Uploader Make(FakeHandler handler, bool voice = true, string token = FakeHandler.Token)
        => new(DemoConfig.From(Site, token, voice), _dir.Path, _host, handler, (d, _) =>
        {
            lock (_delays) _delays.Add(d);
            return Task.CompletedTask;
        });

    private string Demo(string uuid, int size)
    {
        var path = Path.Combine(_dir.Path, uuid + ".dem");
        var bytes = new byte[size];
        new Random(42).NextBytes(bytes);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static Dictionary<string, string> Form(SeenRequest r)
    {
        var parsed = HttpUtility.ParseQueryString(Encoding.UTF8.GetString(r.Body));
        return parsed.AllKeys.ToDictionary(k => k!, k => parsed[k]!);
    }

    private static async Task Run(Uploader up)
    {
        up.Start();
        await up.DrainAsync().WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Streams_the_demo_in_2MiB_chunks_between_init_and_complete()
    {
        var size = 2 * Tunables.ChunkSize + 100;
        var path = Demo("1729012345000001", size);
        var original = File.ReadAllBytes(path);
        var handler = new FakeHandler();
        using var up = Make(handler);
        var meta = """{"map":"de_dust2","chat":"ez 👾 Привет"}""";

        up.Enqueue("1729012345000001", path, meta);
        await Run(up);

        var r = handler.Requests;
        Assert.Equal(5, r.Count);
        Assert.Equal(Site + "?action=init", r[0].Url);
        Assert.Equal("application/x-www-form-urlencoded", r[0].ContentType);
        var init = Form(r[0]);
        Assert.Equal("1729012345000001", init["upload_id"]);
        Assert.Equal(meta, init["json_data"]); // UTF-8 survives the form encoding byte for byte
        Assert.Equal(size.ToString(System.Globalization.CultureInfo.InvariantCulture), init["total_size"]);

        for (var i = 0; i < 3; i++)
        {
            Assert.Equal($"{Site}?action=chunk&upload_id=1729012345000001&chunk={i}", r[1 + i].Url);
            Assert.Equal("application/octet-stream", r[1 + i].ContentType);
        }
        Assert.Equal([Tunables.ChunkSize, Tunables.ChunkSize, 100], r.Skip(1).Take(3).Select(x => x.Body.Length));
        Assert.Equal(original, r.Skip(1).Take(3).SelectMany(x => x.Body).ToArray());

        Assert.Equal(Site + "?action=complete", r[4].Url);
        Assert.Equal(new Dictionary<string, string> { ["upload_id"] = "1729012345000001", ["total_chunks"] = "3" }, Form(r[4]));
        Assert.All(r, x => Assert.True(x.Signed));
        Assert.Equal(5, r.Select(x => x.Nonce).Distinct().Count());

        Assert.False(File.Exists(path)); // a successful upload drops the .dem
        Assert.Empty(_delays);
    }

    [Fact]
    public async Task A_file_of_exactly_one_chunk_sends_one_chunk()
    {
        var path = Demo("7", Tunables.ChunkSize);
        var handler = new FakeHandler();
        using var up = Make(handler);
        up.Enqueue("7", path, "{}");
        await Run(up);

        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal("1", Form(handler.Requests[2])["total_chunks"]);
    }

    [Fact]
    public async Task Transient_failures_back_off_2_5_15_30_60_then_park_120s_and_keep_going()
    {
        var path = Demo("8", 10);
        // init: six 5xx/network failures, then success
        var handler = new FakeHandler(500, 502, -1, 503, 500, 500);
        using var up = Make(handler);
        up.Enqueue("8", path, "{}");
        await Run(up);

        Assert.Equal(new[] { 2, 5, 15, 30, 60, 120 }.Select(s => TimeSpan.FromSeconds(s)), _delays);
        Assert.Equal(9, handler.Requests.Count); // 7x init, chunk, complete
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task A_signed_4xx_is_terminal_and_keeps_the_demo_for_the_next_load()
    {
        var path = Demo("9", 10);
        var handler = new FakeHandler(422);
        using var up = Make(handler);
        up.Enqueue("9", path, "{}");
        await Run(up);

        Assert.Single(handler.Requests);
        Assert.True(File.Exists(path));
        Assert.Empty(up.Jobs);
        Assert.Contains(_host.Logs, l => l.Contains("the site refused ?action=init: refused (http=422)"));
        Assert.Contains(_host.Logs, l => l.Contains("upload aborted (init http=422 (terminal))"));
    }

    [Fact]
    public async Task A_token_the_site_does_not_know_gets_an_unsigned_401_and_stops()
    {
        var path = Demo("14", 10);
        var handler = new FakeHandler();
        using var up = Make(handler, token: "flute_srv_other");
        up.Enqueue("14", path, "{}");
        await Run(up);

        Assert.Single(handler.Requests);
        Assert.True(File.Exists(path));
        Assert.Contains(_host.Logs, l => l.Contains("upload aborted (init http=401 (terminal))"));
    }

    [Fact]
    public async Task A_signed_401_or_429_is_retried()
    {
        var path = Demo("15", 10);
        var handler = new FakeHandler(401, 429);
        using var up = Make(handler);
        up.Enqueue("15", path, "{}");
        await Run(up);

        Assert.Equal(new[] { 2, 5 }.Select(s => TimeSpan.FromSeconds(s)), _delays);
        Assert.False(File.Exists(path));
    }

    // Whoever answers in place of the site must not be able to finish an upload: the .dem would be deleted.
    [Theory]
    [InlineData("unsigned")]
    [InlineData("another nonce")]
    [InlineData("wrong key")]
    public async Task A_complete_answer_the_site_did_not_sign_is_retried_and_keeps_the_demo(string forgery)
    {
        var path = Demo("16", 10);
        var forged = 0;
        var handler = new FakeHandler
        {
            Answer = (seen, status) => !seen.Url.Contains("action=complete") || forged++ > 0 ? null : forgery switch
            {
                "unsigned" => """{"ok":true}""",
                "another nonce" => JsonSerializer.Serialize(new { signed = """{"ok":true}""", signature = RequestSigner.SignAnswer(FakeHandler.Token, "0123456789abcdef0123456789abcdef", status, """{"ok":true}""") }),
                _ => JsonSerializer.Serialize(new { signed = """{"ok":true}""", signature = RequestSigner.SignAnswer("flute_srv_other", seen.Nonce!, status, """{"ok":true}""") }),
            },
        };
        using var up = Make(handler);
        up.Enqueue("16", path, "{}");
        await Run(up);

        Assert.Equal(4, handler.Requests.Count);
        Assert.Equal([TimeSpan.FromSeconds(2)], _delays);
        Assert.Contains(_host.Logs, l => l.Contains("is not signed by the site"));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task A_signed_2xx_that_is_not_ok_is_a_refusal()
    {
        var path = Demo("17", 10);
        const string refusal = """{"ok":false,"errors":[{"code":"size_mismatch","message":"x"}]}""";
        var handler = new FakeHandler
        {
            Answer = (seen, status) => JsonSerializer.Serialize(new { signed = refusal, signature = RequestSigner.SignAnswer(FakeHandler.Token, seen.Nonce!, status, refusal) }),
        };
        using var up = Make(handler);
        up.Enqueue("17", path, "{}");
        await Run(up);

        Assert.Single(handler.Requests);
        Assert.True(File.Exists(path));
        Assert.Contains(_host.Logs, l => l.Contains("size_mismatch"));
    }

    [Fact]
    public async Task A_chunk_retry_resends_the_same_bytes()
    {
        var path = Demo("10", 1000);
        var handler = new FakeHandler(200, 500);
        using var up = Make(handler);
        up.Enqueue("10", path, "{}");
        await Run(up);

        var chunks = handler.Requests.Where(r => r.Url.Contains("action=chunk")).ToList();
        Assert.Equal(2, chunks.Count);
        Assert.Equal(chunks[0].Url, chunks[1].Url);
        Assert.Equal(chunks[0].Body, chunks[1].Body);
    }

    [Fact]
    public async Task A_complete_that_keeps_failing_restarts_from_init()
    {
        var path = Demo("11", 10);
        var handler = new FakeHandler(200, 200, 503, 503, 503, 503, 503, 503);
        using var up = Make(handler);
        up.Enqueue("11", path, "{}");
        await Run(up);

        var actions = handler.Requests.Select(r => HttpUtility.ParseQueryString(new Uri(r.Url).Query)["action"]).ToList();
        Assert.Equal(["init", "chunk", "complete", "complete", "complete", "complete", "complete", "complete", "init", "chunk", "complete"], actions);
        Assert.Equal("1", Form(handler.Requests[^1])["total_chunks"]);
    }

    [Fact]
    public async Task Missing_or_empty_demo_aborts_without_requests()
    {
        var empty = Demo("12", 0);
        var handler = new FakeHandler();
        using var up = Make(handler);
        up.Enqueue("12", empty, "{}");
        up.Enqueue("13", Path.Combine(_dir.Path, "13.dem"), "{}");
        await Run(up);

        Assert.Empty(handler.Requests);
        Assert.Contains(_host.Logs, l => l.Contains("demo file empty"));
        Assert.Contains(_host.Logs, l => l.Contains("open demo file"));
    }

    [Fact]
    public void Backlog_warns_past_5_and_errors_at_the_hard_cap_but_still_queues()
    {
        using var up = Make(new FakeHandler()); // worker not started
        for (var i = 0; i < 70; i++) up.Enqueue($"{i}", "x.dem", "{}");

        Assert.Equal(70, up.Jobs.Count);
        Assert.Contains(_host.Logs, l => l == "W [Demos] upload backlog: 6 jobs queued");
        Assert.Contains(_host.Logs, l => l.StartsWith("E [Demos] upload queue at hard cap (64)"));
    }

    [Fact]
    public void Status_matches_the_metamod_format()
    {
        using var up = Make(new FakeHandler());
        up.Enqueue("1729012345000001", "x.dem", "{}");
        var lines = up.Status(voiceCapture: true).ToList();

        Assert.Equal($"[Demos] queue=1 running=0 steam_ready=1 voice_capture=1 url={Site}", lines[0]);
        Assert.Equal("  uuid=1729012345000001 stage=init chunk=0 retries=0 waiting=0 bytes=0/0", lines[1]);
    }

    [Fact]
    public async Task Crash_recovery_resumes_pairs_and_drops_orphans_and_empty_recordings()
    {
        const string withPlayers = """{"voice":{"participants":[{"steamid64":"76561198000000001"}]}}""";
        const string noPlayers = """{"voice":{"participants":[]}}""";
        Demo("100", 10); File.WriteAllText(Path.Combine(_dir.Path, "100.json"), withPlayers);
        Demo("101", 10); // .dem without metadata
        Demo("102", 10); File.WriteAllText(Path.Combine(_dir.Path, "102.json"), noPlayers);
        Demo("103", 10); File.WriteAllText(Path.Combine(_dir.Path, "103.json"), "{broken");
        File.WriteAllText(Path.Combine(_dir.Path, "104.json"), withPlayers); // uploaded earlier: history
        foreach (var f in Directory.GetFiles(_dir.Path, "*.dem")) File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddMinutes(-5));

        var handler = new FakeHandler();
        using var up = Make(handler);
        up.ScanPending();

        Assert.Equal(["100", "103"], up.Jobs.Select(j => j.Uuid));
        Assert.Equal(withPlayers, up.Jobs[0].Payload);
        Assert.False(File.Exists(Path.Combine(_dir.Path, "101.dem")));
        Assert.False(File.Exists(Path.Combine(_dir.Path, "102.dem")));
        Assert.False(File.Exists(Path.Combine(_dir.Path, "102.json")));
        Assert.True(File.Exists(Path.Combine(_dir.Path, "104.json")));

        await Run(up);
        Assert.True(File.Exists(Path.Combine(_dir.Path, "100.json"))); // metadata stays as a record
        Assert.False(File.Exists(Path.Combine(_dir.Path, "100.dem")));
    }

    [Fact]
    public void Crash_recovery_keeps_empty_recordings_when_voice_capture_is_off()
    {
        Demo("200", 10);
        File.WriteAllText(Path.Combine(_dir.Path, "200.json"), """{"voice":{"enabled":false}}""");
        File.SetLastWriteTimeUtc(Path.Combine(_dir.Path, "200.dem"), DateTime.UtcNow.AddMinutes(-5));
        using var up = Make(new FakeHandler(), voice: false);
        up.ScanPending();
        Assert.Single(up.Jobs);
    }

    [Fact]
    public void Crash_recovery_does_nothing_with_uploads_disabled()
    {
        Demo("300", 10);
        using var up = new Uploader(DemoConfig.From("", ""), _dir.Path, _host, new FakeHandler());
        up.ScanPending();
        Assert.Empty(up.Jobs);
        Assert.True(File.Exists(Path.Combine(_dir.Path, "300.dem")));
    }

    [Fact]
    public async Task Settle_waits_for_a_stable_size_then_queues_or_discards()
    {
        var keep = Demo("400", 10);
        var drop = Demo("401", 10);
        using var up = Make(new FakeHandler());

        await up.SettleAsync(keep, discard: false, uploadOnTimeout: true, () => up.Enqueue("400", keep, "{}"));
        await up.SettleAsync(drop, discard: true, uploadOnTimeout: false, null);

        Assert.Single(up.Jobs);
        Assert.False(File.Exists(drop));
        Assert.Equal(Tunables.SettleStableSamples, _delays.Count(d => d == Tunables.SettleSample) / 2);
    }
}
