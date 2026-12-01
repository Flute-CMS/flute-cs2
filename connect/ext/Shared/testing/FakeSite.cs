using System.Net;
using System.Text;
using System.Text.Json;
using FluteConnect.Core.Http;

namespace FluteExtensions.Tests;

/// The site as the bridge sees it, for end-to-end tests: answers every request, sends the given actions for
/// one player in the first sync answer and records what the server sent. No network. Like the real site, it signs
/// every answer with the key of the token the tests configure, and a request without that key id gets a plain 401.
internal sealed class FakeSite(ulong player, params (string Action, string Args)[] actions) : HttpMessageHandler
{
    public const string Token = "flute_srv_x";

    private int _syncs;
    public List<JsonElement> Syncs { get; } = [];
    public List<JsonElement> Acks { get; } = [];

    /// Until every action is acked and `syncs` syncs arrived; the asserts that follow tell what is missing.
    public async Task Wait(int syncs = 1)
    {
        for (var i = 0; i < 200 && (Acks.Count < actions.Length || Syncs.Count < syncs); i++) await Task.Delay(50);
    }

    /// The acks by command id: the n-th action has id n, counted from 1, and claim token "t<n>".
    public Dictionary<int, JsonElement> AcksById()
    {
        lock (Syncs) return Acks.ToDictionary(a => a.GetProperty("id").GetInt32());
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Headers.Authorization is not null || !request.Headers.TryGetValues(RequestSigner.NonceHeader, out var nonces)
            || !request.Headers.TryGetValues(RequestSigner.KeyHeader, out var key) || key.Single() != RequestSigner.KeyId(Token))
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);

        var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken)).RootElement.Clone();
        var data = """{"results":[]}""";
        lock (Syncs)
        {
            if (body.TryGetProperty("acks", out var acks)) Acks.AddRange(acks.EnumerateArray());
            if (request.RequestUri!.AbsolutePath.EndsWith("/sync", StringComparison.Ordinal))
            {
                Syncs.Add(body);
                var commands = ++_syncs > 1 ? "" : string.Join(',', actions.Select((a, i) =>
                    $$$"""{"id":{{{i + 1}}},"claim_token":"t{{{i + 1}}}","kind":"action","command":null,"action":"{{{a.Action}}}","args":{{{a.Args}}},"player":{"identity":{"type":"steam","value":"{{{player}}}"},"name":"Neo"},"require_online":false,"delay":0,"expires_at":null,"attempt":1}"""));
                data = $$"""{"server_id":3,"server_time":"2026-09-23T12:00:00+00:00","next_sync":3,"maintenance":false,"events":{"accepted":0,"duplicates":0,"rejected":[]},"commands":[{{commands}}],"data":{},"menu_enabled":true,"menu_version":"b1946ac9e5f1"}""";
            }
        }

        var answer = $$"""{"data":{{data}},"meta":{},"errors":[]}""";
        answer = JsonSerializer.Serialize(new { signed = answer, signature = RequestSigner.SignAnswer(Token, nonces.Single(), 200, answer) });
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer, Encoding.UTF8, "application/json") };
    }
}
