// Transport helpers around Host::Http: the response envelope, retry policy and the event buffer.
#pragma once

#include "core/host.h"
#include "core/util.h"

#include <deque>
#include <optional>
#include <random>
#include <string>
#include <vector>

namespace flute {

// errors[0] of the envelope (PROTOCOL.md 1.4) - branch on `code`, never on `message`.
struct ApiError {
    int status = 0;
    std::string code;
    std::string message;
    std::optional<int> retry_after;

    // Network failure, timeout, 429 or 5xx: worth retrying. Other 4xx are not - retrying a bad token
    // or a bad code only burns the rate limit (9.6).
    bool Transient() const { return status == 0 || status == 408 || status == 429 || status >= 500; }
};

// A signed answer {"signed": "<the usual body>", "signature": "sha256=..."} for the nonce this
// request carried: true + the usual body in *response when the signature holds. Nothing of an
// answer that fails here may be parsed any further.
bool OpenSignedAnswer(HttpResponse* response, const std::string& token, const std::string& nonce);

// Parses {"data": ..., "errors": [...]}. true + *data on 2xx with a JSON body; false + *error otherwise.
bool ParseEnvelope(const HttpResponse& response, Json* data, ApiError* error);

// Exponential backoff with "equal jitter": half the window fixed, half random, so a fleet of
// servers restarted together does not hammer the site in lockstep, yet no retry fires at once.
class Backoff {
public:
    Backoff(double initial_seconds, double max_seconds, uint32_t seed = std::random_device{}())
        : initial_(initial_seconds), max_(max_seconds), rng_(seed) {}

    // Registers a failure and returns the delay in seconds. retry_after (429/503) is a floor.
    double Next(std::optional<int> retry_after = std::nullopt);
    void Reset() { failures_ = 0; }
    int Failures() const { return failures_; }

private:
    double initial_, max_;
    int failures_ = 0;
    std::mt19937 rng_;
};

// Game events waiting to ride on the next sync. Bounded: while the site is unreachable the oldest
// events are dropped rather than growing the game process's memory forever.
class EventBuffer {
public:
    static constexpr size_t kBatch = 100;
    explicit EventBuffer(size_t capacity = 5000) : capacity_(capacity) {}

    void Add(Json event);
    std::vector<Json> Take(size_t max = kBatch);
    void Return(const std::vector<Json>& batch);  // back in front, order kept
    size_t Count() const { return events_.size(); }
    uint64_t Dropped() const { return dropped_; }

private:
    void Trim();
    size_t capacity_;
    std::deque<Json> events_;
    uint64_t dropped_ = 0;
};

}  // namespace flute
