// SHA-256, HMAC-SHA256 and the GameLink request signature (PROTOCOL.md 1.2).
//
// Own ~100 lines instead of OpenSSL: one hash is not worth a second libcrypto inside the game
// process (and its symbol clashes with other plugins). Pinned by the FIPS/RFC vectors in the tests.
// Mirrors core/FluteConnect.Core/Http/RequestSigner.cs - change both or neither.
#pragma once

#include <cstdint>
#include <string>

namespace flute {

std::string Sha256Hex(const std::string& data);
std::string HmacSha256Hex(const std::string& key, const std::string& data);

//   K         = hex(sha256(token))                  64 ASCII chars, what the site stores
//   message   = ts_ms "\n" METHOD "\n" path?query "\n" hex(sha256(body)) "\n" nonce
//   signature = "sha256=" hex(hmac_sha256(K, message))
std::string SignRequest(const std::string& token, int64_t timestamp_ms, const std::string& method,
                        const std::string& path_and_query, const std::string& body, const std::string& nonce);

// X-Flute-Key: the first 32 hex of hex(sha256(K)). One-way: names the server without revealing K or the token.
std::string KeyId(const std::string& token);

//   signature = "sha256=" hex(hmac_sha256(K, "response\n" nonce "\n" status "\n" hex(sha256(signed))))
std::string SignAnswer(const std::string& token, const std::string& nonce, int status, const std::string& signed_body);
// Compares every byte whatever the first difference: the time taken must not tell how much of a
// forged signature was right.
bool SameSignature(const std::string& a, const std::string& b);

// X-Flute-Timestamp source: wall clock, but strictly increasing per process - the site accepts
// each (timestamp, signature) pair once, so two requests in one millisecond get ts and ts+1.
class Signer {
public:
    int64_t Next(int64_t now_ms) {
        last_ = now_ms > last_ ? now_ms : last_ + 1;
        return last_;
    }

private:
    int64_t last_ = 0;
};

}  // namespace flute
