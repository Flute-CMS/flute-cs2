#include "core/connector.h"
#include "core/crypto.h"
#include "fake_host.h"
#include "temp.h"

#include <doctest.h>

using namespace flute;
using flute::test::FakeHost;

namespace {

constexpr uint64_t kSid = 76561198000000001ULL;
const std::string kToken = "flute_srv_" + std::string(48, 'a');

std::string Header(const HttpRequest& r, const std::string& name) {
    for (const auto& [k, v] : r.headers)
        if (k == name) return v;
    return "";
}

struct Rig {
    FakeHost host;
    std::string config = test::TempPath("connector_config.json");
    std::string state = test::TempPath("connector_state.json");
    Connector connector{host, config, state, "1.2.3", "Metamod:Source"};

    Rig() {
        AtomicWrite(config, Dump({{"url", "https://site.test/flute/"}, {"token", kToken}, {"allow_raw_commands", true}}), false);
        host.token = kToken;
        host.players = {test::Player(kSid, 4, "Bob")};
        connector.Start();
    }

    // One sync round: `commands` come down and run, the events the plugin had buffered go up.
    Json Sync(const Json& commands = Json::array()) {
        host.now_ms += 6000;
        connector.Tick();
        const Json sent = Json::parse(host.http.back().request.body)["events"];
        host.Answer(200, Dump(SyncBody(commands)));
        connector.Tick();
        while (!host.http.empty()) host.Answer(200, R"({"data":{"results":[]}})");
        return sent;
    }

    Json SyncBody(const Json& commands, int next_sync = 5) {
        return {{"data", {{"server_id", 3}, {"next_sync", next_sync}, {"commands", commands}, {"menu_version", "v1"}}}, {"errors", Json::array()}};
    }
};

}  // namespace

TEST_CASE("sync: signed request, capabilities object, players") {
    Rig r;
    r.connector.Tick();
    REQUIRE(r.host.http.size() == 1);
    const HttpRequest& req = r.host.http[0].request;
    CHECK(req.method == "POST");
    CHECK(req.url == "https://site.test/flute/api/v1/link/sync");
    CHECK(Header(req, "Authorization").empty());

    // The signed path keeps the sub-folder the site lives in.
    const int64_t ts = std::stoll(Header(req, "X-Flute-Timestamp"));
    CHECK(Header(req, "X-Flute-Signature") == SignRequest(kToken, ts, "POST", "/flute/api/v1/link/sync", req.body, Header(req, "X-Flute-Nonce")));

    const Json body = Json::parse(req.body);
    const Json& caps = body["platform"]["capabilities"];
    CHECK(caps["link"] == true);
    CHECK(caps["actions"].is_array());
    CHECK(caps["menu"]["descriptions"] == true);
    CHECK(caps["menu"]["max_items_per_page"] == 6);
    CHECK(body["platform"]["game"] == "cs2");
    CHECK(body["players"][0]["identity"]["value"] == std::to_string(kSid));
    // PROTOCOL.md 3: the plugin's own data under its namespace, numbers in stats, the match block.
    const Json& player = body["players"][0];
    CHECK(player["extra"]["flutecs2"] == Json{{"slot", 4}, {"userid", 104}});
    CHECK(player["stats"] == Json{{"kills", 21}, {"deaths", 4}, {"assists", 3}, {"headshots", 15}, {"score", 47}, {"team", "t"}});
    CHECK_FALSE(player.contains("groups"));
    CHECK(body["match"]["id"].get<std::string>().size() == 16);
    CHECK(body["match"]["map"] == "de_dust2");
    CHECK(body["match"]["started_at"] == "2026-09-21T14:13:20Z");
    CHECK(body["match"]["round"] == 14);
    CHECK(body["match"]["teams"] == Json::array({{{"key", "ct"}, {"name", "Counter-Terrorists"}, {"score", 8}},
                                                 {{"key", "t"}, {"name", "Terrorists"}, {"score", 5}}}));
    CHECK(body["metrics"]["hostname"] == "Test server");
    for (const auto& metric : body["metrics"]) CHECK_FALSE(metric.is_structured());
    // Bans and groups belong to extension plugins: without them the site is not offered the action.
    CHECK(std::find(caps["actions"].begin(), caps["actions"].end(), "ban.apply") == caps["actions"].end());
    CHECK_FALSE(caps.contains("groups"));

    // No second sync while one is in flight.
    r.connector.Tick();
    CHECK(r.host.http.size() == 1);
}

