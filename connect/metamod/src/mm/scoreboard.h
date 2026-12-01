// The scoreboard as the engine holds it: per-player numbers, team scores and the round counter.
// Read through the schema system by class and field NAME (no gamedata file, no hard-coded offsets):
// a field that the game renamed reads as "unknown" and the value stays 0.
// Built only with hl2sdk; nothing here ran on a live server yet (see README.md).
#pragma once

#include <utility>

class CGameEntitySystem;
class CCSGameRules;

namespace flute::mm {

struct Scoreboard {
    int ping = 0, team = 0, kills = 0, deaths = 0, assists = 0, headshots = 0, score = 0;
};

// false = no controller entity in that slot.
bool ReadScoreboard(CGameEntitySystem* entities, int slot, Scoreboard* out);
// {CT, T} from the cs_team_manager entities.
std::pair<int, int> ReadTeamScores(CGameEntitySystem* entities);
int ReadRoundsPlayed(CCSGameRules* rules);
bool ReadWarmup(CCSGameRules* rules);

}  // namespace flute::mm
