// Everything the core needs from the engine side. One implementation in src/mm (Metamod +
// cs2-menus utils + ISteamHTTP), one fake in the tests. The core never includes hl2sdk.
//
// Threading: there is exactly one thread - the game thread. Every Host method is called from it
// and every callback a Host hands back (menu selections, HTTP completions) must run on it too.
// ISteamHTTP dispatches its completions from SteamGameServer_RunCallbacks on the game thread, so
// the Metamod build needs no worker threads, no locks and no queues between them.
#pragma once

#include <cstdint>
#include <functional>
#include <optional>
#include <string>
#include <utility>
#include <vector>

namespace flute {

// A player as the engine sees them right now. A plain copy: nothing here points into the engine.
struct OnlinePlayer {
    uint64_t steam_id = 0;
    int slot = -1;
    int userid = -1;
    std::string name;
    int ping = 0;
    int team = 0;  // engine number: 3 CT, 2 T, 1 spectators
    // The scoreboard of this map.
    int kills = 0;
    int deaths = 0;
    int assists = 0;
    int headshots = 0;
    int score = 0;
};

struct MenuOption {
    std::string key;
    std::string label;        // full text (+ price) for rich renderers
    std::string label_short;  // <= 32 chars, price included - text-only renderers show this
    std::string icon;         // PROTOCOL.md 8.2 generic icon key, may be empty
    bool enabled = true;
    std::optional<bool> toggle;  // set = on/off line
};

// One page, already formatted by the connector; the renderer only draws it.
struct MenuView {
    std::string title;
    std::string description;
    std::vector<std::string> lines;
    std::vector<MenuOption> options;
    bool can_go_back = false;
};

// Reported to the site as platform.capabilities.menu (PROTOCOL.md 3, 8.2) so it strips what the
// renderer cannot draw.
struct MenuFeatures {
    std::string name;
    bool images = false;
    bool descriptions = false;
    bool html = false;
    bool qr = false;
    bool toggles = false;
    bool notifications = false;
    int max_items_per_page = 0;  // 0 = unknown, not reported
};

struct HttpRequest {
    std::string method;  // "GET" / "POST"
    std::string url;
    std::string body;
    std::vector<std::pair<std::string, std::string>> headers;
    int timeout_seconds = 10;
};

struct HttpResponse {
    int status = 0;  // 0 = no HTTP answer at all (DNS, TLS, timeout, Steam API not up yet)
    std::string body;
    std::optional<int> retry_after;  // seconds, from Retry-After
    std::string error;               // transport error text when status == 0
};

enum class LogLevel { Debug, Info, Warn, Error };

class Host {
public:
    virtual ~Host() = default;

    virtual void Log(LogLevel level, const std::string& message) = 0;
    virtual int64_t NowMs() = 0;  // unix time, milliseconds

    // Humans with an authenticated SteamID only.
    virtual std::vector<OnlinePlayer> Players() = 0;
    virtual std::string MapName() = 0;
    virtual int MaxPlayers() = 0;
    virtual std::string HostName() = 0;
    // Rounds won on this map: {CT, T}.
    virtual std::pair<int, int> TeamScores() = 0;
    // Rounds finished on this map (warmup excluded).
    virtual int RoundsPlayed() = 0;
    virtual bool Warmup() = 0;

    // One console line, as if typed into the server console.
    virtual void ServerCommand(const std::string& line) = 0;
    virtual void Kick(uint64_t steam_id, const std::string& reason) = 0;
    // Text may carry CS2 chat colour control characters (see ChatRender).
    virtual void PrintChat(uint64_t steam_id, const std::string& message) = 0;
    virtual void PrintChatAll(const std::string& message) = 0;
    virtual void PrintCenterHtml(uint64_t steam_id, const std::string& html, int seconds) = 0;
    virtual void PrintConsole(uint64_t steam_id, const std::string& message) = 0;
    // Toast; false = not available here, the caller falls back to chat.
    virtual bool Notify(uint64_t steam_id, const std::string& title, const std::string& text,
                        const std::string& type, float seconds) = 0;

    virtual MenuFeatures Menu() = 0;
    virtual void ShowMenu(uint64_t steam_id, const MenuView& view,
                          std::function<void(const std::string& key)> on_select,
                          std::function<void()> on_back) = 0;
    virtual void CloseMenu(uint64_t steam_id) = 0;

    // Asynchronous; `done` runs later on the game thread, exactly once, unless the host shuts down.
    virtual void Http(const HttpRequest& request, std::function<void(const HttpResponse&)> done) = 0;
};

}  // namespace flute
