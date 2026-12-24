#include "stats.h"

#include "fake_api.h"

#include <doctest.h>

using namespace flute;
using flute::test::FakeApi;

namespace {

constexpr uint64_t kVictim = 76561198000000001ULL;
constexpr uint64_t kKiller = 76561198000000002ULL;
constexpr uint64_t kHelper = 76561198000000003ULL;

// The victim and the helper play t, the killer ct.
Json Teams() {
    return Json::array({{{"steam_id", std::to_string(kVictim)}, {"team", "t"}},
                        {{"steam_id", std::to_string(kKiller)}, {"team", "ct"}},
                        {{"steam_id", std::to_string(kHelper)}, {"team", "t"}}});
}

Kill Shot(uint64_t attacker = kKiller, uint64_t assister = kHelper) {
    Kill k;
    k.victim = kVictim;
    k.victim_name = "Victim";
    k.attacker = attacker;
    k.attacker_name = attacker != 0 ? "Killer" : "";
    k.assister = assister;
    k.weapon = "ak47";
    k.headshot = true;
    return k;
}

}  // namespace

// The payloads of PROTOCOL.md 6, as its example and its table spell them.
TEST_CASE("stats: a death is the canonical player.death") {
    FakeApi api;
    Stats stats(api);
    stats.OnRoundStart();
    stats.OnDeath(Shot());

    REQUIRE(api.events.size() == 1);
    CHECK(api.events[0].type == "player.death");
    CHECK(api.events[0].steam_id == kVictim);
    CHECK(api.events[0].name == "Victim");
    CHECK(api.events[0].data == Json{{"attacker", {{"type", "steam"}, {"value", "76561198000000002"}}}, {"attacker_name", "Killer"},
                                     {"assister", {{"type", "steam"}, {"value", "76561198000000003"}}}, {"weapon", "ak47"},
                                     {"headshot", true}, {"tags", {"first_blood"}}, {"match_id", "c1f0c1f0c1f0c1f0"}, {"round", 14}});
}

TEST_CASE("stats: where the fatal hit landed is named when the engine says, left out when it does not") {
    FakeApi api;
    Stats stats(api);
    stats.OnRoundStart();
    Kill head = Shot();
    head.hitgroup = 1;
    Kill gear = Shot();
    gear.hitgroup = 10;
    stats.OnDeath(head);
    stats.OnDeath(gear);
    stats.OnDeath(Shot());

    REQUIRE(api.events.size() == 3);
    CHECK(api.events[0].data["hitgroup"] == "head");
    CHECK_FALSE(api.events[1].data.contains("hitgroup"));
    CHECK_FALSE(api.events[2].data.contains("hitgroup"));
}

TEST_CASE("stats: a suicide, a bot and the world have no attacker, and warmup counts for nothing") {
    FakeApi api;
    Stats stats(api);
    stats.OnDeath(Shot(kVictim, 0));
    stats.OnDeath(Shot(0, 0));
    REQUIRE(api.events.size() == 2);
    for (const auto& e : api.events) CHECK_FALSE((e.data.contains("attacker") || e.data.contains("assister")));

    api.match["warmup"] = true;
    stats.OnDeath(Shot());
    stats.OnRoundEnd(3, 8);
    api.match = Json();
    stats.OnDeath(Shot());
    CHECK(api.events.size() == 2);
}

TEST_CASE("stats: round.end names the winner by team key, with the score and the round that ended") {
    FakeApi api;
    Stats stats(api);
    stats.OnRoundStart();  // round 14 begins at 8:5
    // By the time the plugin calls us the bridge already shows the next round and the new score.
    api.match["round"] = 15;
    api.match["teams"][0]["score"] = 9;

    stats.OnRoundEnd(3, 7);
    stats.OnRoundEnd(2, 99);
    stats.OnRoundEnd(1, 10);
    stats.OnRoundEnd(0, 16);  // "game commencing" is not a round

    REQUIRE(api.events.size() == 3);
    CHECK(api.events[0].type == "round.end");
    CHECK(api.events[0].steam_id == 0);
    CHECK(api.events[0].data == Json{{"winner", "ct"}, {"reason", "bomb_defused"}, {"scores", {{"ct", 9}, {"t", 5}}},
                                     {"match_id", "c1f0c1f0c1f0c1f0"}, {"round", 14}, {"map", "de_mirage"}});
    CHECK(api.events[1].data["winner"] == "t");
    CHECK(api.events[1].data["reason"] == "99");
    CHECK(api.events[2].data["winner"] == "");
}

TEST_CASE("stats: match.start and match.end carry the match id of the sync") {
    FakeApi api;
    Stats stats(api);
    stats.OnMatchStart();
    stats.OnMatchEnd();
    api.match["teams"][1]["score"] = 8;
    stats.OnMatchEnd();

    REQUIRE(api.events.size() == 3);
    CHECK(api.events[0].type == "match.start");
    CHECK(api.events[0].data == Json{{"match_id", "c1f0c1f0c1f0c1f0"}, {"map", "de_mirage"},
                                     {"teams", Json::array({{{"key", "ct"}, {"name", "Counter-Terrorists"}, {"score", 8}},
                                                            {{"key", "t"}, {"name", "Terrorists"}, {"score", 5}}})}});
    CHECK(api.events[1].data == Json{{"match_id", "c1f0c1f0c1f0c1f0"}, {"scores", {{"ct", 8}, {"t", 5}}}, {"winner", "ct"}});
    CHECK_FALSE(api.events[2].data.contains("winner"));  // a draw has no winner
}

