#include "core/extensions.h"

#include "core/executor.h"

#include <algorithm>

namespace flute {
namespace {

constexpr int64_t kCardTtlMs = 60 * 1000;
const char* const kBuiltIn[] = {"player.kick", "message.player", "message.broadcast", "message.title",
                                "notify.player", "menu.refresh", "whitelist.enforce", "raw"};

std::string TeamKey(int team) { return team == 3 ? "ct" : team == 2 ? "t" : team == 1 ? "spec" : "none"; }

void AddUnique(std::vector<std::string>* to, const std::vector<std::string>& from) {
    for (const auto& item : from)
        if (!item.empty() && std::find(to->begin(), to->end(), item) == to->end()) to->push_back(item);
}

template <typename T>
void EraseOwner(std::vector<T>* list, const std::string& owner) {
    list->erase(std::remove_if(list->begin(), list->end(), [&](const T& x) { return x.owner == owner; }), list->end());
}

}  // namespace

Json PlayerJson(const OnlinePlayer& p) {
    return {{"steam_id", std::to_string(p.steam_id)}, {"slot", p.slot}, {"userid", p.userid}, {"name", p.name},
            {"team", TeamKey(p.team)}, {"kills", p.kills}, {"deaths", p.deaths}, {"assists", p.assists},
            {"headshots", p.headshots}, {"score", p.score}};
}

bool ExtensionHub::IsBuiltIn(const std::string& action) {
    return std::find(std::begin(kBuiltIn), std::end(kBuiltIn), action) != std::end(kBuiltIn);
}

bool ExtensionHub::RegisterAction(const char* owner, const char* name, std::function<FluteActionResult(const FluteActionCall&)> handler) {
    if (IsBuiltIn(name)) return false;
    const auto it = actions_.find(name);
    if (it != actions_.end() && it->second.owner != owner) return false;
    actions_[name] = {owner, std::move(handler)};
    bridge_.early_sync();
    return true;
}

void ExtensionHub::SendEvent(const char* type, uint64_t steam_id, const char* name, const char* data_json) {
    auto data = ParseJson(data_json != nullptr ? data_json : "");
    bridge_.send_event(type, steam_id != 0 ? std::optional<uint64_t>(steam_id) : std::nullopt, name != nullptr ? name : "",
                       data && data->is_object() ? *data : Json::object());
}

void ExtensionHub::OnSyncData(const char* owner, const char* key, std::function<void(const char*)> handler) {
    sync_data_.push_back({owner, key, std::move(handler)});
    last_data_.erase(key);
}

void ExtensionHub::SetMetric(const char* key, const char* json_scalar) {
    const auto value = ParseJson(json_scalar != nullptr ? json_scalar : "");
    if (!value || value->is_structured() || value->is_null()) metrics_.erase(key);
    else metrics_[key] = *value;
}

void ExtensionHub::SetPlayerExtra(const char* owner, const char* ns, std::function<std::string(uint64_t)> provider) {
    extras_.push_back({owner, ns, std::move(provider)});
}

void ExtensionHub::GetPlayer(uint64_t steam_id, std::function<void(bool, const char*)> done) {
    const int64_t now = host_.NowMs();
    const auto hit = cards_.find(steam_id);
    if (hit != cards_.end() && now - hit->second.at_ms < kCardTtlMs) return done(true, hit->second.json.c_str());
    bridge_.get_player(steam_id, [this, steam_id, now, done](bool ok, const Json& data, const std::string& code) {
        if (!ok) return done(false, code.c_str());
        cards_[steam_id] = {now, Dump(data)};
        done(true, cards_[steam_id].json.c_str());
    });
}

void ExtensionHub::SetGroups(const char* owner, std::function<std::vector<std::string>()> server,
                             std::function<std::vector<std::string>(uint64_t)> player) {
    EraseOwner(&groups_, owner);
    groups_.push_back({owner, std::move(server), std::move(player)});
}

std::string ExtensionHub::Match() { return Dump(bridge_.match()); }

std::string ExtensionHub::Players() {
    Json list = Json::array();
    for (const auto& p : host_.Players()) list.push_back(PlayerJson(p));
    return Dump(list);
}

void ExtensionHub::ShowMenu(uint64_t steam_id, const char* title, const std::vector<std::pair<std::string, std::string>>& options,
                            std::function<void(const std::string&)> on_select) {
    MenuView view;
    view.title = title != nullptr ? title : "";
    for (const auto& [key, label] : options) {
        MenuOption option;
        option.key = key;
        option.label = option.label_short = label;
        view.options.push_back(option);
    }
    host_.ShowMenu(steam_id, view,
                   [this, steam_id, on_select](const std::string& key) { host_.CloseMenu(steam_id); on_select(key); },
                   [this, steam_id] { host_.CloseMenu(steam_id); });
}

void ExtensionHub::Reply(uint64_t steam_id, const char* text) { bridge_.say(steam_id, text != nullptr ? text : ""); }

void ExtensionHub::Unregister(const char* owner_name) {
    const std::string owner = owner_name;
    for (auto it = actions_.begin(); it != actions_.end();) it = it->second.owner == owner ? actions_.erase(it) : std::next(it);
    EraseOwner(&sync_data_, owner);
    EraseOwner(&extras_, owner);
    EraseOwner(&groups_, owner);
}

std::vector<std::string> ExtensionHub::ActionNames() const {
    std::vector<std::string> names;
    for (const auto& entry : actions_) names.push_back(entry.first);
    return names;
}

std::vector<std::string> ExtensionHub::Owners() const {
    std::vector<std::string> owners;
    for (const auto& entry : actions_) AddUnique(&owners, {entry.second.owner});
    for (const auto& g : groups_) AddUnique(&owners, {g.owner});
    for (const auto& s : sync_data_) AddUnique(&owners, {s.owner});
    for (const auto& e : extras_) AddUnique(&owners, {e.owner});
    return owners;
}

std::optional<Outcome> ExtensionHub::Run(const Command& command, std::optional<uint64_t> steam_id, const OnlinePlayer* online) {
    const auto it = actions_.find(command.action);
    if (it == actions_.end()) return std::nullopt;

    FluteActionCall call;
    call.name = command.action;
    call.args_json = Dump(command.args.is_object() ? command.args : Json::object());
    call.steam_id = steam_id.value_or(0);
    call.player_name = online != nullptr ? online->name : command.PlayerName();
    call.online = online != nullptr;
    if (online != nullptr) {
        call.slot = online->slot;
        call.userid = online->userid;
    }

    const FluteActionResult result = it->second.handler(call);
    switch (result.status) {
        case FluteActionResult::Done: return Outcome::Done();
        case FluteActionResult::Failed: return Outcome::Failed(result.reason);
        default: return Outcome{ack::kDeferred, result.reason, result.retry_in > 0 ? std::optional<int>(result.retry_in) : std::nullopt};
    }
}

std::optional<std::vector<std::string>> ExtensionHub::ServerGroups() const {
    if (groups_.empty()) return std::nullopt;
    std::vector<std::string> all;
    for (const auto& g : groups_) AddUnique(&all, g.server());
    if (all.size() > 200) all.resize(200);
    return all;
}

std::vector<std::string> ExtensionHub::PlayerGroups(uint64_t steam_id) const {
    std::vector<std::string> all;
    for (const auto& g : groups_) AddUnique(&all, g.player(steam_id));
    if (all.size() > 50) all.resize(50);
    return all;
}

Json ExtensionHub::Extra(uint64_t steam_id) const {
    Json extra = Json::object();
    for (const auto& e : extras_)
        if (const auto data = ParseJson(e.provider(steam_id)); data && data->is_object()) extra[e.ns] = *data;
    return extra;
}

void ExtensionHub::Dispatch(const Json& data) {
    if (!data.is_object()) return;
    const std::vector<SyncData> handlers = sync_data_;  // a handler may register or unregister
    for (const auto& s : handlers) {
        const Json* value = Field(data, s.key.c_str());
        if (value == nullptr) continue;
        const std::string raw = Dump(*value);
        const auto last = last_data_.find(s.key);
        if (last != last_data_.end() && last->second == raw) continue;
        s.handler(raw.c_str());
    }
    for (const auto& s : handlers)
        if (const Json* value = Field(data, s.key.c_str())) last_data_[s.key] = Dump(*value);
}

}  // namespace flute
