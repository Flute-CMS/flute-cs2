#include "core/state.h"

#include "core/text.h"

#include <algorithm>
#include <cstdio>

namespace flute {
namespace {

constexpr size_t kMaxAcks = 5000;

std::optional<int64_t> OptTime(const Json& j, const char* key) {
    const Json* v = Field(j, key);
    if (v == nullptr) return std::nullopt;
    if (v->is_number_integer()) return v->get<int64_t>();
    if (v->is_string()) {
        if (const auto t = ParseTime(v->get<std::string>())) return t;
        if (v->get<std::string>().empty()) return std::nullopt;
    }
    // Present but unreadable: we cannot tell the moment, so treat it as already past -
    // executing a command after its deadline is worse than acking it `expired`.
    return 0;
}

void PutTime(Json& j, const char* key, const std::optional<int64_t>& t) {
    if (t) j[key] = *t;
}

}  // namespace

bool ack::IsTerminal(const std::string& reason) {
    return reason == kUnsupported || reason == kExpired || reason == kInvalidArgs;
}

// ---- Command ----

std::optional<uint64_t> Command::SteamId() const {
    const Json* identity = Field(player, "identity");
    if (identity == nullptr || Str(*identity, "type").value_or("") != "steam") return std::nullopt;
    const auto id = ParseUint(Str(*identity, "value").value_or(""));
    if (!id || *id == 0) return std::nullopt;
    return id;
}

std::string Command::PlayerName() const { return Str(player, "name").value_or(""); }

std::optional<Command> Command::FromJson(const Json& j) {
    const auto id = Int(j, "id");
    if (!j.is_object() || !id) return std::nullopt;
    Command c;
    c.id = *id;
    c.claim_token = Str(j, "claim_token").value_or("");
    c.kind = Str(j, "kind").value_or("raw");
    c.command = Str(j, "command").value_or("");
    c.action = Str(j, "action").value_or("");
    if (const Json* a = Field(j, "args"); a != nullptr && a->is_object()) c.args = *a;
    if (const Json* p = Field(j, "player"); p != nullptr && p->is_object()) c.player = *p;
    c.require_online = Bool(j, "require_online").value_or(false);
    c.delay = int(std::max<int64_t>(0, std::min<int64_t>(Int(j, "delay").value_or(0), 86400)));
    c.expires_at = OptTime(j, "expires_at");
    c.attempt = int(Int(j, "attempt").value_or(0));
    return c;
}

Json Command::ToJson() const {
    Json j = {{"id", id}, {"claim_token", claim_token}, {"kind", kind}, {"command", command}, {"action", action},
              {"args", args}, {"player", player}, {"require_online", require_online}, {"delay", delay},
              {"attempt", attempt}};
    PutTime(j, "expires_at", expires_at);
    return j;
}

Json Ack::ToJson() const {
    Json j = {{"id", id}, {"status", status}};
    if (!claim_token.empty()) j["claim_token"] = claim_token;
    if (!reason.empty()) j["reason"] = reason;
    if (retry_in) j["retry_in"] = *retry_in;
    return j;
}

// ---- LocalState ----

LocalState::LocalState(std::string path) : path_(std::move(path)) {
    std::string text;
    if (path_.empty() || !ReadFile(path_, &text)) return;

    const auto parsed = ParseJson(text);
    if (!parsed || !parsed->is_object()) {
        std::rename(path_.c_str(), (path_ + ".corrupt").c_str());
        return;
    }
    const Json& s = *parsed;

    if (const Json* list = Field(s, "pending"); list != nullptr && list->is_array())
        for (const auto& q : *list)
            if (const Json* cj = Field(q, "command"))
                if (auto c = Command::FromJson(*cj)) pending_.push_back({*c, Int(q, "received_at").value_or(0)});

    if (const Json* list = Field(s, "acks"); list != nullptr && list->is_array())
        for (const auto& a : *list) {
            Ack ack;
            ack.id = Int(a, "id").value_or(0);
            ack.claim_token = Str(a, "claim_token").value_or("");
            ack.status = Str(a, "status").value_or("");
            ack.reason = Str(a, "reason").value_or("");
            if (const auto r = Int(a, "retry_in")) ack.retry_in = int(*r);
            if (ack.id != 0 && !ack.status.empty()) AddAck(ack);
        }

    if (const Json* done = Field(s, "done"); done != nullptr && done->is_object())
        for (auto it = done->begin(); it != done->end(); ++it)
            if (const auto id = ParseInt(it.key()); id && it->is_number_integer()) done_[*id] = it->get<int64_t>();
}

LocalState::Receipt LocalState::Receive(const Command& command, int64_t now) {
    (void)now;
    if (done_.count(command.id) > 0) {
        AddAck({command.id, command.claim_token, ack::kDone, "", std::nullopt, 0});
        Save();
        return Receipt::Duplicate;
    }
    for (auto& q : pending_) {
        if (q.command.id == command.id) {
            // Re-delivered after the site's 10-minute claim timeout: keep our copy, take the new token.
            q.command.claim_token = command.claim_token;
            Save();
            return Receipt::AlreadyQueued;
        }
    }
    pending_.push_back({command, now});
    Save();
    return Receipt::Queued;
}

std::vector<Command> LocalState::TakeDue(int64_t now) {
    std::vector<Command> due;
    bool changed = false;
    for (auto it = pending_.begin(); it != pending_.end();) {
        const Command& c = it->command;
        if (c.expires_at && *c.expires_at <= now) {
            Finish(c, ack::kFailed, ack::kExpired, std::nullopt, now);
        } else if (it->received_at + c.delay <= now) {
            due.push_back(c);
        } else {
            ++it;
            continue;
        }
        it = pending_.erase(it);
        changed = true;
    }
    if (changed) Save();
    return due;
}

void LocalState::Complete(const Command& command, const std::string& status, const std::string& reason,
                          std::optional<int> retry_in, int64_t now) {
    Finish(command, status, reason, retry_in, now);
    Save();
}

std::vector<Ack> LocalState::PeekAcks(size_t max) const {
    return std::vector<Ack>(acks_.begin(), acks_.begin() + std::min(max, acks_.size()));
}

void LocalState::RemoveAcks(const std::vector<Ack>& sent) {
    const size_t before = acks_.size();
    acks_.erase(std::remove_if(acks_.begin(), acks_.end(), [&](const Ack& a) {
        return std::any_of(sent.begin(), sent.end(), [&](const Ack& s) { return s.seq == a.seq; });
    }), acks_.end());
    if (acks_.size() != before) Save();
}

void LocalState::PruneDone(int64_t now) {
    size_t removed = 0;
    for (auto it = done_.begin(); it != done_.end();) {
        if (now - it->second > kDedupeWindow) {
            it = done_.erase(it);
            ++removed;
        } else {
            ++it;
        }
    }
    if (removed > 0) Save();
}

void LocalState::Finish(const Command& c, const std::string& status, const std::string& reason,
                        std::optional<int> retry_in, int64_t now) {
    // require_online: the site gates it by the player list and must re-deliver it at the sync that
    // follows the join - a retry_in would hold it back. Nothing is kept locally: the site decides.
    if (status == ack::kDeferred && c.require_online) retry_in.reset();
    AddAck({c.id, c.claim_token, status, reason, retry_in, 0});
    // Only outcomes the site treats as final are remembered: a plain `failed` is retried by the
    // site (4.2) and must run again when it comes back, so it must not be answered `done` from here.
    if (status == ack::kDone || (status == ack::kFailed && ack::IsTerminal(reason))) done_[c.id] = now;
}

void LocalState::AddAck(Ack a) {
    a.seq = next_seq_++;
    acks_.push_back(a);
    if (acks_.size() > kMaxAcks) acks_.erase(acks_.begin(), acks_.begin() + (acks_.size() - kMaxAcks));
}

void LocalState::Save() const {
    if (path_.empty()) return;

    Json pending = Json::array();
    for (const auto& q : pending_) pending.push_back({{"command", q.command.ToJson()}, {"received_at", q.received_at}});
    Json acks = Json::array();
    for (const auto& a : acks_) acks.push_back(a.ToJson());
    Json done = Json::object();
    for (const auto& [id, at] : done_) done[std::to_string(id)] = at;
    const Json s = {{"pending", pending}, {"acks", acks}, {"done", done}};
    MakeDirs(DirName(path_));
    AtomicWrite(path_, Dump(s, 2), /*owner_only=*/false);
}

}  // namespace flute
