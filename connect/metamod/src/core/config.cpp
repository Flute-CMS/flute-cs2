#include "core/config.h"

#include "core/util.h"

namespace flute {
namespace {

// Every reader leaves the default in place when the key is missing or has the wrong type: a
// half-edited file must degrade to defaults field by field, never to zeroes.
void Read(const Json& j, const char* key, std::string* out) {
    const Json* v = Field(j, key);
    if (v != nullptr && v->is_string()) *out = v->get<std::string>();
}

void Read(const Json& j, const char* key, bool* out) {
    const Json* v = Field(j, key);
    if (v != nullptr && v->is_boolean()) *out = v->get<bool>();
}

void Read(const Json& j, const char* key, int* out) {
    if (const auto n = Int(j, key); n && *n >= -2147483647LL && *n <= 2147483647LL) *out = int(*n);
}

void Read(const Json& j, const char* key, std::vector<std::string>* out) {
    const Json* v = Field(j, key);
    if (v == nullptr || !v->is_array()) return;
    out->clear();
    for (const auto& item : *v)
        if (item.is_string()) out->push_back(item.get<std::string>());
}

Json ToJson(const Config& c) {
    Json j = Json::object();
    j["url"] = c.url;
    j["token"] = c.token;
    j["allow_insecure_http"] = c.allow_insecure_http;
    j["sync_interval_seconds"] = c.sync_interval_seconds;
    j["min_sync_interval_seconds"] = c.min_sync_interval_seconds;
    j["max_sync_interval_seconds"] = c.max_sync_interval_seconds;
    j["http_timeout_seconds"] = c.http_timeout_seconds;
    j["max_backoff_seconds"] = c.max_backoff_seconds;
    j["language"] = c.language;
    j["chat_prefix"] = c.chat_prefix;
    j["allow_raw_commands"] = c.allow_raw_commands;
    j["command_blacklist"] = c.command_blacklist;
    j["events"] = c.events;
    j["menu_renderer"] = c.menu_renderer;
    j["commands"] = {{"link", c.commands.link}, {"balance", c.commands.balance}, {"login", c.commands.login},
                     {"menu", c.commands.menu}, {"settings", c.commands.settings}};
    j["admin_permission"] = c.admin_permission;
    j["debug"] = c.debug;
    return j;
}

}  // namespace

std::string CheckUrl(const std::string& url, bool allow_http) {
    const std::string u = Lower(url);
    const size_t scheme = u.rfind("https://", 0) == 0 ? 8 : u.rfind("http://", 0) == 0 ? 7 : 0;
    if (scheme == 0 || url.size() <= scheme || url[scheme] == '/') return "The URL must start with https://";
    if (scheme == 7 && !allow_http)
        return "http:// is refused: use https://, or set allow_insecure_http to true in config.json if the site is on this machine";
    return "";
}

bool Config::IsConfigured() const { return CheckUrl(url, allow_insecure_http).empty() && !token.empty(); }

Config LoadConfig(const std::string& path, std::string* error) {
    error->clear();
    Config c;
    std::string text;
    if (!ReadFile(path, &text)) {
        MakeDirs(DirName(path));
        SaveConfig(path, c);
        return c;
    }

    const auto parsed = ParseJson(text);
    if (!parsed || !parsed->is_object()) {
        *error = path + ": " + (parsed ? std::string("the top level must be an object") : JsonError(text));
        return c;
    }

    const Json& j = *parsed;
    Read(j, "url", &c.url);
    Read(j, "token", &c.token);
    Read(j, "allow_insecure_http", &c.allow_insecure_http);
    Read(j, "sync_interval_seconds", &c.sync_interval_seconds);
    Read(j, "min_sync_interval_seconds", &c.min_sync_interval_seconds);
    Read(j, "max_sync_interval_seconds", &c.max_sync_interval_seconds);
    Read(j, "http_timeout_seconds", &c.http_timeout_seconds);
    Read(j, "max_backoff_seconds", &c.max_backoff_seconds);
    Read(j, "language", &c.language);
    Read(j, "chat_prefix", &c.chat_prefix);
    Read(j, "allow_raw_commands", &c.allow_raw_commands);
    Read(j, "command_blacklist", &c.command_blacklist);
    Read(j, "events", &c.events);
    Read(j, "menu_renderer", &c.menu_renderer);
    if (const Json* names = Field(j, "commands")) {
        Read(*names, "link", &c.commands.link);
        Read(*names, "balance", &c.commands.balance);
        Read(*names, "login", &c.commands.login);
        Read(*names, "menu", &c.commands.menu);
        Read(*names, "settings", &c.commands.settings);
    }
    Read(j, "admin_permission", &c.admin_permission);
    Read(j, "debug", &c.debug);
    return c;
}

bool SaveConfig(const std::string& path, const Config& config) {
    Json j = ToJson(config);
    std::string text;
    if (ReadFile(path, &text))
        if (const auto old = ParseJson(text); old && old->is_object())
            for (auto it = old->begin(); it != old->end(); ++it)
                if (!j.contains(it.key())) j[it.key()] = *it;
    MakeDirs(DirName(path));
    return AtomicWrite(path, Dump(j, 2) + "\n", /*owner_only=*/true);
}

std::optional<Json> LoadModuleSection(const std::string& config_path, const std::string& section, const Json& defaults) {
    std::string text;
    Json root;  // null: no readable config.json, which is never written here
    if (ReadFile(config_path, &text))
        if (auto parsed = ParseJson(text); parsed && parsed->is_object()) root = std::move(*parsed);
    const bool readable = root.is_object();

    if (readable && !root.contains(section)) {
        Json source = defaults;
        source.erase("language");
        Json written = Json::object();
        written["enabled"] = true;
        for (auto it = source.begin(); it != source.end(); ++it)
            if (it.key() != "enabled") written[it.key()] = *it;
        root[section] = written;
        AtomicWrite(config_path, Dump(root, 2) + "\n", /*owner_only=*/true);
    }

    Json settings = defaults;
    const Json* own = readable ? Field(root, section.c_str()) : nullptr;
    if (own != nullptr && own->is_object()) {
        if (Bool(*own, "enabled") == std::optional<bool>(false)) return std::nullopt;
        for (auto it = own->begin(); it != own->end(); ++it) settings[it.key()] = *it;
    }
    if (own == nullptr || !own->contains("language")) settings["language"] = readable ? Str(root, "language").value_or("en") : "en";
    return settings;
}

}  // namespace flute
