#include "core/config.h"
#include "core/state.h"
#include "temp.h"

#include <doctest.h>

using namespace flute;

namespace {

Command Cmd(int64_t id, const std::string& token = "t", int delay = 0, std::optional<int64_t> expires = std::nullopt) {
    Command c;
    c.id = id;
    c.claim_token = token;
    c.kind = "action";
    c.action = "notify.player";
    c.args = {{"text", "hi"}};
    c.player = {{"identity", {{"type", "steam"}, {"value", "76561198000000001"}}}, {"name", "Bob"}};
    c.delay = delay;
    c.expires_at = expires;
    return c;
}

}  // namespace

TEST_CASE("command wire parsing") {
    const auto c = Command::FromJson(Json::parse(R"({"id": 19, "claim_token": "4c", "kind": "action", "action": "notify.player",
        "args": {"title": "VIP"}, "player": {"identity": {"type": "steam", "value": "76561198000000001"}, "name": "Player"},
        "require_online": true, "delay": 0, "expires_at": "2026-09-24T12:00:00+00:00", "attempt": 1})"));
    REQUIRE(c);
    CHECK(c->SteamId() == std::optional<uint64_t>(76561198000000001ULL));
    CHECK(c->PlayerName() == "Player");
    CHECK(c->expires_at == std::optional<int64_t>(1790251200));
    CHECK(c->require_online);

    const auto garbled = Command::FromJson(Json::parse(R"({"id": 1, "expires_at": "someday"})"));
    CHECK(garbled->expires_at == std::optional<int64_t>(0));  // unreadable deadline = already past
    CHECK_FALSE(Command::FromJson(Json::parse(R"({"kind": "raw"})")));
}

TEST_CASE("state survives a restart") {
    const std::string path = test::TempPath("state_roundtrip.json");
    {
        LocalState s(path);
        s.Receive(Cmd(1), 1000);
        s.Receive(Cmd(2, "t", 60), 1000);
        auto due = s.TakeDue(1000);
        REQUIRE(due.size() == 1);
        s.Complete(due[0], ack::kDone, "", std::nullopt, 1000);
    }
    LocalState s(path);
    CHECK(s.PendingCount() == 1);
    CHECK(s.AckCount() == 1);
    CHECK(s.WasExecuted(1));
    CHECK(s.TakeDue(1059).empty());
    CHECK(s.TakeDue(1060).size() == 1);
}

TEST_CASE("a corrupt state file is moved aside, not fatal") {
    const std::string path = test::TempPath("state_corrupt.json");
    AtomicWrite(path, "{ not json", false);
    LocalState s(path);
    CHECK(s.PendingCount() == 0);
    CHECK(PathExists(path + ".corrupt"));
}

TEST_CASE("dedupe: done and terminal failures are answered done, plain failures run again") {
    LocalState s("");
    const Command done = Cmd(10), terminal = Cmd(11), retry = Cmd(12), deferred = Cmd(13);
    for (const auto& c : {done, terminal, retry, deferred}) s.Receive(c, 100);
    REQUIRE(s.TakeDue(100).size() == 4);
    s.Complete(done, ack::kDone, "", std::nullopt, 100);
    s.Complete(terminal, ack::kFailed, ack::kUnsupported, std::nullopt, 100);
    s.Complete(retry, ack::kFailed, "Unknown command", std::nullopt, 100);
    s.Complete(deferred, ack::kDeferred, ack::kPlayerOffline, 60, 100);
    s.RemoveAcks(s.PeekAcks(100));

    CHECK(s.Receive(Cmd(10, "new"), 200) == LocalState::Receipt::Duplicate);
    CHECK(s.Receive(Cmd(11, "new"), 200) == LocalState::Receipt::Duplicate);
    CHECK(s.Receive(Cmd(12), 200) == LocalState::Receipt::Queued);
    CHECK(s.Receive(Cmd(13), 200) == LocalState::Receipt::Queued);

    const auto acks = s.PeekAcks(100);
    REQUIRE(acks.size() == 2);
    CHECK(acks[0].id == 10);
    CHECK(acks[0].status == "done");
    CHECK(acks[0].claim_token == "new");  // echo the NEW claim token (4.1)

    // After 24 h the id is forgotten.
    s.PruneDone(100 + LocalState::kDedupeWindow + 1);
    CHECK_FALSE(s.WasExecuted(10));
}

TEST_CASE("re-delivery of a queued command takes the new claim token") {
    LocalState s("");
    CHECK(s.Receive(Cmd(5, "old", 30), 100) == LocalState::Receipt::Queued);
    CHECK(s.Receive(Cmd(5, "fresh", 30), 110) == LocalState::Receipt::AlreadyQueued);
    auto due = s.TakeDue(130);
    REQUIRE(due.size() == 1);
    CHECK(due[0].claim_token == "fresh");
}

TEST_CASE("expired commands are acked failed/expired and never returned") {
    LocalState s("");
    s.Receive(Cmd(7, "t", 0, 150), 100);
    CHECK(s.TakeDue(150).empty());
    const auto acks = s.PeekAcks(10);
    REQUIRE(acks.size() == 1);
    CHECK(acks[0].status == "failed");
    CHECK(acks[0].reason == "expired");
    CHECK(s.WasExecuted(7));
}

TEST_CASE("acks added while a request is in flight survive its success") {
    LocalState s("");
    s.Complete(Cmd(1), ack::kDone, "", std::nullopt, 1);
    const auto sent = s.PeekAcks(100);
    s.Complete(Cmd(2), ack::kDone, "", std::nullopt, 1);
    s.RemoveAcks(sent);
    const auto left = s.PeekAcks(100);
    REQUIRE(left.size() == 1);
    CHECK(left[0].id == 2);
}

TEST_CASE("config: defaults are written, comments and trailing commas are fine") {
    const std::string path = test::TempPath("config_ok.json");
    std::string error;
    Config c = LoadConfig(path, &error);
    CHECK(error.empty());
    CHECK(PathExists(path));
    CHECK(c.sync_interval_seconds == 10);
    CHECK_FALSE(c.IsConfigured());

    AtomicWrite(path, R"({
        // site
        "url": "https://flute.example/",
        "token": "flute_srv_abc", /* secret */
        "sync_interval_seconds": "15",
        "command_blacklist": ["quit",],
        "unknown_key": 1,
    })", false);
    c = LoadConfig(path, &error);
    CHECK(error.empty());
    CHECK(c.IsConfigured());
    CHECK(c.sync_interval_seconds == 15);
    CHECK(c.command_blacklist == std::vector<std::string>{"quit"});
}

TEST_CASE("config: a broken file yields defaults and an error, and is not overwritten") {
    const std::string path = test::TempPath("config_broken.json");
    const std::string broken = "{\n  \"url\": \"https://x\"\n  \"token\": 1\n}";
    AtomicWrite(path, broken, false);
    std::string error;
    const Config c = LoadConfig(path, &error);
    CHECK_FALSE(c.IsConfigured());
    CHECK(error.find("line 3") != std::string::npos);
    std::string after;
    ReadFile(path, &after);
    CHECK(after == broken);
}
