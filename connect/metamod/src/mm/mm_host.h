// flute::Host on top of Metamod:Source, cs2-menus (the `utils` plugin) and ISteamHTTP.
// Built only in CI (needs hl2sdk); see README.md for what is and is not verified.
#pragma once

#include "core/host.h"

#include <list>
#include <memory>
#include <set>
#include <string>

class IUtilsApi;
class IMenusApi;
class IPlayersApi;

namespace flute::mm {

// cs2-menus 1.9.0 appended ShowNotify, the !settings hooks, SetDescriptionMenu, toggles and
// HUD_LAYOUT to the END of its vtables. Calling one of them on an older utils binary jumps past
// the vtable, so every such call is gated on this.
struct UtilsFeatures {
    bool v190 = false;
};

class MetamodHost final : public Host {
public:
    MetamodHost(IUtilsApi* utils, IMenusApi* menus, IPlayersApi* players, std::string game_dir, UtilsFeatures features);
    ~MetamodHost() override;

    void Log(LogLevel level, const std::string& message) override;
    int64_t NowMs() override;
    std::vector<OnlinePlayer> Players() override;
    std::string MapName() override { return map_; }
    int MaxPlayers() override;
    std::string HostName() override;
    std::pair<int, int> TeamScores() override;
    int RoundsPlayed() override;
    bool Warmup() override;
    void ServerCommand(const std::string& line) override;
    void Kick(uint64_t steam_id, const std::string& reason) override;
    void PrintChat(uint64_t steam_id, const std::string& message) override;
    void PrintChatAll(const std::string& message) override;
    void PrintCenterHtml(uint64_t steam_id, const std::string& html, int seconds) override;
    void PrintConsole(uint64_t steam_id, const std::string& message) override;
    bool Notify(uint64_t steam_id, const std::string& title, const std::string& text, const std::string& type, float seconds) override;
    MenuFeatures Menu() override;
    void ShowMenu(uint64_t steam_id, const MenuView& view, std::function<void(const std::string&)> on_select,
                  std::function<void()> on_back) override;
    void CloseMenu(uint64_t steam_id) override;
    void Http(const HttpRequest& request, std::function<void(const HttpResponse&)> done) override;

    // Engine-side helpers for plugin.cpp.
    int SlotOf(uint64_t steam_id) const;
    OnlinePlayer PlayerAt(int slot) const;
    void KickSlot(int slot, const std::string& reason);
    bool HudMenu(int slot) const;
    void SetMap(std::string map) { map_ = std::move(map); }
    // Menus hold std::function callbacks into this plugin: close every one we opened before unload.
    void CloseOurMenus();
    // Pending ISteamHTTP requests are cancelled; their callbacks never run.
    void Shutdown();

    struct PendingRequest;

private:
    IUtilsApi* utils_;
    IMenusApi* menus_;
    IPlayersApi* players_;
    std::string game_dir_;
    UtilsFeatures features_;
    std::string map_;
    std::set<int> menu_slots_;
    std::list<std::unique_ptr<PendingRequest>> pending_;
};

}  // namespace flute::mm
