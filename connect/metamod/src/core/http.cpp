#include "core/http.h"

#include "core/crypto.h"

#include <algorithm>
#include <cmath>

namespace flute {

bool OpenSignedAnswer(HttpResponse* response, const std::string& token, const std::string& nonce) {
    const auto outer = ParseJson(response->body);
    if (!outer) return false;
    const auto body = Str(*outer, "signed");
    const auto signature = Str(*outer, "signature");
    if (!body || !signature || !SameSignature(*signature, SignAnswer(token, nonce, response->status, *body))) return false;
    response->body = *body;
    return true;
}

bool ParseEnvelope(const HttpResponse& response, Json* data, ApiError* error) {
    error->status = response.status;
    error->retry_after = response.retry_after;
    if (response.status == 0) {
        error->code = "network_error";
        error->message = response.error.empty() ? "no answer" : response.error;
        return false;
    }

    const auto body = response.body.empty() ? std::nullopt : ParseJson(response.body);
    const bool ok = response.status >= 200 && response.status < 300;
    if (!ok) {
        error->code = "http_" + std::to_string(response.status);
        error->message.clear();
        if (body) {
            if (const Json* errors = Field(*body, "errors"); errors != nullptr && errors->is_array() && !errors->empty()) {
                error->code = Str((*errors)[0], "code").value_or("error");
                error->message = Str((*errors)[0], "message").value_or("");
            }
        }
        if (error->message.empty()) error->message = "HTTP " + std::to_string(response.status);
        return false;
    }

    if (!body || !body->is_object()) {
        error->code = "bad_response";
        error->message = "the site did not answer with JSON - does the URL point at Flute?";
        return false;
    }
    const Json* d = Field(*body, "data");
    *data = d != nullptr ? *d : Json();
    return true;
}

double Backoff::Next(std::optional<int> retry_after) {
    ++failures_;
    const double window = std::min(initial_ * std::pow(2.0, std::min(failures_ - 1, 16)), max_);
    double delay = window / 2 + std::uniform_real_distribution<double>(0.0, window / 2)(rng_);
    if (retry_after && *retry_after > delay) delay = std::min<double>(*retry_after, max_);
    return delay;
}

void EventBuffer::Add(Json event) {
    events_.push_back(std::move(event));
    Trim();
}

std::vector<Json> EventBuffer::Take(size_t max) {
    std::vector<Json> batch;
    while (batch.size() < max && !events_.empty()) {
        batch.push_back(std::move(events_.front()));
        events_.pop_front();
    }
    return batch;
}

void EventBuffer::Return(const std::vector<Json>& batch) {
    for (auto it = batch.rbegin(); it != batch.rend(); ++it) events_.push_front(*it);
    Trim();
}

void EventBuffer::Trim() {
    while (events_.size() > capacity_) {
        events_.pop_front();
        ++dropped_;
    }
}

}  // namespace flute
