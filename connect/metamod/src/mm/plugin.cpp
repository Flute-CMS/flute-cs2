// Metamod:Source entry point. Wires cs2-menus `utils` callbacks to flute::Connector.
//
// Threading: everything here runs on the game thread - utils dispatches commands, chat, events and
// timers from the server frame, and ISteamHTTP completions come from SteamGameServer_RunCallbacks.
#include "core/connector.h"
#include "core/text.h"
#include "mm/mm_host.h"
#include "mm/modules.h"
#include "core/config.h"
#include "ext_host.h"

#include <cstdio>
#include <ctime>
#include <memory>
#include <optional>
#include <sstream>
#include <string>
#include <vector>

#include "mm/plugin.h"

#include <engine2/ivengineserver2.h>
#include <entity2/entityidentity.h>
#include <icvar.h>
#include <igameevents.h>
#include <mathlib/vector.h>
#include <tier0/utlstring.h>
#include <entity2/variant.h>

#include "admin.h"
// wingdi.h defines ERROR as a macro; menus.h has an enum member of that name.
#ifdef ERROR
#undef ERROR
#endif
#include "menus.h"

FlutePlugin g_FlutePlugin;
PLUGIN_EXPOSE(FlutePlugin, g_FlutePlugin);

IVEngineServer2* engine = nullptr;

