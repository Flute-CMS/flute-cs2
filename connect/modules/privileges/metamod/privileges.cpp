#include "privileges.h"

#include <algorithm>
#include <cmath>

namespace flute {
namespace {

Json Args(const FluteActionCall& c) { return ParseJson(c.args_json).value_or(Json::object()); }

std::string Arg(const Json& args, const char* key) {
    if (const auto s = Str(args, key)) return *s;
    const Json* v = Field(args, key);
    return v != nullptr && v->is_number() ? Dump(*v) : std::string();
}

void AddUnique(std::vector<std::string>* to, const std::string& item) {
    if (item.empty() || item.size() > 64) return;
    for (const auto& have : *to)
        if (Lower(have) == Lower(item)) return;
    to->push_back(item);
}

}  // namespace

Json Privileges::DefaultConfig() {
    return {{"integrations", Json::object()},
            {"custom_integrations", Json::object()},
            {"group_routing", {{"vip:", "vip"}, {"admin:", "admin"}, {"", "native"}}},
            {"admin_immunity", 0},
            {"currencies", {{"", "credits"}, {"credits", "credits"}, {"exp", "exp"}}},
            {"allow_privileged_groups", false},
            {"privileged_permissions", Json::array({"@css/root", "@css/rcon"})},
            {"groups", Json::array()}};
}

Privileges::Privileges(IFluteConnectApi& api, Server server, const Json& config, std::string state_path, std::function<int64_t()> now,
                       std::function<void(const std::string&)> log)
    : api_(api), state_path_(std::move(state_path)), now_(std::move(now)), log_(std::move(log)), integrations_(MakeRegistry(std::move(server), config)) {
    ReadMap(config, "group_routing", &routing_);
    ReadMap(config, "currencies", &currencies_);
    admin_immunity_ = int(Int(config, "admin_immunity").value_or(0));
    allow_privileged_ = Bool(config, "allow_privileged_groups").value_or(false);
    if (const Json* list = Field(config, "privileged_permissions"); list != nullptr && list->is_array()) {
        privileged_.clear();
        for (const auto& p : *list)
            if (p.is_string()) privileged_.push_back(p.get<std::string>());
    }
    if (const Json* groups = Field(config, "groups"); groups != nullptr && groups->is_array())
        for (const auto& g : *groups)
            if (g.is_string()) declared_.push_back(g.get<std::string>());

    std::string text;
    if (state_path_.empty() || !ReadFile(state_path_, &text)) return;
    const auto list = ParseJson(text);
    if (!list || !list->is_array()) return;
    for (const auto& x : *list) {
        Grant g{ParseUint(Str(x, "steam_id").value_or("")).value_or(0), Str(x, "group").value_or(""), Int(x, "until")};
        if (g.steam_id != 0 && !g.group.empty()) grants_.push_back(g);
    }
}

void Privileges::Attach() {
    integrations_.Refresh();
    api_.Unregister(kName);
    api_.RegisterAction(kName, "group.add", [this](const FluteActionCall& c) { return Group(c, true); });
    api_.RegisterAction(kName, "group.remove", [this](const FluteActionCall& c) { return Group(c, false); });
    api_.RegisterAction(kName, "vip.reload", [this](const FluteActionCall&) {
        integrations_.RunAll(op::kVipReload, {});
        return FluteActionResult::Ok();
    });
    // The sanctions extension offers the same action; whoever registered first keeps it.
    api_.RegisterAction(kName, "admin.reload", [this](const FluteActionCall& c) {
        integrations_.RunAll(op::kAdminReload, c.steam_id != 0 ? CallValues(c) : Values{});
        return FluteActionResult::Ok();
    });
    // Only with a shop or ranks plugin to take it: the site must not sell what the server cannot deliver.
    if (integrations_.Supports(op::kCreditsAdd) || integrations_.Supports(op::kExpAdd))
        api_.RegisterAction(kName, "economy.deposit", [this](const FluteActionCall& c) { return Economy(c, true); });
    if (integrations_.Supports(op::kCreditsTake) || integrations_.Supports(op::kExpTake))
        api_.RegisterAction(kName, "economy.withdraw", [this](const FluteActionCall& c) { return Economy(c, false); });

    api_.SetGroups(kName, [this] { return ServerGroups(); }, [this](uint64_t sid) { return PlayerGroups(sid); });
}

std::vector<std::string> Privileges::ServerGroups() const {
    std::vector<std::string> all;
    for (const auto& g : declared_) AddUnique(&all, g);
    for (const auto& g : grants_) AddUnique(&all, g.group);
    return all;
}

std::vector<std::string> Privileges::PlayerGroups(uint64_t steam_id) const {
    const int64_t now = now_();
    std::vector<std::string> mine;
    for (const auto& g : grants_)
        if (g.steam_id == steam_id && (!g.until || *g.until > now)) mine.push_back(g.group);
    return mine;
}

FluteActionResult Privileges::Group(const FluteActionCall& c, bool add) {
    const Json args = Args(c);
    const std::string raw = Arg(args, "group");
    if (c.steam_id == 0 || raw.empty()) return FluteActionResult::Fail("invalid_args");
    const auto [target, group] = Route(raw);
    if (group.empty() || group.size() > 64) return FluteActionResult::Fail("invalid_args");
    // {group} stands unquoted in the templates: a space or a quote would add arguments of its own.
    for (const unsigned char ch : group)
        if (ch <= 0x20 || ch == 0x7F || ch == '"' || ch == '\'' || ch == ';' || ch == '{' || ch == '}') return FluteActionResult::Fail("invalid_args");
    if (add && IsForbidden(group)) {
        std::string list;
        for (const auto& p : privileged_) list += (list.empty() ? "" : ", ") + p;
        if (log_) log_("group.add of '" + raw + "' refused: it grants " + list +
             " or a wildcard. Set privileges.allow_privileged_groups to true to allow it.");
        return FluteActionResult::Fail("invalid_args");
    }

    std::optional<int64_t> until;
    if (const std::string exp = Arg(args, "expires_at"); !exp.empty()) {
        until = ParseTime(exp);
        if (!until) return FluteActionResult::Fail("invalid_args");
    }

    const int64_t seconds = until ? std::max<int64_t>(1, *until - now_()) : 0;
    Values values = CallValues(c);
    values["group"] = group;
    values["seconds"] = std::to_string(seconds);
    values["minutes"] = std::to_string(seconds == 0 ? 0 : (seconds + 59) / 60);
    values["immunity"] = std::to_string(admin_immunity_);
    values.emplace("name", std::to_string(c.steam_id));

    if (target == "vip" || target == "admin") {
        const bool vip = target == "vip";
        const char* o = vip ? (add ? op::kVipAdd : op::kVipRemove) : (add ? op::kAdminAdd : op::kAdminRemove);
        if (!integrations_.RunFirst(o, values)) {
            // The plugin is there but its line needs the player online (vip_remove): try later.
            // No such plugin: the site is told, the purchase is not "delivered".
            return integrations_.Supports(o) ? FluteActionResult::Offline() : FluteActionResult::Fail("unsupported_action");
        }
        integrations_.RunAll(vip ? op::kVipReload : op::kAdminReload, values);
    }
    // "native": Metamod has no permission groups of its own. The grant is only kept and reported in
    // players[].groups, so site modules can still see it.

    grants_.erase(std::remove_if(grants_.begin(), grants_.end(), [&](const Grant& g) {
        return g.steam_id == c.steam_id && Lower(g.group) == Lower(raw);
    }), grants_.end());
    if (add) grants_.push_back({c.steam_id, raw, until});
    Save();
    return FluteActionResult::Ok();
}

// Metamod's admin plugins keep their groups to themselves: only the group's own name can be checked.
bool Privileges::IsForbidden(const std::string& group) const {
    if (allow_privileged_) return false;
    if (group.find('*') != std::string::npos) return true;
    for (const auto& p : privileged_)
        if (Lower(Trim(p)) == Lower(group)) return true;
    return false;
}

std::pair<std::string, std::string> Privileges::Route(const std::string& group) const {
    // Longest matching prefix wins ("vip:gold" before "").
    const std::pair<const std::string, std::string>* best = nullptr;
    for (const auto& entry : routing_)
        if (StartsWithI(group, entry.first) && (best == nullptr || entry.first.size() > best->first.size())) best = &entry;
    if (best == nullptr) return {"native", group};
    return {Lower(best->second), group.substr(best->first.size())};
}

FluteActionResult Privileges::Economy(const FluteActionCall& c, bool deposit) {
    if (c.steam_id == 0) return FluteActionResult::Fail("invalid_args");
    const Json args = Args(c);
    const auto amount = Num(args, "amount");
    if (!amount || !(*amount > 0)) return FluteActionResult::Fail("invalid_args");

    const auto kind = currencies_.find(Arg(args, "currency"));
    const std::string k = kind == currencies_.end() ? "" : Lower(kind->second);
    const char* o = k == "credits" ? (deposit ? op::kCreditsAdd : op::kCreditsTake)
                  : k == "exp"     ? (deposit ? op::kExpAdd : op::kExpTake)
                                   : nullptr;
    if (o == nullptr) return FluteActionResult::Fail("unsupported_action");

    // Shop credits and exp are whole numbers in every supported plugin.
    if (*amount != std::floor(*amount) || *amount > 2e9) return FluteActionResult::Fail("invalid_args");

    Values values = CallValues(c);
    values["amount"] = std::to_string(static_cast<int64_t>(*amount));
    if (integrations_.RunFirst(o, values)) return FluteActionResult::Ok();
    return integrations_.Supports(o) ? FluteActionResult::Offline() : FluteActionResult::Fail("unsupported_action");
}

void Privileges::Save() {
    const int64_t now = now_();
    grants_.erase(std::remove_if(grants_.begin(), grants_.end(), [&](const Grant& g) { return g.until && *g.until <= now; }), grants_.end());
    if (state_path_.empty()) return;
    Json list = Json::array();
    for (const auto& g : grants_) {
        Json x = {{"steam_id", std::to_string(g.steam_id)}, {"group", g.group}};
        if (g.until) x["until"] = *g.until;
        list.push_back(x);
    }
    MakeDirs(DirName(state_path_));
    AtomicWrite(state_path_, Dump(list, 2), /*owner_only=*/false);
}

}  // namespace flute
