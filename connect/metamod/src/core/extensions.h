// IFluteConnectApi over the connector: what extension plugins registered, and the bridge's side of
// each call. Mirrors Extensions/ExtensionHub.cs.
#pragma once

#include "core/host.h"
#include "core/state.h"
#include "core/util.h"
#include "flute_api.h"

#include <functional>
#include <map>
#include <optional>
#include <string>
#include <vector>

namespace flute {

struct Outcome;

class ExtensionHub : public IFluteConnectApi {
public:
    // What the hub needs from the connector that owns it.
    struct Bridge {
        std::function<void(const std::string& type, std::optional<uint64_t> steam_id, const std::string& name, Json data)> send_event;
        std::function<void(uint64_t steam_id, std::function<void(bool ok, const Json& data, const std::string& code)>)> get_player;
        std::function<Json()> match;
        std::function<void(uint64_t steam_id, const std::string& text)> say;
        std::function<void()> early_sync;
    };

    ExtensionHub(Host& host, Bridge bridge) : host_(host), bridge_(std::move(bridge)) {}

    int Version() override { return 1; }
    bool RegisterAction(const char* owner, const char* name, std::function<FluteActionResult(const FluteActionCall&)> handler) override;
    void SendEvent(const char* type, uint64_t steam_id, const char* name, const char* data_json) override;
    void OnSyncData(const char* owner, const char* key, std::function<void(const char* json)> handler) override;
    void SetMetric(const char* key, const char* json_scalar) override;
    void SetPlayerExtra(const char* owner, const char* ns, std::function<std::string(uint64_t)> provider) override;
    void GetPlayer(uint64_t steam_id, std::function<void(bool ok, const char* json)> done) override;
    void SetGroups(const char* owner, std::function<std::vector<std::string>()> server,
                   std::function<std::vector<std::string>(uint64_t)> player) override;
    std::string Match() override;
    std::string Players() override;
    void ShowMenu(uint64_t steam_id, const char* title, const std::vector<std::pair<std::string, std::string>>& options,
                  std::function<void(const std::string& key)> on_select) override;
    void Reply(uint64_t steam_id, const char* text) override;
    void Unregister(const char* owner) override;

    // ---- the bridge's side ----
    static bool IsBuiltIn(const std::string& action);
    std::vector<std::string> ActionNames() const;
    std::vector<std::string> Owners() const;
    // nullopt = no extension took the name.
    std::optional<Outcome> Run(const Command& command, std::optional<uint64_t> steam_id, const OnlinePlayer* online);
    const std::map<std::string, Json>& Metrics() const { return metrics_; }
    // nullopt = nobody on this server knows its groups (the field is omitted, PROTOCOL.md 3).
    std::optional<std::vector<std::string>> ServerGroups() const;
    std::vector<std::string> PlayerGroups(uint64_t steam_id) const;
    Json Extra(uint64_t steam_id) const;
    // `data` of a sync answer: each handler sees its key when the JSON under it changed.
    void Dispatch(const Json& data);

private:
    struct Action { std::string owner; std::function<FluteActionResult(const FluteActionCall&)> handler; };
    struct SyncData { std::string owner, key; std::function<void(const char*)> handler; };
    struct Extras { std::string owner, ns; std::function<std::string(uint64_t)> provider; };
    struct Groups {
        std::string owner;
        std::function<std::vector<std::string>()> server;
        std::function<std::vector<std::string>(uint64_t)> player;
    };
    struct Card { int64_t at_ms = 0; std::string json; };

    Host& host_;
    Bridge bridge_;
    std::map<std::string, Action> actions_;
    std::vector<SyncData> sync_data_;
    std::map<std::string, std::string> last_data_;
    std::vector<Extras> extras_;
    std::vector<Groups> groups_;
    std::map<std::string, Json> metrics_;
    std::map<uint64_t, Card> cards_;
};

}  // namespace flute
