// Third-party plugins driven through their own console commands. Console commands are the one API
// every popular CS2 plugin exposes identically across its versions - no compile-time reference, no
// ABI lock, nothing to break when the plugin updates. Mirrors Shared/Integrations.cs.
// Compiled into every extension that needs it: extensions never depend on each other at run time.
#pragma once

#include "core/text.h"
#include "core/util.h"
#include "flute_api.h"

#include <functional>
#include <map>
#include <optional>
#include <string>
#include <vector>

namespace flute {

struct IntegrationSpec {
    std::vector<std::string> detect;              // paths under csgo/ that mean "installed"
    std::map<std::string, std::string> commands;  // op -> template; '\n' separates several lines
};

namespace op {
inline const char* const kBan = "ban";                 // online player
inline const char* const kBanOffline = "ban_offline";  // by SteamID
inline const char* const kUnban = "unban";
inline const char* const kGag = "gag";
inline const char* const kGagOffline = "gag_offline";
inline const char* const kMute = "mute";
inline const char* const kMuteOffline = "mute_offline";
inline const char* const kUngag = "ungag";
inline const char* const kUnmute = "unmute";
inline const char* const kAdminAdd = "admin_add";
inline const char* const kAdminRemove = "admin_remove";
inline const char* const kAdminReload = "admin_reload";
inline const char* const kVipAdd = "vip_add";
inline const char* const kVipRemove = "vip_remove";
inline const char* const kVipReload = "vip_reload";
inline const char* const kCreditsAdd = "credits_add";
inline const char* const kCreditsTake = "credits_take";
inline const char* const kExpAdd = "exp_add";
inline const char* const kExpTake = "exp_take";
}  // namespace op

using Catalog = std::map<std::string, IntegrationSpec, ILess>;
using IMap = std::map<std::string, std::string, ILess>;

// The server as an extension's logic sees it: one console line, and "does this path exist under csgo/".
struct Server {
    std::function<void(const std::string& line)> command;
    std::function<bool(const std::string& path)> present;
};

// The Pisex Metamod ecosystem (all built on the cs2-menus `utils` plugin), verified against their
// sources in September 2026.
Catalog MetamodIntegrations();

// Built-in catalogue with the config's custom_integrations merged on top: a known name overrides
// single operations (a plugin renamed a command), a new name adds a plugin.
Catalog MergeIntegrations(const Catalog& built_in, const Catalog& custom);

// An extension's config.json: missing -> `defaults` are written and returned; broken -> `defaults`
// are returned, the file is left alone and *error says why. Keys absent from the file keep their default.
Json LoadConfig(const std::string& path, const Json& defaults, std::string* error);
// "integrations" (name -> auto|on|off) and "custom_integrations" of such a config.
void ReadIntegrations(const Json& config, IMap* modes, Catalog* custom);
void ReadMap(const Json& config, const char* key, IMap* out);

class IntegrationRegistry {
public:
    IntegrationRegistry(Server server, IMap modes, Catalog catalog)
        : server_(std::move(server)), modes_(std::move(modes)), catalog_(std::move(catalog)) {}

    // Re-detects installed plugins. Call on load and on map start.
    void Refresh();
    std::vector<std::string> Active() const;
    bool Supports(const std::string& op) const;

    // Runs `op` through the first active integration that has it and whose placeholders all
    // resolve (so an online-only line is skipped for an offline player). Returns its name.
    std::optional<std::string> RunFirst(const std::string& op, const Values& values);
    // Runs `op` on every active integration that has it (reloads).
    std::vector<std::string> RunAll(const std::string& op, const Values& values);

private:
    bool Run(const IntegrationSpec& spec, const std::string& op, const Values& values);

    Server server_;
    IMap modes_;
    Catalog catalog_;
    std::vector<const Catalog::value_type*> active_;  // into catalog_, which never changes
};

// Values of the action's player for templates: {steamid} always, {slot} {userid} {name} while online.
Values CallValues(const FluteActionCall& call);

// The registry an extension gets from its config.json: the built-in catalogue, the config's
// "custom_integrations" on top and its "integrations" modes.
IntegrationRegistry MakeRegistry(Server server, const Json& config);

}  // namespace flute