namespace {

using flute::Connector;
using flute::OnlinePlayer;

IUtilsApi* g_utils = nullptr;
IMenusApi* g_menus = nullptr;
IPlayersApi* g_players = nullptr;
IAdminApi* g_admin = nullptr;  // optional: AdminSystem, for the mm_flute_* permission check

std::unique_ptr<flute::mm::MetamodHost> g_host;
std::unique_ptr<Connector> g_connector;
CTimer* g_timer = nullptr;

constexpr const char* kLog = "[FluteCS2Connect] ";

std::vector<std::string> Tokens(const std::string& text) {
    std::vector<std::string> out;
    std::istringstream in(text);
    for (std::string t; in >> t;) {
        if (t.size() >= 2 && t.front() == '"' && t.back() == '"') t = t.substr(1, t.size() - 2);
        else if (!t.empty() && (t.front() == '"' || t.back() == '"')) t.erase(t.front() == '"' ? 0 : t.size() - 1, 1);
        if (!t.empty()) out.push_back(t);
    }
    return out;
}

// Chat text arrives as the raw `say` argument, usually wrapped in quotes.
std::string Unquote(const char* raw) {
    std::string s = raw != nullptr ? raw : "";
    if (!s.empty() && s.front() == '"') s.erase(0, 1);
    if (!s.empty() && s.back() == '"') s.pop_back();
    return s;
}

// "1.9.0" / "1.9.0f" -> true when >= major.minor.patch.
bool VersionAtLeast(const char* version, int major, int minor, int patch) {
    int v[3] = {0, 0, 0};
    std::sscanf(version != nullptr ? version : "", "%d.%d.%d", &v[0], &v[1], &v[2]);
    if (v[0] != major) return v[0] > major;
    if (v[1] != minor) return v[1] > minor;
    return v[2] >= patch;
}

void Reply(int slot, const std::string& line) {
    if (slot < 0) META_CONPRINTF("%s%s\n", kLog, line.c_str());
    else g_utils->PrintToConsole(slot, "%s%s\n", kLog, line.c_str());
}

// mm_flute_* from a player's console: AdminSystem permission from config.json (server console always may).
bool Allowed(int slot) {
    if (slot < 0) return true;
    const bool ok = g_admin != nullptr && g_admin->HasPermission(slot, g_connector->config().admin_permission.c_str());
    if (!ok) Reply(slot, "You do not have access to this command.");
    return ok;
}

OnlinePlayer PlayerFor(int slot) { return g_host->PlayerAt(slot); }

bool Human(int slot) { return slot >= 0 && !g_players->IsFakeClient(slot) && g_players->GetSteamID64(slot) != 0; }

void RegisterConsoleCommands() {
    g_utils->RegCommand(g_PLID, {"mm_flute_setup"}, {}, [](int slot, const char* content) {
        // Console or RCON only: an in-game admin could point the plugin at a site of their own and collect the token.
        if (slot >= 0) {
            Reply(slot, "mm_flute_setup runs only in the server console.");
            return true;
        }
        const auto args = Tokens(content != nullptr ? content : "");
        if (args.size() < 3) {
            Reply(slot, "Usage: mm_flute_setup your-site.com flute_srv_... (the site without https://: the console drops everything after //)");
            return true;
        }
        Reply(slot, g_connector->Setup(args[1], args[2], [slot](const std::string& result) { Reply(slot, result); }));
        return true;
    });
    g_utils->RegCommand(g_PLID, {"mm_flute_status"}, {}, [](int slot, const char*) {
        if (!Allowed(slot)) return true;
        for (const auto& line : g_connector->Status()) Reply(slot, line);
        return true;
    });
    g_utils->RegCommand(g_PLID, {"mm_flute_reload"}, {}, [](int slot, const char*) {
        if (!Allowed(slot)) return true;
        g_connector->Stop();
        g_connector->Start();
        Reply(slot, "config.json reloaded (chat command names apply after a plugin reload).");
        return true;
    });
}

using ChatRun = std::function<void(int slot, const std::vector<std::string>& args)>;

// `taken`: a chat name cs2-menus itself registers by default. utils calls EVERY plugin's handler
// for a name, so sharing one would open two menus at once; that variant is left to utils.
void RegisterChat(const std::string& name, ChatRun run, const std::string& taken = "", std::vector<std::string> extra = {}) {
    if (name.empty()) return;
    std::vector<std::string> chat = std::move(extra);
    for (const std::string& variant : {"!" + name, "/" + name})
        if (flute::Lower(variant) != taken) chat.push_back(variant);
    g_utils->RegCommand(g_PLID, {}, chat, [run](int slot, const char* content) {
        if (Human(slot)) run(slot, Tokens(Unquote(content)));
        return true;  // swallow the chat line
    });
}

void RegisterChatCommands(const flute::mm::UtilsFeatures& features) {
    const auto& names = g_connector->config().commands;
    RegisterChat(names.link, [](int slot, const std::vector<std::string>& args) {
        g_connector->LinkCommand(PlayerFor(slot), args.size() > 1 ? args[1] : "");
    });
    RegisterChat(names.balance, [](int slot, const std::vector<std::string>&) { g_connector->BalanceCommand(PlayerFor(slot)); });
    RegisterChat(names.login, [](int slot, const std::vector<std::string>&) { g_connector->LoginCommand(PlayerFor(slot)); });
    // utils' default MenuChangeCommand is "!menu" (its menu-type picker): we answer "/menu" and "!flute".
    RegisterChat(names.menu, [](int slot, const std::vector<std::string>&) { g_connector->MenuCommand(g_players->GetSteamID64(slot)); },
                 "!menu", {"!flute", "/flute"});

    // cs2-menus >= 1.9.0 owns !settings and lets plugins add entries to it (hooks below), so there
    // only "/settings" (or a renamed command) opens the site page directly.
    RegisterChat(names.settings, [](int slot, const std::vector<std::string>&) { g_connector->SettingsCommand(g_players->GetSteamID64(slot)); },
                 features.v190 ? "!settings" : "");
}

// The site's core.settings page inside the cs2-menus !settings menu.
void RegisterSettingsHooks() {
    static const std::string kPrefix = "flute:";
    g_utils->HookOnSettingsOpen(g_PLID, [](int slot, Menu& menu) {
        if (!Human(slot) || !g_connector->MenuEnabled()) return;
        const uint64_t sid = g_players->GetSteamID64(slot);
        const auto options = g_connector->SettingsOptions(sid);
        if (options.empty()) {
            // Nothing cached yet (a fetch just started) or no toggles: an entry that opens our page.
            const std::string label = flute::Phrase(g_connector->config().language, "settings_entry");
            g_menus->AddItemMenu(menu, (kPrefix + "open").c_str(), label.c_str(), ITEM_DEFAULT);
            return;
        }
        const bool hud = g_host->HudMenu(slot);
        for (const auto& option : options) {
            const std::string key = kPrefix + option.key;
            const std::string& text = hud ? option.label : option.label_short;
            const int type = option.enabled ? ITEM_DEFAULT : ITEM_DISABLED;
            if (option.toggle && hud) {
                // HUD toggles flip in place: no redraw needed after the site answers.
                g_menus->AddToggleMenu(menu, key.c_str(), text.c_str(), *option.toggle,
                                       [sid, k = option.key](const char*, bool, int, int) { g_connector->SettingsSelect(sid, k, [] {}); }, type);
            } else {
                const std::string line = option.toggle ? text + (*option.toggle ? " [ON]" : " [OFF]") : text;
                g_menus->AddItemMenu(menu, key.c_str(), line.c_str(), type);
            }
        }
    });
    g_utils->HookOnSettingsItem(g_PLID, [](const char* back, const char*, int, int slot) {
        const std::string b = back != nullptr ? back : "";
        if (b.compare(0, kPrefix.size(), kPrefix) != 0 || !Human(slot)) return;
        const uint64_t sid = g_players->GetSteamID64(slot);
        const std::string key = b.substr(kPrefix.size());
        if (key == "open") return g_connector->SettingsCommand(sid);
        g_connector->SettingsSelect(sid, key, [slot] { g_utils->OpenSettingsMenu(slot); });
    });
}

void RegisterEvents() {
    // Steam authorisation, not connect_full: the SteamID is known here.
    g_players->HookOnClientAuthorized(g_PLID, [](int slot, uint64 steam_id) {
        if (steam_id == 0 || g_players->IsFakeClient(slot)) return;
        OnlinePlayer player = PlayerFor(slot);
        player.steam_id = steam_id;
        g_connector->OnPlayerJoined(player);
    });
    flute::ext::utils = g_utils;
    flute::ext::HookEvent("player_disconnect", [](const char*, IGameEvent* event, bool) {
        // The slot may already be free: take the id and name from the event itself.
        const uint64_t sid = event->GetUint64("xuid");
        if (sid != 0) g_connector->OnPlayerLeft(sid, event->GetString("name"), std::to_string(event->GetInt("reason")));
    });
    g_utils->MapStartHook(g_PLID, [](const char* map) {
        g_host->SetMap(map != nullptr ? map : "");
        g_connector->OnMapStart(map != nullptr ? map : "");
    });
    // `mute`: another plugin swallowed the line (a gag) - it was never said.
    g_utils->AddChatListenerPost(g_PLID, [](int slot, const char* content, bool mute, bool team) {
        if (mute || !Human(slot)) return true;
        const char* name = g_players->GetPlayerName(slot);
        g_connector->OnChat(g_players->GetSteamID64(slot), name != nullptr ? name : "", Unquote(content), team);
        return true;
    });
}

// The modules built into the plugin, in the order they start.
struct BuiltIn {
    const char* section;  // of config.json
    const char* state;    // its state file under data/, "" = none
    flute::Json (*defaults)();
    void (*start)(const flute::Json& settings, const std::string& state_path);
    void (*stop)();
    void (*tick)();
};

namespace m = flute::modules;
const BuiltIn kModules[] = {
    {"stats", "", m::stats::Defaults, m::stats::Start, m::stats::Stop, m::stats::Tick},
    {"sanctions", "sanctions.json", m::sanctions::Defaults, m::sanctions::Start, m::sanctions::Stop, m::sanctions::Tick},
    {"reports", "", m::reports::Defaults, m::reports::Start, m::reports::Stop, m::reports::Tick},
    {"privileges", "grants.json", m::privileges::Defaults, m::privileges::Start, m::privileges::Stop, m::privileges::Tick},
};
std::vector<const BuiltIn*> g_started;

void StartModules(const std::string& base) {
    if (!g_started.empty()) return;
    flute::ext::utils = g_utils;
    flute::ext::players = g_players;
    flute::ext::api = g_connector->Extensions();
    flute::ext::game_dir = base;
    const std::string config = base + "/addons/configs/FluteCS2Connect/config.json";
    for (const BuiltIn& module : kModules) {
        const auto settings = flute::LoadModuleSection(config, module.section, module.defaults());
        if (!settings) continue;
        const std::string state = *module.state != '\0' ? base + "/addons/FluteCS2Connect/data/" + module.state : "";
        module.start(*settings, state);
        g_started.push_back(&module);
    }
}

// Once a second, not once at load: AdminSystem may load after this plugin or be unloaded under it,
// and a stale pointer would be called on the next permission check.
void PollAdminSystem() {
    int ret = META_IFACE_FAILED;
    auto* admin = static_cast<IAdminApi*>(g_SMAPI->MetaFactory(Admin_INTERFACE, &ret, nullptr));
    g_admin = ret == META_IFACE_FAILED ? nullptr : admin;
}

}  // namespace

