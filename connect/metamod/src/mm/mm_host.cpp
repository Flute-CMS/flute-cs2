// Core headers first: they only pull the standard library and nlohmann/json, which should not see
// the SDK's macros.
#include "mm/mm_host.h"

#include "core/text.h"
#include "mm/scoreboard.h"

#include <chrono>
#include <cstdio>
#include <cstdlib>

#include "mm/plugin.h"  // PLUGIN_GLOBALVARS: g_SMAPI for META_CONPRINTF

#include <engine2/ivengineserver2.h>
#include <entity2/entityidentity.h>
#include <engine2/gameshareddefs.h>
#include <igameevents.h>
#include <mathlib/vector.h>
#include <steam/steam_gameserver.h>
#include <tier0/convar.h>
#include <tier0/utlstring.h>
#include <variant.h>

// wingdi.h defines ERROR as a macro; menus.h has an enum member of that name.
#ifdef ERROR
#undef ERROR
#endif
#include "menus.h"

extern IVEngineServer2* engine;

namespace flute::mm {

namespace {

constexpr int kMaxSlots = 64;
// Our item keys inside a cs2-menus Menu. The prefix keeps site ids ("back", "exit", "next" are
// ids a site module could pick) apart from the navigation keys cs2-menus reports.
const std::string kKey = "flute:";

}  // namespace

// One in-flight ISteamHTTP request. The CCallResult is dispatched by SteamGameServer_RunCallbacks,
// i.e. on the game thread, once per server frame.
struct MetamodHost::PendingRequest {
    MetamodHost* owner = nullptr;
    HTTPRequestHandle handle = INVALID_HTTPREQUEST_HANDLE;
    CCallResult<PendingRequest, HTTPRequestCompleted_t> call;
    std::function<void(const HttpResponse&)> done;

