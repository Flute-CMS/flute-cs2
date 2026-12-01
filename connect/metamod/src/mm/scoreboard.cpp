#include "mm/scoreboard.h"

#include <cstring>
#include <map>
#include <string>

#include "mm/plugin.h"  // g_SMAPI

#include <entity2/entityidentity.h>
#include <entity2/entitysystem.h>
#include <gameentitysystem.h>
#include <schemasystem/schemasystem.h>

namespace flute::mm {
namespace {

#ifdef _WIN32
constexpr const char* kServerModule = "server.dll";
#else
constexpr const char* kServerModule = "libserver.so";
#endif

// -1 = the class or the field is not in this build of the game. Looked up once per field.
int Offset(const char* cls, const char* field) {
    static std::map<std::string, int> cache;
    const std::string key = std::string(cls) + "::" + field;
    if (const auto hit = cache.find(key); hit != cache.end()) return hit->second;

    int offset = -1;
    static ISchemaSystem* schema =
        static_cast<ISchemaSystem*>(g_SMAPI->GetEngineFactory()(SCHEMASYSTEM_INTERFACE_VERSION, nullptr));
    CSchemaSystemTypeScope* scope = schema != nullptr ? schema->FindTypeScopeForModule(kServerModule) : nullptr;
    const SchemaClassInfoData_t* info = scope != nullptr ? scope->FindDeclaredClass(cls).Get() : nullptr;
    if (info != nullptr && info->m_pFields != nullptr)
        for (int i = 0; i < info->m_nNumFields; ++i)
            if (info->m_pFields[i].m_pName != nullptr && std::strcmp(info->m_pFields[i].m_pName, field) == 0)
                offset = info->m_pFields[i].m_nSingleInheritanceOffset;
    cache[key] = offset;
    return offset;
}

template <typename T>
T Read(const void* object, const char* cls, const char* field, T fallback = T()) {
    const int offset = Offset(cls, field);
    if (object == nullptr || offset < 0) return fallback;
    T value;
    std::memcpy(&value, static_cast<const char*>(object) + offset, sizeof(T));
    return value;
}

// Walks the active entity list: needs nothing from the SDK that is not inline in its headers.
template <typename Fn>
void ForEach(CGameEntitySystem* entities, const char* classname, Fn fn) {
    if (entities == nullptr) return;
    for (CEntityIdentity* id = entities->m_EntityList.m_pFirstActiveEntity; id != nullptr; id = id->m_pNext) {
        const char* name = id->GetClassname();
        if (id->m_pInstance != nullptr && name != nullptr && std::strcmp(name, classname) == 0) fn(id);
    }
}

}  // namespace

bool ReadScoreboard(CGameEntitySystem* entities, int slot, Scoreboard* out) {
    bool found = false;
    ForEach(entities, "cs_player_controller", [&](CEntityIdentity* id) {
        // A player's controller is the entity right after the world: index = slot + 1.
        if (found || id->GetEntityIndex().Get() != slot + 1) return;
        found = true;
        const void* controller = id->m_pInstance;
        out->ping = static_cast<int>(Read<uint32>(controller, "CCSPlayerController", "m_iPing"));
        out->score = Read<int32>(controller, "CCSPlayerController", "m_iScore");
        out->team = Read<uint8>(controller, "CBaseEntity", "m_iTeamNum");

        const void* tracking = Read<const void*>(controller, "CCSPlayerController", "m_pActionTrackingServices", nullptr);
        const int stats = Offset("CCSPlayerController_ActionTrackingServices", "m_matchStats");
        if (tracking == nullptr || stats < 0) return;
        const void* match = static_cast<const char*>(tracking) + stats;  // CSMatchStats_t : CSPerRoundStats_t
        out->kills = Read<int32>(match, "CSPerRoundStats_t", "m_iKills");
        out->deaths = Read<int32>(match, "CSPerRoundStats_t", "m_iDeaths");
        out->assists = Read<int32>(match, "CSPerRoundStats_t", "m_iAssists");
        out->headshots = Read<int32>(match, "CSPerRoundStats_t", "m_iHeadShotKills");
    });
    return found;
}

std::pair<int, int> ReadTeamScores(CGameEntitySystem* entities) {
    std::pair<int, int> scores{0, 0};
    ForEach(entities, "cs_team_manager", [&](CEntityIdentity* id) {
        const int team = Read<uint8>(id->m_pInstance, "CBaseEntity", "m_iTeamNum");
        const int score = Read<int32>(id->m_pInstance, "CTeam", "m_iScore");
        if (team == 3) scores.first = score;
        if (team == 2) scores.second = score;
    });
    return scores;
}

int ReadRoundsPlayed(CCSGameRules* rules) {
    const int rounds = Read<int32>(rules, "CCSGameRules", "m_totalRoundsPlayed");
    return rounds > 0 ? rounds : 0;
}

bool ReadWarmup(CCSGameRules* rules) { return Read<bool>(rules, "CCSGameRules", "m_bWarmupPeriod"); }

}  // namespace flute::mm