bool FlutePlugin::Load(PluginId id, ISmmAPI* ismm, char* error, size_t maxlen, bool late) {
    (void)late;
    PLUGIN_SAVEVARS();
    GET_V_IFACE_CURRENT(GetEngineFactory, engine, IVEngineServer2, INTERFACEVERSION_VENGINESERVER);
    GET_V_IFACE_CURRENT(GetEngineFactory, g_pCVar, ICvar, CVAR_INTERFACE_VERSION);
    g_SMAPI->AddListener(this, this);
    return true;
}

// The connector exists once cs2-menus is there (AllPluginsLoaded); until then the answer is "not yet",
// which is why extensions ask again every second instead of once.
void* FlutePlugin::OnMetamodQuery(const char* iface, int* ret) {
    if (g_connector && iface != nullptr && std::string(iface) == FLUTE_CONNECT_INTERFACE) {
        if (ret != nullptr) *ret = META_IFACE_OK;
        return g_connector->Extensions();
    }
    if (ret != nullptr) *ret = META_IFACE_FAILED;
    return nullptr;
}

// cs2-menus registers its interfaces in its own Load, so they are only reachable from here.
void FlutePlugin::AllPluginsLoaded() {
    int ret = META_IFACE_FAILED;
    g_utils = static_cast<IUtilsApi*>(g_SMAPI->MetaFactory(UTILS_INTERFACE, &ret, nullptr));
    if (ret == META_IFACE_FAILED) g_utils = nullptr;
    g_menus = static_cast<IMenusApi*>(g_SMAPI->MetaFactory(MENUS_INTERFACE, &ret, nullptr));
    if (ret == META_IFACE_FAILED) g_menus = nullptr;
    g_players = static_cast<IPlayersApi*>(g_SMAPI->MetaFactory(PLAYERS_INTERFACE, &ret, nullptr));
    if (ret == META_IFACE_FAILED) g_players = nullptr;

    if (g_utils == nullptr || g_menus == nullptr || g_players == nullptr) {
        // Inert, not unloaded: Pisex plugins run `meta unload` on themselves here, but a missing
        // dependency should read as one clear line, not as a plugin that vanished from `meta list`.
        META_CONPRINTF("%sERROR cs2-menus (the `utils` Metamod plugin, github.com/Pisex/cs2-menus) is not loaded. "
                       "FluteCS2Connect needs it for commands, chat, events, menus and timers and stays inactive.\n", kLog);
        return;
    }

    flute::mm::UtilsFeatures features;
    features.v190 = VersionAtLeast(g_utils->GetVersion(), 1, 9, 0);
    if (!features.v190)
        META_CONPRINTF("%scs2-menus %s is older than 1.9.0: no toasts, no !settings entries, no HUD toggles.\n", kLog, g_utils->GetVersion());

    const std::string base = g_SMAPI->GetBaseDir();
    g_host = std::make_unique<flute::mm::MetamodHost>(g_utils, g_menus, g_players, base, features);
    g_connector = std::make_unique<Connector>(*g_host, base + "/addons/configs/FluteCS2Connect/config.json",
                                              base + "/addons/FluteCS2Connect/data/state.json", PLUGIN_FULL_VERSION,
                                              std::string("Metamod:Source + cs2-menus ") + g_utils->GetVersion());
    g_connector->Start();

    RegisterConsoleCommands();
    RegisterChatCommands(features);
    RegisterEvents();
    if (features.v190) RegisterSettingsHooks();
    PollAdminSystem();
    StartModules(base);

    // utils timers run from GameFrame, i.e. only while a map is loaded - which is also when
    // there is anything to sync.
    g_timer = g_utils->CreateTimer(1.0f, [] {
        g_connector->Tick();
        PollAdminSystem();
        for (const BuiltIn* module : g_started) module->tick();
        return 1.0f;
    });
}

bool FlutePlugin::Unload(char* error, size_t maxlen) {
    (void)error;
    (void)maxlen;
    // Order matters: nothing that can call back into this module may outlive it.
    if (g_utils != nullptr) {
        if (g_timer != nullptr) g_utils->RemoveTimer(g_timer);
        g_utils->ClearAllHooks(g_PLID);
    }
    if (g_host) {
        g_host->CloseOurMenus();
        g_host->Shutdown();
    }
    for (const BuiltIn* module : g_started) module->stop();
    g_started.clear();
    flute::ext::events.clear();
    flute::ext::api = nullptr;
    g_timer = nullptr;
    g_connector.reset();
    g_host.reset();
    return true;
}
