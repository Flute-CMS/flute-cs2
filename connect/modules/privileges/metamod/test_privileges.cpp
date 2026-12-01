#include "privileges.h"

#include "fake_api.h"

#include <doctest.h>
#include <set>

using namespace flute;
using flute::test::FakeApi;

namespace {

constexpr uint64_t kNeo = 76561198000000001ULL;

struct Rig {
    FakeApi api;
    std::vector<std::string> commands;
    int64_t now = 1790000000;
    std::unique_ptr<Privileges> privileges;

    explicit Rig(std::set<std::string> installed = {}, Json config = Privileges::DefaultConfig()) {
        privileges = std::make_unique<Privileges>(
            api, Server{[this](const std::string& line) { commands.push_back(line); },
                        [installed](const std::string& path) { return installed.count(path) > 0; }},
            config, "", [this] { return now; });
        privileges->Attach();
    }
};

}  // namespace

TEST_CASE("privileges: root and rcon are not granted by default, a vip group is") {
    Rig r({"addons/vip"});
    for (const char* group : {"@css/root", "@CSS/RCON", "admin:@css/root", "vip:*", "@css/*"})
        CHECK(r.api.Run("group.add", kNeo, {{"group", group}}).reason == "invalid_args");
    CHECK(r.commands.empty());
    CHECK(r.api.Run("group.add", kNeo, {{"group", "vip:gold 0; quit"}}).reason == "invalid_args");
    CHECK(r.api.Run("group.add", kNeo, {{"group", "vip:gold"}}).status == FluteActionResult::Done);
    CHECK(r.api.Run("group.remove", kNeo, {{"group", "@css/root"}}).status == FluteActionResult::Done);

    Json allow = Privileges::DefaultConfig();
    allow["allow_privileged_groups"] = true;
    Rig open({}, allow);
    CHECK(open.api.Run("group.add", kNeo, {{"group", "@css/root"}}).status == FluteActionResult::Done);
}

TEST_CASE("privileges: vip: and admin: go to the plugins, a missing plugin is an honest failure, the rest is kept") {
    Rig r({"addons/vip"});

    CHECK(r.api.Run("group.add", kNeo, {{"group", "vip:gold"}, {"expires_at", r.now + 100}}).status == FluteActionResult::Done);
    CHECK(r.commands == std::vector<std::string>{"vip_give 39734273 100 gold", "vip_reload"});

    // No admin plugin on this server: the site is told the action cannot be delivered here.
    CHECK(r.api.Run("group.add", kNeo, {{"group", "admin:moder"}}).reason == "unsupported_action");

    // vip_remove works on online players only: later, not never.
    CHECK(r.api.Run("group.remove", kNeo, {{"group", "vip:gold"}}).status == FluteActionResult::Deferred);
    CHECK(r.api.Run("group.remove", kNeo, {{"group", "vip:gold"}}, true).status == FluteActionResult::Done);

    CHECK(r.api.Run("group.add", kNeo, {{"group", "vip:"}}).reason == "invalid_args");
    CHECK(r.api.Run("group.add", kNeo, {{"group", "x"}, {"expires_at", "soon"}}).reason == "invalid_args");
    CHECK(r.api.Run("group.add", 0, {{"group", "x"}}).reason == "invalid_args");
}

// PROTOCOL.md 3: capabilities.groups and players[].groups, spelled as group.add takes them.
TEST_CASE("privileges: reports what can be granted here and what each player was granted") {
    Json config = Privileges::DefaultConfig();
    config["groups"] = {"vip:gold", "vip:premium"};
    Rig r({"addons/vip"}, config);
    CHECK(r.api.server_groups() == std::vector<std::string>{"vip:gold", "vip:premium"});
    CHECK(r.api.player_groups(kNeo).empty());

    r.api.Run("group.add", kNeo, {{"group", "VIP:Gold"}});
    r.api.Run("group.add", kNeo, {{"group", "donor"}, {"expires_at", r.now + 60}});
    CHECK(r.api.player_groups(kNeo) == std::vector<std::string>{"VIP:Gold", "donor"});
    CHECK(r.api.server_groups() == std::vector<std::string>{"vip:gold", "vip:premium", "donor"});

    r.now += 61;
    CHECK(r.api.player_groups(kNeo) == std::vector<std::string>{"VIP:Gold"});
    r.api.Run("group.remove", kNeo, {{"group", "vip:gold"}}, true);
    CHECK(r.api.player_groups(kNeo).empty());
}

TEST_CASE("privileges: economy is offered only with a shop or ranks plugin and takes whole amounts") {
    Rig bare;
    CHECK(bare.api.actions.count("economy.deposit") == 0);
    CHECK(bare.api.actions.count("group.add") == 1);

    Rig r({"addons/shop_modules/rcon_commands.so", "addons/lr_modules/lr_ge.so"});
    CHECK(r.api.Run("economy.deposit", kNeo, {{"amount", 100}}).status == FluteActionResult::Done);
    CHECK(r.api.Run("economy.deposit", kNeo, {{"amount", 5}, {"currency", "exp"}}).status == FluteActionResult::Done);
    // LR_GiveExp cannot take exp away.
    CHECK(r.api.Run("economy.withdraw", kNeo, {{"amount", 5}, {"currency", "exp"}}).reason == "unsupported_action");
    CHECK(r.api.Run("economy.deposit", kNeo, {{"amount", 1.5}}).reason == "invalid_args");
    CHECK(r.api.Run("economy.deposit", kNeo, {{"amount", 1}, {"currency", "gems"}}).reason == "unsupported_action");
    CHECK(r.commands == std::vector<std::string>{"mm_shop_give_currency 76561198000000001 credits 100", "lr_giveexp \"STEAM_1:1:19867136\" 5"});
}

TEST_CASE("privileges: another extension holding admin.reload does not break the rest") {
    FakeApi api;
    api.taken.insert("admin.reload");
    Privileges p(api, Server{[](const std::string&) {}, [](const std::string&) { return false; }}, Privileges::DefaultConfig(), "", [] { return int64_t(1); });
    p.Attach();
    CHECK(api.actions.count("admin.reload") == 0);
    CHECK(api.actions.size() == 3);
}