TEST_CASE("extensions: actions, groups, extra, metrics, sync data and events go through the bridge") {
    Rig r;
    IFluteConnectApi* api = r.connector.Extensions();
    FluteActionCall seen;
    CHECK(api->RegisterAction("FluteCS2Sanctions", "ban.apply", [&](const FluteActionCall& call) {
        seen = call;
        return FluteActionResult::Offline();
    }));
    CHECK_FALSE(api->RegisterAction("Other", "ban.apply", [](const FluteActionCall&) { return FluteActionResult::Ok(); }));
    CHECK_FALSE(api->RegisterAction("Other", "player.kick", [](const FluteActionCall&) { return FluteActionResult::Ok(); }));
    api->SetGroups("FluteCS2Privileges", [] { return std::vector<std::string>{"vip:gold", "admin:moder"}; },
                   [](uint64_t) { return std::vector<std::string>{"vip:gold"}; });
    api->SetPlayerExtra("FluteCS2Stats", "flutecs2stats", [](uint64_t) { return std::string(R"({"rank":7})"); });
    api->SetMetric("stats_revision", "3");
    std::vector<std::string> pushed;
    api->OnSyncData("FluteCS2Stats", "stats", [&](const char* json) { pushed.push_back(json); });
    api->SendEvent("player.death", kSid, "Bob", R"({"weapon":"ak47","headshot":true})");

    r.connector.Tick();
    const Json body = Json::parse(r.host.http[0].request.body);
    const Json& caps = body["platform"]["capabilities"];
    CHECK(std::find(caps["actions"].begin(), caps["actions"].end(), "ban.apply") != caps["actions"].end());
    CHECK(caps["groups"] == Json::array({"vip:gold", "admin:moder"}));
    CHECK(body["players"][0]["groups"] == Json::array({"vip:gold"}));
    CHECK(body["players"][0]["extra"]["flutecs2stats"]["rank"] == 7);
    CHECK(body["metrics"]["stats_revision"] == 3);
    REQUIRE(body["events"].size() == 1);
    CHECK(body["events"][0]["type"] == "player.death");
    CHECK(body["events"][0]["identity"]["value"] == std::to_string(kSid));
    CHECK(body["events"][0]["data"]["headshot"] == true);
    CHECK_FALSE(body["events"][0]["id"].get<std::string>().empty());
    CHECK(Json::parse(api->Match())["id"] == body["match"]["id"]);
    CHECK(Json::parse(api->Players())[0]["team"] == "t");

    // The action comes down, the extension's answer goes up as the ack; data.<key> reaches its reader once.
    Json answer = r.SyncBody(Json::array({{{"id", 9}, {"claim_token", "c9"}, {"kind", "action"}, {"action", "ban.apply"},
                                           {"args", {{"duration", 60}, {"ref", "41"}}},
                                           {"player", {{"identity", {{"type", "steam"}, {"value", std::to_string(kSid)}}}}}}}), 60);
    answer["data"]["data"] = {{"stats", {{"revision", 2}}}, {"other", 1}};
    r.host.Answer(200, Dump(answer));
    r.host.now_ms += 1000;
    r.connector.Tick();
    CHECK(seen.steam_id == kSid);
    CHECK(seen.online);
    CHECK(seen.userid == 104);
    CHECK(Json::parse(seen.args_json)["ref"] == "41");
    CHECK(pushed == std::vector<std::string>{R"({"revision":2})"});
    REQUIRE_FALSE(r.host.http.empty());
    const Json ack = Json::parse(r.host.http[0].request.body)["acks"][0];
    CHECK(ack["status"] == "deferred");
    CHECK(ack["reason"] == "player_offline");

    api->Unregister("FluteCS2Sanctions");
    CHECK(r.connector.Status()[5].find("FluteCS2Privileges") != std::string::npos);
}

