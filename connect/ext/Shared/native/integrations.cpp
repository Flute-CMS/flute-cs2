#include "integrations.h"

namespace flute {

// Values available in templates: {steamid} {steam2} {steam32} {accountid} {slot} {userid} {name}
// {reason} {seconds} {minutes} {group} {amount} {immunity}, {admin} and {ref} on ban/comms lines
// (the site moderator's name, "Flute" without one; the site's handle of the sanction, may be
// empty), and {online} (always empty, but only resolvable while the player is connected - marks a
// line as online-only).
Catalog MetamodIntegrations() {
    Catalog c;

    // Pisex/cs2-admin_system. Durations in SECONDS, 0 = permanent. The first argument is a slot
    // (<= 2 digits) or a SteamID64; a 17+ digit id of a player who is not on the server takes the
    // offline path (writes the database). Online we pass the slot: the name-substring match that
    // follows in its lookup loop can then never hit a different player. The commands take no
    // admin: whoever runs them is the admin, so a site sanction is recorded as "Console".
    //
    // mm_add_admin <steamid> <name> <flags> <immunity> <seconds> [group_id]: the site group (after
    // group_routing strips "admin:") is passed as the FLAGS string, so an "admin:@admin/ban" group
    // or a flag name defined in admin_system's core.ini works as is. Numeric AdminSystem group ids
    // need a custom_integrations override of admin_add. The SteamID64 is always used here: its
    // online lookup compares a 32-bit account id against the 64-bit argument and falls through to
    // the offline path, which also covers online players (mm_as_reload_admin then applies it).
    c["adminsystem"] = {
        {"addons/admin_system"},
        {
            {op::kBan, "mm_ban {slot} {seconds} \"{reason}\"{online}"},
            {op::kBanOffline, "mm_ban {steamid} {seconds} \"{reason}\""},
            {op::kUnban, "mm_unban {steamid}"},
            {op::kGag, "mm_gag {slot} {seconds} \"{reason}\"{online}"},
            {op::kGagOffline, "mm_gag {steamid} {seconds} \"{reason}\""},
            {op::kMute, "mm_mute {slot} {seconds} \"{reason}\"{online}"},
            {op::kMuteOffline, "mm_mute {steamid} {seconds} \"{reason}\""},
            {op::kUngag, "mm_ungag {steamid}"},
            {op::kUnmute, "mm_unmute {steamid}"},
            {op::kAdminAdd, "mm_add_admin {steamid} \"{name}\" {group} {immunity} {seconds}"},
            {op::kAdminRemove, "mm_remove_admin {steamid}"},
            // Per player only (it re-reads one online admin); skipped for admin.reload without a player.
            {op::kAdminReload, "mm_as_reload_admin {steamid}{online}"},
        },
    };

    // Pisex/cs2-vip. vip_give <target> <seconds> <group> - time BEFORE group, 0 = permanent. The
    // target is matched against online players by name substring, 32-bit account id or slot; an
    // unmatched 9-11 digit value is written to the database as an offline account id. {accountid}
    // therefore serves both cases (a slot like "3" could match a player named "x3x" first).
    // Accounts with an id shorter than 9 digits can only be granted while online.
    // vip_remove works on online players only; vip_reload re-reads the group list.
    c["vip"] = {
        {"addons/vip"},
        {
            {op::kVipAdd, "vip_give {accountid} {seconds} {group}"},
            {op::kVipRemove, "vip_remove {accountid}{online}"},
            {op::kVipReload, "vip_reload"},
        },
    };

    // Pisex/cs2-lvl_ranks + module LR_GiveExp (addons/lr_modules/lr_ge). Takes STEAM_1:Y:Z and a
    // positive amount only - there is no way to take exp, so exp_take is not offered.
    c["levelsranks"] = {
        {"addons/lr_modules/lr_ge.so", "addons/lr_modules/lr_ge.dll"},
        {{op::kExpAdd, "lr_giveexp \"{steam2}\" {amount}"}},
    };

    // Pisex Shop through its Rcon_Commands module (addons/shop_modules/rcon_commands). Works offline.
    // The currency is Shop's own name for it; override the two lines in custom_integrations for a
    // currency other than "credits".
    c["shop"] = {
        {"addons/shop_modules/rcon_commands.so", "addons/shop_modules/rcon_commands.dll"},
        {
            {op::kCreditsAdd, "mm_shop_give_currency {steamid} credits {amount}"},
            {op::kCreditsTake, "mm_shop_take_currency {steamid} credits {amount}"},
        },
    };

    return c;
}

Catalog MergeIntegrations(const Catalog& built_in, const Catalog& custom) {
    Catalog merged = built_in;
    for (const auto& [name, spec] : custom) {
        IntegrationSpec& target = merged[name];
        if (!spec.detect.empty()) target.detect = spec.detect;
        for (const auto& [o, line] : spec.commands) target.commands[o] = line;
    }
    return merged;
}

Json LoadConfig(const std::string& path, const Json& defaults, std::string* error) {
    error->clear();
    std::string text;
    if (!ReadFile(path, &text)) {
        MakeDirs(DirName(path));
        AtomicWrite(path, Dump(defaults, 2) + "\n", /*owner_only=*/false);
        return defaults;
    }
    const auto parsed = ParseJson(text);
    if (!parsed || !parsed->is_object()) {
        *error = path + ": " + (parsed ? std::string("the top level must be an object") : JsonError(text));
        return defaults;
    }
    Json config = defaults;
    for (auto it = parsed->begin(); it != parsed->end(); ++it) config[it.key()] = *it;
    return config;
}

void ReadMap(const Json& config, const char* key, IMap* out) {
    const Json* v = Field(config, key);
    if (v == nullptr || !v->is_object()) return;
    out->clear();
    for (auto it = v->begin(); it != v->end(); ++it)
        if (it->is_string()) (*out)[it.key()] = it->get<std::string>();
}

void ReadIntegrations(const Json& config, IMap* modes, Catalog* custom) {
    ReadMap(config, "integrations", modes);
    const Json* v = Field(config, "custom_integrations");
    if (v == nullptr || !v->is_object()) return;
    for (auto it = v->begin(); it != v->end(); ++it) {
        if (!it->is_object()) continue;
        IntegrationSpec spec;
        if (const Json* detect = Field(*it, "detect"); detect != nullptr && detect->is_array())
            for (const auto& path : *detect)
                if (path.is_string()) spec.detect.push_back(path.get<std::string>());
        if (const Json* commands = Field(*it, "commands"); commands != nullptr && commands->is_object())
            for (auto c = commands->begin(); c != commands->end(); ++c)
                if (c->is_string()) spec.commands[c.key()] = c->get<std::string>();
        (*custom)[it.key()] = spec;
    }
}

Values CallValues(const FluteActionCall& call) {
    OnlinePlayer online;
    online.steam_id = call.steam_id;
    online.slot = call.slot;
    online.userid = call.userid;
    online.name = call.player_name;
    Values values = PlayerValues(call.steam_id, call.online ? &online : nullptr);
    if (!call.online && !call.player_name.empty()) values["name"] = SiteText(call.player_name, 64);
    return values;
}

IntegrationRegistry MakeRegistry(Server server, const Json& config) {
    IMap modes;
    Catalog custom;
    ReadIntegrations(config, &modes, &custom);
    return IntegrationRegistry(std::move(server), std::move(modes), MergeIntegrations(MetamodIntegrations(), custom));
}

void IntegrationRegistry::Refresh() {
    active_.clear();
    for (const auto& entry : catalog_) {
        const auto it = modes_.find(entry.first);
        const std::string mode = it == modes_.end() ? "auto" : Lower(it->second);
        bool enabled = mode == "on" || mode == "true";
        if (mode != "on" && mode != "true" && mode != "off" && mode != "false")
            for (const auto& path : entry.second.detect) enabled = enabled || server_.present(path);
        if (enabled) active_.push_back(&entry);
    }
}

std::vector<std::string> IntegrationRegistry::Active() const {
    std::vector<std::string> names;
    for (const auto* entry : active_) names.push_back(entry->first);
    return names;
}

bool IntegrationRegistry::Supports(const std::string& o) const {
    for (const auto* entry : active_)
        if (entry->second.commands.count(o) > 0) return true;
    return false;
}

bool IntegrationRegistry::Run(const IntegrationSpec& spec, const std::string& o, const Values& values) {
    const auto it = spec.commands.find(o);
    if (it == spec.commands.end()) return false;

    // All lines must resolve before any runs: half of a multi-line template is worse than none.
    std::vector<std::string> lines;
    size_t start = 0;
    while (start <= it->second.size()) {
        size_t end = it->second.find('\n', start);
        if (end == std::string::npos) end = it->second.size();
        const std::string line = Trim(it->second.substr(start, end - start));
        if (!line.empty()) {
            if (!Unresolved(line, values).empty()) return false;
            lines.push_back(Trim(ApplyPlaceholders(line, values)));
        }
        start = end + 1;
    }
    for (const auto& line : lines) server_.command(line);
    return !lines.empty();
}

std::optional<std::string> IntegrationRegistry::RunFirst(const std::string& o, const Values& values) {
    for (const auto* entry : active_)
        if (Run(entry->second, o, values)) return entry->first;
    return std::nullopt;
}

std::vector<std::string> IntegrationRegistry::RunAll(const std::string& o, const Values& values) {
    std::vector<std::string> used;
    for (const auto* entry : active_)
        if (Run(entry->second, o, values)) used.push_back(entry->first);
    return used;
}

}  // namespace flute
