// A player's report on another player (`chat.report`): !report -> who -> why. The last chat lines of
// every player are kept in memory only, and leave the server only as the context of a report about
// that player. How often a player may report is limited here, before anything reaches the site.
// Mirrors Reports/core/Reports.cs. Engine-free: the Metamod layer is plugin.cpp.
#pragma once

#include "core/util.h"
#include "flute_api.h"

#include <cstdint>
#include <deque>
#include <functional>
#include <map>
#include <optional>
#include <string>
#include <vector>

namespace flute {

class Reports {
public:
    static constexpr const char* kName = "FluteCS2Reports";

    // `tick` is the server tick for the demo position; `now` is unix seconds.
    Reports(IFluteConnectApi& api, const Json& config, std::function<int()> tick, std::function<int64_t()> now);

    static Json DefaultConfig();
    const std::string& command() const { return command_; }

    // Every chat line of every human player.
    void OnChat(uint64_t steam_id, const std::string& text, bool team);
    // A new map: yesterday's chat is nobody's context.
    void OnMapStart() { chat_.clear(); }
    // !report - the list of players, then the list of reasons.
    void Command(uint64_t reporter);
    // true = the report went to the site.
    bool Submit(uint64_t reporter, uint64_t target, const std::string& reason);

private:
    struct Line {
        int64_t at;
        std::string text;
        bool team;
    };
    struct Sent {
        uint64_t target;
        int64_t at;
    };

    void Say(uint64_t steam_id, const char* key, const std::string& arg = "");
    std::string Phrase(const char* key, const std::string& arg = "") const;

    IFluteConnectApi& api_;
    std::function<int()> tick_;
    std::function<int64_t()> now_;
    std::string language_ = "en", command_ = "report";
    std::vector<std::pair<std::string, std::string>> reasons_;  // code -> label in the configured language
    int same_target_seconds_ = 300, max_reports_ = 3, window_seconds_ = 600, chat_lines_ = 20;
    std::map<uint64_t, std::deque<Line>> chat_;
    std::map<uint64_t, std::vector<Sent>> sent_;
};

}  // namespace flute