TEST_CASE("sync: commands run once, acks go out, re-deliveries are answered done") {
    Rig r;
    r.connector.Tick();
    const Json commands = Json::array({
        {{"id", 5}, {"claim_token", "c5"}, {"kind", "raw"}, {"command", "say hi {name}"},
         {"player", {{"identity", {{"type", "steam"}, {"value", std::to_string(kSid)}}}}}},
        {{"id", 6}, {"claim_token", "c6"}, {"kind", "action"}, {"action", "no.such.thing"}},
    });
    r.host.Answer(200, Dump(r.SyncBody(commands)));

    r.connector.Tick();  // executes both, posts one ack batch
    CHECK(r.host.commands == std::vector<std::string>{"say hi Bob"});
    REQUIRE(r.host.http.size() == 1);
    const Json ack = Json::parse(r.host.http[0].request.body);
    REQUIRE(ack["acks"].size() == 2);
    CHECK(ack["acks"][0] == Json({{"id", 5}, {"claim_token", "c5"}, {"status", "done"}}));
    CHECK(ack["acks"][1]["reason"] == "unsupported_action");
    r.host.Answer(200, R"({"data":{"results":[]}})");

    // Same id again after the claim timeout: not executed, acked done with the new token.
    r.host.now_ms += 6000;
    r.connector.Tick();
    REQUIRE(r.host.http.size() == 1);
    CHECK(Json::parse(r.host.http[0].request.body)["acks"].empty());
    r.host.Answer(200, Dump(r.SyncBody(Json::array({{{"id", 5}, {"claim_token", "again"}, {"kind", "raw"}, {"command", "say hi"}}}))));
    r.host.now_ms += 6000;
    r.connector.Tick();
    CHECK(r.host.commands.size() == 1);
    const Json next = Json::parse(r.host.http[0].request.body);
    REQUIRE(next["acks"].size() == 1);
    CHECK(next["acks"][0]["claim_token"] == "again");
    CHECK(next["acks"][0]["status"] == "done");
}

namespace {

Json OnlineCommand(const std::string& token) {
    return Json::array({{{"id", 50}, {"claim_token", token}, {"kind", "raw"}, {"command", "sm_vip {steamid}"}, {"require_online", true},
                         {"player", {{"identity", {{"type", "steam"}, {"value", std::to_string(kSid)}}}}}}});
}

// The player "left meanwhile": the site offered #50 and the plugin must ack it deferred, keeping nothing.
void DeferWhileAway(Rig& r) {
    r.host.players.clear();
    r.connector.Tick();
    r.host.Answer(200, Dump(r.SyncBody(OnlineCommand("c1"), 60)));
    r.connector.Tick();
    REQUIRE(r.host.http.size() == 1);
    const Json ack = Json::parse(r.host.http[0].request.body)["acks"];
    REQUIRE(ack.size() == 1);
    CHECK(ack[0] == Json({{"id", 50}, {"claim_token", "c1"}, {"status", "deferred"}, {"reason", "player_offline"}}));  // no retry_in
    r.host.Answer(200, R"({"data":{"results":[{"id":50,"status":"pending"}]}})");
    CHECK(r.host.commands.empty());
    CHECK(r.connector.Status()[4].find("Queue: 0 waiting") == 0);
}

}  // namespace

TEST_CASE("offline: deferred without a local copy, the join sync re-delivers it and it runs once") {
    Rig r;
    DeferWhileAway(r);

    r.host.players = {test::Player(kSid, 4, "Bob")};
    r.connector.OnPlayerJoined(r.host.players[0]);
    r.host.now_ms += 1000;  // next_sync was 60 s: only the early sync asks this soon
    r.connector.Tick();
    REQUIRE(r.host.http.size() == 1);
    CHECK(Json::parse(r.host.http[0].request.body)["players"][0]["identity"]["value"] == std::to_string(kSid));
    r.host.Answer(200, Dump(r.SyncBody(OnlineCommand("c2"), 60)));
    r.connector.Tick();
    CHECK(r.host.commands == std::vector<std::string>{"sm_vip " + std::to_string(kSid)});
    REQUIRE(r.host.http.size() == 1);
    CHECK(Json::parse(r.host.http[0].request.body)["acks"][0] == Json({{"id", 50}, {"claim_token", "c2"}, {"status", "done"}}));
}

