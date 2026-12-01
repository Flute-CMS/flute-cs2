// The reports module on Metamod:Source: wires cs2-menus `utils` to flute::Reports.
#include "reports.h"

#include "integrations.h"

#include <ctime>
#include <memory>

#define FLUTE_EXT_NAME "FluteCS2Reports"
#include "ext_host.h"
#include "mm/modules.h"

#include <engine2/gameshareddefs.h>

namespace {
std::unique_ptr<flute::Reports> g_reports;
}

namespace flute::modules::reports {

Json Defaults() { return Reports::DefaultConfig(); }

void Start(const Json& settings, const std::string&) {
    using namespace flute::ext;
    // The command name is read once: utils cannot rename a registered command.
    const std::string name = Str(settings, "command").value_or("report");
    utils->RegCommand(g_PLID, {}, {"!" + name, "/" + name}, [](int slot, const char*) {
        if (g_reports && Human(slot)) g_reports->Command(players->GetSteamID64(slot));
        return true;  // swallow the chat line
    });
    // `mute`: another plugin swallowed the line (a gag) - it was never said.
    utils->AddChatListenerPost(g_PLID, [](int slot, const char* content, bool mute, bool team) {
        if (g_reports && !mute && Human(slot)) g_reports->OnChat(players->GetSteamID64(slot), Unquote(content), team);
        return true;
    });
    utils->MapStartHook(g_PLID, [](const char*) {
        if (g_reports) g_reports->OnMapStart();
    });
    g_reports = std::make_unique<Reports>(
        *api, settings,
        [] {
            CGlobalVars* globals = utils->GetCGlobalVars();
            return globals != nullptr ? globals->tickcount : 0;
        },
        [] { return static_cast<int64_t>(std::time(nullptr)); });
}

void Stop() { g_reports.reset(); }

void Tick() {}

}  // namespace flute::modules::reports
