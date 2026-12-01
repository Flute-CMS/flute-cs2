// The bridge as an extension sees it, for the tests: records registrations and events and lets a
// test play the site.
#pragma once

#include "core/util.h"
#include "flute_api.h"

#include <map>
#include <set>
#include <string>
#include <vector>

namespace flute::test {

struct FakeApi : IFluteConnectApi {
    struct Event {
        std::string type;
        uint64_t steam_id;
        std::string name;
        Json data;
    };

    std::map<std::string, std::function<FluteActionResult(const FluteActionCall&)>> actions;
    std::set<std::string> taken;
    std::vector<Event> events;
    std::vector<std::string> replies;
    Json match = {{"id", "c1f0c1f0c1f0c1f0"}, {"map", "de_mirage"}, {"round", 14}, {"warmup", false},
                  {"teams", Json::array({{{"key", "ct"}, {"name", "Counter-Terrorists"}, {"score", 8}},
                                         {{"key", "t"}, {"name", "Terrorists"}, {"score", 5}}})}};
    Json players = Json::array();
    std::function<std::vector<std::string>()> server_groups;
    std::function<std::vector<std::string>(uint64_t)> player_groups;
    std::string menu_title;
    std::vector<std::pair<std::string, std::string>> menu_options;
    std::function<void(const std::string&)> menu_select;

    int Version() override { return 1; }
    bool RegisterAction(const char*, const char* name, std::function<FluteActionResult(const FluteActionCall&)> handler) override {
        if (taken.count(name) > 0) return false;
        actions[name] = std::move(handler);
        return true;
    }
    void SendEvent(const char* type, uint64_t steam_id, const char* name, const char* data_json) override {
        events.push_back({type, steam_id, name != nullptr ? name : "", Json::parse(data_json)});
    }
    void OnSyncData(const char*, const char*, std::function<void(const char*)>) override {}
    void SetMetric(const char*, const char*) override {}
    void SetPlayerExtra(const char*, const char*, std::function<std::string(uint64_t)>) override {}
    void GetPlayer(uint64_t, std::function<void(bool, const char*)> done) override { done(true, "{\"linked\":false}"); }
    void SetGroups(const char*, std::function<std::vector<std::string>()> server,
                   std::function<std::vector<std::string>(uint64_t)> player) override {
        server_groups = std::move(server);
        player_groups = std::move(player);
    }
    std::string Match() override { return match.is_null() ? std::string() : match.dump(); }
    std::string Players() override { return players.dump(); }
    void ShowMenu(uint64_t, const char* title, const std::vector<std::pair<std::string, std::string>>& options,
                  std::function<void(const std::string&)> on_select) override {
        menu_title = title;
        menu_options = options;
        menu_select = std::move(on_select);
    }
    void Reply(uint64_t, const char* text) override { replies.push_back(text); }
    void Unregister(const char*) override { actions.clear(); }

    // An action as the bridge hands it over. `online` puts the player on the server in slot 3.
    FluteActionResult Run(const std::string& action, uint64_t steam_id, const Json& args = Json::object(), bool online = false) {
        FluteActionCall call;
        call.name = action;
        call.args_json = args.dump();
        call.steam_id = steam_id;
        call.player_name = "Bob";
        call.online = online;
        if (online) {
            call.slot = 3;
            call.userid = 103;
        }
        return actions.at(action)(call);
    }

    void AddPlayer(uint64_t steam_id, const std::string& name, const std::string& team = "ct", int kills = 0, int deaths = 0, int headshots = 0) {
        players.push_back({{"steam_id", std::to_string(steam_id)}, {"slot", int(players.size())}, {"userid", 100 + int(players.size())},
                           {"name", name}, {"team", team}, {"kills", kills}, {"deaths", deaths}, {"assists", 0},
                           {"headshots", headshots}, {"score", 0}});
    }
};

}  // namespace flute::test
