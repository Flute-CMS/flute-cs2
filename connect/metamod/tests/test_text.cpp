#include "core/config.h"
#include "core/http.h"
#include "core/text.h"

#include <doctest.h>

using namespace flute;

namespace {
constexpr uint64_t kSid = 76561198000000001ULL;
}

TEST_CASE("steam id forms") {
    CHECK(AccountId(kSid) == 39734273u);
    CHECK(Steam2(kSid) == "STEAM_1:1:19867136");
    CHECK(Steam3(kSid) == "[U:1:39734273]");
}

TEST_CASE("placeholders: online values, offline leaves live ones unresolved") {
    OnlinePlayer p;
    p.steam_id = kSid;
    p.slot = 7;
    p.name = "Bob";
    const Values online = PlayerValues(kSid, &p);
    CHECK(ApplyPlaceholders("mm_ban {slot} {seconds} {steamid}{online}", online) == "mm_ban 7 {seconds} 76561198000000001");
    CHECK(ApplyPlaceholders("vip_give {accountid}", online) == "vip_give 39734273");

    const Values offline = PlayerValues(kSid, nullptr);
    const std::string line = ApplyPlaceholders("kick #{userid}{online}", offline);
    const auto missing = Unresolved(line);
    CHECK(missing.size() == 2);
    CHECK(NeedsOnline(missing));
    CHECK_FALSE(NeedsOnline(Unresolved("say {typo}")));
}

TEST_CASE("substituted values cannot break out of the console line") {
    const Values v = {{"name", "x\"; quit; \""}};
    const std::string line = ApplyPlaceholders("say \"{name}\"", v);
    CHECK(line == "say \"x quit\"");
    CHECK_FALSE(FindBlocked(line, {"quit"}));

    CHECK(SanitizeArg("a'b\\c\nd") == "abcd");
    CHECK(SanitizeArg("http://x//y") == "http:/x/y");  // `//` would start a console comment
    CHECK(SanitizeArg("a\xC2\x85" "b") == "ab");       // C1 control (NEL) in UTF-8
    CHECK(SanitizeArg("  Иван  ") == "Иван");
}

TEST_CASE("command guard checks every statement") {
    const std::vector<std::string> rules = {"quit", "meta unload", "sv_cheats"};
    CHECK(FindBlocked("quit", rules) == std::optional<std::string>("quit"));
    CHECK(FindBlocked("say hi; QUIT", rules) == std::optional<std::string>("quit"));
    CHECK(FindBlocked("say hi\nmeta   unload 3", rules) == std::optional<std::string>("meta unload"));
    CHECK(FindBlocked("sv_cheats\t1", rules) == std::optional<std::string>("sv_cheats"));
    CHECK(FindBlocked("\"quit\"", rules) == std::optional<std::string>("quit"));
    CHECK_FALSE(FindBlocked("quitter 1", rules));
    CHECK_FALSE(FindBlocked("say quit", rules));
    CHECK_FALSE(FindBlocked("", rules));
}

// The cases the C# guard and placeholders run too (CommandGuardTests); the tests run from connect/metamod.
TEST_CASE("shared command vectors") {
    std::string text;
    REQUIRE(ReadFile("../tests/command-vectors.json", &text));
    const auto vectors = ParseJson(text);
    REQUIRE(vectors);
    const auto blacklist = Config().command_blacklist;
    for (const auto& c : (*vectors)["guard"]) {
        const std::string line = c["line"].get<std::string>();
        INFO(Dump(c["line"]));
        CHECK(FindBlocked(line, blacklist).has_value() == c["blocked"].get<bool>());
    }
    for (const auto& c : (*vectors)["placeholders"]) {
        const std::string tpl = c["template"].get<std::string>();
        Values values;
        for (auto it = c["values"].begin(); it != c["values"].end(); ++it) values[it.key()] = it->get<std::string>();
        INFO(tpl);
        const std::string got = Unresolved(tpl, values).empty() ? ApplyPlaceholders(tpl, values) : "<unresolved>";
        CHECK(got == (c["result"].is_null() ? "<unresolved>" : c["result"].get<std::string>()));
    }
    CHECK(FindBlocked("say hi; exec evil.cfg", {}) == std::optional<std::string>("exec"));
}

