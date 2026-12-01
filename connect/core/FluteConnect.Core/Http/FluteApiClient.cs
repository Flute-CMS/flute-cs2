using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using FluteConnect.Core.Config;
using FluteConnect.Core.Menu;
using FluteConnect.Core.Protocol;

namespace FluteConnect.Core.Http;

public sealed class FluteApiException(HttpStatusCode? status, string code, string message, TimeSpan? retryAfter = null)
    : Exception(message)
{
    public HttpStatusCode? Status { get; } = status;
    /// The envelope's errors[0].code (PROTOCOL.md §1.4) — branch on this, never on Message.
    public string Code { get; } = code;
    public TimeSpan? RetryAfter { get; } = retryAfter;

    /// Network failure, timeout, 429 or 5xx: worth retrying. 4xx is not — retrying a bad token or a bad
    /// code only burns the rate limit (§9.6).
    public bool Transient => Status is null or HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout
                             || (int)Status >= 500;
}

/// Typed client over /api/v1/link/*. Thread-safe; one instance per configured site.
public sealed class FluteApiClient : IDisposable
{
    private const string Prefix = "api/v1/link";

    private readonly HttpClient _http;
    private readonly ConnectConfig _config;
    private readonly RequestSigner _signer;

    public FluteApiClient(ConnectConfig config, string userAgent, HttpMessageHandler? handler = null, RequestSigner? signer = null)
    {
        _config = config;
        _signer = signer ?? new RequestSigner();
        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        // Trailing slash + relative request URIs: a site living in a sub-folder (https://x.com/flute/) keeps its prefix.
        _http.BaseAddress = new Uri(config.Url.TrimEnd('/') + "/");
        _http.Timeout = TimeSpan.FromSeconds(Math.Max(2, config.HttpTimeoutSeconds));
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    public Task<SyncResponse> SyncAsync(SyncRequest request, CancellationToken ct)
        => SendAsync<SyncResponse>(HttpMethod.Post, "/sync", request, ct: ct);

    public Task AckAsync(IReadOnlyList<Ack> acks, CancellationToken ct)
        => SendAsync<JsonElement>(HttpMethod.Post, "/commands/ack", new AckRequest { Acks = [.. acks] }, attempts: 2, ct: ct);

    public Task SendEventsAsync(IReadOnlyList<GameEvent> events, CancellationToken ct)
        => SendAsync<JsonElement>(HttpMethod.Post, "/events", new EventsRequest { Events = [.. events] }, ct: ct);

    public Task<LinkAccountResponse> LinkAccountAsync(LinkAccountRequest request, CancellationToken ct)
        => SendAsync<LinkAccountResponse>(HttpMethod.Post, "/accounts/link", request, ct: ct);

    public Task<LoginUrlResponse> LoginUrlAsync(Identity identity, CancellationToken ct)
        => SendAsync<LoginUrlResponse>(HttpMethod.Post, "/accounts/login-url", new LoginUrlRequest { Identity = identity }, ct: ct);

    public Task<PlayerProfile> GetPlayerAsync(Identity identity, CancellationToken ct)
        => SendAsync<PlayerProfile>(HttpMethod.Get, $"/players/{Uri.EscapeDataString(identity.Type)}:{Uri.EscapeDataString(identity.Value)}", null, attempts: 2, ct: ct);

    /// The card as the site sent it: modules add their own keys (§7.3).
    public Task<JsonElement> GetPlayerRawAsync(Identity identity, CancellationToken ct)
        => SendAsync<JsonElement>(HttpMethod.Get, $"/players/{Uri.EscapeDataString(identity.Type)}:{Uri.EscapeDataString(identity.Value)}", null, attempts: 2, ct: ct);

    /// §7.4. The Idempotency-Key makes a retried charge safe: the site replays the first answer instead
    /// of charging twice, so the SAME key must be reused for the same purchase.
    public Task<ChargeResponse> ChargeAsync(ChargeRequest request, string idempotencyKey, CancellationToken ct)
        => SendAsync<ChargeResponse>(HttpMethod.Post, "/balance/charge", request, idempotencyKey, attempts: 3, ct);

    public async Task<MenuDocument> GetMenuAsync(Identity identity, string locale, string? name, CancellationToken ct)
    {
        var query = $"/menu?identity={Uri.EscapeDataString(identity.ToString())}&locale={Uri.EscapeDataString(Text.Phrases.Locale(locale))}";
        if (!string.IsNullOrEmpty(name)) query += "&name=" + Uri.EscapeDataString(name);
        var raw = await SendAsync<JsonElement>(HttpMethod.Get, query, null, attempts: 2, ct: ct).ConfigureAwait(false);
        return MenuDocument.Parse(raw);
    }

    public Task<MenuActionResponse> MenuActionAsync(MenuActionRequest request, CancellationToken ct)
        => SendAsync<MenuActionResponse>(HttpMethod.Post, "/menu/action", request, attempts: 2, ct: ct); // request_id makes the retry safe

    private async Task<T> SendAsync<T>(HttpMethod method, string path, object? body, string? idempotencyKey = null,
        int attempts = 1, CancellationToken ct = default)
    {
        var backoff = new Backoff(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(8));
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await SendOnceAsync<T>(method, path, body, idempotencyKey, ct).ConfigureAwait(false);
            }
            catch (FluteApiException ex) when (ex.Transient && attempt < attempts && !ct.IsCancellationRequested)
            {
                await Task.Delay(backoff.Next(ex.RetryAfter), ct).ConfigureAwait(false);
            }
        }
    }

    private async Task<T> SendOnceAsync<T>(HttpMethod method, string path, object? body, string? idempotencyKey, CancellationToken ct)
    {
        var relative = Prefix + path;
        var bytes = body is null ? [] : JsonSerializer.SerializeToUtf8Bytes(body, body.GetType(), Json.Wire);

        using var request = new HttpRequestMessage(method, relative);
        if (idempotencyKey is not null) request.Headers.Add("Idempotency-Key", idempotencyKey);
        if (body is not null)
        {
            request.Content = new ByteArrayContent(bytes);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        }

        // The token never travels: the key id names the server, the signature proves it holds the token. The signed
        // path is the request target exactly as sent: sub-folder prefix + ?query included.
        var nonce = RequestSigner.NewNonce();
        var target = new Uri(_http.BaseAddress!, relative).PathAndQuery;
        var ts = _signer.NextTimestamp();
        request.Headers.Add(RequestSigner.KeyHeader, RequestSigner.KeyId(_config.Token));
        request.Headers.Add(RequestSigner.NonceHeader, nonce);
        request.Headers.Add(RequestSigner.TimestampHeader, ts.ToString(CultureInfo.InvariantCulture));
        request.Headers.Add(RequestSigner.SignatureHeader, RequestSigner.Sign(_config.Token, ts, method.Method, target, bytes, nonce));

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new FluteApiException(null, "network_error", ex.Message);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new FluteApiException(null, "timeout", $"no answer within {_http.Timeout.TotalSeconds:0}s");
        }

        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            text = OpenSigned(text, nonce, response.StatusCode);
            JsonElement envelope = default;
            var parsed = false;
            try
            {
                if (text.Length > 0)
                {
                    using var doc = JsonDocument.Parse(text);
                    envelope = doc.RootElement.Clone();
                    parsed = envelope.ValueKind == JsonValueKind.Object;
                }
            }
            catch (JsonException)
            {
            }

            if (!response.IsSuccessStatusCode)
            {
                var (code, message) = parsed ? FirstError(envelope) : ("http_" + (int)response.StatusCode, "");
                if (message.Length == 0) message = $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}";
                throw new FluteApiException(response.StatusCode, code, message, RetryAfter(response));
            }

            if (!parsed)
                throw new FluteApiException(response.StatusCode, "bad_response", "the site did not answer with JSON — does the URL point at Flute?");

            var data = envelope.TryGetProperty("data", out var d) ? d : envelope;
            if (typeof(T) == typeof(JsonElement)) return (T)(object)data;
            if (data.ValueKind == JsonValueKind.Null) return default!;
            return data.Deserialize<T>(Json.Wire)!;
        }
    }

    /// Returns the body the site signed. An answer without a valid signature is a network failure
    /// (status null): nothing in it is read, the caller keeps its queue and backs off.
    private string OpenSigned(string text, string nonce, HttpStatusCode status)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("signed", out var s) && s.GetString() is { } signed
                && doc.RootElement.TryGetProperty("signature", out var g) && g.GetString() is { } signature
                && RequestSigner.VerifyAnswer(_config.Token, nonce, (int)status, signed, signature))
                return signed;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
        }

        // The site has no key for a token or key id it does not know, so that one answer is never signed.
        if (status == HttpStatusCode.Unauthorized)
            throw new FluteApiException(status, "unauthorized", "the site does not know this server's key");
        throw new FluteApiException(null, "unsigned_answer",
            "the answer is not signed by the site: an old site (update it), or something between the server and the site");
    }

    private static (string Code, string Message) FirstError(JsonElement envelope)
    {
        if (envelope.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0)
        {
            var e = errors[0];
            var code = e.TryGetProperty("code", out var c) ? c.GetString() ?? "error" : "error";
            var msg = e.TryGetProperty("message", out var m) ? m.GetString() ?? "" : "";
            return (code, msg);
        }

        return ("error", "");
    }

    private static TimeSpan? RetryAfter(HttpResponseMessage response)
    {
        var ra = response.Headers.RetryAfter;
        if (ra?.Delta is { } delta) return delta;
        if (ra?.Date is { } date) return date - DateTimeOffset.UtcNow;
        return null;
    }

    public void Dispose() => _http.Dispose();
}
