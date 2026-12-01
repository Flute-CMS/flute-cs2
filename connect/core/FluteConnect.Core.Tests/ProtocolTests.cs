using System.Net;
using System.Text;
using System.Text.Json;
using FluteConnect.Core.Config;
using FluteConnect.Core.Http;
using FluteConnect.Core.Protocol;

namespace FluteConnect.Core.Tests;

public class SignerTests
{
    private const string Token = "flute_srv_000000000000000000000000000000000000000000000000";

    private const string Nonce = "0123456789abcdef0123456789abcdef";

    [Fact]
    public void Key_id_and_signature_match_the_protocol_test_vectors()
    {
        Assert.Equal("198d655d2b718c74ee009a316dccfb17", RequestSigner.KeyId(Token));
        Assert.Equal("sha256=509dbb33cb45c3632c295cbc3d9aed2784d5184729aa4210a11be4aa8aa88a29",
            RequestSigner.Sign(Token, 1790000000000, "POST", "/api/v1/link/sync", "{}"u8, Nonce));
    }

    [Fact]
    public void Body_path_and_nonce_are_bound_into_the_signature()
    {
        var a = RequestSigner.Sign(Token, 1, "POST", "/api/v1/link/sync", "{}"u8, Nonce);
        Assert.NotEqual(a, RequestSigner.Sign(Token, 1, "POST", "/api/v1/link/sync", "{ }"u8, Nonce));
        Assert.NotEqual(a, RequestSigner.Sign(Token, 1, "POST", "/api/v1/link/events", "{}"u8, Nonce));
        Assert.NotEqual(a, RequestSigner.Sign(Token, 2, "POST", "/api/v1/link/sync", "{}"u8, Nonce));
        Assert.NotEqual(a, RequestSigner.Sign(Token, 1, "POST", "/api/v1/link/sync", "{}"u8, "1123456789abcdef0123456789abcdef"));
    }

    [Fact]
    public void Answer_signature_matches_the_protocol_test_vector()
    {
        const string nonce = "0123456789abcdef0123456789abcdef", signed = """{"ok":true,"data":{}}""";
        const string signature = "sha256=62e84f9e7f19ab2ae80abdd78c0f2841f5f5571eedec5f5091028e4b16a20edd";

        Assert.Equal(signature, RequestSigner.SignAnswer(Token, nonce, 200, signed));
        Assert.True(RequestSigner.VerifyAnswer(Token, nonce, 200, signed, signature));
        Assert.False(RequestSigner.VerifyAnswer(Token, nonce, 500, signed, signature));
        Assert.False(RequestSigner.VerifyAnswer(Token, nonce, 200, signed, "sha256=62e8"));
        Assert.NotEqual(RequestSigner.NewNonce(), RequestSigner.NewNonce());
        Assert.Matches("^[0-9a-f]{32}$", RequestSigner.NewNonce());
    }

    [Fact]
    public void Timestamps_strictly_increase_within_one_millisecond()
    {
        var signer = new RequestSigner(() => 1000);
        Assert.Equal(1000, signer.NextTimestamp());
        Assert.Equal(1001, signer.NextTimestamp());
        Assert.Equal(1002, signer.NextTimestamp());
    }
}

public class BackoffTests
{
    [Fact]
    public void Grows_exponentially_within_jitter_bounds_and_caps()
    {
        var b = new Backoff(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(60), new Random(1));
        double[] windows = [2, 4, 8, 16, 32, 60, 60];
        foreach (var w in windows)
        {
            var d = b.Next().TotalSeconds;
            Assert.InRange(d, w / 2, w);
        }
    }

    [Fact]
    public void Retry_after_is_a_floor_but_never_beyond_max()
    {
        var b = new Backoff(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(30));
        Assert.Equal(20, b.Next(TimeSpan.FromSeconds(20)).TotalSeconds);
        Assert.Equal(30, b.Next(TimeSpan.FromSeconds(300)).TotalSeconds);
        b.Reset();
        Assert.Equal(0, b.Failures);
    }
}

