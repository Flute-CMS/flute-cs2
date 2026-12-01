// Commands from the site and everything that must survive a map change, a plugin reload or a
// crash - one small JSON file (data/state.json). Mirrors Commands/LocalState.cs:
//  - received commands not executed yet (their `delay` has not elapsed),
//  - acks not yet delivered to the site,
//  - ids executed in the last 24 h (PROTOCOL.md 4.1: delivery is at-least-once, a re-delivered id
//    is answered `done` without running it again).
//
// ponytail: whole-file atomic rewrite on every change - fine for hundreds of entries; switch to an
// append-only log if a server ever keeps tens of thousands.
#pragma once

#include "core/util.h"

#include <cstdint>
#include <map>
#include <optional>
#include <string>
#include <vector>

namespace flute {

// PROTOCOL.md 3/4 command.
struct Command {
    int64_t id = 0;
    std::string claim_token;
    std::string kind = "raw";  // "raw" | "action"
    std::string command;
    std::string action;
    Json args = Json::object();
    Json player;  // {"identity": {...}, "name": ...} or null; kept verbatim for the state file
    bool require_online = false;
    int delay = 0;
    std::optional<int64_t> expires_at;  // unix seconds
    int attempt = 0;

    std::optional<uint64_t> SteamId() const;
    std::string PlayerName() const;

    static std::optional<Command> FromJson(const Json& j);
    Json ToJson() const;
};

namespace ack {
inline const char* const kDone = "done";
inline const char* const kFailed = "failed";
inline const char* const kDeferred = "deferred";
inline const char* const kUnsupported = "unsupported_action";
inline const char* const kExpired = "expired";
inline const char* const kInvalidArgs = "invalid_args";
inline const char* const kPlayerOffline = "player_offline";
bool IsTerminal(const std::string& reason);
}  // namespace ack

struct Ack {
    int64_t id = 0;
    std::string claim_token;
    std::string status;
    std::string reason;
    std::optional<int> retry_in;
    uint64_t seq = 0;  // local identity: RemoveAcks drops exactly what PeekAcks handed out

    Json ToJson() const;
};

class LocalState {
public:
    static constexpr int64_t kDedupeWindow = 24 * 3600;

    // Empty path keeps everything in memory (tests). A corrupt file is moved aside to .corrupt:
    // it must not keep the plugin from starting, and a human may want to look at it.
    explicit LocalState(std::string path);

    enum class Receipt { Queued, Duplicate, AlreadyQueued };
    Receipt Receive(const Command& command, int64_t now);

    // Removes and returns every command whose delay has elapsed. Expired ones are acked
    // failed/expired here and never returned (4.1: never execute after expires_at).
    std::vector<Command> TakeDue(int64_t now);
    void Complete(const Command& command, const std::string& status, const std::string& reason,
                  std::optional<int> retry_in, int64_t now);

    std::vector<Ack> PeekAcks(size_t max) const;
    void RemoveAcks(const std::vector<Ack>& sent);
    void PruneDone(int64_t now);

    size_t PendingCount() const { return pending_.size(); }
    size_t AckCount() const { return acks_.size(); }
    bool WasExecuted(int64_t id) const { return done_.count(id) > 0; }

private:
    struct Queued {
        Command command;
        int64_t received_at = 0;
    };

    void Finish(const Command& c, const std::string& status, const std::string& reason, std::optional<int> retry_in, int64_t now);
    void AddAck(Ack ack);
    void Save() const;

    std::string path_;
    std::vector<Queued> pending_;
    std::vector<Ack> acks_;
    std::map<int64_t, int64_t> done_;  // command id -> finished at
    uint64_t next_seq_ = 1;
};

}  // namespace flute
