// In-memory Host for the tests: records what the core asked the engine to do and holds HTTP
// requests until a test answers them.
#pragma once

#include "core/crypto.h"
#include "core/host.h"
#include "core/util.h"

#include <set>
#include <string>
#include <vector>

namespace flute::test {

struct FakeHost : Host {
    struct Pending {
        HttpRequest request;
        std::function<void(const HttpResponse&)> done;
    };

    int64_t now_ms = 1790000000000;
    std::vector<OnlinePlayer> players;
    std::pair<int, int> scores{8, 5};
    int rounds = 13;
    bool warmup = false;
    bool notify_supported = false;
    MenuFeatures features{"cs2-menus", false, true, false, false, true, true, 6};

    std::vector<std::string> commands, chats, kicks, logs, consoles, notifies;
    std::vector<MenuView> menus;
    std::function<void(const std::string&)> last_select;
    std::vector<Pending> http;

    void Log(LogLevel, const std::string& m) override { logs.push_back(m); }
    int64_t NowMs() override { return now_ms; }
    std::vector<OnlinePlayer> Players() override { return players; }
    std::string MapName() override { return "de_dust2"; }
    int MaxPlayers() override { return 64; }
    std::string HostName() override { return "Test server"; }
    std::pair<int, int> TeamScores() override { return scores; }
    int RoundsPlayed() override { return rounds; }
    bool Warmup() override { return warmup; }
    void ServerCommand(const std::string& line) override { commands.push_back(line); }
    void Kick(uint64_t sid, const std::string& reason) override { kicks.push_back(std::to_string(sid) + " " + reason); }
    void PrintChat(uint64_t, const std::string& m) override { chats.push_back(m); }
    void PrintChatAll(const std::string& m) override { chats.push_back(m); }
    void PrintCenterHtml(uint64_t, const std::string& html, int) override { chats.push_back(html); }
    void PrintConsole(uint64_t, const std::string& m) override { consoles.push_back(m); }
    bool Notify(uint64_t, const std::string& title, const std::string& text, const std::string&, float) override {
        if (notify_supported) notifies.push_back(title + "|" + text);
        return notify_supported;
    }
    MenuFeatures Menu() override { return features; }
    void ShowMenu(uint64_t, const MenuView& view, std::function<void(const std::string&)> on_select, std::function<void()>) override {
        menus.push_back(view);
        last_select = on_select;
    }
    void CloseMenu(uint64_t) override {}
    void Http(const HttpRequest& request, std::function<void(const HttpResponse&)> done) override {
        http.push_back({request, std::move(done)});
    }

    // Set: Answer signs as the site does, and a request that does not name this token's key or carries
    // a bearer gets the one unsigned answer, a 401.
    std::string token;

    // Answers the oldest pending request.
    HttpRequest Answer(int status, const std::string& body) {
        if (token.empty()) return Raw(status, body);
        const HttpRequest& request = http.front().request;
        std::string nonce, key, bearer;
        for (const auto& [k, v] : request.headers) {
            if (k == "X-Flute-Nonce") nonce = v;
            if (k == "X-Flute-Key") key = v;
            if (k == "Authorization") bearer = v;
        }
        if (nonce.empty() || key != KeyId(token) || !bearer.empty()) return Raw(401, "");
        return Raw(status, Dump({{"signed", body}, {"signature", SignAnswer(token, nonce, status, body)}}));
    }

    // Answers the oldest pending request with exactly `body`.
    HttpRequest Raw(int status, const std::string& body) {
        Pending p = std::move(http.front());
        http.erase(http.begin());
        HttpResponse r;
        r.status = status;
        r.body = body;
        p.done(r);
        return p.request;
    }};

inline OnlinePlayer Player(uint64_t sid, int slot, const std::string& name) {
    OnlinePlayer p;
    p.steam_id = sid;
    p.slot = slot;
    p.userid = 100 + slot;
    p.name = name;
    p.team = 2;
    p.kills = 21;
    p.deaths = 4;
    p.assists = 3;
    p.headshots = 15;
    p.score = 47;
    return p;
}

}  // namespace flute::test
