#include "core/whitelist.h"
#include "fake_host.h"
#include "temp.h"

#include <doctest.h>

using namespace flute;
using flute::test::FakeHost;

namespace {

constexpr uint64_t kSteam = 76561198000000001ull;

struct Site {
    int asked = 0;
    bool down = false;
    Json card = Json::parse(R"({"linked": true, "whitelist": {"allowed": true}})");

    WhitelistGate::Fetch Fetch() {
        return [this](uint64_t, std::function<void(bool, const Json&, const std::string&)> done) {
            ++asked;
            if (down) return done(false, Json(), "server_error");
            done(true, card, "");
        };
    }
};

OnlinePlayer Online(uint64_t id) {
    OnlinePlayer p;
    p.steam_id = id;
    p.name = "P";
    return p;
}

Json State(const char* mode, const char* down = "cached", int revision = 1) {
    return {{"revision", revision}, {"mode", mode}, {"on_site_down", down}};
}

}  // namespace

TEST_CASE("whitelist: off asks nothing") {
    FakeHost host;
    Site site;
    WhitelistGate gate(host, site.Fetch(), [] { return std::string("en"); }, "");
    gate.OnState(State("off", "deny"));
    host.players.push_back(Online(kSteam));
    gate.OnJoin(kSteam);
    CHECK(site.asked == 0);
    CHECK(host.kicks.empty());
}

TEST_CASE("whitelist: a refusal shows the player out with the site's message, kept until the revision grows") {
    FakeHost host;
    Site site;
    site.card = Json::parse(R"({"whitelist": {"allowed": false, "message": "Apply on the site"}})");
    WhitelistGate gate(host, site.Fetch(), [] { return std::string("en"); }, "");
    gate.OnState(State("rules"));
    host.players.push_back(Online(kSteam));
    gate.OnJoin(kSteam);
    REQUIRE(host.kicks.size() == 1);
    CHECK(host.kicks[0] == std::to_string(kSteam) + " Apply on the site");
    gate.OnJoin(kSteam);
    CHECK(site.asked == 1);

    site.card = Json::parse(R"({"whitelist": {"allowed": true}})");
    gate.OnState(State("rules", "cached", 2));
    gate.OnJoin(kSteam);
    CHECK(site.asked == 2);
    CHECK(host.kicks.size() == 2);  // the second join was answered from the kept refusal
}

TEST_CASE("whitelist: a card without the key is not a refusal; enforce asks everyone again") {
    FakeHost host;
    Site site;
    site.card = Json::parse(R"({"linked": false})");
    WhitelistGate gate(host, site.Fetch(), [] { return std::string("en"); }, "");
    gate.OnState(State("rules"));
    host.players.push_back(Online(kSteam));
    gate.OnJoin(kSteam);
    CHECK(host.kicks.empty());
    site.card = Json::parse(R"({"whitelist": {"allowed": false}})");
    gate.Enforce();
    CHECK(site.asked == 1);  // paced: asked on the next tick
    gate.Tick();
    CHECK(site.asked == 2);
    REQUIRE(host.kicks.size() == 1);
    CHECK(host.kicks[0].find("whitelisted players only") != std::string::npos);
}

TEST_CASE("whitelist: a site that is down — cached lets in the known only, deny nobody; both survive a restart") {
    const std::string path = test::TempPath("whitelist-gate-test.json");
    FakeHost host;
    Site site;
    {
        WhitelistGate gate(host, site.Fetch(), [] { return std::string("en"); }, path);
        gate.OnState(State("rules"));
        gate.Decide(kSteam, [](bool allowed, const std::string&) { CHECK(allowed); });
    }
    site.down = true;
    WhitelistGate again(host, site.Fetch(), [] { return std::string("en"); }, path);
    CHECK(again.Active());
    CHECK(again.Revision() == 1);
    again.Decide(kSteam, [](bool allowed, const std::string&) { CHECK(allowed); });
    again.Decide(kSteam + 1, [](bool allowed, const std::string& message) {
        CHECK_FALSE(allowed);
        CHECK_FALSE(message.empty());
    });
    again.OnState(State("rules", "deny"));
    again.Decide(kSteam, [](bool allowed, const std::string&) { CHECK_FALSE(allowed); });
}

TEST_CASE("whitelist: enforce never shows out a player for want of an answer") {
    FakeHost host;
    Site site;
    WhitelistGate gate(host, site.Fetch(), [] { return std::string("en"); }, "");
    gate.OnState(State("rules", "deny"));
    for (uint64_t i = 0; i < 6; ++i) host.players.push_back(Online(kSteam + i));
    site.down = true;
    gate.Enforce();
    gate.Tick();
    CHECK(site.asked == 4);
    gate.Tick();
    CHECK(site.asked == 6);
    CHECK(host.kicks.empty());
}
