#include "core/crypto.h"

#include <doctest.h>

using namespace flute;

TEST_CASE("sha256 matches FIPS 180-2 vectors") {
    CHECK(Sha256Hex("") == "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855");
    CHECK(Sha256Hex("abc") == "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad");
    // 56 bytes: the length no longer fits in the first padding block.
    CHECK(Sha256Hex("abcdbcdecdefdefgefghfghighijhijkijkljklmklmnlmnomnopnopq") ==
          "248d6a61d20638b8e5c026930c3e6039a33ce45964ff2167f6ecedd419db06c1");
    CHECK(Sha256Hex(std::string(1000000, 'a')) == "cdc76e5c9914fb9281a1c7e284d73e67f1809a48a497200e046d39ccc7112cd0");
}

TEST_CASE("hmac-sha256 matches RFC 4231") {
    CHECK(HmacSha256Hex("Jefe", "what do ya want for nothing?") ==
          "5bdcc146bf60754e6a042426089575c75a003f089d2739839dec58b964ec3843");
    // Key longer than the block: hashed first.
    CHECK(HmacSha256Hex(std::string(131, '\xaa'), "Test Using Larger Than Block-Size Key - Hash Key First") ==
          "60e431591ee0b67f0d8a26aacbf5b77f8e0bc6213728c5140546040f0ee37f54");
}

TEST_CASE("key id and request signature pin the PROTOCOL.md test vectors") {
    const std::string token = "flute_srv_" + std::string(48, '0');
    const std::string nonce = "0123456789abcdef0123456789abcdef";
    CHECK(Sha256Hex("{}") == "44136fa355b3678a1146ad16f7e8649e94fb4fc21fe77e8310c060f61caaff8a");
    CHECK(KeyId(token) == "198d655d2b718c74ee009a316dccfb17");
    // Computed independently with python3 hashlib/hmac; the C# core pins the same value.
    CHECK(SignRequest(token, 1790000000000, "POST", "/api/v1/link/sync", "{}", nonce) ==
          "sha256=509dbb33cb45c3632c295cbc3d9aed2784d5184729aa4210a11be4aa8aa88a29");
    CHECK(SignRequest(token, 1790000000000, "post", "/api/v1/link/sync", "{}", nonce) ==
          SignRequest(token, 1790000000000, "POST", "/api/v1/link/sync", "{}", nonce));
}

TEST_CASE("answer signature pins the PROTOCOL.md 1.5 test vector") {
    const std::string token = "flute_srv_" + std::string(48, '0');
    const std::string body = R"({"ok":true,"data":{}})";
    CHECK(Sha256Hex(body) == "4abf9b7abadb46bb07b55d2551254999420515d76e9d5f6542407e892f731d60");
    const std::string signature = SignAnswer(token, "0123456789abcdef0123456789abcdef", 200, body);
    CHECK(signature == "sha256=62e84f9e7f19ab2ae80abdd78c0f2841f5f5571eedec5f5091028e4b16a20edd");
    CHECK(SameSignature(signature, signature));
    CHECK_FALSE(SameSignature(signature, signature.substr(0, 70) + "0"));
    CHECK_FALSE(SameSignature(signature, signature.substr(0, 70)));
    CHECK_FALSE(SameSignature(signature, ""));
}

TEST_CASE("signer timestamps strictly increase") {
    Signer s;
    CHECK(s.Next(1000) == 1000);
    CHECK(s.Next(1000) == 1001);  // same millisecond
    CHECK(s.Next(999) == 1002);   // clock stepped back
    CHECK(s.Next(5000) == 5000);
}
