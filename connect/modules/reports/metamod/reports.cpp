#include "reports.h"

#include "core/text.h"

#include <algorithm>

namespace flute {
namespace {

constexpr size_t kMaxLine = 200;
constexpr size_t kMaxTracked = 256;

// Cuts at a character boundary: half a UTF-8 sequence would make the whole event invalid JSON.
std::string Cut(const std::string& text, size_t max) {
    if (text.size() <= max) return text;
    size_t end = max;
    while (end > 0 && (static_cast<unsigned char>(text[end]) & 0xC0) == 0x80) --end;
    return text.substr(0, end);
}

}  // namespace

Json Reports::DefaultConfig() {
    return {{"language", "en"},
            {"command", "report"},
            // code -> label. The code is what the site receives; its four categories are cheat, abuse,
            // grief and other, any other code is filed under "other" with the code as the text.
            {"reasons", {{"cheat", {{"en", "Cheats"}, {"ru", "Читы"}}},
                         {"abuse", {{"en", "Insults, toxic chat or voice"}, {"ru", "Оскорбления, токсичность"}}},
                         {"grief", {{"en", "Griefing, team damage"}, {"ru", "Грифинг, урон по своим"}}},
                         {"other", {{"en", "Other"}, {"ru", "Другое"}}}}},
            {"same_target_seconds", 300},
            {"max_reports", 3},
            {"window_seconds", 600},
            {"chat_lines", 20}};
}

Reports::Reports(IFluteConnectApi& api, const Json& config, std::function<int()> tick, std::function<int64_t()> now)
    : api_(api), tick_(std::move(tick)), now_(std::move(now)) {
    language_ = Str(config, "language").value_or("en");
    command_ = Str(config, "command").value_or("report");
    same_target_seconds_ = int(Int(config, "same_target_seconds").value_or(300));
    max_reports_ = std::max(1, int(Int(config, "max_reports").value_or(3)));
    window_seconds_ = int(Int(config, "window_seconds").value_or(600));
    chat_lines_ = std::clamp(int(Int(config, "chat_lines").value_or(20)), 0, 20);

    const bool ru = StartsWithI(language_, "ru");
    const Json defaults = DefaultConfig();
    const Json* reasons = Field(config, "reasons");
    if (reasons == nullptr || !reasons->is_object() || reasons->empty()) reasons = Field(defaults, "reasons");
    // The order players see: the four categories of the site first, then the server's own.
    std::vector<std::string> order = {"cheat", "abuse", "grief"};
    for (auto it = reasons->begin(); it != reasons->end(); ++it)
        if (std::find(order.begin(), order.end(), it.key()) == order.end() && it.key() != "other") order.push_back(it.key());
    order.push_back("other");
    for (const auto& code : order) {
        const Json* label = Field(*reasons, code.c_str());
        if (label == nullptr) continue;
        std::string text = Str(*label, ru ? "ru" : "en").value_or("");
        if (text.empty()) text = Str(*label, "en").value_or(code);
        reasons_.emplace_back(code, text);
    }
}

void Reports::OnChat(uint64_t steam_id, const std::string& raw, bool team) {
    const std::string text = Trim(raw);
    if (chat_lines_ == 0 || text.empty()) return;
    // ponytail: drops everything at the cap instead of evicting the oldest player - 256 chatting
    // players between two map starts do not happen on a 64-slot server.
    if (chat_.count(steam_id) == 0 && chat_.size() >= kMaxTracked) chat_.clear();
    auto& lines = chat_[steam_id];
    lines.push_back({now_(), Cut(text, kMaxLine), team});
    while (lines.size() > static_cast<size_t>(chat_lines_)) lines.pop_front();
}

void Reports::Command(uint64_t reporter) {
    const Json players = ParseJson(api_.Players()).value_or(Json::array());
    std::vector<std::pair<std::string, std::string>> targets;
    for (const auto& p : players) {
        const std::string sid = Str(p, "steam_id").value_or("");
        if (!sid.empty() && sid != std::to_string(reporter)) targets.emplace_back(sid, Str(p, "name").value_or(sid));
    }
    if (targets.empty()) return Say(reporter, "nobody");
    std::sort(targets.begin(), targets.end(), [](const auto& a, const auto& b) { return Lower(a.second) < Lower(b.second); });

    api_.ShowMenu(reporter, Phrase("who").c_str(), targets, [this, reporter, targets](const std::string& key) {
        const auto target = ParseUint(key);
        if (!target) return;
        std::string name;
        for (const auto& t : targets)
            if (t.first == key) name = t.second;
        api_.ShowMenu(reporter, Phrase("why", name).c_str(), reasons_,
                      [this, reporter, sid = *target](const std::string& reason) { Submit(reporter, sid, reason); });
    });
}

bool Reports::Submit(uint64_t reporter, uint64_t target, const std::string& reason) {
    const bool known = std::any_of(reasons_.begin(), reasons_.end(), [&](const auto& r) { return r.first == reason; });
    if (reporter == target || !known) return false;

    const Json players = ParseJson(api_.Players()).value_or(Json::array());
    const Json* suspect = nullptr;
    std::string reporter_name;
    for (const auto& p : players) {
        const std::string sid = Str(p, "steam_id").value_or("");
        if (sid == std::to_string(target)) suspect = &p;
        if (sid == std::to_string(reporter)) reporter_name = Str(p, "name").value_or("");
    }
    if (suspect == nullptr) {
        Say(reporter, "gone");
        return false;
    }

    const int64_t now = now_();
    auto& sent = sent_[reporter];
    const int64_t keep = std::max(same_target_seconds_, window_seconds_);
    sent.erase(std::remove_if(sent.begin(), sent.end(), [&](const Sent& s) { return now - s.at >= keep; }), sent.end());

    int in_window = 0;
    int64_t oldest = now, last_same = -1;
    for (const auto& s : sent) {
        if (s.target == target) last_same = std::max(last_same, s.at);
        if (now - s.at < window_seconds_) {
            ++in_window;
            oldest = std::min(oldest, s.at);
        }
    }
    if (last_same >= 0 && now - last_same < same_target_seconds_) {
        Say(reporter, "same", std::to_string(std::max<int64_t>(1, same_target_seconds_ - (now - last_same))));
        return false;
    }
    if (in_window >= max_reports_) {
        Say(reporter, "many", std::to_string(std::max<int64_t>(1, window_seconds_ - (now - oldest))));
        return false;
    }
    sent.push_back({target, now});

    const std::string target_name = Str(*suspect, "name").value_or("");
    Json recent = Json::array();
    if (const auto it = chat_.find(target); it != chat_.end())
        for (const auto& line : it->second) recent.push_back({{"at", IsoTime(line.at)}, {"text", line.text}, {"team", line.team}});

    Json data = {{"target", {{"type", "steam"}, {"value", std::to_string(target)}}},
                 {"target_name", target_name},
                 {"reason", reason},
                 {"target_stats", {{"kills", Int(*suspect, "kills").value_or(0)}, {"deaths", Int(*suspect, "deaths").value_or(0)},
                                   {"headshots", Int(*suspect, "headshots").value_or(0)}}},
                 {"recent_chat", recent}};
    if (const auto match = ParseJson(api_.Match()); match && match->is_object()) {
        data["map"] = Str(*match, "map").value_or("");
        data["match_id"] = Str(*match, "id").value_or("");
        data["round"] = Int(*match, "round").value_or(0);
    }
    if (const int tick = tick_(); tick > 0) data["tick"] = tick;

    api_.SendEvent("chat.report", reporter, reporter_name.c_str(), Dump(data).c_str());
    Say(reporter, "sent", target_name);
    return true;
}

void Reports::Say(uint64_t steam_id, const char* key, const std::string& arg) { api_.Reply(steam_id, Phrase(key, arg).c_str()); }

std::string Reports::Phrase(const char* key, const std::string& arg) const {
    static const std::map<std::string, std::pair<std::string, std::string>> table = {
        {"who", {"Report a player", "Пожаловаться на игрока"}},
        {"why", {"Reason: {0}", "Причина: {0}"}},
        {"nobody", {"There is nobody to report.", "Жаловаться не на кого."}},
        {"sent", {"Report on {green}{0}{default} sent to the moderators.", "Жалоба на {green}{0}{default} отправлена модераторам."}},
        {"same", {"You have already reported this player. Try again in {0} s.", "Вы уже жаловались на этого игрока. Повторить можно через {0} с."}},
        {"many", {"Too many reports. Try again in {0} s.", "Слишком много жалоб. Повторить можно через {0} с."}},
        {"gone", {"The player has left the server.", "Игрок уже вышел с сервера."}},
    };
    const auto& entry = table.at(key);
    std::string text = StartsWithI(language_, "ru") ? entry.second : entry.first;
    if (const size_t at = text.find("{0}"); at != std::string::npos) text.replace(at, 3, arg);
    return text;
}

}  // namespace flute
