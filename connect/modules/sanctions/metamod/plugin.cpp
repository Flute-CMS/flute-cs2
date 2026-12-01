// The sanctions module on Metamod:Source: wires cs2-menus `utils` and Pisex AdminSystem to flute::Sanctions.
#include "sanctions.h"

#include <ctime>
#include <memory>

#define FLUTE_EXT_NAME "FluteCS2Sanctions"
#include "ext_host.h"
#include "mm/modules.h"

#include "admin.h"

namespace {

using namespace flute::ext;

std::unique_ptr<flute::Sanctions> g_sanctions;
IAdminApi* g_admin = nullptr;  // optional: Pisex AdminSystem, for the sanctions admins issue in the game
constexpr int kSlots = 64;

// AdminSystem reports a chat/voice block that ran out exactly like a console unblock, and has
// already cleared it by then: the expiry polled a second earlier tells the two apart.
int g_block_until[kSlots][RT_SILENCE + 1];

void ReportSanction(uint64_t steam_id, const char* name, int type, bool lifted, int seconds, const char* reason, int admin) {
    if (!g_sanctions || steam_id == 0 || type < RT_BAN || type > RT_SILENCE) return;
    flute::SanctionReport s;
    s.steam_id = steam_id;
    s.name = name != nullptr ? name : "";
    s.lifted = lifted;
    s.seconds = seconds > 0 ? seconds : 0;
    s.reason = reason != nullptr ? reason : "";
    s.source = "adminsystem";
    // AdminSystem passes the admin's slot, -1 for the console. Its re-read of a player's
    // punishments from the database passes a row id instead, so only a slot that holds an admin
    // right now is taken for one.
    if (admin >= 0 && admin < kSlots && Human(admin) && g_admin->IsAdmin(admin)) {
        s.admin = players->GetSteamID64(admin);
        s.admin_name = PlayerName(admin);
    }
    // Silence is both blocks at once.
    const std::vector<std::string> types = type == RT_BAN ? std::vector<std::string>{"ban"}
                                         : type == RT_GAG ? std::vector<std::string>{"gag"}
                                         : type == RT_MUTE ? std::vector<std::string>{"mute"}
                                         : lifted ? std::vector<std::string>{"all"}
                                                  : std::vector<std::string>{"gag", "mute"};
    for (const auto& t : types) {
        s.type = t;
        g_sanctions->Report(s);
    }
}

// AdminSystem has no way to remove a callback: see README "AdminSystem sanctions" about unloading.
void RegisterAdminSystem() {
    g_admin->OnPlayerPunish(g_PLID, [](int slot, int type, int seconds, const char* reason, int admin) {
        if (slot < 0 || slot >= kSlots) return;
        ReportSanction(players->GetSteamID64(slot), players->GetPlayerName(slot), type, false, seconds, reason, admin);
    });
    g_admin->OnOfflinePlayerPunish(g_PLID, [](const char* steam_id, const char*, int type, int seconds, const char* reason, int admin) {
        ReportSanction(flute::ParseUint(steam_id != nullptr ? steam_id : "").value_or(0), "", type, false, seconds, reason, admin);
    });
    g_admin->OnPlayerUnpunish(g_PLID, [](int slot, int type, int admin) {
        if (slot < 0 || slot >= kSlots || type < RT_BAN || type > RT_SILENCE) return;
        const int until = g_block_until[slot][type];
        if (admin == -1 && until > 0 && until <= std::time(nullptr)) return;
        ReportSanction(players->GetSteamID64(slot), players->GetPlayerName(slot), type, true, 0, "", admin);
    });
    g_admin->OnOfflinePlayerUnpunish(g_PLID, [](const char* steam_id, int type, int admin) {
        ReportSanction(flute::ParseUint(steam_id != nullptr ? steam_id : "").value_or(0), "", type, true, 0, "", admin);
    });
}

void Kick(int slot, const std::string& reason) {
    // CS2 shows the kicked player a stock message; the reason goes to the server log only.
    if (slot >= 0) engine->DisconnectClient(CPlayerSlot(slot), NETWORK_DISCONNECT_KICKED, reason.c_str());
}

}  // namespace

namespace flute::modules::sanctions {

Json Defaults() { return Sanctions::DefaultConfig(); }

void Start(const Json& settings, const std::string& state_path) {
    using namespace flute::ext;
    // Steam authorisation, not connect_full: a locally banned player is dropped before they finish loading.
    players->HookOnClientAuthorized(g_PLID, [](int slot, uint64 steam_id) {
        if (!g_sanctions || steam_id == 0 || players->IsFakeClient(slot)) return;
        if (const auto reason = g_sanctions->OnPlayerJoined(steam_id)) Kick(slot, *reason);
    });
    // false = block the message (utils' pre-listener contract).
    utils->AddChatListenerPre(g_PLID, [](int slot, const char*, bool) {
        return !g_sanctions || !Human(slot) || !g_sanctions->OnChat(players->GetSteamID64(slot));
    });
    // false = nobody hears this speaker.
    utils->HookIsHearingClient(g_PLID, [](int slot) {
        return !g_sanctions || !Human(slot) || !g_sanctions->IsVoiceMuted(players->GetSteamID64(slot));
    });
    utils->MapStartHook(g_PLID, [](const char*) {
        if (g_sanctions) g_sanctions->Attach();
    });
    g_sanctions = std::make_unique<Sanctions>(
        *api, flute::Server{ext::ServerCommand, ext::PathExists}, [](uint64_t steam_id, const std::string& reason) { Kick(SlotOf(steam_id), reason); },
        settings, state_path, [] { return static_cast<int64_t>(std::time(nullptr)); });
    g_sanctions->Attach();
}

void Stop() { g_sanctions.reset(); }

// Once a second, not once at load: AdminSystem may load after this plugin or be unloaded under it,
// and a stale pointer would be called on the next tick.
void Tick() {
    int ret = META_IFACE_FAILED;
    auto* admin = static_cast<IAdminApi*>(g_SMAPI->MetaFactory(Admin_INTERFACE, &ret, nullptr));
    if (ret == META_IFACE_FAILED) admin = nullptr;
    if (admin != g_admin) {
        g_admin = admin;
        if (g_admin != nullptr) RegisterAdminSystem();
    }
    if (g_admin == nullptr) return;
    for (int slot = 0; slot < kSlots; ++slot)
        for (int type = RT_MUTE; type <= RT_SILENCE; ++type) g_block_until[slot][type] = g_admin->GetPlayerPunishmentExpired(slot, type);
}

}  // namespace flute::modules::sanctions