    void OnCompleted(HTTPRequestCompleted_t* result, bool io_failure) {
        ISteamHTTP* http = SteamGameServerHTTP();
        HttpResponse response;
        if (io_failure || result == nullptr || !result->m_bRequestSuccessful || http == nullptr) {
            response.error = "no answer (timeout, DNS or TLS failure)";
        } else {
            response.status = static_cast<int>(result->m_eStatusCode);
            uint32 size = 0;
            if (http->GetHTTPResponseBodySize(handle, &size) && size > 0) {
                response.body.resize(size);
                http->GetHTTPResponseBodyData(handle, reinterpret_cast<uint8*>(&response.body[0]), size);
            }
            uint32 header = 0;
            if (http->GetHTTPResponseHeaderSize(handle, "Retry-After", &header) && header > 0 && header < 32) {
                std::string value(header, '\0');
                if (http->GetHTTPResponseHeaderValue(handle, "Retry-After", reinterpret_cast<uint8*>(&value[0]), header))
                    response.retry_after = std::atoi(value.c_str());  // HTTP-date form is not used by the site
            }
        }
        if (http != nullptr) http->ReleaseHTTPRequest(handle);

        // Removing ourselves destroys this object (and the CCallResult we are called from - Steam
        // allows that, CS2Fixes does the same with `delete this`). Touch no member afterwards.
        auto callback = std::move(done);
        MetamodHost* host = owner;
        host->pending_.remove_if([this](const std::unique_ptr<PendingRequest>& p) { return p.get() == this; });
        callback(response);
    }
};

MetamodHost::MetamodHost(IUtilsApi* utils, IMenusApi* menus, IPlayersApi* players, std::string game_dir, UtilsFeatures features)
    : utils_(utils), menus_(menus), players_(players), game_dir_(std::move(game_dir)), features_(features) {}

MetamodHost::~MetamodHost() { Shutdown(); }

void MetamodHost::Shutdown() {
    ISteamHTTP* http = SteamGameServerHTTP();
    for (auto& p : pending_) {
        p->call.Cancel();
        if (http != nullptr) http->ReleaseHTTPRequest(p->handle);
    }
    pending_.clear();
}

void MetamodHost::Log(LogLevel level, const std::string& message) {
    const char* tag = level == LogLevel::Error ? "ERROR " : level == LogLevel::Warn ? "WARN " : "";
    META_CONPRINTF("[FluteCS2Connect] %s%s\n", tag, message.c_str());
}

int64_t MetamodHost::NowMs() {
    return std::chrono::duration_cast<std::chrono::milliseconds>(std::chrono::system_clock::now().time_since_epoch()).count();
}

OnlinePlayer MetamodHost::PlayerAt(int slot) const {
    OnlinePlayer p;
    p.slot = slot;
    p.userid = engine->GetPlayerUserId(CPlayerSlot(slot)).Get();
    p.steam_id = players_->GetSteamID64(slot);
    const char* name = players_->GetPlayerName(slot);
    p.name = name != nullptr ? name : "";
    Scoreboard board;
    if (ReadScoreboard(utils_->GetCGameEntitySystem(), slot, &board)) {
        p.ping = board.ping;
        p.team = board.team;
        p.kills = board.kills;
        p.deaths = board.deaths;
        p.assists = board.assists;
        p.headshots = board.headshots;
        p.score = board.score;
    }
    return p;
}

std::vector<OnlinePlayer> MetamodHost::Players() {
    std::vector<OnlinePlayer> list;
    for (int slot = 0; slot < kMaxSlots; ++slot) {
        if (!players_->IsConnected(slot) || players_->IsFakeClient(slot) || !players_->IsAuthenticated(slot)) continue;
        OnlinePlayer p = PlayerAt(slot);
        if (p.steam_id != 0) list.push_back(p);
    }
    return list;
}

int MetamodHost::SlotOf(uint64_t steam_id) const {
    if (steam_id == 0) return -1;
    const int slot = players_->FindPlayer(static_cast<uint64>(steam_id));
    return slot >= 0 && slot < kMaxSlots ? slot : -1;
}

int MetamodHost::MaxPlayers() {
    CGlobalVars* globals = utils_->GetCGlobalVars();
    return globals != nullptr ? globals->maxClients : 0;
}

std::string MetamodHost::HostName() {
    ConVarRefAbstract hostname("hostname");
    return hostname.IsValidRef() ? std::string(hostname.GetString().Get()) : std::string();
}

std::pair<int, int> MetamodHost::TeamScores() { return ReadTeamScores(utils_->GetCGameEntitySystem()); }

int MetamodHost::RoundsPlayed() { return ReadRoundsPlayed(utils_->GetCCSGameRules()); }

bool MetamodHost::Warmup() { return ReadWarmup(utils_->GetCCSGameRules()); }

void MetamodHost::ServerCommand(const std::string& line) {
    // ServerCommand only queues the text; the trailing newline terminates it.
    engine->ServerCommand((line + "\n").c_str());
}

void MetamodHost::KickSlot(int slot, const std::string& reason) {
    if (slot < 0) return;
    // CS2 shows the kicked player a stock message; the reason goes to the server log only.
    engine->DisconnectClient(CPlayerSlot(slot), NETWORK_DISCONNECT_KICKED, reason.c_str());
}

void MetamodHost::Kick(uint64_t steam_id, const std::string& reason) { KickSlot(SlotOf(steam_id), reason); }

void MetamodHost::PrintChat(uint64_t steam_id, const std::string& message) {
    const int slot = SlotOf(steam_id);
    // "%s": the text comes from the site and players; it must never be a format string.
    if (slot >= 0) utils_->PrintToChat(slot, "%s", message.c_str());
}

void MetamodHost::PrintChatAll(const std::string& message) { utils_->PrintToChatAll("%s", message.c_str()); }

void MetamodHost::PrintCenterHtml(uint64_t steam_id, const std::string& html, int seconds) {
    const int slot = SlotOf(steam_id);
    if (slot >= 0) utils_->PrintToCenterHtml(slot, seconds, "%s", html.c_str());
}

void MetamodHost::PrintConsole(uint64_t steam_id, const std::string& message) {
    const int slot = SlotOf(steam_id);
    if (slot >= 0) utils_->PrintToConsole(slot, "%s\n", message.c_str());
}

bool MetamodHost::Notify(uint64_t steam_id, const std::string& title, const std::string& text, const std::string& type, float seconds) {
    const int slot = SlotOf(steam_id);
    if (!features_.v190 || slot < 0) return false;
    const int kind = type == "error" ? 2 : type == "warning" ? 1 : 0;
    // utils prints the fallback to chat itself when the player or the server turned toasts off.
    const std::string fallback = title.empty() ? text : title + ": " + text;
    utils_->ShowNotify(slot, kind, title.c_str(), text.c_str(), seconds, 0, fallback.c_str());
    return true;
}

bool MetamodHost::HudMenu(int slot) const {
    return features_.v190 && menus_->GetMenuType(slot) == MenuType::HUD_LAYOUT;
}

MenuFeatures MetamodHost::Menu() {
    // Reported per server; the default menu type (GetMenuType of an out-of-range slot) stands for
    // everyone. A player on another type still gets a readable page: ShowMenu degrades per player.
    const bool hud = HudMenu(-1);
    MenuFeatures f;
    f.name = hud ? "cs2-menus (HUD)" : "cs2-menus";
    f.descriptions = hud;
    f.toggles = hud;
    f.notifications = features_.v190;
    f.max_items_per_page = hud ? 6 : 0;
    return f;
}

void MetamodHost::ShowMenu(uint64_t steam_id, const MenuView& view, std::function<void(const std::string&)> on_select,
                           std::function<void()> on_back) {
    const int slot = SlotOf(steam_id);
    if (slot < 0) return;
    const bool hud = HudMenu(slot);

    ::Menu menu;
    menus_->SetTitleMenu(menu, view.title.c_str());
    if (!view.description.empty()) {
        if (hud) menus_->SetDescriptionMenu(menu, view.description.c_str());
        else menus_->AddItemMenu(menu, "", view.description.c_str(), ITEM_DISABLED);
    }
    for (const auto& line : view.lines) menus_->AddItemMenu(menu, "", line.c_str(), ITEM_DISABLED);

    for (const auto& option : view.options) {
        const std::string key = kKey + option.key;
        const std::string& text = hud ? option.label : option.label_short;
        const int type = option.enabled ? ITEM_DEFAULT : ITEM_DISABLED;
        if (option.toggle && hud) {
            menus_->AddToggleMenu(menu, key.c_str(), text.c_str(), *option.toggle,
                                  [on_select, k = option.key](const char*, bool, int, int) { on_select(k); }, type);
        } else {
            const std::string line = option.toggle ? text + (*option.toggle ? " [ON]" : " [OFF]") : text;
            menus_->AddItemMenu(menu, key.c_str(), line.c_str(), type);
        }
    }

    menus_->SetBackMenu(menu, view.can_go_back);
    menus_->SetExitMenu(menu, true);
    menus_->SetCallback(menu, [on_select, on_back](const char* back, const char*, int, int) {
        const std::string b = back != nullptr ? back : "";
        if (b == "back") on_back();
        else if (b.compare(0, kKey.size(), kKey) == 0) on_select(b.substr(kKey.size()));
        // "exit"/"next" are handled by cs2-menus itself.
    });
    menus_->DisplayPlayerMenu(menu, slot, true, true);
    // cs2-menus keys descriptions by the Menu's address and copies it on display; drop the entry
    // so a later menu of another plugin at the same stack address does not inherit our text.
    if (hud && !view.description.empty()) menus_->SetDescriptionMenu(menu, "");
    menu_slots_.insert(slot);
}

void MetamodHost::CloseMenu(uint64_t steam_id) {
    const int slot = SlotOf(steam_id);
    if (slot >= 0) menus_->ClosePlayerMenu(slot);
}

void MetamodHost::CloseOurMenus() {
    for (int slot : menu_slots_)
        if (menus_->IsMenuOpen(slot)) menus_->ClosePlayerMenu(slot);
    menu_slots_.clear();
}

void MetamodHost::Http(const HttpRequest& request, std::function<void(const HttpResponse&)> done) {
    HttpResponse failed;
    // Null until the game server has logged on to Steam (GameServerSteamAPIActivated). The
    // connector backs off and retries, so no hook on that event is needed.
    ISteamHTTP* http = SteamGameServerHTTP();
    if (http == nullptr) {
        failed.error = "Steam API is not up yet";
        return done(failed);
    }

    const HTTPRequestHandle handle =
        http->CreateHTTPRequest(request.method == "POST" ? k_EHTTPMethodPOST : k_EHTTPMethodGET, request.url.c_str());
    if (handle == INVALID_HTTPREQUEST_HANDLE) {
        failed.error = "CreateHTTPRequest failed (bad URL?)";
        return done(failed);
    }

    for (const auto& [name, value] : request.headers) {
        if (name == "User-Agent") http->SetHTTPRequestUserAgentInfo(handle, value.c_str());  // appended to Steam's UA
        else http->SetHTTPRequestHeaderValue(handle, name.c_str(), value.c_str());
    }
    if (request.method == "POST") {
        // Raw bytes exactly as signed; the body hash in X-Flute-Signature covers them.
        http->SetHTTPRequestRawPostBody(handle, "application/json; charset=utf-8",
                                        reinterpret_cast<uint8*>(const_cast<char*>(request.body.data())),
                                        static_cast<uint32>(request.body.size()));
    }
    http->SetHTTPRequestNetworkActivityTimeout(handle, static_cast<uint32>(request.timeout_seconds));
    http->SetHTTPRequestAbsoluteTimeoutMS(handle, static_cast<uint32>(request.timeout_seconds) * 1000u + 5000u);

    SteamAPICall_t call = k_uAPICallInvalid;
    if (!http->SendHTTPRequest(handle, &call)) {
        http->ReleaseHTTPRequest(handle);
        failed.error = "SendHTTPRequest failed";
        return done(failed);
    }

    auto pending = std::make_unique<PendingRequest>();
    pending->owner = this;
    pending->handle = handle;
    pending->done = std::move(done);
    pending->call.SetGameserverFlag();
    pending->call.Set(call, pending.get(), &PendingRequest::OnCompleted);
    pending_.push_back(std::move(pending));
}

}  // namespace flute::mm
