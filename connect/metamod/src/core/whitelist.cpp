#include "core/whitelist.h"

#include "core/text.h"

namespace flute {

WhitelistGate::WhitelistGate(Host& host, Fetch fetch, std::function<std::string()> language, std::string state_path)
    : host_(host), fetch_(std::move(fetch)), language_(std::move(language)), path_(std::move(state_path)) {
    Load();
}

void WhitelistGate::OnState(const Json& data) {
    if (!data.is_object()) return;
    const int64_t revision = Int(data, "revision").value_or(0);
    const std::string mode = Str(data, "mode").value_or("off");
    const std::string down = Str(data, "on_site_down").value_or("cached") == "deny" ? "deny" : "cached";
    if (revision != revision_) answers_.clear();
    if (revision == revision_ && mode == mode_ && down == on_site_down_) return;
    revision_ = revision;
    mode_ = mode;
    on_site_down_ = down;
    Save();
}

void WhitelistGate::OnJoin(uint64_t steam_id) {
    if (!Active()) return;
    const auto hit = answers_.find(steam_id);
    if (hit != answers_.end() && hit->second.revision == revision_ && host_.NowMs() - hit->second.at_ms < kAnswerTtlMs) {
        Apply(steam_id, hit->second.allowed, hit->second.message);
        return;
    }
    Decide(steam_id, [this, steam_id](bool allowed, const std::string& message) { Apply(steam_id, allowed, message); });
}

void WhitelistGate::Enforce() {
    answers_.clear();
    pending_.clear();
    if (!Active()) return;
    for (const auto& player : host_.Players()) pending_.push_back(player.steam_id);
}

void WhitelistGate::Tick() {
    for (size_t i = 0; i < kEnforcePerTick && !pending_.empty(); ++i) {
        const uint64_t steam_id = pending_.front();
        pending_.pop_front();
        Decide(steam_id, [this, steam_id](bool allowed, const std::string& message) { Apply(steam_id, allowed, message); }, false);
    }
}

void WhitelistGate::Decide(uint64_t steam_id, std::function<void(bool, const std::string&)> done, bool joining) {
    const int64_t revision = revision_;
    fetch_(steam_id, [this, steam_id, revision, done, joining](bool ok, const Json& card, const std::string& code) {
        if (!ok && code == "not_configured") return done(true, "");  // no site to ask, nothing to enforce
        if (!ok && !joining) {
            host_.Log(LogLevel::Warn, "Whitelist: no answer about " + std::to_string(steam_id) + " (" + code + "), left as is until the next check");
            return done(true, "");
        }
        if (!ok) {
            host_.Log(LogLevel::Warn, "Whitelist: no answer about " + std::to_string(steam_id) + " (" + code +
                                          "), acting by on_site_down=" + on_site_down_);
            const bool allowed = on_site_down_ == "cached" && allowed_.count(steam_id) > 0;
            return done(allowed, allowed ? "" : Phrase(language_(), "whitelist_site_down"));
        }
        const Json* verdict = Field(card, "whitelist");
        const bool allowed = verdict == nullptr || !verdict->is_object() || Bool(*verdict, "allowed").value_or(false);
        const std::string message = verdict != nullptr && verdict->is_object() ? Str(*verdict, "message").value_or("") : "";
        answers_[steam_id] = {allowed, message, revision, host_.NowMs()};
        const bool changed = allowed ? allowed_.insert(steam_id).second : allowed_.erase(steam_id) > 0;
        if (changed) Save();
        done(allowed, message);
    });
}

void WhitelistGate::Apply(uint64_t steam_id, bool allowed, const std::string& message) {
    if (allowed || !Active()) return;
    for (const auto& player : host_.Players()) {
        if (player.steam_id == steam_id) {
            host_.Kick(steam_id, message.empty() ? Phrase(language_(), "whitelist_denied") : message);
            return;
        }
    }
}

void WhitelistGate::Load() {
    std::string text;
    if (path_.empty() || !ReadFile(path_, &text)) return;
    const auto parsed = ParseJson(text);
    if (!parsed || !parsed->is_object()) {
        host_.Log(LogLevel::Warn, "Whitelist: " + path_ + " is unreadable, starting empty");
        return;
    }
    revision_ = Int(*parsed, "revision").value_or(0);
    mode_ = Str(*parsed, "mode").value_or("off");
    on_site_down_ = Str(*parsed, "on_site_down").value_or("cached");
    if (const Json* ids = Field(*parsed, "allowed"); ids != nullptr && ids->is_array())
        for (const auto& id : *ids)
            if (id.is_string())
                if (const auto value = ParseUint(id.get<std::string>())) allowed_.insert(*value);
}

void WhitelistGate::Save() {
    if (path_.empty()) return;
    Json ids = Json::array();
    for (const auto id : allowed_) ids.push_back(std::to_string(id));
    const Json state = {{"revision", revision_}, {"mode", mode_}, {"on_site_down", on_site_down_}, {"allowed", ids}};
    if (!AtomicWrite(path_, Dump(state), false)) host_.Log(LogLevel::Warn, "Whitelist: could not write " + path_);
}

}  // namespace flute
