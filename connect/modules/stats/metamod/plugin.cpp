// The statistics module on Metamod:Source: wires the game's events (through cs2-menus `utils`) to flute::Stats.
#include "stats.h"

#include <memory>

#define FLUTE_EXT_NAME "FluteCS2Stats"
#include "ext_host.h"
#include "mm/modules.h"

namespace {
std::unique_ptr<flute::Stats> g_stats;

void CountOn(const char* event_name, const char* counter) {
    using namespace flute::ext;
    flute::ext::HookEvent(event_name, [counter](const char*, IGameEvent* event, bool) {
        const int slot = event->GetPlayerSlot("userid").Get();
        if (g_stats && Human(slot)) g_stats->Count(SteamId(slot), counter);
    });
}
}  // namespace

namespace flute::modules::stats {

Json Defaults() { return Json::object(); }

void Start(const Json&, const std::string&) {
    using namespace flute::ext;
    flute::ext::HookEvent("player_death", [](const char*, IGameEvent* event, bool) {
        const int victim = event->GetPlayerSlot("userid").Get();
        if (!g_stats || !Human(victim)) return;
        const int attacker = event->GetPlayerSlot("attacker").Get();
        const int assister = event->GetPlayerSlot("assister").Get();
        flute::Kill kill;
        kill.victim = SteamId(victim);
        kill.victim_name = PlayerName(victim);
        kill.attacker = SteamId(attacker);
        kill.attacker_name = kill.attacker != 0 ? PlayerName(attacker) : "";
        kill.assister = SteamId(assister);
        kill.weapon = event->GetString("weapon");
        kill.headshot = event->GetBool("headshot");
        kill.hitgroup = event->GetInt("hitgroup");
        kill.no_scope = event->GetBool("noscope");
        kill.thru_smoke = event->GetBool("thrusmoke");
        kill.wallbang = event->GetInt("penetrated") > 0;
        kill.blind = event->GetBool("attackerblind");
        kill.domination = event->GetInt("dominated") > 0;
        kill.revenge = event->GetInt("revenge") > 0;
        g_stats->OnDeath(kill);
    });
    flute::ext::HookEvent("weapon_fire", [](const char*, IGameEvent* event, bool) {
        const int shooter = event->GetPlayerSlot("userid").Get();
        if (g_stats && Human(shooter)) g_stats->OnShot(SteamId(shooter), event->GetString("weapon"));
    });
    flute::ext::HookEvent("player_hurt", [](const char*, IGameEvent* event, bool) {
        const int victim = event->GetPlayerSlot("userid").Get();
        if (!g_stats || !Human(victim)) return;
        g_stats->OnHurt(SteamId(event->GetPlayerSlot("attacker").Get()), SteamId(victim), event->GetString("weapon"),
                        event->GetInt("dmg_health"), event->GetInt("health"));
    });
    CountOn("round_mvp", "mvp");
    CountOn("bomb_planted", "bombs_planted");
    CountOn("bomb_defused", "bombs_defused");
    CountOn("bomb_exploded", "bombs_exploded");
    CountOn("hostage_rescued", "hostages");
    flute::ext::HookEvent("player_disconnect", [](const char*, IGameEvent* event, bool) {
        // The slot may already be free: the id comes from the event itself.
        const uint64_t steam_id = event->GetUint64("xuid");
        if (g_stats && steam_id != 0) g_stats->Flush(steam_id);
    });
    utils->MapEndHook(g_PLID, [] {
        if (g_stats) g_stats->Flush();
    });
    flute::ext::HookEvent("round_start", [](const char*, IGameEvent*, bool) {
        if (g_stats) g_stats->OnRoundStart();
    });
    flute::ext::HookEvent("round_end", [](const char*, IGameEvent* event, bool) {
        const int winner = event->GetInt("winner"), reason = event->GetInt("reason");
        utils->NextFrame([winner, reason] {
            if (g_stats) g_stats->OnRoundEnd(winner, reason);
        });
    });
    flute::ext::HookEvent("round_announce_match_start", [](const char*, IGameEvent*, bool) {
        if (g_stats) g_stats->OnMatchStart();
    });
    flute::ext::HookEvent("cs_win_panel_match", [](const char*, IGameEvent*, bool) {
        if (g_stats) g_stats->OnMatchEnd();
    });
    g_stats = std::make_unique<flute::Stats>(*api);
}

void Stop() {
    if (g_stats) g_stats->Flush();
    g_stats.reset();
}

void Tick() {}

}  // namespace flute::modules::stats
