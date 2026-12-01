using System.Net;
using System.Text;
using System.Text.Json;
using FluteConnect.Core.Http;

namespace FluteConnect.Core.Tests;

/// How the site answers a plugin: the body signed for the request's nonce. A request that does not name its key,
/// or carries a bearer, gets the one unsigned answer: 401.
internal static class SiteAnswer
{
    public static HttpResponseMessage Signed(HttpRequestMessage request, HttpStatusCode status, string body, string token = "flute_srv_x")
    {
        if (request.Headers.Authorization is not null || !request.Headers.TryGetValues(RequestSigner.NonceHeader, out var nonce)
            || !request.Headers.TryGetValues(RequestSigner.KeyHeader, out var key) || key.Single() != RequestSigner.KeyId(token))
            return Json(HttpStatusCode.Unauthorized, """{"data":null,"meta":{},"errors":[{"code":"unauthorized","message":"unknown key"}]}""");
        return Json(status, JsonSerializer.Serialize(new { signed = body, signature = RequestSigner.SignAnswer(token, nonce.Single(), (int)status, body) }));
    }

    public static HttpResponseMessage Json(HttpStatusCode status, string body)
        => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}