TEST_CASE("site text loses control characters and is cut to length") {
    CHECK(SiteText("wall\r\nhack\v \"aim\"", 128) == "wall hack \"aim\"");
    CHECK(SiteText(std::string(300, 'a'), 128) == std::string(128, 'a'));
    CHECK(SiteText("ab\xF0\x9F\x98\x80", 3) == "ab");      // an emoji is two UTF-16 units, as on the C# side
    CHECK(SiteText("\xD0\x98\xD0\xB2", 1) == "\xD0\x98");  // never half of a UTF-8 sequence
    CHECK(SanitizeArg("{steamid}") == "steamid");
}

TEST_CASE("chat colours") {
    CHECK(ChatRender("{green}[Flute]{default} hi") == " \x04[Flute]\x01 hi");
    CHECK(ChatRender("a {unknown} b") == "a {unknown} b");
    CHECK(ChatStrip("{RED}x{nope}\x02y") == "x{nope}y");
}

TEST_CASE("phrases") {
    CHECK(Phrase("ru", "banned", {"cheat"}) == "Вы забанены на этом сервере: cheat");
    CHECK(Phrase("en", "balance", {"5 RUB"}) == "Balance: {green}5 RUB{default}");
    CHECK(Phrase("en", "no_such_key") == "no_such_key");
    CHECK(Phrase("uk", "banned", {"cheat"}) == "Вас забанено на цьому сервері: cheat");
    CHECK(Phrase("ua", "balance", {"5 UAH"}) == "Баланс: {green}5 UAH{default}");
    CHECK(Phrase("UK-ua", "confirm_yes") == "Так");
    CHECK(Phrase("de", "confirm_yes") == "Yes");
}

TEST_CASE("site locale") {
    CHECK(SiteLocale("uk") == "uk");
    CHECK(SiteLocale("ua") == "uk");
    CHECK(SiteLocale("uk-UA") == "uk");
    CHECK(SiteLocale("ru") == "ru");
    CHECK(SiteLocale("de") == "de");
}

TEST_CASE("time parsing") {
    CHECK(ParseTime("2026-09-24T12:00:00+00:00") == std::optional<int64_t>(1790251200));
    CHECK(ParseTime("2026-09-24T12:00:00Z") == std::optional<int64_t>(1790251200));
    CHECK(ParseTime("2026-09-24T15:00:00.123+03:00") == std::optional<int64_t>(1790251200));
    CHECK(ParseTime("2026-09-24 12:00:00") == std::optional<int64_t>(1790251200));
    CHECK(ParseTime("1790251200") == std::optional<int64_t>(1790251200));
    CHECK_FALSE(ParseTime("tomorrow"));
    CHECK_FALSE(ParseTime("2026-13-01T00:00:00Z"));
}

TEST_CASE("backoff stays within bounds and honours Retry-After") {
    Backoff b(2, 120, 42);
    for (int i = 1; i <= 30; ++i) {
        const double window = std::min(2.0 * (1 << std::min(i - 1, 16)), 120.0);
        const double d = b.Next();
        CHECK(d >= window / 2);
        CHECK(d <= window);
    }
    CHECK(b.Failures() == 30);
    b.Reset();
    CHECK(b.Next(30) == doctest::Approx(30));   // Retry-After is a floor
    CHECK(b.Next(999) == doctest::Approx(120)); // ...capped at max
}

TEST_CASE("envelope errors") {
    Json data;
    ApiError e;
    HttpResponse r{429, R"({"data":null,"errors":[{"code":"too_many_requests","message":"slow down"}]})", 7, ""};
    CHECK_FALSE(ParseEnvelope(r, &data, &e));
    CHECK(e.code == "too_many_requests");
    CHECK(e.retry_after == std::optional<int>(7));
    CHECK(e.Transient());

    r = {401, R"({"errors":[{"code":"unauthorized","message":"x"}]})", std::nullopt, ""};
    CHECK_FALSE(ParseEnvelope(r, &data, &e));
    CHECK_FALSE(e.Transient());

    r = {200, "<html>", std::nullopt, ""};
    CHECK_FALSE(ParseEnvelope(r, &data, &e));
    CHECK(e.code == "bad_response");

    r = {200, R"({"data":{"x":1},"meta":{},"errors":[]})", std::nullopt, ""};
    CHECK(ParseEnvelope(r, &data, &e));
    CHECK(Int(data, "x") == std::optional<int64_t>(1));
}
