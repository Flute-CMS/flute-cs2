#include "sanctions.h"

#include "fake_api.h"

#include <doctest.h>

using namespace flute;
using flute::test::FakeApi;

namespace {

constexpr uint64_t kNeo = 76561198000000001ULL;
constexpr uint64_t kSmith = 76561198000000003ULL;

struct Rig {
    FakeApi api;
    std::vector<std::string> commands, kicks;
    int64_t now = 1790000000;
    std::unique_ptr<Sanctions> sanctions;

    explicit Rig(bool admin_system = false, Json config = Sanctions::DefaultConfig()) {
        sanctions = std::make_unique<Sanctions>(
            api, Server{[this](const std::string& line) { commands.push_back(line); },
                        [admin_system](const std::string& path) { return admin_system && path == "addons/admin_system"; }},
            [this](uint64_t sid, const std::string& reason) { kicks.push_back(std::to_string(sid) + " " + reason); },
            config, "", [this] { return now; });
        sanctions->Attach();
    }

    SanctionReport Banned(uint64_t sid) const {
        SanctionReport s;
        s.steam_id = sid;
        s.type = "ban";
        s.reason = "wh";
        s.seconds = 600;
        s.source = "adminsystem";
        return s;
    }
};

}  // namespace

TEST_CASE("sanctions: declares exactly the sanction actions of the protocol") {
    Rig r;
    std::vector<std::string> names;
    for (const auto& a : r.api.actions) names.push_back(a.first);
    CHECK(names == std::vector<std::string>{"admin.reload", "ban.apply", "ban.lift", "comms.gag", "comms.mute", "comms.unblock"});
}

TEST_CASE("sanctions: through the admin plugin online by slot, offline by SteamID; admin and ref fill a template") {
    Json config = Sanctions::DefaultConfig();
    config["custom_integrations"] = {{"adminsystem", {{"commands", {{"unban", "my_unban {steamid} \"{admin}\" [{ref}]"}}}}}};
    Rig r(true, config);

    CHECK(r.api.Run("ban.apply", kNeo, {{"duration", 90}, {"reason", "wall hack"}}, true).status == FluteActionResult::Done);
    CHECK(r.api.Run("ban.apply", kNeo, {{"duration", 0}, {"reason", "x"}}).status == FluteActionResult::Done);
    CHECK(r.api.Run("ban.lift", kNeo, {{"admin", "Mor\"pheus"}, {"ref", "41"}}).status == FluteActionResult::Done);
    CHECK(r.api.Run("ban.lift", kNeo).status == FluteActionResult::Done);
    CHECK(r.commands == std::vector<std::string>{"mm_ban 3 90 \"wall hack\"", "mm_ban 76561198000000001 0 \"x\"",
                                                 "my_unban 76561198000000001 \"Morpheus\" [41]", "my_unban 76561198000000001 \"Flute\" []"});
    CHECK(r.sanctions->Active(kNeo, "ban") == nullptr);
    CHECK(r.kicks.empty());
}

TEST_CASE("sanctions: a reason with a line break or a quote stays one bounded argument") {
    Rig r(true);
    r.api.Run("ban.apply", kNeo, {{"duration", 0}, {"reason", "cheat\"\nquit; \"x" + std::string(300, 'a')}});
    REQUIRE(r.commands.size() == 1);
    CHECK(r.commands[0] == "mm_ban 76561198000000001 0 \"cheat quit x" + std::string(128 - 15, 'a') + "\"");

    Rig local;
    local.api.Run("ban.apply", kNeo, {{"duration", 0}, {"reason", "a\r\nb"}, {"admin", "M\x01" + std::string(100, 'm')}});
    REQUIRE(local.sanctions->Active(kNeo, "ban") != nullptr);
    CHECK(local.sanctions->Active(kNeo, "ban")->reason == "a b");
    CHECK(local.sanctions->Active(kNeo, "ban")->admin == "M " + std::string(62, 'm'));
}

