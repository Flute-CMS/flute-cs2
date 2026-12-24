// The facts the site's statistics are built from, in the canonical payloads of PROTOCOL.md 6:
// player.death (with its tags), round.end, match.start, match.end and player.stats. Counting, points and
// ranks are the site's; so are the scoreboard numbers of the sync, which the bridge reads itself. Nothing
// is sent during warmup, and nothing is counted for a bot.
// Mirrors Stats/core/Stats.cs. Engine-free: the Metamod layer is plugin.cpp.
#pragma once

#include "core/util.h"
#include "flute_api.h"

#include <cstdint>
#include <map>
#include <string>
#include <utility>

namespace flute {

// One kill as the game reports it. A steam id is 0 for a bot or the world; the victim is always a human.
struct Kill {
    uint64_t victim = 0;
    std::string victim_name;
    uint64_t attacker = 0;
    std::string attacker_name;
    uint64_t assister = 0;
    std::string weapon;
    bool headshot = false;
    int hitgroup = 0;  // the engine's number of where the fatal hit landed; 0 = it does not say
    // The event's own: noscope, thrusmoke, penetrated > 0, attackerblind, dominated > 0, revenge > 0.
    bool no_scope = false;
    bool thru_smoke = false;
    bool wallbang = false;
    bool blind = false;
    bool domination = false;
    bool revenge = false;
};

class Stats {
public:
    static constexpr const char* kName = "FluteCS2Stats";

    explicit Stats(IFluteConnectApi& api) : api_(api) {}

    // The round number is taken here: by round_end the engine may already count the next one.
    void OnRoundStart();
    void OnDeath(const Kill& kill);
    // Call it a frame after round_end, so that the bridge already sees the new score.
    void OnRoundEnd(int winner_team, int reason);
    // The match went live (warmup is over).
    void OnMatchStart();
    // The final scoreboard is on screen.
    void OnMatchEnd();
    // weapon_fire of a human; the name may carry the weapon_ prefix.
    void OnShot(uint64_t shooter, const std::string& weapon);
    // player_hurt of a human victim. attacker is 0 for a bot or the world; health is what is left.
    void OnHurt(uint64_t attacker, uint64_t victim, const std::string& weapon, int damage, int health);
    // One more of a word of player.stats (mvp, bombs_planted, ...) for a human.
    void Count(uint64_t player, const std::string& counter) { Add(player, counter, 1); }
    // player.stats of everybody whose counters moved: at the end of a round and before a map change.
    // The bridge gives each event its id once, so a batch sent again adds once.
    void Flush();
    // The player leaves: their counters go now.
    void Flush(uint64_t player);

private:
    void Add(uint64_t player, const std::string& counter, int amount);
    std::pair<std::string, std::string> Teams(uint64_t a, uint64_t b);

    IFluteConnectApi& api_;
    int64_t round_ = 0;
    bool blood_drawn_ = false;
    std::map<uint64_t, std::map<std::string, int64_t>> counters_;
    // The match as the last counted fact saw it. Counters are sent with it: at map end, on shutdown and on a
    // late disconnect the game's entities may already be freed, and reading them then crashes the server.
    Json match_;
    // Health a hit left each player with this round: a killing blow is credited only up to it.
    std::map<uint64_t, int> health_;
};

}  // namespace flute