public class ApiClientTests
{
    /// `respond` gives the plain answer; the handler signs it as the site does unless `sign` is false.
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond, bool sign = true) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Body)> Seen { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Seen.Add((request, request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct)));
            var response = respond(request);
            if (!sign) return response;
            using (response)
                return SiteAnswer.Signed(request, response.StatusCode, await response.Content.ReadAsStringAsync(ct), "flute_srv_abc");
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode code, string body) => SiteAnswer.Json(code, body);

    private static ConnectConfig Config() => new() { Url = "https://example.com/flute/", Token = "flute_srv_abc" };

    [Fact]
    public async Task Sync_unwraps_the_envelope_and_reads_snake_case_commands()
    {
        var handler = new Handler(_ => Json(HttpStatusCode.OK, """
            {"data":{"server_id":3,"next_sync":5,"commands":[
              {"id":19,"claim_token":"4c","kind":"action","action":"notify.player","args":{"title":"VIP"},
               "player":{"identity":{"type":"steam","value":"76561198000000001"},"name":"P"},
               "require_online":true,"delay":0,"expires_at":"2026-09-24T12:00:00+00:00","attempt":1}],
             "menu_version":"b19"},"meta":{},"errors":[]}
            """));
        using var client = new FluteApiClient(Config(), "test", handler);

        var res = await client.SyncAsync(new SyncRequest(), CancellationToken.None);

        Assert.Equal(3, res.ServerId);
        Assert.Equal(5, res.NextSync);
        var cmd = Assert.Single(res.Commands);
        Assert.Equal(19, cmd.Id);
        Assert.Equal(76561198000000001UL, cmd.SteamId);
        Assert.True(cmd.RequireOnline);
        Assert.Equal(new DateTimeOffset(2026, 9, 24, 12, 0, 0, TimeSpan.Zero), cmd.ExpiresAt);

        var (request, body) = Assert.Single(handler.Seen);
        Assert.Equal("https://example.com/flute/api/v1/link/sync", request.RequestUri!.ToString());
        Assert.Null(request.Headers.Authorization);
        Assert.Contains("\"max_players\":", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Requests_sign_the_full_request_target_including_subfolder()
    {
        var handler = new Handler(_ => Json(HttpStatusCode.OK, """{"data":{"accepted":1},"meta":{},"errors":[]}"""));
        using var client = new FluteApiClient(Config(), "test", handler, new RequestSigner(() => 1790000000000));

        await client.SendEventsAsync([new GameEvent { Type = "x" }], CancellationToken.None);

        var (request, body) = Assert.Single(handler.Seen);
        Assert.Equal("1790000000000", request.Headers.GetValues(RequestSigner.TimestampHeader).Single());
        var expected = RequestSigner.Sign("flute_srv_abc", 1790000000000, "POST", "/flute/api/v1/link/events", Encoding.UTF8.GetBytes(body),
            request.Headers.GetValues(RequestSigner.NonceHeader).Single());
        Assert.Equal(expected, request.Headers.GetValues(RequestSigner.SignatureHeader).Single());
    }

    private const string Sync = """{"data":{"server_id":3,"commands":[{"id":19,"kind":"raw","command":"say hi"}]},"meta":{},"errors":[]}""";

    /// A signed answer with the nonce or the key of a test's choosing: a forgery.
    private static HttpResponseMessage Signed(HttpRequestMessage request, HttpStatusCode code, string body, string? nonce = null, string token = "flute_srv_abc")
    {
        nonce ??= request.Headers.GetValues(RequestSigner.NonceHeader).Single();
        return Json(code, JsonSerializer.Serialize(new { signed = body, signature = RequestSigner.SignAnswer(token, nonce, (int)code, body) }));
    }

    [Fact]
    public async Task The_token_never_leaves_the_server()
    {
        var handler = new Handler(_ => Json(HttpStatusCode.OK, Sync));
        using var client = new FluteApiClient(Config(), "test", handler, new RequestSigner(() => 1790000000000));

        await client.SyncAsync(new SyncRequest(), CancellationToken.None);

        var (request, body) = Assert.Single(handler.Seen);
        Assert.Null(request.Headers.Authorization);
        Assert.DoesNotContain("flute_srv_abc", string.Join('\n', request.Headers.Select(h => string.Join(',', h.Value))), StringComparison.Ordinal);
        Assert.Equal(RequestSigner.KeyId("flute_srv_abc"), request.Headers.GetValues(RequestSigner.KeyHeader).Single());
        var nonce = request.Headers.GetValues(RequestSigner.NonceHeader).Single();
        Assert.Equal(RequestSigner.Sign("flute_srv_abc", 1790000000000, "POST", "/flute/api/v1/link/sync", Encoding.UTF8.GetBytes(body), nonce),
            request.Headers.GetValues(RequestSigner.SignatureHeader).Single());
    }

    [Fact]
    public async Task A_signed_401_or_429_is_an_error_of_its_own_status()
    {
        foreach (var (status, code) in new[] { (HttpStatusCode.Unauthorized, "invalid_signature"), (HttpStatusCode.TooManyRequests, "too_many_requests") })
        {
            var handler = new Handler(_ => Json(status, $$"""{"data":null,"meta":{},"errors":[{"code":"{{code}}","message":"x"}]}"""));
            using var client = new FluteApiClient(Config(), "test", handler);
            var ex = await Assert.ThrowsAsync<FluteApiException>(() => client.SyncAsync(new SyncRequest(), CancellationToken.None));
            Assert.Equal((status, code), (ex.Status!.Value, ex.Code));
            Assert.Null(handler.Seen[0].Request.Headers.Authorization);
        }
    }

    [Fact]
    public async Task Signed_answers_are_verified_then_read_and_every_request_has_its_own_nonce()
    {
        var handler = new Handler(r => r.RequestUri!.AbsolutePath.EndsWith("/sync", StringComparison.Ordinal)
            ? Json(HttpStatusCode.OK, Sync)
            : Json(HttpStatusCode.UnprocessableEntity, """{"data":null,"meta":{},"errors":[{"code":"link_code_invalid","message":"x"}]}"""));
        using var client = new FluteApiClient(Config(), "test", handler);

        Assert.Equal(19, (await client.SyncAsync(new SyncRequest(), CancellationToken.None)).Commands.Single().Id);
        await client.SyncAsync(new SyncRequest(), CancellationToken.None);
        var ex = await Assert.ThrowsAsync<FluteApiException>(() => client.LinkAccountAsync(
            new LinkAccountRequest { Identity = Identity.Steam(76561198000000001), Code = "X" }, CancellationToken.None));

        Assert.Equal("link_code_invalid", ex.Code);
        Assert.Equal(3, handler.Seen.Select(s => s.Request.Headers.GetValues(RequestSigner.NonceHeader).Single()).Distinct().Count());
    }

    [Theory]
    [InlineData("unsigned")]
    [InlineData("wrong key")]
    [InlineData("another nonce")]
    [InlineData("body changed")]
    public async Task An_answer_without_a_valid_signature_is_a_network_failure(string forgery)
    {
        var handler = new Handler(r => forgery switch
        {
            "unsigned" => Json(HttpStatusCode.OK, Sync),
            "wrong key" => Signed(r, HttpStatusCode.OK, Sync, token: "flute_srv_other"),
            "another nonce" => Signed(r, HttpStatusCode.OK, Sync, nonce: "0123456789abcdef0123456789abcdef"),
            _ => Json(HttpStatusCode.OK, JsonSerializer.Serialize(new
            {
                signed = Sync.Replace("say hi", "quit"),
                signature = RequestSigner.SignAnswer("flute_srv_abc", r.Headers.GetValues(RequestSigner.NonceHeader).Single(), 200, Sync),
            })),
        }, sign: false);
        using var client = new FluteApiClient(Config(), "test", handler);

        var ex = await Assert.ThrowsAsync<FluteApiException>(() => client.SyncAsync(new SyncRequest(), CancellationToken.None));

        Assert.Equal(("unsigned_answer", (HttpStatusCode?)null, true), (ex.Code, ex.Status, ex.Transient));
    }

    [Fact]
    public async Task A_plain_401_is_the_key_being_unknown_to_the_site()
    {
        var unauthorized = new Handler(_ => Json(HttpStatusCode.Unauthorized, """{"data":null,"meta":{},"errors":[{"code":"anything","message":"x"}]}"""), sign: false);
        using var client = new FluteApiClient(Config(), "test", unauthorized);
        var ex = await Assert.ThrowsAsync<FluteApiException>(() => client.SyncAsync(new SyncRequest(), CancellationToken.None));
        Assert.Equal(("unauthorized", false), (ex.Code, ex.Transient));
    }

    [Fact]
    public async Task Error_code_comes_from_the_envelope_and_4xx_is_not_retried()
    {
        var handler = new Handler(_ => Json(HttpStatusCode.UnprocessableEntity,
            """{"data":null,"meta":{},"errors":[{"code":"link_code_invalid","message":"Code expired"}]}"""));
        using var client = new FluteApiClient(Config(), "test", handler);

        var ex = await Assert.ThrowsAsync<FluteApiException>(() => client.LinkAccountAsync(
            new LinkAccountRequest { Identity = Identity.Steam(76561198000000001), Code = "K7Q2M9XP" }, CancellationToken.None));

        Assert.Equal("link_code_invalid", ex.Code);
        Assert.False(ex.Transient);
        Assert.Single(handler.Seen);
    }

    [Fact]
    public async Task Server_errors_are_retried_and_charge_carries_the_idempotency_key()
    {
        var calls = 0;
        var handler = new Handler(_ => ++calls == 1
            ? Json(HttpStatusCode.InternalServerError, """{"data":null,"meta":{},"errors":[{"code":"server_error","message":"x"}]}""")
            : Json(HttpStatusCode.OK, """{"data":{"charged":49.9,"balance":70.6,"currency":"RUB"},"meta":{},"errors":[]}"""));
        using var client = new FluteApiClient(Config(), "test", handler);

        var res = await client.ChargeAsync(new ChargeRequest { Identity = Identity.Steam(76561198000000001), Amount = 49.9m }, "order-1", CancellationToken.None);

        Assert.Equal(49.9m, res.Charged);
        Assert.Equal(2, handler.Seen.Count);
        Assert.All(handler.Seen, s => Assert.Equal("order-1", s.Request.Headers.GetValues("Idempotency-Key").Single()));
    }

    [Fact]
    public async Task Player_card_uses_the_compact_identity_in_the_path()
    {
        var handler = new Handler(_ => Json(HttpStatusCode.OK, """{"data":{"linked":true,"balance":"12.50","currency":"RUB"},"meta":{},"errors":[]}"""));
        using var client = new FluteApiClient(Config(), "test", handler);

        var card = await client.GetPlayerAsync(Identity.Steam(76561198000000001), CancellationToken.None);

        Assert.Equal(12.5m, card.Balance);
        Assert.EndsWith("/api/v1/link/players/steam:76561198000000001", handler.Seen[0].Request.RequestUri!.AbsolutePath, StringComparison.Ordinal);
    }

    [Fact]
    public void Wire_json_is_snake_case()
    {
        var json = JsonSerializer.Serialize(new Ack { Id = 1, ClaimToken = "t", Status = AckStatus.Deferred, RetryIn = 60 }, Protocol.Json.Wire);
        Assert.Equal("""{"id":1,"claim_token":"t","status":"deferred","retry_in":60}""", json);
    }
}
