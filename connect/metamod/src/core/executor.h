// Runs one command from the site: raw console lines, the few actions that are the bridge's own
// (kick, messages, menu) and whatever extension plugins registered (bans, groups, ...).
// Mirrors Commands/CommandExecutor.cs.
#pragma once

#include "core/config.h"
#include "core/host.h"
#include "core/extensions.h"
#include "core/state.h"

#include <functional>
#include <map>
#include <optional>
#include <string>
#include <vector>

namespace flute {

struct Outcome {
    std::string status;
    std::string reason;
    std::optional<int> retry_in;

    static Outcome Done() { return {ack::kDone, "", std::nullopt}; }
    static Outcome Failed(const std::string& reason) { return {ack::kFailed, reason, std::nullopt}; }
    static Outcome Offline() { return {ack::kDeferred, ack::kPlayerOffline, 60}; }
    static Outcome Unsupported() { return Failed(ack::kUnsupported); }
    static Outcome InvalidArgs() { return Failed(ack::kInvalidArgs); }
};

class CommandExecutor {
public:
    using MenuRefresh = std::function<void(std::optional<uint64_t>)>;

    CommandExecutor(Host& host, const Config& config, ExtensionHub& extensions, MenuRefresh on_menu_refresh,
                    std::function<void()> on_enforce = nullptr);

    // Reported as platform.capabilities.actions: only what can run right now, so an action of an
    // extension that is not installed is never offered by the site.
    std::vector<std::string> Capabilities() const;

    Outcome Execute(const Command& command, const std::vector<OnlinePlayer>& players, int64_t now);

    // Toast through cs2-menus when available, chat otherwise.
    void ShowNotify(uint64_t steam_id, const std::string& title, const std::string& text, const std::string& icon);

private:
    struct Ctx {
        const Command& command;
        std::optional<uint64_t> steam_id;
        const OnlinePlayer* online;
        Values values;
        int64_t now;
        std::string Arg(const char* key) const;
    };
    using Handler = Outcome (CommandExecutor::*)(Ctx&);

    Outcome Raw(Ctx& c);
    Outcome Kick(Ctx& c);
    Outcome MessagePlayer(Ctx& c);
    Outcome Broadcast(Ctx& c);
    Outcome Title(Ctx& c);
    Outcome Notify(Ctx& c);
    Outcome MenuRefreshAction(Ctx& c);
    Outcome Enforce(Ctx& c);

    std::string Chat(const std::string& text) const;

    Host& host_;
    const Config& config_;
    ExtensionHub& extensions_;
    MenuRefresh on_menu_refresh_;
    std::function<void()> on_enforce_;
    std::map<std::string, Handler> actions_;
};

}  // namespace flute
