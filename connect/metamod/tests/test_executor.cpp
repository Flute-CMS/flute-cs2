#include "core/executor.h"
#include "fake_host.h"

#include <doctest.h>

using namespace flute;
using flute::test::FakeHost;

namespace {

constexpr uint64_t kSid = 76561198000000001ULL;
constexpr int64_t kNow = 1790000000;

struct Rig {
    FakeHost host;
    Config config;
    ExtensionHub hub{host, {[](const std::string&, std::optional<uint64_t>, const std::string&, Json) {},
                            [](uint64_t, std::function<void(bool, const Json&, const std::string&)>) {},
                            [] { return Json::object(); }, [](uint64_t, const std::string&) {}, [] {}}};
    std::unique_ptr<CommandExecutor> executor;
    std::vector<std::optional<uint64_t>> refreshed;

    Rig() {
        config.allow_raw_commands = true;
        executor = std::make_unique<CommandExecutor>(host, config, hub, [this](std::optional<uint64_t> s) { refreshed.push_back(s); });
    }

    void Online() { host.players = {test::Player(kSid, 3, "Bob")}; }
    Outcome Run(const Command& c) { return executor->Execute(c, host.players, kNow); }
};

Command Action(const std::string& action, Json args = Json::object(), bool with_player = true) {
    Command c;
    c.id = 1;
    c.kind = "action";
    c.action = action;
    c.args = std::move(args);
    if (with_player) c.player = {{"identity", {{"type", "steam"}, {"value", std::to_string(kSid)}}}, {"name", "Bob"}};
    return c;
}

Command Raw(const std::string& line) {
    Command c;
    c.id = 2;
    c.kind = "raw";
    c.command = line;
    c.player = {{"identity", {{"type", "steam"}, {"value", std::to_string(kSid)}}}, {"name", "Bob"}};
    return c;
}

}  // namespace

TEST_CASE("raw commands are off by default") {
    CHECK_FALSE(Config().allow_raw_commands);
}

TEST_CASE("a player named like a placeholder still gets the command") {
    Rig r;
    Command c = Raw("css_give {steamid} \"{name}\"");
    c.player["name"] = "{steamid}";
    CHECK(r.Run(c).status == "done");
    CHECK(r.host.commands == std::vector<std::string>{"css_give 76561198000000001 \"steamid\""});
}

TEST_CASE("unknown actions are unsupported, never a crash") {
    Rig r;
    const Outcome o = r.Run(Action("teleport.player"));
    CHECK(o.status == "failed");
    CHECK(o.reason == "unsupported_action");
}

TEST_CASE("an offline player defers with player_offline and retry_in 60") {
    Rig r;
    Command c = Action("message.player", {{"text", "hi"}});
    c.require_online = true;
    Outcome o = r.Run(c);
    CHECK(o.status == "deferred");
    CHECK(o.reason == "player_offline");
    CHECK(o.retry_in == std::optional<int>(60));

    CHECK(r.Run(Action("player.kick")).status == "deferred");
    r.Online();
    CHECK(r.Run(c).status == "done");
    CHECK(r.host.chats.back().find("hi") != std::string::npos);
}

TEST_CASE("raw commands: placeholders, blacklist, offline markers") {
    Rig r;
    r.Online();
    CHECK(r.Run(Raw("say {name} {steamid}")).status == "done");
    CHECK(r.host.commands.back() == "say Bob 76561198000000001");

    const Outcome blocked = r.Run(Raw("say ok; rcon_password x"));
    CHECK(blocked.status == "failed");
    CHECK(blocked.reason == "invalid_args");
    CHECK(r.host.commands.size() == 1);

    CHECK(r.Run(Raw("say {typo}")).reason == "invalid_args");
    r.host.players.clear();
    CHECK(r.Run(Raw("kick #{userid}")).status == "deferred");

    r.config.allow_raw_commands = false;
    CHECK(r.Run(Raw("say hi")).reason == "unsupported_action");
    const auto caps = r.executor->Capabilities();
    CHECK(std::find(caps.begin(), caps.end(), "raw") == caps.end());
}

TEST_CASE("notify falls back to chat; title, broadcast, reloads, menu.refresh") {
    Rig r;
    r.Online();
    CHECK(r.Run(Action("notify.player", {{"title", "VIP"}, {"text", "Thanks"}})).status == "done");
    CHECK(r.host.chats.back().find("Thanks") != std::string::npos);
    r.host.notify_supported = true;
    CHECK(r.Run(Action("notify.player", {{"title", "VIP"}, {"text", "Thanks"}})).status == "done");
    CHECK(r.host.notifies == std::vector<std::string>{"VIP|Thanks"});

    CHECK(r.Run(Action("message.title", {{"title", "<b>Hi</b>"}})).status == "done");
    CHECK(r.host.chats.back().find("&lt;b&gt;Hi") != std::string::npos);
    CHECK(r.Run(Action("message.broadcast", {{"text", "all"}}, false)).status == "done");
    CHECK(r.Run(Action("message.broadcast", {}, false)).reason == "invalid_args");
    // Not the bridge's own any more: without the extension that owns it, the site is told so.
    CHECK(r.Run(Action("admin.reload", {}, false)).reason == "unsupported_action");
    CHECK(r.Run(Action("menu.refresh", {}, false)).status == "done");
    CHECK(r.refreshed.back() == std::nullopt);
}
