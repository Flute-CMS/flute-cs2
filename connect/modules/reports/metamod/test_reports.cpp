#include "reports.h"

#include "fake_api.h"

#include <doctest.h>

using namespace flute;
using flute::test::FakeApi;

namespace {

constexpr uint64_t kNeo = 76561198000000001ULL;
constexpr uint64_t kSmith = 76561198000000002ULL;

struct Rig {
    FakeApi api;
    int64_t now = 1791548040;  // 2026-10-09T12:14:00Z
    std::unique_ptr<Reports> reports;

    Rig() {
        api.AddPlayer(kNeo, "Neo");
        api.AddPlayer(kSmith, "Smith", "t", 21, 4, 15);
        api.AddPlayer(76561198000000003ULL, "cypher", "t");
        reports = std::make_unique<Reports>(api, Reports::DefaultConfig(), [] { return 182340; }, [this] { return now; });
    }
};

}  // namespace

// The payload of layer 02 4.7, key for key as the site's intake reads it.
TEST_CASE("reports: !report is the canonical chat.report event") {
    Rig r;
    r.reports->OnChat(kNeo, "not about the suspect", false);
    r.reports->OnChat(kSmith, "  ez noobs  ", false);
    r.now += 2;
    r.reports->OnChat(kSmith, std::string(300, 'x'), true);

    r.reports->Command(kNeo);
    REQUIRE(r.api.menu_options.size() == 2);
    CHECK(r.api.menu_options[0].second == "cypher");
    CHECK(r.api.menu_options[1].second == "Smith");
    r.api.menu_select(std::to_string(kSmith));
    REQUIRE(r.api.menu_options.size() == 4);
    CHECK(r.api.menu_options[0].first == "cheat");
    CHECK(r.api.menu_options[3].first == "other");
    CHECK(r.api.menu_title.find("Smith") != std::string::npos);
    r.api.menu_select("cheat");

    REQUIRE(r.api.events.size() == 1);
    const auto& e = r.api.events[0];
    CHECK(e.type == "chat.report");
    CHECK(e.steam_id == kNeo);
    CHECK(e.name == "Neo");
    CHECK(e.data["target"] == Json{{"type", "steam"}, {"value", "76561198000000002"}});
    CHECK(e.data["target_name"] == "Smith");
    CHECK(e.data["reason"] == "cheat");
    CHECK(e.data["map"] == "de_mirage");
    CHECK(e.data["match_id"] == "c1f0c1f0c1f0c1f0");
    CHECK(e.data["round"] == 14);
    CHECK(e.data["tick"] == 182340);
    CHECK(e.data["target_stats"] == Json{{"kills", 21}, {"deaths", 4}, {"headshots", 15}});
    REQUIRE(e.data["recent_chat"].size() == 2);  // the suspect's lines only, oldest first
    CHECK(e.data["recent_chat"][0] == Json{{"at", "2026-10-09T12:14:00Z"}, {"text", "ez noobs"}, {"team", false}});
    CHECK(e.data["recent_chat"][1]["text"].get<std::string>().size() == 200);
    CHECK(e.data["recent_chat"][1]["team"] == true);
    CHECK(r.api.replies.back().find("Smith") != std::string::npos);
}

TEST_CASE("reports: only the last twenty lines of a player, cut at a character boundary") {
    Rig r;
    for (int i = 1; i <= 25; ++i) r.reports->OnChat(kSmith, "line " + std::to_string(i), false);
    r.reports->OnChat(kSmith, std::string(199, 'x') + "\xD0\xB9", false);  // 201 bytes: the two-byte letter must go whole
    CHECK(r.reports->Submit(kNeo, kSmith, "abuse"));
    const Json& chat = r.api.events[0].data["recent_chat"];
    CHECK(chat.size() == 20);
    CHECK(chat[0]["text"] == "line 7");
    CHECK(chat[19]["text"].get<std::string>().size() == 199);

    r.reports->OnMapStart();
    r.now += 600;
    CHECK(r.reports->Submit(kNeo, kSmith, "abuse"));
    CHECK(r.api.events[1].data["recent_chat"].empty());
}

TEST_CASE("reports: one per target in five minutes and three in ten, per reporter") {
    Rig r;
    for (uint64_t id = 11; id <= 13; ++id) r.api.AddPlayer(id, "P" + std::to_string(id));

    CHECK(r.reports->Submit(kNeo, kSmith, "cheat"));
    r.now += 299;
    CHECK_FALSE(r.reports->Submit(kNeo, kSmith, "grief"));
    CHECK(r.api.replies.back().find(" 1 ") != std::string::npos);
    CHECK(r.reports->Submit(kNeo, 11, "cheat"));
    CHECK(r.reports->Submit(kNeo, 12, "cheat"));
    CHECK_FALSE(r.reports->Submit(kNeo, 13, "cheat"));  // the fourth in ten minutes
    CHECK(r.reports->Submit(kSmith, 13, "cheat"));      // the limit is per reporter

    r.now += 301;
    CHECK(r.reports->Submit(kNeo, kSmith, "cheat"));    // the first one left the window
    CHECK(r.api.events.size() == 5);
}

TEST_CASE("reports: refuses oneself, an unknown reason and a player who left") {
    Rig r;
    CHECK_FALSE(r.reports->Submit(kNeo, kNeo, "cheat"));
    CHECK_FALSE(r.reports->Submit(kNeo, kSmith, "because"));
    CHECK_FALSE(r.reports->Submit(kNeo, 42, "cheat"));
    CHECK(r.api.events.empty());

    r.api.players = Json::array();
    r.api.AddPlayer(kNeo, "Neo");
    r.reports->Command(kNeo);
    CHECK(r.api.menu_options.empty());
}
