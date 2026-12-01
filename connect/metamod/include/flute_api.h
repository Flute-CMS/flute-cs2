// FluteCS2Connect's local API for extension plugins (Metamod:Source target).
//
// One process talks to the site - one client per server token - and everything else on the server
// goes through it. An extension takes the interface in AllPluginsLoaded():
//
//     int ret;
//     auto* flute = static_cast<IFluteConnectApi*>(g_SMAPI->MetaFactory(FLUTE_CONNECT_INTERFACE, &ret, nullptr));
//     if (ret == META_IFACE_FAILED) ...  // the bridge is not installed
//
// Everything runs on the game thread, callbacks included. JSON crosses the boundary as text so that
// an extension is free to use any JSON library (or none). `owner` is the extension's plugin name:
// Unregister(owner) drops everything it registered - call it from Unload().
//
// The interface only grows at the end; a breaking change gets a new FLUTE_CONNECT_INTERFACE string.
#pragma once

#include <cstdint>
#include <functional>
#include <string>
#include <utility>
#include <vector>

#define FLUTE_CONNECT_INTERFACE "IFluteConnectApi001"

// One action from the site (PROTOCOL.md 5). steam_id is 0 for an action without a player.
struct FluteActionCall {
    std::string name;
    std::string args_json;  // always a JSON object
    uint64_t steam_id = 0;
    std::string player_name;
    bool online = false;
    int slot = -1;
    int userid = -1;
};

// What the bridge acks (PROTOCOL.md 4.2). Reasons unsupported_action, expired and invalid_args are
// terminal on the site; anything else is retried.
struct FluteActionResult {
    enum Status { Done, Failed, Deferred } status = Done;
    std::string reason;
    int retry_in = 0;  // seconds, Deferred only; 0 = no hint

    static FluteActionResult Ok() { return {}; }
    static FluteActionResult Fail(const std::string& reason) { return {Failed, reason, 0}; }
    static FluteActionResult Offline() { return {Deferred, "player_offline", 60}; }
};

class IFluteConnectApi {
public:
    virtual int Version() = 0;

    // Declares an action the site may send: the name appears in platform.capabilities.actions and
    // the bridge acks the handler's result. false = the name is taken.
    virtual bool RegisterAction(const char* owner, const char* name,
                                std::function<FluteActionResult(const FluteActionCall&)> handler) = 0;

    // Queues an event for the site (PROTOCOL.md 6); the bridge assigns the id, batches and resends.
    // steam_id 0 = no player; data_json is a JSON object.
    virtual void SendEvent(const char* type, uint64_t steam_id, const char* name, const char* data_json) = 0;

    // `handler` gets data.<key> of a sync answer (as JSON text) whenever it changed.
    virtual void OnSyncData(const char* owner, const char* key, std::function<void(const char* json)> handler) = 0;

    // A scalar in `metrics` of every sync, as JSON text ("3", "\"x\"", "true"); "" removes it.
    virtual void SetMetric(const char* key, const char* json_scalar) = 0;

    // players[].extra.<ns> of every sync; the provider returns a JSON object or "" for nothing.
    virtual void SetPlayerExtra(const char* owner, const char* ns, std::function<std::string(uint64_t)> provider) = 0;

    // GET /link/players/steam:<id> (PROTOCOL.md 7.3), cached for a minute per player. `json` is the
    // card when ok, the error code otherwise.
    virtual void GetPlayer(uint64_t steam_id, std::function<void(bool ok, const char* json)> done) = 0;

    // ---- beyond the six operations of the spec ----

    // Groups this extension can grant: `server` -> platform.capabilities.groups, `player` -> players[].groups.
    virtual void SetGroups(const char* owner, std::function<std::vector<std::string>()> server,
                           std::function<std::vector<std::string>(uint64_t)> player) = 0;

    // The match of sync.match as JSON: {"id","map","round","teams":[{"key","name","score"}],"warmup"}.
    // `warmup` is not part of the site's protocol: extensions use it to keep warmup kills out of statistics.
    virtual std::string Match() = 0;

    // Humans with an authenticated SteamID, as the next sync reports them:
    // [{"steam_id":"7656...","slot","userid","name","team","kills","deaths","assists","headshots","score"}].
    virtual std::string Players() = 0;

    // A menu drawn by the bridge's renderer; `on_select` gets the option's key.
    virtual void ShowMenu(uint64_t steam_id, const char* title,
                          const std::vector<std::pair<std::string, std::string>>& options,
                          std::function<void(const std::string& key)> on_select) = 0;

    // A chat line with the bridge's prefix; {green}-style colour tags are rendered.
    virtual void Reply(uint64_t steam_id, const char* text) = 0;

    virtual void Unregister(const char* owner) = 0;
};
