#include "stats.h"

#include <algorithm>
#include <optional>
#include <vector>

namespace flute {
namespace {

Json Identity(uint64_t steam_id) { return {{"type", "steam"}, {"value", std::to_string(steam_id)}}; }

// The match while it counts: nullopt before the first map start and during warmup.
std::optional<Json> Live(IFluteConnectApi& api) {
    auto match = ParseJson(api.Match());
    if (!match || !match->is_object() || Bool(*match, "warmup").value_or(false)) return std::nullopt;
    return match;
}

Json Scores(const Json& match) {
    Json scores = Json::object();
    if (const Json* teams = Field(match, "teams"); teams != nullptr && teams->is_array())
        for (const auto& team : *teams) scores[Str(team, "key").value_or("")] = Int(team, "score").value_or(0);
    return scores;
}

// The engine's round-end reason codes that mean something to a reader; any other goes as its number.
std::string Reason(int code) {
    switch (code) {
        case 1: return "target_bombed";
        case 7: return "bomb_defused";
        case 8: return "ct_win";
        case 9: return "t_win";
        case 10: return "draw";
        case 11: return "hostages_rescued";
        case 12: return "target_saved";
        case 13: return "hostages_not_rescued";
        case 17: return "t_surrender";
        case 18: return "ct_surrender";
        default: return std::to_string(code);
    }
}

// What a weapon_fire or a hit with it says nothing about aim with: melee, grenades and their fire, the bomb.
bool IsShot(const std::string& weapon) {
    static const char* const kNotShots[] = {"hegrenade", "flashbang", "smokegrenade", "molotov", "incgrenade",
                                            "decoy",     "inferno",   "c4",           "healthshot", "bayonet"};
    const std::string name = weapon.rfind("weapon_", 0) == 0 ? weapon.substr(7) : weapon;
    if (name.empty() || name.find("knife") != std::string::npos) return false;
    return std::none_of(std::begin(kNotShots), std::end(kNotShots), [&](const char* w) { return name == w; });
}

}  // namespace

void Stats::OnRoundStart() {
    const auto match = ParseJson(api_.Match());
    round_ = match ? Int(*match, "round").value_or(0) : 0;
    blood_drawn_ = false;
    health_.clear();
}

void Stats::OnDeath(const Kill& kill) {
    const auto match = Live(api_);
    if (!match || kill.victim == 0) return;
    Json data = {{"weapon", kill.weapon}, {"headshot", kill.headshot}};
    // The engine's hit groups the protocol has a name for; generic, gear and anything else are not sent.
    static constexpr const char* kHitgroups[] = {nullptr,       "head",     "chest",     "stomach", "left_arm",
                                                 "right_arm", "left_leg", "right_leg", "neck"};
    if (kill.hitgroup > 0 && kill.hitgroup < 9) data["hitgroup"] = kHitgroups[kill.hitgroup];
    // A suicide or the world has no attacker: the site counts the death and nobody's kill.
    if (kill.attacker != 0 && kill.attacker != kill.victim) {
        data["attacker"] = Identity(kill.attacker);
        if (!kill.attacker_name.empty()) data["attacker_name"] = kill.attacker_name;
        const auto [team, other] = Teams(kill.attacker, kill.victim);
        // The site skips a teamkill by the teams of the sync; it is counted here instead.
        if (!team.empty() && team == other) {
            Add(kill.attacker, "teamkills", 1);
        } else {
            std::vector<std::string> tags;
            if (!blood_drawn_) tags.push_back("first_blood");
            blood_drawn_ = true;
            if (kill.no_scope) tags.push_back("no_scope");
            if (kill.thru_smoke) tags.push_back("thru_smoke");
            if (kill.wallbang) tags.push_back("wallbang");
            if (kill.blind) tags.push_back("blind");
            if (kill.domination) tags.push_back("domination");
            if (kill.revenge) tags.push_back("revenge");
            if (!tags.empty()) data["tags"] = tags;
        }
    } else if (kill.attacker == kill.victim) {
        Add(kill.victim, "suicides", 1);
    }
    if (kill.assister != 0 && kill.assister != kill.victim) data["assister"] = Identity(kill.assister);
    data["match_id"] = Str(*match, "id").value_or("");
    data["round"] = round_ > 0 ? round_ : Int(*match, "round").value_or(0);
    api_.SendEvent("player.death", kill.victim, kill.victim_name.c_str(), Dump(data).c_str());
}

void Stats::OnRoundEnd(int winner_team, int reason) {
    const auto match = Live(api_);
    // 16, "game commencing", restarts the round that never counted.
    if (!match || reason == 16) return;
    // Nobody won: an empty winner is what the site skips, any other word would read as "both teams lost".
    const Json data = {{"winner", winner_team == 3 ? "ct" : winner_team == 2 ? "t" : ""},
                       {"reason", Reason(reason)},
                       {"scores", Scores(*match)},
                       {"match_id", Str(*match, "id").value_or("")},
                       {"round", round_ > 0 ? round_ : Int(*match, "round").value_or(0)},
                       {"map", Str(*match, "map").value_or("")}};
    api_.SendEvent("round.end", 0, "", Dump(data).c_str());
    Flush();
}

void Stats::OnMatchStart() {
    const auto match = ParseJson(api_.Match());
    if (!match || !match->is_object()) return;
    round_ = 1;
    const Json* teams = Field(*match, "teams");
    const Json data = {{"match_id", Str(*match, "id").value_or("")}, {"map", Str(*match, "map").value_or("")},
                       {"teams", teams != nullptr ? *teams : Json::array()}};
    api_.SendEvent("match.start", 0, "", Dump(data).c_str());
}

void Stats::OnMatchEnd() {
    const auto match = ParseJson(api_.Match());
    if (!match || !match->is_object()) return;
    const Json scores = Scores(*match);
    Json data = {{"match_id", Str(*match, "id").value_or("")}, {"scores", scores}};
    // A draw has no winner.
    std::string winner;
    int64_t best = -1;
    bool tie = false;
    for (auto it = scores.begin(); it != scores.end(); ++it) {
        const int64_t score = it->get<int64_t>();
        if (score > best) {
            best = score;
            winner = it.key();
            tie = false;
        } else if (score == best) {
            tie = true;
        }
    }
    if (!winner.empty() && !tie) data["winner"] = winner;
    api_.SendEvent("match.end", 0, "", Dump(data).c_str());
}

void Stats::OnShot(uint64_t shooter, const std::string& weapon) {
    if (IsShot(weapon)) Add(shooter, "shots", 1);
}

void Stats::OnHurt(uint64_t attacker, uint64_t victim, const std::string& weapon, int damage, int health) {
    // The engine reports the whole blow even when it kills: credit no more than the victim had.
    // ponytail: a victim not hurt yet this round is taken at 100; a healthshot or a custom spawn health is not seen.
    const auto known = health_.find(victim);
    const int dealt = health > 0 ? damage : std::min(damage, known != health_.end() ? known->second : 100);
    if (health > 0) health_[victim] = health;
    else health_.erase(victim);
    if (attacker == 0 || attacker == victim) return;
    const auto [team, other] = Teams(attacker, victim);
    if (team.empty() || other.empty() || team == other) return;
    if (IsShot(weapon)) Add(attacker, "hits", 1);
    Add(attacker, "damage", dealt);
}

void Stats::Flush() {
    while (!counters_.empty()) Flush(counters_.begin()->first);
}

void Stats::Flush(uint64_t player) {
    const auto it = counters_.find(player);
    if (it == counters_.end()) return;
    const Json counters = it->second;
    counters_.erase(it);
    if (!match_.is_object()) return;
    const Json data = {{"counters", counters},
                       {"match_id", Str(match_, "id").value_or("")},
                       {"round", round_ > 0 ? round_ : Int(match_, "round").value_or(0)}};
    api_.SendEvent("player.stats", player, "", Dump(data).c_str());
}

void Stats::Add(uint64_t player, const std::string& counter, int amount) {
    if (amount <= 0 || player == 0) return;
    auto match = Live(api_);
    if (!match) return;
    match_ = std::move(*match);
    counters_[player][counter] += amount;
}

// "ct" or "t" of two humans in the bridge's player list, "" for anyone else; read once, as the bridge
// builds the list on every call.
std::pair<std::string, std::string> Stats::Teams(uint64_t a, uint64_t b) {
    std::pair<std::string, std::string> teams;
    const auto players = ParseJson(api_.Players());
    if (!players || !players->is_array()) return teams;
    const std::string id_a = std::to_string(a), id_b = std::to_string(b);
    for (const auto& p : *players) {
        const std::string id = Str(p, "steam_id").value_or(""), team = Str(p, "team").value_or("");
        if (team != "ct" && team != "t") continue;
        if (id == id_a) teams.first = team;
        if (id == id_b) teams.second = team;
    }
    return teams;
}

}  // namespace flute
