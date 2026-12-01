using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluteConnect.Core.Http;

namespace Demos.Core;

/// The Metamod tunables (demos.cpp), shared by every framework. docs/demos/README.md lists them.
public static class Tunables
{
    public const int ChunkSize = 2 * 1024 * 1024;
    public static readonly TimeSpan HttpIdleTimeout = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan HttpAbsoluteTimeout = TimeSpan.FromSeconds(120);
    public const int MaxRetriesPerStep = 5;
    public static readonly TimeSpan RetryRoundPause = TimeSpan.FromSeconds(120);
    public static readonly int[] BackoffSeconds = [2, 5, 15, 30, 60];
    public const int QueueWarnThreshold = 5;
    public const int QueueHardCap = 64;
    public const int SettleStableSamples = 3;
    public static readonly TimeSpan SettleSample = TimeSpan.FromMilliseconds(250);
    public static readonly TimeSpan SettleTimeout = TimeSpan.FromSeconds(180);
}

public enum UploadStage { Init, Chunk, Complete, Done }

/// One queued demo. The worker mutates it; demos_status reads it from the game thread — a torn read
/// of a counter only affects one status line, so there is no lock.
public sealed class UploadJob(string uuid, string demoPath, string payload)
{
    public string Uuid { get; } = uuid;
    public string DemoPath { get; } = demoPath;
    public string Payload { get; } = payload;
    public UploadStage Stage { get; internal set; }
    public int Chunk { get; internal set; }
    public int Retries { get; internal set; }
    public bool Waiting { get; internal set; }
    public long BytesUploaded { get; internal set; }
    public long TotalSize { get; internal set; }
}

/// Sequential init → chunk[0..N-1] → complete uploader (docs/demos/reference.md). One request in flight,
/// one worker task, never the game thread: HttpClient needs no main-thread pumping, unlike ISteamHTTP.
public sealed class Uploader : IDisposable
{
    private readonly DemoConfig _config;
    private readonly string _demoDir;
    private readonly IDemoHost _log;
    private readonly HttpClient _http;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly RequestSigner _signer = new();
    private readonly List<UploadJob> _jobs = [];
    private readonly SemaphoreSlim _signal = new(0);
    private readonly CancellationTokenSource _cts = new();
    private Task? _worker;
    private volatile bool _running;