TEST_CASE("stats: tags say how the kill was made, first_blood goes to the first enemy kill of the round") {
    FakeApi api;
    api.players = Teams();
    Stats stats(api);
    stats.OnRoundStart();
    Kill tk = Shot(kHelper, 0);
    tk.attacker_name = "Helper";
    stats.OnDeath(tk);  // a teamkill draws no blood
    Kill all = Shot(kKiller, 0);
    all.weapon = "awp";
    all.no_scope = all.thru_smoke = all.wallbang = all.blind = all.domination = all.revenge = true;
    stats.OnDeath(all);
    stats.OnDeath(Shot(kKiller, 0));
    stats.OnDeath(Shot(0, 0));
    stats.OnRoundStart();
    stats.OnDeath(Shot(kKiller, 0));

    REQUIRE(api.events.size() == 5);
    CHECK_FALSE(api.events[0].data.contains("tags"));
    CHECK(api.events[1].data == Json{{"weapon", "awp"}, {"headshot", true}, {"attacker", {{"type", "steam"}, {"value", "76561198000000002"}}},
                                     {"attacker_name", "Killer"},
                                     {"tags", {"first_blood", "no_scope", "thru_smoke", "wallbang", "blind", "domination", "revenge"}},
                                     {"match_id", "c1f0c1f0c1f0c1f0"}, {"round", 14}});
    CHECK_FALSE(api.events[2].data.contains("tags"));
    CHECK_FALSE(api.events[3].data.contains("tags"));
    CHECK(api.events[4].data["tags"] == Json{"first_blood"});
}

TEST_CASE("stats: player.stats carry what each player did since the last one, only for who did something") {
    FakeApi api;
    api.players = Teams();
    Stats stats(api);
    stats.OnRoundStart();
    stats.OnShot(kKiller, "weapon_ak47");
    stats.OnShot(kKiller, "weapon_ak47");
    stats.OnShot(kKiller, "weapon_knife_t");
    stats.OnShot(kKiller, "weapon_hegrenade");
    stats.OnHurt(kKiller, kVictim, "ak47", 27, 73);
    stats.OnHurt(kKiller, kVictim, "hegrenade", 40, 33);
    stats.OnHurt(kHelper, kVictim, "ak47", 30, 3);  // a teammate's damage is not credited
    stats.OnHurt(0, kVictim, "world", 1, 2);        // nor the world's
    stats.OnHurt(kKiller, kVictim, "ak47", 111, 0);  // the killing blow counts up to the 2 left
    stats.Count(kKiller, "mvp");
    stats.OnDeath(Shot(kHelper, 0));  // a teamkill
    Kill self = Shot(kHelper, 0);
    self.victim = kHelper;
    stats.OnDeath(self);  // a suicide
    stats.OnRoundEnd(3, 8);

    REQUIRE(api.events.size() == 5);
    CHECK(api.events[2].type == "round.end");  // the round first, then what was done in it
    CHECK(api.events[3].type == "player.stats");
    CHECK(api.events[3].steam_id == kKiller);
    CHECK(api.events[3].data == Json{{"counters", {{"shots", 2}, {"hits", 2}, {"damage", 69}, {"mvp", 1}}},
                                     {"match_id", "c1f0c1f0c1f0c1f0"}, {"round", 14}});
    CHECK(api.events[4].steam_id == kHelper);
    CHECK(api.events[4].data["counters"] == Json{{"teamkills", 1}, {"suicides", 1}});

    stats.Flush();
    stats.OnRoundEnd(2, 9);
    CHECK(api.events.size() == 6);  // one more round.end; nothing moved, no player.stats
}

TEST_CASE("stats: player.stats go when the player leaves and before the map changes, never for warmup") {
    FakeApi api;
    Stats stats(api);
    stats.OnRoundStart();
    stats.OnShot(kKiller, "weapon_deagle");
    stats.Count(kHelper, "bombs_planted");
    stats.Flush(kKiller);
    stats.Flush(kKiller);
    stats.Flush();

    REQUIRE(api.events.size() == 2);
    CHECK(api.events[0].steam_id == kKiller);
    CHECK(api.events[0].data["counters"] == Json{{"shots", 1}});
    CHECK(api.events[1].steam_id == kHelper);
    CHECK(api.events[1].data["counters"] == Json{{"bombs_planted", 1}});

    api.match["warmup"] = true;
    stats.OnShot(kKiller, "weapon_deagle");
    stats.Count(kKiller, "mvp");
    api.match["warmup"] = false;
    stats.Flush();
    CHECK(api.events.size() == 2);
}

TEST_CASE("stats: a flush at map end sends with the match seen last and reads nothing from the game") {
    FakeApi api;
    Stats stats(api);
    stats.OnRoundStart();
    stats.OnShot(kKiller, "weapon_deagle");
    api.match = Json();  // the map is unloading: reading the game's entities now would crash the server
    stats.Flush();
    REQUIRE(api.events.size() == 1);
    CHECK(api.events[0].data == Json{{"counters", {{"shots", 1}}}, {"match_id", "c1f0c1f0c1f0c1f0"}, {"round", 14}});
}