TEST_CASE("offline: a command cancelled on the site while the player was away never runs") {
    Rig r;
    DeferWhileAway(r);

    r.host.players = {test::Player(kSid, 4, "Bob")};
    r.connector.OnPlayerJoined(r.host.players[0]);
    r.host.now_ms += 1000;
    r.connector.Tick();
    REQUIRE(r.host.http.size() == 1);
    r.host.Answer(200, Dump(r.SyncBody(Json::array(), 60)));  // cancelled: not offered again
    for (int i = 0; i < 5; ++i) {
        r.host.now_ms += 1000;
        r.connector.Tick();
    }
    CHECK(r.host.commands.empty());
}

TEST_CASE("sync: failures back off and keep events") {
    Rig r;
    r.connector.OnMapStart("de_mirage");
    r.connector.OnMapStart("de_nuke");
    r.connector.Tick();
    const Json first = Json::parse(r.host.http[0].request.body)["events"];
    REQUIRE(first.size() == 2);
    CHECK(first[0]["id"].get<std::string>().size() <= 64);
    CHECK(first[0]["id"] != first[1]["id"]);
    r.host.Answer(503, "");
    CHECK(r.connector.Status()[3].find("http_503") != std::string::npos);

    r.connector.Tick();  // still inside the backoff window
    CHECK(r.host.http.empty());
    r.host.now_ms += 5000;
    r.connector.Tick();
    REQUIRE(r.host.http.size() == 1);
    // The same batch again, ids untouched: the site drops what it already took.
    CHECK(Json::parse(r.host.http[0].request.body)["events"] == first);
}

TEST_CASE("link: a claimed code is not a linked account") {
    Rig r;
    r.connector.LinkCommand(r.host.players[0], "K7Q2M9XP");
    REQUIRE(r.host.http.size() == 1);
    r.host.Answer(200, R"({"data":{"user_id":5,"name":"Site name","linked":false,"pending":true,"message":"Confirm the link on the website."}})");
    REQUIRE(r.host.chats.size() == 1);
    CHECK(r.host.chats[0].find("Confirm the link on the website.") != std::string::npos);
    CHECK(r.host.chats[0].find("Site name") == std::string::npos);

    r.host.now_ms += 4000;
    r.connector.LinkCommand(r.host.players[0], "K7Q2M9XP");
    r.host.Answer(200, R"({"data":{"user_id":5,"name":"Site name","linked":true,"pending":false}})");
    REQUIRE(r.host.chats.size() == 2);
    CHECK(r.host.chats[1].find("Account linked") != std::string::npos);
    CHECK(r.host.chats[1].find("Site name") != std::string::npos);
}

namespace {

// What the site sends for a request that carried `nonce`.
std::string Signed(const std::string& nonce, int status, const Json& body, const std::string& token = kToken) {
    const std::string inner = Dump(body);
    return Dump({{"signed", inner}, {"signature", SignAnswer(token, nonce, status, inner)}});
}

Json OneCommand() {
    return Json::array({{{"id", 9}, {"claim_token", "c9"}, {"kind", "raw"}, {"command", "say signed"}}});
}

struct SignedRig : Rig {
    SignedRig() {
        AtomicWrite(config, Dump({{"url", "https://site.test"}, {"token", kToken}, {"allow_raw_commands", true}}), false);
        connector.Stop();
        connector.Start();
        connector.OnMapStart("de_mirage");
        connector.Tick();
    }

    std::string Nonce() const { return Header(host.http.at(0).request, "X-Flute-Nonce"); }

    // The answer was refused: nothing ran, the event is still queued, the next sync waits.
    void CheckRefused(const std::string& status_line) {
        connector.Tick();
        CHECK(host.commands.empty());
        CHECK(host.http.empty());
        CHECK(connector.Status()[3].find(status_line) != std::string::npos);
        CHECK(connector.Status()[4].find("1 events buffered") != std::string::npos);
    }
};

}  // namespace