    public Uploader(DemoConfig config, string demoDir, IDemoHost log,
        HttpMessageHandler? handler = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _config = config;
        _demoDir = demoDir;
        _log = log;
        // Redirects are not followed: a 3xx is terminal, as with ISteamHTTP. Timeouts are per request
        // (Send), so the client-wide one is off.
        _http = new HttpClient(handler ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            ConnectTimeout = Tunables.HttpIdleTimeout,
        }) { Timeout = Timeout.InfiniteTimeSpan };
        _delay = delay ?? Task.Delay;
    }

    public void Start() => _worker ??= Task.Run(WorkerAsync);

    /// Test hook: completes when the queue is empty and nothing is running.
    internal async Task DrainAsync()
    {
        while (true)
        {
            lock (_jobs) if (_jobs.Count == 0 && !_running) return;
            await Task.Delay(5).ConfigureAwait(false);
        }
    }

    internal IReadOnlyList<UploadJob> Jobs { get { lock (_jobs) return [.. _jobs]; } }

    public void Enqueue(string uuid, string demoPath, string payload)
    {
        int count;
        lock (_jobs)
        {
            count = _jobs.Count;
            _jobs.Add(new UploadJob(uuid, demoPath, payload));
        }

        if (count >= Tunables.QueueHardCap)
            _log.Error($"[Demos] upload queue at hard cap ({Tunables.QueueHardCap}) — job uuid={uuid} queued anyway, demos dir may bloat");
        else if (count >= Tunables.QueueWarnThreshold)
            _log.Warn($"[Demos] upload backlog: {count + 1} jobs queued");
        _signal.Release();
    }

    public IEnumerable<string> Status(bool voiceCapture)
    {
        var jobs = Jobs;
        // steam_ready stays in the line for scrapers written against the Metamod build; HttpClient
        // does not depend on the Steam login, so it is always 1 here.
        yield return $"[Demos] queue={jobs.Count} running={(_running ? 1 : 0)} steam_ready=1 voice_capture={(voiceCapture ? 1 : 0)} url={(_config.UploadsEnabled ? _config.Site : "(disabled)")}";
        foreach (var j in jobs)
            yield return $"  uuid={j.Uuid} stage={StageName(j.Stage)} chunk={j.Chunk} retries={j.Retries} waiting={(j.Waiting ? 1 : 0)} bytes={j.BytesUploaded}/{j.TotalSize}";
    }

    internal static string StageName(UploadStage s) => s switch
    {
        UploadStage.Init => "init",
        UploadStage.Chunk => "chunk",
        UploadStage.Complete => "complete",
        _ => "done",
    };

    public void Dispose()
    {
        // In-flight requests are cancelled; demos stay on disk and resume on the next load.
        _cts.Cancel();
        try { _worker?.Wait(TimeSpan.FromSeconds(2)); } catch (AggregateException) { }
        // ponytail: _cts/_signal are not disposed — a settle task may still observe them after unload,
        // and neither holds a timer or a handle.
        _http.Dispose();
    }

    // ------------------------------------------------------------------ settle

    /// The engine flushes and closes the .dem a moment AFTER tv_stoprecord: wait for the size to hold
    /// steady before measuring total_size, or `complete` fails on a size mismatch forever.
    public void EnqueueWhenClosed(string uuid, string demoPath, string payload)
        => _ = Task.Run(() => SettleAsync(demoPath, discard: false, uploadOnTimeout: true, () => Enqueue(uuid, demoPath, payload)));

    /// A discarded recording is deleted after the engine closed it — deleting earlier is useless, the
    /// engine recreates the file when the queued tv_stoprecord runs.
    public void DiscardWhenClosed(string demoPath)
        => _ = Task.Run(() => SettleAsync(demoPath, discard: true, uploadOnTimeout: false, null));

    internal async Task SettleAsync(string path, bool discard, bool uploadOnTimeout, Action? ready)
    {
        var ct = _cts.Token;
        var deadline = DateTime.UtcNow + Tunables.SettleTimeout;
        long last = -1;
        var stable = 0;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var info = new FileInfo(path);
                var size = info.Exists ? info.Length : -1;
                stable = size > 0 && size == last ? stable + 1 : 0;
                last = size;
                var timedOut = DateTime.UtcNow >= deadline;

                if (stable >= Tunables.SettleStableSamples || timedOut)
                {
                    if (discard)
                    {
                        TryDelete(path);
                    }
                    else if (size <= 0)
                    {
                        _log.Error($"[Demos] demo file missing or empty after stop: {path}");
                    }
                    else if (timedOut && !uploadOnTimeout)
                    {
                        _log.Warn($"[Demos] {path} is still being written; it will be picked up on the next plugin load");
                    }
                    else
                    {
                        if (timedOut)
                            _log.Error($"[Demos] demo still growing after {(int)Tunables.SettleTimeout.TotalSeconds}s — uploading {size} bytes as-is");
                        ready?.Invoke();
                    }
                    return;
                }

                await _delay(Tunables.SettleSample, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _log.Error($"[Demos] settle failed for {path}: {ex.Message}"); }
    }

    // ------------------------------------------------------------------ crash recovery

    /// Re-enqueues every <uuid>.dem + <uuid>.json pair left by a crash, a failed upload or an unload.
    /// Same rules as the Metamod ScanPending: a .dem without .json is deleted, and so is a pair whose
    /// metadata never saw a real player (voice capture on only — the participant list is the signal).
    public void ScanPending()
    {
        if (!_config.UploadsEnabled || !Directory.Exists(_demoDir)) return;

        int resumed = 0, dropped = 0;
        foreach (var demoPath in Directory.EnumerateFiles(_demoDir, "*.dem").Order(StringComparer.Ordinal))
        {
            var uuid = Path.GetFileNameWithoutExtension(demoPath);
            var jsonPath = Path.Combine(_demoDir, uuid + ".json");
            if (!File.Exists(jsonPath))
            {
                TryDelete(demoPath);
                dropped++;
                continue;
            }

            string body;
            try { body = File.ReadAllText(jsonPath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }

            if (_config.VoiceCapture && !SawRealPlayers(body))
            {
                TryDelete(demoPath);
                TryDelete(jsonPath);
                dropped++;
                continue;
            }

            // Written in the last seconds (a hot reload right after tv_stoprecord): let it settle first.
            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(demoPath) < TimeSpan.FromSeconds(5))
                _ = Task.Run(() => SettleAsync(demoPath, discard: false, uploadOnTimeout: false, () => Enqueue(uuid, demoPath, body)));
            else
                Enqueue(uuid, demoPath, body);
            resumed++;
        }

        if (resumed > 0) _log.Info($"[Demos] resumed {resumed} pending upload(s) on startup");
        if (dropped > 0) _log.Info($"[Demos] removed {dropped} orphaned demo file(s) with no metadata");
    }

    internal static bool SawRealPlayers(string metadata)
    {
        try
        {
            return JsonNode.Parse(metadata)?["voice"]?["participants"] is JsonArray { Count: > 0 };
        }
        catch (JsonException)
        {
            return true; // unreadable metadata is not ours to throw away
        }
    }

    private void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log.Warn($"[Demos] cannot delete {path}: {ex.Message}"); }
    }

    // ------------------------------------------------------------------ worker

    private async Task WorkerAsync()
    {
        var ct = _cts.Token;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                UploadJob? job;
                lock (_jobs) job = _jobs.Count > 0 ? _jobs[0] : null;
                if (job is null)
                {
                    await _signal.WaitAsync(ct).ConfigureAwait(false);
                    continue;
                }

                _running = true;
                try { await RunJobAsync(job, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
                catch (Exception ex) { _log.Error($"[Demos] upload aborted ({ex.Message}) uuid={job.Uuid} after {job.Retries} retries"); }

                lock (_jobs) _jobs.Remove(job);
                _running = false;
            }
        }
        catch (OperationCanceledException) { }
        finally { _running = false; }
    }

    private async Task RunJobAsync(UploadJob job, CancellationToken ct)
    {
        var started = DateTime.UtcNow;
        FileStream src;
        try
        {
            src = new FileStream(job.DemoPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Abort(job, "open demo file");
            return;
        }

        await using var _ = src.ConfigureAwait(false);
        job.TotalSize = src.Length;
        if (job.TotalSize <= 0)
        {
            Abort(job, "demo file empty");
            return;
        }

        job.Stage = UploadStage.Init;
        job.Retries = 0;
        job.Chunk = 0;
        job.BytesUploaded = 0;
        var buffer = new byte[Tunables.ChunkSize];
        var baseUrl = _config.Site;

        while (true)
        {
            int status;
            var read = 0;
            switch (job.Stage)
            {
                case UploadStage.Init:
                    status = await PostAsync(baseUrl + "?action=init", Form(
                        ("upload_id", job.Uuid),
                        ("json_data", job.Payload),
                        ("total_size", job.TotalSize.ToString(System.Globalization.CultureInfo.InvariantCulture))), ct).ConfigureAwait(false);
                    break;

                case UploadStage.Chunk:
                    // Seek to the chunk we owe: a retry re-reads exactly the same bytes.
                    src.Seek((long)job.Chunk * Tunables.ChunkSize, SeekOrigin.Begin);
                    read = await ReadFullAsync(src, buffer, ct).ConfigureAwait(false);
                    if (read == 0)
                    {
                        job.Stage = UploadStage.Complete;
                        job.Retries = 0;
                        continue;
                    }

                    status = await PostAsync($"{baseUrl}?action=chunk&upload_id={job.Uuid}&chunk={job.Chunk}",
                        new ActivityContent(buffer.AsMemory(0, read), "application/octet-stream"), ct).ConfigureAwait(false);
                    break;

                case UploadStage.Complete:
                    status = await PostAsync(baseUrl + "?action=complete", Form(
                        ("upload_id", job.Uuid),
                        ("total_chunks", job.Chunk.ToString(System.Globalization.CultureInfo.InvariantCulture))), ct).ConfigureAwait(false);
                    break;

                default:
                    return;
            }

            if (status is >= 200 and < 300)
            {
                job.Retries = 0;
                switch (job.Stage)
                {
                    case UploadStage.Init:
                        job.Stage = UploadStage.Chunk;
                        break;
                    case UploadStage.Chunk:
                        job.BytesUploaded += read;
                        job.Chunk++;
                        break;
                    case UploadStage.Complete:
                        job.Stage = UploadStage.Done;
                        await src.DisposeAsync().ConfigureAwait(false);
                        TryDelete(job.DemoPath);
                        _log.Info($"[Demos] upload OK uuid={job.Uuid} bytes={job.BytesUploaded} in {(long)(DateTime.UtcNow - started).TotalSeconds}s (chunks={job.Chunk})");
                        return;
                }
                continue;
            }

            // 5xx, network errors, timeouts and answers the site did not sign are transient; anything else
            // (4xx, 3xx, a refusal) is terminal — retrying a bad token will not help. The demo stays on disk
            // for the next plugin load.
            if (status >= 0 && status < 500)
            {
                Abort(job, $"{StageName(job.Stage)} http={status} (terminal)");
                return;
            }

            await WaitForRetryAsync(job, status, ct).ConfigureAwait(false);
        }
    }

    /// 2/5/15/30/60 s, then a 120 s pause and a new round, for as long as the server runs. A `complete`
    /// that keeps failing restarts the upload from `init` (an idempotent backend repairs itself).
    internal async Task WaitForRetryAsync(UploadJob job, int status, CancellationToken ct)
    {
        var why = StageName(job.Stage);
        TimeSpan delay;
        if (job.Retries >= Tunables.MaxRetriesPerStep)
        {
            job.Retries = 0;
            if (job.Stage == UploadStage.Complete)
            {
                job.Stage = UploadStage.Init;
                job.Chunk = 0;
                job.BytesUploaded = 0;
            }
            delay = Tunables.RetryRoundPause;
            _log.Error($"[Demos] upload still failing; parking for {(int)delay.TotalSeconds}s ({why}, http={status}) uuid={job.Uuid} stage={StageName(job.Stage)}");
        }
        else
        {
            delay = TimeSpan.FromSeconds(Tunables.BackoffSeconds[job.Retries]);
            job.Retries++;
            _log.Error($"[Demos] upload retry {job.Retries}/{Tunables.MaxRetriesPerStep} in {(int)delay.TotalSeconds}s ({why}, http={status}) uuid={job.Uuid} stage={why}");
        }

        job.Waiting = true;
        try { await _delay(delay, ct).ConfigureAwait(false); }
        finally { job.Waiting = false; }
    }

    private void Abort(UploadJob job, string why)
    {
        job.Stage = UploadStage.Done;
        _log.Error($"[Demos] upload aborted ({why}) uuid={job.Uuid} after {job.Retries} retries");
    }

    private static async Task<int> ReadFullAsync(FileStream src, byte[] buffer, CancellationToken ct)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var n = await src.ReadAsync(buffer.AsMemory(total), ct).ConfigureAwait(false);
            if (n == 0) break;
            total += n;
        }
        return total;
    }

    /// Form-urlencoded like ISteamHTTP's GetOrPostParameter (PHP reads it from $_POST).
    private static ActivityContent Form(params (string Key, string Value)[] fields)
    {
        using var form = new FormUrlEncodedContent(fields.Select(f => new KeyValuePair<string, string>(f.Key, f.Value)));
        return new ActivityContent(form.ReadAsByteArrayAsync().GetAwaiter().GetResult(), "application/x-www-form-urlencoded");
    }

    /// Returns the HTTP status of an answer the site signed, -1 for a network error, a timeout or an answer
    /// nobody proved came from the site, and 0 for a signed 2xx that is not {"ok":true}. Timeouts match
    /// ISteamHTTP's: 30 s without bytes moving (idle timer re-armed while the body streams), 120 s absolute.
    private async Task<int> PostAsync(string url, ActivityContent content, CancellationToken ct)
    {
        using var absolute = CancellationTokenSource.CreateLinkedTokenSource(ct);
        absolute.CancelAfter(Tunables.HttpAbsoluteTimeout);
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(absolute.Token);
        idle.CancelAfter(Tunables.HttpIdleTimeout);
        content.Progress = () => idle.CancelAfter(Tunables.HttpIdleTimeout);

        // Signed over the exact bytes and request target sent; the token itself never travels. A retry is a
        // new request with its own timestamp and nonce.
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
        var nonce = RequestSigner.NewNonce();
        var ts = _signer.NextTimestamp();
        request.Headers.Add(RequestSigner.KeyHeader, RequestSigner.KeyId(_config.Token));
        request.Headers.Add(RequestSigner.NonceHeader, nonce);
        request.Headers.Add(RequestSigner.TimestampHeader, ts.ToString(CultureInfo.InvariantCulture));
        request.Headers.Add(RequestSigner.SignatureHeader,
            RequestSigner.Sign(_config.Token, ts, "POST", new Uri(url).PathAndQuery, content.Body.Span, nonce));
        try
        {
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, idle.Token).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            var text = await ReadBoundedAsync(response.Content, idle.Token).ConfigureAwait(false);
            var answer = OpenSigned(text, nonce, status);
            // Anybody can get the site to sign a 401 or a 429 for this nonce: a pause, not a refusal of the upload.
            if (answer is not null && status is 401 or 429)
            {
                _log.Warn($"[Demos] the site answered {new Uri(url).Query} with http={status}: retrying later");
                return -1;
            }

            if (answer is null)
            {
                // The site has no key to sign with for a token it does not know: that one answer is a bare 401.
                if (status == 401) return 401;
                _log.Warn($"[Demos] the answer to {new Uri(url).Query} is not signed by the site (http={status}): treated as a network failure");
                return -1;
            }

            if (answer["ok"]?.GetValueKind() == JsonValueKind.True) return status;
            var reason = answer["errors"] is JsonArray { Count: > 0 } errors && errors[0] is JsonObject first ? first["code"]?.ToString() : null;
            _log.Error($"[Demos] the site refused {new Uri(url).Query}: {reason ?? "no reason"} (http={status})");
            return status is >= 200 and < 300 ? 0 : status;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return -1;
        }
        catch (HttpRequestException)
        {
            return -1;
        }
    }

    /// The site's own answer, or null when it is not signed for this request's nonce (PROTOCOL.md, signed answers).
    private JsonObject? OpenSigned(string text, string nonce, int status)
    {
        try
        {
            if (JsonNode.Parse(text) is JsonObject { } outer
                && outer["signed"]?.GetValueKind() == JsonValueKind.String && outer["signature"]?.GetValueKind() == JsonValueKind.String
                && RequestSigner.VerifyAnswer(_config.Token, nonce, status, outer["signed"]!.GetValue<string>(), outer["signature"]!.GetValue<string>()))
                return JsonNode.Parse(outer["signed"]!.GetValue<string>()) as JsonObject ?? [];
        }
        catch (JsonException)
        {
        }
        return null;
    }

    /// An answer is a short JSON envelope; anything longer is not one and is cut rather than buffered.
    private static async Task<string> ReadBoundedAsync(HttpContent content, CancellationToken ct)
    {
        const int Limit = 64 * 1024;
        var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var _ = stream.ConfigureAwait(false);
        var buffer = new byte[Limit];
        var total = 0;
        int n;
        while (total < Limit && (n = await stream.ReadAsync(buffer.AsMemory(total), ct).ConfigureAwait(false)) > 0) total += n;
        return Encoding.UTF8.GetString(buffer, 0, total);
    }
}

/// A body streamed in 64 KiB slices, reporting progress so the idle timeout only fires on a stall.
internal sealed class ActivityContent : HttpContent
{
    private const int Slice = 64 * 1024;
    private readonly ReadOnlyMemory<byte> _body;

    public ActivityContent(ReadOnlyMemory<byte> body, string contentType)
    {
        _body = body;
        Headers.ContentType = new MediaTypeHeaderValue(contentType);
    }

    public Action? Progress { get; set; }

    public ReadOnlyMemory<byte> Body => _body;

    protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context)
        => SerializeToStreamAsync(stream, context, CancellationToken.None);

    protected override async Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context, CancellationToken cancellationToken)
    {
        for (var offset = 0; offset < _body.Length; offset += Slice)
        {
            await stream.WriteAsync(_body.Slice(offset, Math.Min(Slice, _body.Length - offset)), cancellationToken).ConfigureAwait(false);
            Progress?.Invoke();
        }
    }

    protected override bool TryComputeLength(out long length)
    {
        length = _body.Length;
        return true;
    }
}
