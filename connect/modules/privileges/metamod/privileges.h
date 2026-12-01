// group.add / group.remove / vip.reload / admin.reload / economy.* of the site (PROTOCOL.md 5) through
// the VIP, admin, shop and ranks plugins of the server, and the two group lists of the sync (3):
// what can be granted here and what each online player was granted. Mirrors Privileges/core/Privileges.cs.
// Engine-free: the Metamod layer is plugin.cpp.
#pragma once

#include "integrations.h"
#include "flute_api.h"

#include <cstdint>
#include <functional>
#include <optional>
#include <string>
#include <vector>

namespace flute {

// A group the site granted here, spelled as the site sent it: that is what it looks for in players[].groups.
struct Grant {
    uint64_t steam_id = 0;
    std::string group;
    std::optional<int64_t> until;  // unix seconds
};

class Privileges {
public:
    static constexpr const char* kName = "FluteCS2Privileges";

    // `state_path` empty keeps the grants in memory (tests).
    Privileges(IFluteConnectApi& api, Server server, const Json& config, std::string state_path, std::function<int64_t()> now,
               std::function<void(const std::string&)> log = nullptr);

    static Json DefaultConfig();

    // Call on load and on every map start: plugins come and go with the map, and with them what
    // this server can deliver.
    void Attach();

    std::vector<std::string> ServerGroups() const;
    std::vector<std::string> PlayerGroups(uint64_t steam_id) const;

private:
    FluteActionResult Group(const FluteActionCall& c, bool add);
    FluteActionResult Economy(const FluteActionCall& c, bool deposit);
    std::pair<std::string, std::string> Route(const std::string& group) const;
    bool IsForbidden(const std::string& group) const;
    void Save();

    IFluteConnectApi& api_;
    std::string state_path_;
    std::function<int64_t()> now_;
    std::function<void(const std::string&)> log_;
    IntegrationRegistry integrations_;
    IMap routing_ = {{"vip:", "vip"}, {"admin:", "admin"}, {"", "native"}};
    IMap currencies_ = {{"", "credits"}, {"credits", "credits"}, {"exp", "exp"}};
    int admin_immunity_ = 0;
    bool allow_privileged_ = false;
    std::vector<std::string> privileged_ = {"@css/root", "@css/rcon"};
    std::vector<std::string> declared_;
    std::vector<Grant> grants_;
};

}  // namespace flute