TEST_CASE("the token never leaves the server: key id, nonce and a signature over both") {
    SignedRig r;
    const HttpRequest& req = r.host.http.at(0).request;
    CHECK(Header(req, "Authorization").empty());
    for (const auto& [name, value] : req.headers) CHECK(value.find(kToken) == std::string::npos);
    CHECK(Header(req, "X-Flute-Key") == KeyId(kToken));
    const std::string nonce = r.Nonce();
    CHECK(Header(req, "X-Flute-Signature") ==
          SignRequest(kToken, std::stoll(Header(req, "X-Flute-Timestamp")), "POST", "/api/v1/link/sync", req.body, nonce));
}

TEST_CASE("signed answers: a fresh nonce per request, a valid signature is opened and run") {
    SignedRig r;
    const std::string nonce = r.Nonce();
    CHECK(nonce.size() == 32);
    r.host.Raw(200, Signed(nonce, 200, r.SyncBody(OneCommand())));
    r.connector.Tick();
    CHECK(r.host.commands == std::vector<std::string>{"say signed"});
    REQUIRE(r.host.http.size() == 1);
    CHECK(r.Nonce() != nonce);
}

TEST_CASE("signed answers: anything without a valid signature is a network failure") {
    SignedRig r;
    const Json body = r.SyncBody(OneCommand());

    SUBCASE("no signature at all") {
        r.host.Raw(200, Dump(body));
        r.CheckRefused("not signed by the site");
    }
    SUBCASE("wrong signature") {
        r.host.Raw(200, Signed(r.Nonce(), 200, body, "flute_srv_" + std::string(48, 'b')));
        r.CheckRefused("not signed by the site");
    }
    SUBCASE("an answer signed for another nonce") {
        r.host.Raw(200, Signed("0123456789abcdef0123456789abcdef", 200, body));
        r.CheckRefused("not signed by the site");
    }
    SUBCASE("an answer signed for another status") {
        r.host.Raw(200, Signed(r.Nonce(), 201, body));
        r.CheckRefused("not signed by the site");
    }
    SUBCASE("a plain 401 says the site does not know the key, and nothing falls back to a bearer") {
        r.host.Raw(401, R"({"errors":[{"code":"unauthorized","message":"x"}]})");
        r.CheckRefused("does not know this server's key");
        r.host.now_ms += 600000;
        r.connector.Tick();
        REQUIRE(r.host.http.size() == 1);
        CHECK(Header(r.host.http[0].request, "Authorization").empty());
    }
    // Anybody can get the site to sign a 401 or 429 for the plugin's nonce: neither may cost the queue.
    SUBCASE("a signed 401 keeps the queue") {
        r.host.Raw(401, Signed(r.Nonce(), 401, {{"errors", Json::array({{{"code", "unauthorized"}, {"message", "x"}}})}}));
        r.CheckRefused("does not know this server's key");
    }
    SUBCASE("a signed 429 keeps the queue") {
        r.host.Raw(429, Signed(r.Nonce(), 429, {{"errors", Json::array({{{"code", "too_many_requests"}, {"message", "x"}}})}}));
        r.CheckRefused("too_many_requests");
    }
    SUBCASE("a signed error is still an error from the site") {
        r.host.Raw(403, Signed(r.Nonce(), 403, {{"errors", Json::array({{{"code", "invalid_signature"}, {"message", "x"}}})}}));
        r.CheckRefused("signature rejected");
    }
}

namespace {

}  // namespace

TEST_CASE("setup validates input and reports the first sync") {
    Rig r;
    std::string reported;
    CHECK(r.connector.Setup("ftp://x", kToken, nullptr).find("https://") != std::string::npos);
    CHECK(r.connector.Setup("http://x.test", kToken, nullptr).find("allow_insecure_http") != std::string::npos);
    CHECK(r.connector.Setup("https://x.test", "abc", nullptr).find("flute_srv_") != std::string::npos);
    CHECK(r.connector.Setup("https:", kToken, nullptr).find("//") != std::string::npos);
    CHECK(r.connector.Setup("new.test/", kToken, [&](const std::string& m) { reported = m; }).find("Saved") == 0);
    r.connector.Tick();
    REQUIRE(r.host.http.size() == 1);
    CHECK(r.host.http[0].request.url == "https://new.test/api/v1/link/sync");
    r.host.Answer(200, Dump(r.SyncBody(Json::array())));
    CHECK(reported == "Connected to https://new.test (server #3)");
}

