// config.json - the same keys and defaults as core/FluteConnect.Core/Config/ConnectConfig.cs
// (snake_case), so one file format serves every target. Metamod-specific differences are only in
// defaults that name framework things: admin_permission is an AdminSystem permission here.
#pragma once

#include "core/text.h"
#include "core/util.h"

#include <map>
#include <optional>
#include <string>
#include <vector>

namespace flute {

using IMap = std::map<std::string, std::string, ILess>;

struct CommandNames {
    std::string link = "link";
    std::string balance = "balance";
    std::string login = "login";
    std::string menu = "menu";
    std::string settings = "settings";
};

struct Config {
    std::string url;    // site root, e.g. https://example.com
    std::string token;  // flute_srv_...; never logged
    // http:// shows the whole conversation to anyone on the way: refused unless switched on.
    bool allow_insecure_http = false;

    int sync_interval_seconds = 10;
    int min_sync_interval_seconds = 3;
    int max_sync_interval_seconds = 120;
    int http_timeout_seconds = 10;
    int max_backoff_seconds = 120;

    std::string language = "en";
    std::string chat_prefix = "{green}[Flute]{default}";

    bool allow_raw_commands = false;
    std::vector<std::string> command_blacklist = {
        "rcon_password", "rcon", "sv_password", "quit", "exit", "_restart", "restart", "killserver",
        "exec", "alias", "sv_cheats", "writeid", "writeip",
        "meta", "css_plugins", "sw", "css_flute_setup", "sw_flute_setup", "mm_flute_setup",
    };

    std::vector<std::string> events = {"player.join", "player.quit", "map.start"};
    std::string menu_renderer = "auto";  // kept for file compatibility; Metamod always uses cs2-menus
    CommandNames commands;
    // A player (not the server console) may run mm_flute_* with this AdminSystem permission.
    std::string admin_permission = "@admin/root";
    bool debug = false;

    bool IsConfigured() const;
};

// Empty when the plugin may talk to this URL, else why not.
std::string CheckUrl(const std::string& url, bool allow_http);

// Loads `path`, creating it with defaults when absent. A broken file is NOT overwritten (that
// would destroy a human's edits along with their typo): defaults are returned and *error says why.
Config LoadConfig(const std::string& path, std::string* error);
// Keys Config does not know (the sections of the built-in modules) are kept as the file has them.
bool SaveConfig(const std::string& path, const Config& config);

// The built-in modules (stats, sanctions, reports, privileges) keep their settings as sections of
// config.json, each with its own "enabled" (ModuleSections.cs on the C# targets). Returns the
// module's settings - `defaults` with the section on top - or nullopt when its "enabled" is false.
// A missing section is written once from `defaults`, so the owner finds every key in the file. A
// broken config.json is never rewritten. Without "language" of its own a module speaks the language
// of the connection.
std::optional<Json> LoadModuleSection(const std::string& config_path, const std::string& section, const Json& defaults);

}  // namespace flute
