// What the built-in modules (modules/*/metamod/plugin.cpp) share on Metamod:Source: cs2-menus `utils`
// for commands/chat/events/timers, the engine and the bridge's own API. The bridge (src/mm/plugin.cpp)
// sets all of it before it starts a module, and a module never outlives the bridge.
//
// A module's plugin.cpp defines FLUTE_EXT_NAME (its log tag) before including this file.
#pragma once

#include <map>
#include <string>
#include <sys/stat.h>
#include <vector>

#include <ISmmPlugin.h>
#include <engine2/ivengineserver2.h>
#include <entity2/entityidentity.h>
#include <igameevents.h>
#include <mathlib/vector.h>
#include <tier0/utlstring.h>
#include <variant.h>

// wingdi.h defines ERROR as a macro; menus.h has an enum member of that name.
#ifdef ERROR
#undef ERROR
#endif
#include "flute_api.h"
#include "menus.h"

PLUGIN_GLOBALVARS();

extern IVEngineServer2* engine;

namespace flute::ext {

inline IUtilsApi* utils = nullptr;
inline IPlayersApi* players = nullptr;
inline IFluteConnectApi* api = nullptr;
inline std::string game_dir;

inline bool Human(int slot) { return slot >= 0 && slot < 64 && !players->IsFakeClient(slot) && players->GetSteamID64(slot) != 0; }
inline uint64_t SteamId(int slot) { return Human(slot) ? players->GetSteamID64(slot) : 0; }
inline std::string PlayerName(int slot) {
    const char* name = slot >= 0 ? players->GetPlayerName(slot) : nullptr;
    return name != nullptr ? name : "";
}
inline int SlotOf(uint64_t steam_id) {
    const int slot = steam_id != 0 ? players->FindPlayer(static_cast<uint64>(steam_id)) : -1;
    return slot >= 0 && slot < 64 ? slot : -1;
}
// utils keeps one callback per plugin and event name, and the bridge and its modules are one plugin:
// every game event goes through here, registered with utils once, so no hook replaces another.
inline std::map<std::string, std::vector<EventCallback>> events;
inline void HookEvent(const char* name, EventCallback callback) {
    auto& list = events[name];
    if (list.empty())
        utils->HookEvent(g_PLID, name, [key = std::string(name)](const char* event_name, IGameEvent* event, bool dont_broadcast) {
            for (auto& f : events[key]) f(event_name, event, dont_broadcast);
        });
    list.push_back(std::move(callback));
}

// ServerCommand only queues the text; the trailing newline terminates it.
inline void ServerCommand(const std::string& line) { engine->ServerCommand((line + "\n").c_str()); }
inline bool PathExists(const std::string& path) {
    struct stat info;
    return stat((game_dir + "/" + path).c_str(), &info) == 0;
}
// Chat text arrives as the raw `say` argument, usually wrapped in quotes.
inline std::string Unquote(const char* raw) {
    std::string s = raw != nullptr ? raw : "";
    if (!s.empty() && s.front() == '"') s.erase(0, 1);
    if (!s.empty() && s.back() == '"') s.pop_back();
    return s;
}

#ifdef FLUTE_EXT_NAME
// Per translation unit: every module logs under its own tag.
namespace {
inline void Log(const std::string& message) { META_CONPRINTF("[%s] %s\n", FLUTE_EXT_NAME, message.c_str()); }
}  // namespace
#endif

}  // namespace flute::ext
