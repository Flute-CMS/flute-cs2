// The whole plugin minus the engine: sync loop, command queue, events, player commands and the
// site menu. The Metamod layer forwards engine events to the On* methods and chat/console commands
// to the *Command methods, calls Tick() once a second, and implements Host. Nothing else.
// Mirrors FluteConnector.cs + Menu/MenuService.cs.
//
// Single-threaded by design (see host.h): the C# core runs its loop on a worker thread and hops to
// the game thread; here every HTTP completion already arrives on the game thread, so the loop is a
// small state machine driven by Tick() and those completions.
#pragma once

#include "core/config.h"
#include "core/crypto.h"
#include "core/executor.h"
#include "core/host.h"
#include "core/http.h"
#include "core/extensions.h"
#include "core/menu.h"
#include "core/state.h"
#include "core/whitelist.h"

#include <functional>
#include <map>
#include <memory>
#include <optional>
#include <random>
#include <string>
#include <vector>

namespace flute {

class Connector {
public:
    static constexpr const char* kPluginName = "FluteCS2Connect";

    Connector(Host& host, std::string config_path, std::string state_path, std::string version, std::string software);

    void Start();  // (re)loads config.json + state and starts syncing when configured
    void Stop();   // in-flight answers are ignored from here on
    void Tick();   // once a second

    // mm_flute_setup <url> <token>. Returns the immediate answer; `report` gets the result of the
    // first sync (or a timeout) later.
    std::string Setup(const std::string& url, const std::string& token, std::function<void(const std::string&)> report);
    std::vector<std::string> Status() const;
    const Config& config() const { return config_; }

    // ---- game events ----
    void OnPlayerJoined(const OnlinePlayer& player);
    void OnPlayerLeft(uint64_t steam_id, const std::string& name, const std::string& reason);
    void OnChat(uint64_t steam_id, const std::string& name, const std::string& text, bool team);
    void OnMapStart(const std::string& map);
    // The local API for extension plugins; the Metamod layer hands it out through OnMetamodQuery.
    IFluteConnectApi* Extensions() { return &extensions_; }

    // ---- player commands ----
    void LinkCommand(const OnlinePlayer& player, const std::string& code);
    void BalanceCommand(const OnlinePlayer& player);
    void LoginCommand(const OnlinePlayer& player);
    void MenuCommand(uint64_t steam_id) { OpenMenu(steam_id, std::nullopt); }
    void SettingsCommand(uint64_t steam_id) { OpenMenu(steam_id, std::string(MenuDocument::kSettingsPageId)); }

    // ---- cs2-menus !settings page ----
    // Options of the site's core.settings page from the player's cached menu. Empty (and a fetch
    // started in the background) when nothing is cached yet - the hook that asks is synchronous.
    std::vector<MenuOption> SettingsOptions(uint64_t steam_id);
    // A settings option was chosen there; `reopen` redraws the cs2-menus settings page afterwards.
    void SettingsSelect(uint64_t steam_id, const std::string& key, std::function<void()> reopen);

    // A purchase or a new player: pull commands now instead of waiting up to next_sync.
    void RequestEarlySync();
    // menu_enabled from the last sync: false = the admin switched the in-game menu off.
    bool MenuEnabled() const { return menu_enabled_; }

private:
    using Done = std::function<void(bool ok, const Json& data, const ApiError& error)>;

    void Send(const std::string& method, const std::string& path, const Json* body, Done done);
    void StartSync(int64_t now_ms);
    void OnSynced(bool ok, const Json& data, const ApiError& error, const std::vector<Ack>& acks, const std::vector<Json>& events);
    Json BuildSyncRequest(int64_t now_ms);
    Json Match(int64_t now_ms);
    void ProcessDue(int64_t now_ms);
    void FinishSetup(bool ok);
    void AddEvent(const std::string& type, std::optional<uint64_t> steam_id, const std::string& name, Json data);
    void PushEvent(const std::string& type, std::optional<uint64_t> steam_id, const std::string& name, Json data);

    bool Ready(uint64_t steam_id);
    void Report(uint64_t steam_id, const ApiError& error);
    void Chat(uint64_t steam_id, const std::string& key, const std::vector<std::string>& args = {});
    void Say(uint64_t steam_id, const std::string& text);
    void Url(uint64_t steam_id, const std::string& url);

    // menu
    void OpenMenu(uint64_t steam_id, std::optional<std::string> page);
    void FetchMenu(uint64_t steam_id, std::function<void()> then);
    void ShowCurrent(uint64_t steam_id);
    void Back(uint64_t steam_id);
    void Select(uint64_t steam_id, const std::string& key);
    void PostAction(uint64_t steam_id, const std::string& item_id, Json payload, std::function<void()> after);
    void HandleReply(uint64_t steam_id, const std::string& item_id, const Json& payload, const Json& reply,
                     std::function<void()> after);
    void InvalidateMenu(std::optional<uint64_t> steam_id);
    std::string RandomId();

    Host& host_;
    std::string config_path_, state_path_, version_, software_;
    int64_t started_ms_;

    Config config_;
    std::unique_ptr<LocalState> state_;
    ExtensionHub extensions_;
    WhitelistGate whitelist_;
    std::unique_ptr<CommandExecutor> executor_;
    EventBuffer events_;
    Backoff backoff_{2, 120};
    Signer signer_;
    std::mt19937_64 rng_;
    // Event ids: unique per plugin run + a counter, so the site can drop a batch it already took.
    std::string run_id_;
    uint64_t event_seq_ = 0;

    // Answers that arrive after Stop()/Restart or after the connector is gone are dropped: every
    // callback checks both.
    std::shared_ptr<bool> alive_ = std::make_shared<bool>(true);
    uint64_t generation_ = 0;

    bool configured_ = false;
    bool sync_in_flight_ = false;
    bool ack_in_flight_ = false;
    int64_t next_sync_ms_ = 0;
    std::optional<int64_t> last_sync_ok_ms_;
    std::string last_error_;
    std::optional<int64_t> server_id_;
    std::function<void(const std::string&)> setup_report_;
    int64_t setup_deadline_ms_ = 0;

    std::map<uint64_t, int64_t> cooldown_;
    std::map<uint64_t, int64_t> joined_ms_;
    // One match per map start: the id every event of this map carries as match_id.
    std::string match_id_, match_map_, match_started_;
    std::map<uint64_t, MenuDocument> menus_;
    std::map<uint64_t, std::vector<std::string>> paths_;
    std::string menu_version_;
    bool menu_enabled_ = true;
};

}  // namespace flute
