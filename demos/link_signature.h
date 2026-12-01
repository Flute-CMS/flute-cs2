// The GameLink signature on the demo upload route (PROTOCOL.md): the token never travels, every request
// names the server by its key id and is signed over its exact target and body, and only an answer the site
// signed for the request's nonce is read. Pure functions, no Steam: Uploader.cs does the same for CSS and Swiftly.
#pragma once

#include <cstdint>
#include <random>
#include <string>
#include <utility>
#include <vector>

#include <nlohmann/json.hpp>

#include "core/crypto.h"

namespace demolink {

using Fields = std::vector<std::pair<std::string, std::string>>;

// application/x-www-form-urlencoded, as PHP reads it into $_POST: unreserved characters kept, space as '+'.
inline std::string FormEncode(const Fields& fields) {
	static const char* hex = "0123456789ABCDEF";
	std::string out;
	for (const auto& [key, value] : fields) {
		if (!out.empty()) out += '&';
		for (const std::string* part : {&key, &value}) {
			for (const unsigned char c : *part) {
				if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '.' || c == '_' || c == '~')
					out += static_cast<char>(c);
				else if (c == ' ')
					out += '+';
				else {
					out += '%';
					out += hex[c >> 4];
					out += hex[c & 15];
				}
			}
			if (part == &key) out += '=';
		}
	}
	return out;
}

// The request target the site signs: "/sub/upload?action=init" of "https://site/sub/upload?action=init".
inline std::string Target(const std::string& url) {
	const size_t scheme = url.find("://");
	const size_t start = url.find_first_of("/?#", scheme == std::string::npos ? 0 : scheme + 3);
	if (start == std::string::npos || url[start] == '#') return "/";
	const std::string rest = url.substr(start, url.find('#', start) - start);
	return rest[0] == '?' ? "/" + rest : rest;
}

inline std::string NewNonce() {
	std::random_device random;
	static const char* hex = "0123456789abcdef";
	std::string out;
	for (int i = 0; i < 16; ++i) {
		const unsigned byte = random() & 0xff;
		out += hex[byte >> 4];
		out += hex[byte & 15];
	}
	return out;
}

inline Fields Headers(const std::string& token, int64_t timestamp_ms, const std::string& url, const std::string& body, const std::string& nonce) {
	return {{"X-Flute-Key", flute::KeyId(token)},
	        {"X-Flute-Nonce", nonce},
	        {"X-Flute-Timestamp", std::to_string(timestamp_ms)},
	        {"X-Flute-Signature", flute::SignRequest(token, timestamp_ms, "POST", Target(url), body, nonce)}};
}

// What the uploader makes of an answer, as Uploader.PostAsync does:
//   status  a signed 2xx with {"ok":true}, or a signed refusal (4xx terminal, 5xx retried)
//   -1      not signed for this nonce: a network failure; also a signed 401 or 429, which anybody can get
//           the site to sign for this nonce
//   0       a signed 2xx that is not {"ok":true}: a refusal
//   401     the bare 401 the site gives a key it does not know
// *why gets a line for the log when the answer is not a plain success.
inline int Open(const std::string& token, const std::string& nonce, int status, const std::string& text, std::string* why) {
	const nlohmann::json outer = nlohmann::json::parse(text, nullptr, false);
	const bool signed_ok = outer.is_object() && outer.contains("signed") && outer["signed"].is_string() && outer.contains("signature") &&
	                       outer["signature"].is_string() &&
	                       flute::SameSignature(flute::SignAnswer(token, nonce, status, outer["signed"].get<std::string>()), outer["signature"].get<std::string>());
	if (!signed_ok) {
		if (status == 401) return 401;
		*why = "the answer is not signed by the site (http=" + std::to_string(status) + "): treated as a network failure";
		return -1;
	}
	if (status == 401 || status == 429) {
		*why = "the site answered http=" + std::to_string(status) + ": retrying later";
		return -1;
	}
	const nlohmann::json inner = nlohmann::json::parse(outer["signed"].get<std::string>(), nullptr, false);
	if (inner.is_object() && inner.contains("ok") && inner["ok"].is_boolean() && inner["ok"].get<bool>()) return status;
	std::string reason = "no reason";
	if (inner.is_object() && inner.contains("errors") && inner["errors"].is_array() && !inner["errors"].empty() && inner["errors"][0].is_object() &&
	    inner["errors"][0].contains("code") && inner["errors"][0]["code"].is_string())
		reason = inner["errors"][0]["code"].get<std::string>();
	*why = "the site refused: " + reason + " (http=" + std::to_string(status) + ")";
	return status >= 200 && status < 300 ? 0 : status;
}

}  // namespace demolink