TEST_CASE("menu asks the site in Ukrainian when the language is ua") {
    Rig r;
    AtomicWrite(r.config, Dump({{"url", "https://site.test/flute/"}, {"token", kToken}, {"language", "ua"}}), false);
    r.connector.Stop();
    r.connector.Start();
    r.connector.MenuCommand(kSid);
    REQUIRE(r.host.http.size() == 1);
    CHECK(r.host.http[0].request.url == "https://site.test/flute/api/v1/link/menu?identity=steam%3A76561198000000001&locale=uk&name=Bob");
}

TEST_CASE("menu: fetch, navigate, confirm with a fresh request_id per post") {
    Rig r;
    r.connector.MenuCommand(kSid);
    REQUIRE(r.host.http.size() == 1);
    CHECK(r.host.http[0].request.url == "https://site.test/flute/api/v1/link/menu?identity=steam%3A76561198000000001&locale=en&name=Bob");
    r.host.Answer(200, Dump(Json{{"data", {{"version", "v1"}, {"root", {{"id", "root"}, {"type", "page"}, {"label", "Menu"}, {"items", Json::array({
        {{"id", "shop"}, {"type", "page"}, {"label", "Shop"}, {"items", Json::array({
            {{"id", "shop.vip"}, {"type", "button"}, {"label", "VIP"}, {"price_label", "5 FC"}, {"price", {{"amount", 5}}}},
        })}},
    })}}}}}}));
    REQUIRE(r.host.menus.size() == 1);
    CHECK(r.host.menus[0].title == "Menu");

    r.host.last_select("shop");
    REQUIRE(r.host.menus.size() == 2);
    CHECK(r.host.menus[1].options[0].label == "VIP - 5 FC");
    CHECK(r.host.menus[1].can_go_back);

    r.host.last_select("shop.vip");
    REQUIRE(r.host.http.size() == 1);
    const Json first = Json::parse(r.host.http[0].request.body);
    CHECK(first["item_id"] == "shop.vip");
    const std::string id1 = first["payload"]["request_id"];
    CHECK(id1.size() == 32);
    r.host.Answer(200, R"({"data":{"result":"confirm","confirm":{"text":"Buy VIP?"}}})");
    CHECK(r.host.menus.back().title == "Buy VIP?");

    r.host.last_select("yes");
    const Json second = Json::parse(r.host.http[0].request.body);
    CHECK(second["payload"]["confirmed"] == true);
    CHECK(second["payload"]["request_id"] != id1);
    r.host.Answer(200, R"({"data":{"result":"ok","message":"Purchased!","refresh":false}})");
    CHECK(r.host.chats.back().find("Purchased!") != std::string::npos);
}

TEST_CASE("menu: switched off by the admin, via sync or via the menu answer") {
    Rig r;
    r.connector.Tick();
    Json body = r.SyncBody(Json::array());
    body["data"]["menu_enabled"] = false;
    r.host.Answer(200, Dump(body));
    r.connector.MenuCommand(kSid);
    CHECK(r.host.http.empty());  // no request at all
    CHECK(r.host.chats.back().find("turned off") != std::string::npos);
    CHECK(r.connector.SettingsOptions(kSid).empty());

    r.host.now_ms += 6000;
    r.connector.Tick();
    r.host.Answer(200, Dump(r.SyncBody(Json::array())));  // menu_enabled absent = on
    r.connector.MenuCommand(kSid);
    REQUIRE(r.host.http.size() == 1);
    r.host.Answer(200, R"({"data":{"enabled":false,"version":"v1","root":null}})");
    CHECK(r.host.menus.empty());
    CHECK(r.host.chats.back().find("turned off") != std::string::npos);
}
