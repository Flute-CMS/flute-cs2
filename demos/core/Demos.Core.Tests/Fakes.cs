using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using FluteConnect.Core.Http;

namespace Demos.Core.Tests;

/// Records what the core asks the "engine" to do. NextFrame runs inline.
internal sealed class FakeHost : IDemoHost
{
    public List<LivePlayer> Players { get; } = [];
    public List<string> Commands { get; } = [];
    public ConcurrentQueue<string> Logs { get; } = new();
    public List<int> Heard { get; } = [];
    public (int, int) Scores { get; set; } = (13, 11);
    public (int, bool) Round { get; set; } = (1, false);
    /// The map is unloading: reading the game's entities now would crash the server.
    public bool MapGone { get; set; }

    public string MapName => "de_dust2";
    public string? MatchId { get; set; }
    public void Info(string message) => Logs.Enqueue("I " + message);
    public void Warn(string message) => Logs.Enqueue("W " + message);
    public void Error(string message) => Logs.Enqueue("E " + message);
    public IReadOnlyList<LivePlayer> GetPlayers() => MapGone ? throw new InvalidOperationException("players read after the map ended") : Players;
    public (int Ct, int T) GetScores() => MapGone ? throw new InvalidOperationException("score read after the map ended") : Scores;
    public (int RoundNum, bool Warmup) GetRoundState() => Round;
    public void ServerCommand(string command) => Commands.Add(command);
    public void NextFrame(Action action) => action();
    public void MakeSourceTvHear(int slot) => Heard.Add(slot);

    public static LivePlayer Player(int slot, ulong steamId, string name, int team = 3)
        => new(slot, steamId, name, team, new PlayerStats(5, 2, 1, 412, 4700, 0, 1500, 72, 3, 0, 2400, 44, 2));
}

/// `Signed`: the request named the key of FakeHandler.Token and its signature covers the exact target and body.
internal sealed record SeenRequest(string Url, string? ContentType, bool Signed, string? Nonce, byte[] Body);

/// The site's demo route: answers each request with the next scripted status (or 200 when the script runs out),
/// signed for the request's nonce like LinkGuard does. A request it cannot verify gets the one unsigned answer, a
/// 401. `answer` replaces the whole HTTP answer for a test that forges one.
internal sealed class FakeHandler(params int[] script) : HttpMessageHandler
{
    public const string Token = "secret";
    private readonly Queue<int> _script = new(script);
    public List<SeenRequest> Requests { get; } = [];
    public Func<SeenRequest, int, string?>? Answer { get; init; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
        string? Header(string name) => request.Headers.TryGetValues(name, out var v) ? v.Single() : null;
        var nonce = Header(RequestSigner.NonceHeader);
        var signed = request.Headers.Authorization is null && !request.Headers.Contains("X-API-KEY") && nonce is not null
            && Header(RequestSigner.KeyHeader) == RequestSigner.KeyId(Token)
            && long.TryParse(Header(RequestSigner.TimestampHeader), out var ts)
            && Header(RequestSigner.SignatureHeader) == RequestSigner.Sign(Token, ts, "POST", request.RequestUri!.PathAndQuery, body, nonce);
        var seen = new SeenRequest(request.RequestUri!.ToString(), request.Content?.Headers.ContentType?.ToString(), signed, nonce, body);
        lock (Requests) Requests.Add(seen);

        var status = _script.Count > 0 ? _script.Dequeue() : 200;
        if (status < 0) throw new HttpRequestException("connection refused");
        if (!signed) return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        var inner = status is >= 200 and < 300 ? """{"ok":true}""" : """{"ok":false,"errors":[{"code":"refused","message":"x"}]}""";
        var text = Answer?.Invoke(seen, status)
            ?? JsonSerializer.Serialize(new { signed = inner, signature = RequestSigner.SignAnswer(Token, nonce!, status, inner) });
        return new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
    }
}

internal sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "demos-tests-" + Guid.NewGuid().ToString("N"));
    public TempDir() => Directory.CreateDirectory(Path);
    public void Dispose() { try { Directory.Delete(Path, true); } catch (IOException) { } }
}
