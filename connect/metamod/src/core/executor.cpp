#include "core/executor.h"

#include "core/text.h"

#include <algorithm>
#include <cmath>

namespace flute {
std::string CommandExecutor::Ctx::Arg(const char* key) const { return Str(command.args, key).value_or(""); }

CommandExecutor::CommandExecutor(Host& host, const Config& config, ExtensionHub& extensions, MenuRefresh on_menu_refresh,
                                 std::function<void()> on_enforce)
    : host_(host), config_(config), extensions_(extensions), on_menu_refresh_(std::move(on_menu_refresh)),
      on_enforce_(std::move(on_enforce)) {
    actions_ = {
        {"player.kick", &CommandExecutor::Kick},
        {"message.player", &CommandExecutor::MessagePlayer},
        {"message.broadcast", &CommandExecutor::Broadcast},
        {"message.title", &CommandExecutor::Title},
        {"notify.player", &CommandExecutor::Notify},
        {"menu.refresh", &CommandExecutor::MenuRefreshAction},
        {"whitelist.enforce", &CommandExecutor::Enforce},
    };
}

std::vector<std::string> CommandExecutor::Capabilities() const {
    std::vector<std::string> names;
    for (const auto& entry : actions_) names.push_back(entry.first);
    for (const auto& name : extensions_.ActionNames()) names.push_back(name);
    if (config_.allow_raw_commands) names.push_back("raw");
    return names;
}

Outcome CommandExecutor::Execute(const Command& command, const std::vector<OnlinePlayer>& players, int64_t now) {
    const auto steam_id = command.SteamId();
    const OnlinePlayer* online = nullptr;
    if (steam_id)
        for (const auto& p : players)
            if (p.steam_id == *steam_id) online = &p;
    if (command.require_online && online == nullptr) return Outcome::Offline();

    Ctx c{command, steam_id, online, steam_id ? PlayerValues(*steam_id, online) : Values{}, now};
    if (online == nullptr && !command.PlayerName().empty()) c.values["name"] = SiteText(command.PlayerName(), 64);

    if (command.kind == "raw") return Raw(c);
    const auto it = actions_.find(command.action);
    if (it == actions_.end()) return extensions_.Run(command, steam_id, online).value_or(Outcome::Unsupported());
    return (this->*(it->second))(c);
}

Outcome CommandExecutor::Raw(Ctx& c) {
    if (!config_.allow_raw_commands || Trim(c.command.command).empty()) return Outcome::Unsupported();

    const auto unresolved = Unresolved(c.command.command, c.values);
    if (!unresolved.empty()) return NeedsOnline(unresolved) ? Outcome::Offline() : Outcome::InvalidArgs();
    const std::string line = ApplyPlaceholders(c.command.command, c.values);

    if (const auto rule = FindBlocked(line, config_.command_blacklist)) {
        host_.Log(LogLevel::Warn, "Command #" + std::to_string(c.command.id) + " refused by command_blacklist ('" + *rule + "'): " + line);
        return Outcome::InvalidArgs();
    }
    if (config_.debug) host_.Log(LogLevel::Debug, "Command #" + std::to_string(c.command.id) + ": " + line);
    host_.ServerCommand(line);
    return Outcome::Done();
}

Outcome CommandExecutor::Kick(Ctx& c) {
    if (c.online == nullptr) return Outcome::Offline();
    host_.Kick(c.online->steam_id, SiteText(c.Arg("reason"), 128));
    return Outcome::Done();
}

Outcome CommandExecutor::MessagePlayer(Ctx& c) {
    if (c.online == nullptr) return Outcome::Offline();
    const std::string text = c.Arg("text");
    if (text.empty()) return Outcome::InvalidArgs();
    host_.PrintChat(c.online->steam_id, Chat(text));
    return Outcome::Done();
}

Outcome CommandExecutor::Broadcast(Ctx& c) {
    const std::string text = c.Arg("text");
    if (text.empty()) return Outcome::InvalidArgs();
    host_.PrintChatAll(Chat(text));
    return Outcome::Done();
}

Outcome CommandExecutor::Title(Ctx& c) {
    const std::string title = c.Arg("title"), subtitle = c.Arg("subtitle");
    if (title.empty() && subtitle.empty()) return Outcome::InvalidArgs();

    const int seconds = int(std::clamp<int64_t>(Int(c.command.args, "stay").value_or(5), 1, 30));
    const std::string html = "<font class='fontSize-l'>" + HtmlEncode(title) + "</font>" +
                             (subtitle.empty() ? "" : "<br>" + HtmlEncode(subtitle));
    if (c.steam_id) {
        if (c.online == nullptr) return Outcome::Offline();
        host_.PrintCenterHtml(c.online->steam_id, html, seconds);
    } else {
        for (const auto& p : host_.Players()) host_.PrintCenterHtml(p.steam_id, html, seconds);
    }
    return Outcome::Done();
}

Outcome CommandExecutor::Notify(Ctx& c) {
    if (c.online == nullptr) return Outcome::Offline();
    const std::string title = c.Arg("title"), text = c.Arg("text");
    if (title.empty() && text.empty()) return Outcome::InvalidArgs();
    ShowNotify(c.online->steam_id, title, text, c.Arg("icon"));
    return Outcome::Done();
}

void CommandExecutor::ShowNotify(uint64_t steam_id, const std::string& title, const std::string& text, const std::string& icon) {
    const std::string type = icon == "error" || icon == "warning" ? icon : "success";
    if (host_.Notify(steam_id, title, text, type, 5.0f)) return;
    host_.PrintChat(steam_id, Chat(title.empty() ? text : "{green}" + title + "{default} " + text));
}

Outcome CommandExecutor::MenuRefreshAction(Ctx& c) {
    if (on_menu_refresh_) on_menu_refresh_(c.steam_id);
    return Outcome::Done();
}

// Drop the whitelist answers and check everyone online now.
Outcome CommandExecutor::Enforce(Ctx&) {
    if (on_enforce_) on_enforce_();
    return Outcome::Done();
}

std::string CommandExecutor::Chat(const std::string& text) const { return ChatRender(config_.chat_prefix + " " + text); }

}  // namespace flute
