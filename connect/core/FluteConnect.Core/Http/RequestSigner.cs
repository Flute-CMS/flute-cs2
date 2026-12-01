using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace FluteConnect.Core.Http;

/// PROTOCOL.md request signature:
///
///   K         = hex(sha256(token))                      — 64 ASCII chars, what the site stores
///   bodyHash  = hex(sha256(raw_body))
///   message   = timestamp_ms + "\n" + METHOD + "\n" + path(?query) + "\n" + bodyHash + "\n" + nonce
///   X-Flute-Signature: "sha256=" + hex(hmac_sha256(K, message))
///
/// The timestamp is unix MILLISECONDS and strictly increasing per process (the site accepts each
/// (timestamp, signature) pair once). Mirrored in metamod/src/core/crypto.cpp — change both or neither.
public sealed class RequestSigner(Func<long>? unixMillis = null)
{
    public const string TimestampHeader = "X-Flute-Timestamp";
    public const string SignatureHeader = "X-Flute-Signature";
    public const string NonceHeader = "X-Flute-Nonce";
    public const string KeyHeader = "X-Flute-Key";

    private readonly Func<long> _clock = unixMillis ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    private readonly object _lock = new();
    private long _last;

    /// Next timestamp: wall clock, bumped past the previous one when two requests share a millisecond.
    public long NextTimestamp()
    {
        lock (_lock)
        {
            var now = _clock();
            _last = now > _last ? now : _last + 1;
            return _last;
        }
    }

    public static string Sign(string token, long timestampMs, string method, string pathAndQuery, ReadOnlySpan<byte> body, string nonce)
    {
        var key = Key(token);
        var message = string.Join('\n',
            timestampMs.ToString(CultureInfo.InvariantCulture),
            method.ToUpperInvariant(),
            pathAndQuery,
            Hex(SHA256.HashData(body)),
            nonce);
        return "sha256=" + Hex(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(message)));
    }

    /// Names the server in a token-less request: one-way, so neither K nor the token can be read from it.
    public static string KeyId(string token) => Hex(SHA256.HashData(Key(token)))[..32];

    public static string NewNonce() => Hex(RandomNumberGenerator.GetBytes(16));

    /// The site's signature over its answer to the request that carried `nonce`:
    ///   "sha256=" + hex(hmac_sha256(K, "response\n" + nonce + "\n" + status + "\n" + hex(sha256(body)))), body = the `signed` string of the answer
    public static string SignAnswer(string token, string nonce, int status, string body)
    {
        var message = string.Join('\n', "response", nonce, status.ToString(CultureInfo.InvariantCulture),
            Hex(SHA256.HashData(Encoding.UTF8.GetBytes(body))));
        return "sha256=" + Hex(HMACSHA256.HashData(Key(token), Encoding.UTF8.GetBytes(message)));
    }

    public static bool VerifyAnswer(string token, string nonce, int status, string body, string signature)
        => CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(SignAnswer(token, nonce, status, body)), Encoding.UTF8.GetBytes(signature));

    private static byte[] Key(string token) => Encoding.ASCII.GetBytes(Hex(SHA256.HashData(Encoding.UTF8.GetBytes(token))));

    private static string Hex(byte[] bytes) => Convert.ToHexStringLower(bytes);
}