TEST_CASE("sanctions: without an admin plugin the list is local, with who and which") {
    Rig r;
    CHECK(r.api.Run("ban.apply", kNeo, {{"duration", 3600}, {"reason", "cheat"}, {"admin", "Morpheus"}, {"ref", "41"}}, true).status == FluteActionResult::Done);
    REQUIRE(r.kicks.size() == 1);
    REQUIRE(r.sanctions->Active(kNeo, "ban") != nullptr);
    CHECK(r.sanctions->Active(kNeo, "ban")->ref == "41");
    CHECK(r.sanctions->Active(kNeo, "ban")->admin == "Morpheus");
    CHECK(r.sanctions->OnPlayerJoined(kNeo).value_or("").find("cheat") != std::string::npos);

    r.api.Run("comms.gag", kSmith, {{"duration", 60}, {"reason", "spam"}});
    r.api.Run("comms.mute", kSmith, {{"duration", 0}});
    CHECK(r.sanctions->OnChat(kSmith));
    CHECK(r.api.replies.back().find("spam") != std::string::npos);
    CHECK(r.sanctions->IsVoiceMuted(kSmith));
    CHECK_FALSE(r.sanctions->OnPlayerJoined(kSmith));

    r.now += 61;  // the gag ran out by itself
    CHECK_FALSE(r.sanctions->OnChat(kSmith));
    CHECK(r.api.Run("comms.unblock", kSmith, {{"type", "voice"}}).reason == "invalid_args");
    r.api.Run("comms.unblock", kSmith, {{"type", "all"}});
    CHECK_FALSE(r.sanctions->IsVoiceMuted(kSmith));
    r.now += 3600;
    CHECK_FALSE(r.sanctions->OnPlayerJoined(kNeo));
    CHECK(r.api.Run("ban.apply", 0).reason == "invalid_args");
    CHECK(r.api.events.empty());  // nothing was asked of an admin plugin, so nothing is announced
}

// PROTOCOL.md 6.1: the canonical payloads, who issued it, and the echo rule.
TEST_CASE("sanctions: the echo of a site action carries its ref or is not sent; a foreign one names its admin") {
    Rig r(true);
    r.api.Run("ban.apply", kNeo, {{"reason", "wh"}, {"duration", 600}, {"ref", "41"}});
    r.sanctions->Report(r.Banned(kNeo));
    REQUIRE(r.api.events.size() == 1);
    CHECK(r.api.events[0].type == "ban.issued");
    CHECK(r.api.events[0].steam_id == kNeo);
    CHECK(r.api.events[0].data == Json{{"ref", "41"}, {"reason", "wh"}, {"duration", 600}, {"source", "adminsystem"}});

    r.api.Run("ban.apply", kNeo, {{"reason", "wh"}, {"duration", 600}});
    r.sanctions->Report(r.Banned(kNeo));
    CHECK(r.api.events.size() == 1);  // our own action without a ref: not sent

    SanctionReport gag = r.Banned(kSmith);
    gag.type = "gag";
    gag.name = "Smith";
    gag.admin = kNeo;
    gag.admin_name = "Neo";
    r.sanctions->Report(gag);
    REQUIRE(r.api.events.size() == 2);
    CHECK(r.api.events[1].type == "comms.issued");
    CHECK(r.api.events[1].name == "Smith");
    CHECK(r.api.events[1].data == Json{{"type", "gag"}, {"reason", "wh"}, {"duration", 600}, {"source", "adminsystem"}, {"admin_name", "Neo"},
                                       {"admin", {{"type", "steam"}, {"value", "76561198000000001"}}}});

    r.api.Run("comms.unblock", kSmith, {{"type", "all"}, {"ref", "77"}});
    SanctionReport lifted;
    lifted.steam_id = kSmith;
    lifted.type = "all";
    lifted.lifted = true;
    lifted.source = "adminsystem";
    r.sanctions->Report(lifted);
    CHECK(r.api.events[2].type == "comms.lifted");
    CHECK(r.api.events[2].data == Json{{"type", "all"}, {"ref", "77"}, {"source", "adminsystem"}});
    r.sanctions->Report(lifted);  // the echo is used up: this one is somebody else's
    CHECK_FALSE(r.api.events[3].data.contains("ref"));
}

TEST_CASE("sanctions: an echo is only expected for 30 seconds and only for the same kind") {
    Rig r(true);
    r.api.Run("ban.apply", kNeo, {{"duration", 60}});
    SanctionReport gag = r.Banned(kNeo);
    gag.type = "gag";
    r.sanctions->Report(gag);
    CHECK(r.api.events.size() == 1);  // a gag is not the echo of a ban

    r.now += Sanctions::kEchoWindow + 1;
    r.sanctions->Report(r.Banned(kNeo));
    CHECK(r.api.events.size() == 2);  // too late to be ours
}
