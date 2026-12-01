// The privileges module on Metamod:Source: wires cs2-menus `utils` to flute::Privileges.
#include "privileges.h"

#include <ctime>
#include <memory>

#define FLUTE_EXT_NAME "FluteCS2Privileges"
#include "ext_host.h"
#include "mm/modules.h"

namespace {
std::unique_ptr<flute::Privileges> g_privileges;
}

namespace flute::modules::privileges {

Json Defaults() { return Privileges::DefaultConfig(); }

void Start(const Json& settings, const std::string& state_path) {
    using namespace flute::ext;
    utils->MapStartHook(g_PLID, [](const char*) {
        if (g_privileges) g_privileges->Attach();
    });
    g_privileges = std::make_unique<Privileges>(*api, Server{ext::ServerCommand, ext::PathExists}, settings, state_path,
                                                [] { return static_cast<int64_t>(std::time(nullptr)); }, ext::Log);
    g_privileges->Attach();
}

void Stop() { g_privileges.reset(); }

void Tick() {}

}  // namespace flute::modules::privileges
