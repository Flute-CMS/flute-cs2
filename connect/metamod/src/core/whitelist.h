// The `whitelist` extension of the protocol: the site decides, the server only asks and obeys.
// Mirrors Access/WhitelistGate.cs.
//
// State comes in sync as data.whitelist {revision, mode, on_site_down}; the decision about a player is
// the `whitelist {allowed, message?}` key of their card, asked when they join. Answers are kept 30 s
// and only for the revision they were given under. While the site cannot be reached, on_site_down says
// what to do: `cached` lets in whoever the site last let in and nobody unknown, `deny` lets nobody in.
// The site's `whitelist.enforce` drops every answer and checks everyone online again.
#pragma once

#include "core/host.h"
#include "core/util.h"

#include <cstdint>
#include <functional>
#include <deque>
#include <map>
#include <set>
#include <string>

namespace flute {

class WhitelistGate {
public:
    static constexpr const char* kEnforceAction = "whitelist.enforce";
    static constexpr int64_t kAnswerTtlMs = 30000;
    static constexpr size_t kEnforcePerTick = 4;  // Tick() runs once a second: a full server is asked over ~16 s

    // ok + the card, or !ok + the error code.
    using Fetch = std::function<void(uint64_t steam_id, std::function<void(bool ok, const Json& card, const std::string& code)>)>;

    WhitelistGate(Host& host, Fetch fetch, std::function<std::string()> language, std::string state_path);

    bool Active() const { return mode_ != "off"; }
    int64_t Revision() const { return revision_; }

    void OnState(const Json& data);  // data.whitelist of a sync; a new revision makes every answer stale
    void OnJoin(uint64_t steam_id);  // a player has an authenticated SteamID: let them stay or show them out
    void Enforce();                  // the site's whitelist.enforce: everyone online is asked again, paced by Tick()
    void Tick();                     // once a second

    // The site's answer about one player, or what on_site_down says when there is none. A player already
    // playing (`joining` false) is never shown out for want of an answer: only a real refusal does that.
    void Decide(uint64_t steam_id, std::function<void(bool allowed, const std::string& message)> done, bool joining = true);

private:
    struct Answer {
        bool allowed = false;
        std::string message;
        int64_t revision = 0;
        int64_t at_ms = 0;
    };

    void Apply(uint64_t steam_id, bool allowed, const std::string& message);
    void Load();
    void Save();

    Host& host_;
    Fetch fetch_;
    std::function<std::string()> language_;
    std::string path_;
    int64_t revision_ = 0;
    std::string mode_ = "off";
    std::string on_site_down_ = "cached";
    std::map<uint64_t, Answer> answers_;
    std::deque<uint64_t> pending_;  // the enforce pass still to ask
    std::set<uint64_t> allowed_;  // who the site last let in: survives a restart, for a site that is down
};

}  // namespace flute
