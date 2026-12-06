#include "core/connector.h"

#include "core/crypto.h"
#include "core/text.h"

#include <algorithm>
#include <cctype>
#include <cstdio>

namespace flute {
namespace {

constexpr const char* kApi = "/api/v1/link";
constexpr int64_t kCooldownMs = 3000;
constexpr int64_t kSetupTimeoutMs = 15000;

std::string UrlEncode(const std::string& s) {
    static const char* hex = "0123456789ABCDEF";
    std::string out;
    for (unsigned char c : s) {
        if (std::isalnum(c) || c == '-' || c == '_' || c == '.' || c == '~') {
            out += char(c);
        } else {
            out += '%';
            out += hex[c >> 4];
            out += hex[c & 15];
        }
    }
    return out;
}

// "https://x.com/flute/" -> "/flute": the signed path is the request target exactly as sent,
// sub-folder prefix included (PROTOCOL.md 1.2).
std::string BasePath(const std::string& url) {
    const size_t scheme = url.find("://");
    const size_t slash = url.find('/', scheme == std::string::npos ? 0 : scheme + 3);
    return slash == std::string::npos ? "" : url.substr(slash);
}

std::string StripSlash(std::string s) {
    while (!s.empty() && s.back() == '/') s.pop_back();
    return s;
}

Json Identity(uint64_t steam_id) { return {{"type", "steam"}, {"value", std::to_string(steam_id)}}; }

std::string Money(double amount) {
    char buf[64];
    std::snprintf(buf, sizeof(buf), "%.2f", amount);
    std::string s = buf;
    while (!s.empty() && s.back() == '0') s.pop_back();
    if (!s.empty() && s.back() == '.') s.pop_back();
    return s;
}

}  // namespace

Connector::Connector(Host& host, std::string config_path, std::string state_path, std::string version, std::string software)
    : host_(host),
      config_path_(std::move(config_path)),
      state_path_(std::move(state_path)),
      version_(std::move(version)),
      software_(std::move(software)),
      started_ms_(host.NowMs()),
      extensions_(host, {
          [this](const std::string& type, std::optional<uint64_t> sid, const std::string& name, Json data) {
              PushEvent(type, sid, name, std::move(data));
          },
          [this](uint64_t sid, std::function<void(bool, const Json&, const std::string&)> done) {
              if (!configured_) return done(false, Json(), "not_configured");
              Send("GET", "/players/steam:" + std::to_string(sid), nullptr,
                   [done](bool ok, const Json& data, const ApiError& error) { done(ok, data, error.code); });
          },
          [this] {
              Json match = Match(host_.NowMs());
              match["warmup"] = host_.Warmup();
              return match;
          },
          [this](uint64_t sid, const std::string& text) { Say(sid, text); },
          [this] { RequestEarlySync(); },
      }),
      whitelist_(host,
                 [this](uint64_t sid, std::function<void(bool, const Json&, const std::string&)> done) {
                     if (!configured_) return done(false, Json(), "not_configured");
                     // Straight to the site, past the extensions' minute-long card cache: the gate keeps its own.
                     Send("GET", "/players/steam:" + std::to_string(sid), nullptr,
                          [done](bool ok, const Json& data, const ApiError& error) { done(ok, data, error.code); });
                 },
                 [this] { return config_.language; }, DirName(state_path_) + "/whitelist.json"),
      rng_(std::random_device{}() ^ static_cast<uint64_t>(host.NowMs())),
      run_id_(RandomId().substr(0, 12)) {}

// ------------------------------------------------------------------ lifecycle

void Connector::Start() {
    std::string error;
    config_ = LoadConfig(config_path_, &error);
    if (!error.empty()) host_.Log(LogLevel::Error, "config.json is invalid, running on defaults until it is fixed: " + error);

    state_ = std::make_unique<LocalState>(state_path_);
    executor_ = std::make_unique<CommandExecutor>(host_, config_, extensions_,
                                                  [this](std::optional<uint64_t> sid) { InvalidateMenu(sid); },
                                                  [this] { whitelist_.Enforce(); });
    backoff_ = Backoff(2, std::max(10, config_.max_backoff_seconds));

    if (!config_.IsConfigured()) {
        const std::string problem = config_.url.empty() ? "" : CheckUrl(config_.url, config_.allow_insecure_http);
        host_.Log(LogLevel::Warn, !problem.empty() ? "Not connecting to " + config_.url + ": " + problem
                                                   : "Not connected to a site yet. Run in the server console: mm_flute_setup <site url> <server token> (config: " + config_path_ + ")");
        return;
    }
    configured_ = true;
    next_sync_ms_ = 0;
    host_.Log(LogLevel::Info, "Connecting to " + config_.url);
}

void Connector::Stop() {
    ++generation_;
    configured_ = false;
    sync_in_flight_ = false;
    ack_in_flight_ = false;
}

void Connector::Tick() {
    whitelist_.Tick();
    if (!configured_) return;
    const int64_t now = host_.NowMs();
    ProcessDue(now);
    if (!sync_in_flight_ && now >= next_sync_ms_) StartSync(now);
    if (setup_report_ && now >= setup_deadline_ms_) {
        last_error_ = last_error_.empty() ? "no answer" : last_error_;
        FinishSetup(false);
    }
}

std::string Connector::Setup(const std::string& raw_url, const std::string& raw_token, std::function<void(const std::string&)> report) {
    std::string url = StripSlash(Trim(raw_url));
    const std::string token = Trim(raw_token);
    if (const std::string bare = Lower(url); bare == "https" || bare == "https:" || bare == "http" || bare == "http:")
        return "The console drops everything after //: type the site without https:// or in quotes";
    if (url.find("://") == std::string::npos) url = "https://" + url;
    std::string error;
    Config config = LoadConfig(config_path_, &error);
    if (!error.empty()) return "config.json is broken, fix it first: " + error;
    if (const std::string problem = CheckUrl(url, config.allow_insecure_http); !problem.empty()) return problem;
    if (token.rfind("flute_srv_", 0) != 0) return "The token must start with flute_srv_ - copy it from Admin -> Servers -> server -> GameLink";
    config.url = url;
    config.token = token;
    if (!SaveConfig(config_path_, config)) return "Could not write " + config_path_;

    Stop();
    Start();
    last_sync_ok_ms_.reset();
    last_error_.clear();
    setup_report_ = std::move(report);
    setup_deadline_ms_ = host_.NowMs() + kSetupTimeoutMs;
    return "Saved. Connecting to " + url + "...";
}

void Connector::FinishSetup(bool ok) {
    if (!setup_report_) return;
    auto report = std::move(setup_report_);
    setup_report_ = nullptr;
    report(ok ? "Connected to " + config_.url + " (server #" + (server_id_ ? std::to_string(*server_id_) : "?") + ")"
              : "Connection failed: " + last_error_);
}

std::vector<std::string> Connector::Status() const {
    std::vector<std::string> lines;
    lines.push_back(std::string(kPluginName) + " " + version_ + " on " + software_);
    lines.push_back(config_.IsConfigured()
        ? "Site: " + config_.url + " (token " + config_.token.substr(0, 16) + "...)"
        : "Site: not configured - mm_flute_setup <url> <token>");
    const std::string ago = last_sync_ok_ms_ ? std::to_string((host_.NowMs() - *last_sync_ok_ms_) / 1000) + " s ago" : "never";
    lines.push_back("Last sync: " + ago + ", server #" + (server_id_ ? std::to_string(*server_id_) : "?"));
    lines.push_back("Last error: " + (last_error_.empty() ? std::string("none") : last_error_));
    if (state_)
        lines.push_back("Queue: " + std::to_string(state_->PendingCount()) + " waiting, " + std::to_string(state_->AckCount()) +
                        " acks unsent, " + std::to_string(events_.Count()) + " events buffered (" + std::to_string(events_.Dropped()) + " dropped)");
    std::string names;
    for (const auto& n : extensions_.Owners()) names += (names.empty() ? "" : ", ") + n;
    lines.push_back("Extensions: " + (names.empty() ? std::string("none") : names));
    const std::string renderer = host_.Menu().name;
    lines.push_back("Menu renderer: " + (renderer.empty() ? std::string("none") : renderer));
    lines.push_back(std::string("Whitelist: ") + (whitelist_.Active() ? "on" : "off") + ", revision " + std::to_string(whitelist_.Revision()));
    return lines;
}

// ------------------------------------------------------------------ transport

void Connector::Send(const std::string& method, const std::string& path, const Json* body, Done done) {
    const std::string base = StripSlash(config_.url);
    HttpRequest request;
    request.method = method;
    request.url = base + kApi + path;
    request.body = body != nullptr ? Dump(*body) : "";
    request.timeout_seconds = std::max(2, config_.http_timeout_seconds);
    request.headers = {
        {"Accept", "application/json"},
        {"User-Agent", std::string(kPluginName) + "/" + version_ + " (" + software_ + ")"},
    };

    // The token never travels: the key id names the server, the signature proves it holds the token.
    // The nonce is fresh per request: an answer recorded earlier cannot be replayed for this one.
    const std::string nonce = RandomId();
    const int64_t ts = signer_.Next(host_.NowMs());
    request.headers.emplace_back("X-Flute-Key", KeyId(config_.token));
    request.headers.emplace_back("X-Flute-Nonce", nonce);
    request.headers.emplace_back("X-Flute-Timestamp", std::to_string(ts));
    request.headers.emplace_back("X-Flute-Signature", SignRequest(config_.token, ts, method, BasePath(base) + kApi + path, request.body, nonce));

    std::weak_ptr<bool> alive = alive_;
    const uint64_t generation = generation_;
    host_.Http(request, [this, alive, generation, nonce, done = std::move(done)](const HttpResponse& answer) {
        if (alive.expired() || generation != generation_) return;
        HttpResponse response = answer;
        Json data;
        ApiError error;
        if (response.status != 0 && !OpenSignedAnswer(&response, config_.token, nonce)) {
            // Whoever wrote this answer could not prove they are the site: it is a network failure
            // and nothing in it is read. A bare 401 is how the site answers a token it does not
            // know (it has no key to sign with), so that much is worth telling the admin.
            error.status = response.status == 401 ? 401 : 0;
            error.retry_after = std::nullopt;
            error.code = response.status == 401 ? "unauthorized" : "unsigned_answer";
            error.message = "the answer is not signed by the site";
            return done(false, data, error);
        }
        const bool ok = ParseEnvelope(response, &data, &error);
        done(ok, data, error);
    });
}

void Connector::StartSync(int64_t now_ms) {
    Json request = BuildSyncRequest(now_ms);
    const std::vector<Ack> acks = state_->PeekAcks(100);
    std::vector<Json> events = events_.Take();
    Json ack_list = Json::array();
    for (const auto& a : acks) ack_list.push_back(a.ToJson());
    request["acks"] = ack_list;
    request["events"] = events;

    // Set before sending: a host may answer synchronously (Steam API not up yet).
    sync_in_flight_ = true;
    Send("POST", "/sync", &request, [this, acks, events](bool ok, const Json& data, const ApiError& error) {
        OnSynced(ok, data, error, acks, events);
    });
}

void Connector::OnSynced(bool ok, const Json& data, const ApiError& error, const std::vector<Ack>& acks, const std::vector<Json>& events) {
    sync_in_flight_ = false;
    const int64_t now = host_.NowMs();
    if (!ok) {
        events_.Return(events);
        const double delay = backoff_.Next(error.retry_after);
        next_sync_ms_ = now + static_cast<int64_t>(delay * 1000);
        last_error_ = error.code == "unauthorized" ? "the site does not know this server's key - reset the token in the admin panel and run mm_flute_setup again"
                    : error.code == "invalid_signature" ? "signature rejected - check the server clock (60 s)"
                    : error.code == "unsigned_answer" ? "the answer was not signed by the site - update the site, or something sits between it and this server"
                    : error.code + ": " + error.message;
        // First failure and then every 10th: an unreachable site must not flood the console.
        if (backoff_.Failures() == 1 || backoff_.Failures() % 10 == 0)
            host_.Log(LogLevel::Warn, "Sync failed (" + last_error_ + "); retrying in " + std::to_string(int(delay)) + "s");
        FinishSetup(false);
        return;
    }

    backoff_.Reset();
    state_->RemoveAcks(acks);
    last_sync_ok_ms_ = now;
    last_error_.clear();
    server_id_ = Int(data, "server_id");

    const int64_t now_s = now / 1000;
    if (const Json* commands = Field(data, "commands"); commands != nullptr && commands->is_array())
        for (const auto& c : *commands)
            if (const auto command = Command::FromJson(c)) state_->Receive(*command, now_s);
    state_->PruneDone(now_s);

    if (const Json* extra = Field(data, "data")) {
        extensions_.Dispatch(*extra);
        if (const Json* whitelist = Field(*extra, "whitelist")) whitelist_.OnState(*whitelist);
    }

    menu_enabled_ = Bool(data, "menu_enabled").value_or(true);
    if (const auto version = Str(data, "menu_version"); version && *version != menu_version_) {
        menu_version_ = *version;
        menus_.clear();
    }

    // More events than one sync carries: send one extra batch right away.
    if (events_.Count() > 0) {
        const std::vector<Json> batch = events_.Take();
        const Json body = {{"events", batch}};
        Send("POST", "/events", &body, [this, batch](bool sent, const Json&, const ApiError&) {
            if (!sent) events_.Return(batch);
        });
    }

    const int64_t lo = std::max(1, config_.min_sync_interval_seconds);
    const int64_t next = std::clamp<int64_t>(Int(data, "next_sync").value_or(config_.sync_interval_seconds), lo,
                                             std::max<int64_t>(lo, config_.max_sync_interval_seconds));
    next_sync_ms_ = now + next * 1000;
    FinishSetup(true);
}

Json Connector::BuildSyncRequest(int64_t now_ms) {
    const MenuFeatures menu = host_.Menu();
    Json capabilities = {{"actions", executor_->Capabilities()}, {"link", true}};
    if (!menu.name.empty()) {
        capabilities["menu"] = {{"images", menu.images}, {"descriptions", menu.descriptions}, {"html", menu.html},
                                {"qr", menu.qr}, {"colors", false}, {"input", false}};
        if (menu.max_items_per_page > 0) capabilities["menu"]["max_items_per_page"] = menu.max_items_per_page;
    }

    // players[].groups is sent only with an extension that tracks grants: a list without them would
    // read on the site as "the player lost the group" and be granted again on every sync.
    const auto server_groups = extensions_.ServerGroups();
    if (server_groups) capabilities["groups"] = *server_groups;

    Json players = Json::array();
    for (const auto& p : host_.Players()) {
        Json stats = {{"kills", std::max(0, p.kills)}, {"deaths", std::max(0, p.deaths)}, {"assists", std::max(0, p.assists)},
                      {"headshots", std::max(0, p.headshots)}, {"score", p.score},
                      {"team", p.team == 3 ? "ct" : p.team == 2 ? "t" : p.team == 1 ? "spec" : "none"}};
        // Absent when the plugin did not see the player join (loaded mid-map).
        if (const auto it = joined_ms_.find(p.steam_id); it != joined_ms_.end())
            stats["connected_seconds"] = std::max<int64_t>(0, (now_ms - it->second) / 1000);
        Json extra = extensions_.Extra(p.steam_id);
        extra["flutecs2"] = {{"slot", p.slot}, {"userid", p.userid}};
        Json player = {{"identity", Identity(p.steam_id)}, {"name", p.name}, {"ping", p.ping}, {"stats", stats}, {"extra", extra}};
        if (server_groups) player["groups"] = extensions_.PlayerGroups(p.steam_id);
        players.push_back(std::move(player));
    }

    std::string owners;
    for (const auto& n : extensions_.Owners()) owners += (owners.empty() ? "" : ",") + n;
    Json metrics = {{"map", host_.MapName()}, {"hostname", host_.HostName()}, {"queued_commands", state_->PendingCount()},
                    {"extensions", owners}, {"menu_renderer", menu.name}};
    for (const auto& [key, value] : extensions_.Metrics()) metrics[key] = value;

    return {
        {"platform", {{"game", "cs2"}, {"software", software_}, {"plugin", std::string(kPluginName) + "/" + version_},
                      {"capabilities", capabilities}}},
        {"full", true},
        // ponytail: counted from plugin load, not process start; good enough for the admin's "up for".
        {"uptime", (now_ms - started_ms_) / 1000},
        {"max_players", host_.MaxPlayers()},
        {"metrics", metrics},
        {"match", Match(now_ms)},
        {"players", players},
    };
}

Json Connector::Match(int64_t now_ms) {
    if (match_id_.empty()) {
        match_id_ = RandomId().substr(0, 16);
        match_map_ = host_.MapName();
        match_started_ = IsoTime(now_ms / 1000);
    }
    const auto [ct, t] = host_.TeamScores();
    return {{"id", match_id_}, {"map", match_map_}, {"started_at", match_started_}, {"round", host_.RoundsPlayed() + 1},
            {"teams", Json::array({{{"key", "ct"}, {"name", "Counter-Terrorists"}, {"score", ct}},
                                   {{"key", "t"}, {"name", "Terrorists"}, {"score", t}}})}};
}

// Executes due commands and reports the outcomes right away (one ack request for everything that
// finished in this tick; if it fails they ride on the next sync).
void Connector::ProcessDue(int64_t now_ms) {
    const int64_t now_s = now_ms / 1000;
    const std::vector<Command> due = state_->TakeDue(now_s);
    if (due.empty()) return;

    const std::vector<OnlinePlayer> players = host_.Players();
    for (const auto& command : due) {
        const Outcome outcome = executor_->Execute(command, players, now_s);
        state_->Complete(command, outcome.status, outcome.reason, outcome.retry_in, now_s);
    }

    if (ack_in_flight_ || state_->AckCount() == 0) return;
    ack_in_flight_ = true;
    const std::vector<Ack> acks = state_->PeekAcks(100);
    Json list = Json::array();
    for (const auto& a : acks) list.push_back(a.ToJson());
    const Json body = {{"acks", list}};
    Send("POST", "/commands/ack", &body, [this, acks](bool ok, const Json&, const ApiError& error) {
        ack_in_flight_ = false;
        if (ok) state_->RemoveAcks(acks);
        else if (config_.debug) host_.Log(LogLevel::Debug, "Ack delivery postponed to the next sync: " + error.code);
    });
}

void Connector::RequestEarlySync() {
    const int64_t soon = host_.NowMs() + 1000;
    if (next_sync_ms_ > soon) next_sync_ms_ = soon;
}

// ------------------------------------------------------------------ game events

void Connector::AddEvent(const std::string& type, std::optional<uint64_t> steam_id, const std::string& name, Json data) {
    if (std::find(config_.events.begin(), config_.events.end(), type) == config_.events.end()) return;
    PushEvent(type, steam_id, name, std::move(data));
}

void Connector::PushEvent(const std::string& type, std::optional<uint64_t> steam_id, const std::string& name, Json data) {
    Json event = {{"type", type}, {"id", run_id_ + "-" + std::to_string(++event_seq_)}, {"at", host_.NowMs() / 1000}, {"data", std::move(data)}};
    if (steam_id) event["identity"] = Identity(*steam_id);
    if (!name.empty()) event["name"] = name;
    events_.Add(std::move(event));
}

void Connector::OnPlayerJoined(const OnlinePlayer& player) {
    joined_ms_[player.steam_id] = host_.NowMs();
    AddEvent("player.join", player.steam_id, player.name, Json::object());
    whitelist_.OnJoin(player.steam_id);
    // require_online commands are only sent for players in the last reported list: report them now.
    RequestEarlySync();
}

void Connector::OnPlayerLeft(uint64_t steam_id, const std::string& name, const std::string& reason) {
    cooldown_.erase(steam_id);
    menus_.erase(steam_id);
    paths_.erase(steam_id);
    Json data = {{"reason", reason}};
    if (const auto it = joined_ms_.find(steam_id); it != joined_ms_.end()) {
        data["seconds"] = std::max<int64_t>(0, (host_.NowMs() - it->second) / 1000);
        joined_ms_.erase(it);
    }
    AddEvent("player.quit", steam_id, name, std::move(data));
}

void Connector::OnChat(uint64_t steam_id, const std::string& name, const std::string& text, bool team) {
    AddEvent("chat.message", steam_id, name, {{"text", text}, {"team", team}});
}

// A new map is a new match (PROTOCOL.md 3: the id is new on every map start).
void Connector::OnMapStart(const std::string& map) {
    match_id_ = RandomId().substr(0, 16);
    match_map_ = map;
    match_started_ = IsoTime(host_.NowMs() / 1000);
    AddEvent("map.start", std::nullopt, "", {{"map", map}, {"match_id", match_id_}});
}

// ------------------------------------------------------------------ player commands

bool Connector::Ready(uint64_t steam_id) {
    if (!configured_) {
        Chat(steam_id, "not_configured");
        return false;
    }
    // The site limits link attempts to 5/min per player; a local cooldown keeps spam off it.
    const int64_t now = host_.NowMs();
    const auto it = cooldown_.find(steam_id);
    if (it != cooldown_.end() && now - it->second < kCooldownMs) {
        Chat(steam_id, "cooldown");
        return false;
    }
    cooldown_[steam_id] = now;
    return true;
}

void Connector::LinkCommand(const OnlinePlayer& player, const std::string& raw_code) {
    const std::string code = Trim(raw_code);
    if (code.empty()) {
        Chat(player.steam_id, "link_usage");
        return;
    }
    if (!Ready(player.steam_id)) return;
    const uint64_t sid = player.steam_id;
    const Json body = {{"identity", Identity(sid)}, {"name", player.name}, {"code", code}};
    Send("POST", "/accounts/link", &body, [this, sid](bool ok, const Json& data, const ApiError& error) {
        if (!ok) return Report(sid, error);
        if (Bool(data, "linked").value_or(false) && !Bool(data, "pending").value_or(false))
            return Chat(sid, "link_ok_named", {Str(data, "name").value_or("")});
        // Claimed, not linked: the account owner still has to confirm it on the site.
        const std::string message = Str(data, "message").value_or("");
        if (message.empty()) Chat(sid, "link_pending");
        else Say(sid, message);
    });
}

void Connector::BalanceCommand(const OnlinePlayer& player) {
    if (!Ready(player.steam_id)) return;
    const uint64_t sid = player.steam_id;
    Send("GET", "/players/steam:" + std::to_string(sid), nullptr, [this, sid](bool ok, const Json& data, const ApiError& error) {
        if (!ok) return Report(sid, error);
        if (!Bool(data, "linked").value_or(false)) return Chat(sid, "not_linked");
        Chat(sid, "balance", {Trim(Money(Num(data, "balance").value_or(0)) + " " + Str(data, "currency").value_or(""))});
    });
}

void Connector::LoginCommand(const OnlinePlayer& player) {
    if (!Ready(player.steam_id)) return;
    const uint64_t sid = player.steam_id;
    const Json body = {{"identity", Identity(sid)}};
    Send("POST", "/accounts/login-url", &body, [this, sid](bool ok, const Json& data, const ApiError& error) {
        if (!ok) return Report(sid, error);
        const auto expires = ParseTime(Str(data, "expires_at").value_or(""));
        const int64_t seconds = expires ? std::max<int64_t>(0, *expires - host_.NowMs() / 1000) : 600;
        Url(sid, Str(data, "url").value_or(""));
        Chat(sid, "login_hint", {std::to_string(seconds)});
    });
}

void Connector::Report(uint64_t steam_id, const ApiError& error) {
    const char* key = error.code == "not_linked" ? "not_linked"
                    : error.code == "link_code_invalid" ? "link_invalid"
                    : error.code == "already_linked" ? "already_linked"
                    : error.code == "too_many_requests" ? "cooldown"
                    : error.code == "feature_disabled" ? "menu_disabled"
                    : error.Transient() ? "site_unreachable"
                                        : nullptr;
    if (key == nullptr || std::string(key) == "site_unreachable")
        host_.Log(LogLevel::Warn, "Request for " + std::to_string(steam_id) + " failed: " + error.code + " " + error.message);
    if (key != nullptr) Chat(steam_id, key);
    else Say(steam_id, "{red}" + error.message);
}

void Connector::Chat(uint64_t steam_id, const std::string& key, const std::vector<std::string>& args) {
    Say(steam_id, Phrase(config_.language, key, args));
}

void Connector::Say(uint64_t steam_id, const std::string& text) {
    host_.PrintChat(steam_id, ChatRender(config_.chat_prefix + " " + text));
}

void Connector::Url(uint64_t steam_id, const std::string& url) {
    // Chat cannot make a link clickable: the console copy is the one a player can select.
    host_.PrintConsole(steam_id, url);
    Chat(steam_id, "url", {url});
}

// ------------------------------------------------------------------ menu (PROTOCOL.md 8)

void Connector::OpenMenu(uint64_t steam_id, std::optional<std::string> page) {
    if (!menu_enabled_) return Chat(steam_id, "menu_disabled");
    paths_[steam_id] = page ? std::vector<std::string>{*page} : std::vector<std::string>{};
    if (menus_.count(steam_id) > 0) return ShowCurrent(steam_id);
    if (!configured_) return Chat(steam_id, "not_configured");
    FetchMenu(steam_id, [this, steam_id] { ShowCurrent(steam_id); });
}

void Connector::FetchMenu(uint64_t steam_id, std::function<void()> then) {
    if (!configured_) return;
    std::string path = "/menu?identity=" + UrlEncode("steam:" + std::to_string(steam_id)) + "&locale=" + UrlEncode(SiteLocale(config_.language));
    for (const auto& p : host_.Players())
        if (p.steam_id == steam_id && !p.name.empty()) path += "&name=" + UrlEncode(p.name);
    Send("GET", path, nullptr, [this, steam_id, then = std::move(then)](bool ok, const Json& data, const ApiError& error) {
        if (!ok) return Report(steam_id, error);
        menus_[steam_id] = MenuDocument::Parse(data);
        if (then) then();
    });
}

void Connector::ShowCurrent(uint64_t steam_id) {
    const auto doc = menus_.find(steam_id);
    if (doc == menus_.end()) return;
    if (!doc->second.enabled) return Chat(steam_id, "menu_disabled");
    if (!doc->second.root) return Chat(steam_id, "menu_empty");

    // Walk the stack back to the deepest page that still exists (the menu may have changed).
    std::vector<std::string>& path = paths_[steam_id];
    while (!path.empty()) {
        const MenuItem* item = doc->second.Find(path.back());
        if (item != nullptr && item->type == ItemType::Page) break;
        path.pop_back();
    }
    const MenuItem& page = path.empty() ? *doc->second.root : *doc->second.Find(path.back());
    host_.ShowMenu(steam_id, BuildView(page, !path.empty()),
                   [this, steam_id](const std::string& key) { Select(steam_id, key); },
                   [this, steam_id] { Back(steam_id); });
}

void Connector::Back(uint64_t steam_id) {
    auto path = paths_.find(steam_id);
    if (path == paths_.end() || path->second.empty() || menus_.count(steam_id) == 0) return host_.CloseMenu(steam_id);
    path->second.pop_back();
    ShowCurrent(steam_id);
}

void Connector::Select(uint64_t steam_id, const std::string& key) {
    const auto doc = menus_.find(steam_id);
    if (doc == menus_.end()) return;
    const MenuItem* item = doc->second.Find(key);
    if (item == nullptr || item->disabled) return;

    switch (item->type) {
        case ItemType::Page:
            paths_[steam_id].push_back(item->id);
            ShowCurrent(steam_id);
            break;
        case ItemType::Button:
            PostAction(steam_id, item->id, Json::object(), nullptr);
            break;
        case ItemType::Toggle:
            PostAction(steam_id, item->id, {{"value", !item->value}}, nullptr);
            break;
        case ItemType::Info:
            break;
    }
}

void Connector::PostAction(uint64_t steam_id, const std::string& item_id, Json payload, std::function<void()> after) {
    if (!configured_) return;
    // A fresh request_id per click (8.3): the site answers a repeat of the same id with the first
    // result, so a retried click can never charge twice. The confirmed repost is a new click.
    Json sent = payload;
    sent["request_id"] = RandomId();
    const Json body = {{"identity", Identity(steam_id)}, {"item_id", item_id}, {"payload", sent}};
    Send("POST", "/menu/action", &body,
         [this, steam_id, item_id, payload, after = std::move(after)](bool ok, const Json& data, const ApiError& error) {
             if (ok) return HandleReply(steam_id, item_id, payload, data, after);
             if (error.code == "unknown_menu_item") {
                 // The menu changed under the player: refetch and show it again.
                 menus_.erase(steam_id);
                 return FetchMenu(steam_id, after ? after : [this, steam_id] { ShowCurrent(steam_id); });
             }
             Report(steam_id, error);
         });
}

void Connector::HandleReply(uint64_t steam_id, const std::string& item_id, const Json& payload, const Json& reply,
                            std::function<void()> after) {
    const std::string result = Str(reply, "result").value_or("ok");
    if (result == "confirm") {
        std::string text = Str(reply, "message").value_or("?");
        if (const Json* confirm = Field(reply, "confirm")) text = Str(*confirm, "text").value_or(text);
        MenuView view;
        view.title = text;
        view.can_go_back = true;
        view.options = {{"yes", Phrase(config_.language, "confirm_yes"), Phrase(config_.language, "confirm_yes"), "", true, std::nullopt},
                        {"no", Phrase(config_.language, "confirm_no"), Phrase(config_.language, "confirm_no"), "", true, std::nullopt}};
        auto redraw = [this, steam_id, after] {
            if (after) after();
            else ShowCurrent(steam_id);
        };
        host_.ShowMenu(steam_id, view,
                       [this, steam_id, item_id, payload, after, redraw](const std::string& key) {
                           if (key != "yes") return redraw();
                           Json confirmed = payload;
                           confirmed["confirmed"] = true;
                           PostAction(steam_id, item_id, confirmed, after);
                       },
                       redraw);
        return;
    }

    if (const auto message = Str(reply, "message"); message && !message->empty())
        Say(steam_id, result == "error" ? "{red}" + *message : *message);
    if (const Json* n = Field(reply, "notify"))
        executor_->ShowNotify(steam_id, Str(*n, "title").value_or(""), Str(*n, "text").value_or(""), Str(*n, "icon").value_or(""));
    if (const Json* open = Field(reply, "open_url"))
        if (const auto url = Str(*open, "url"); url && !url->empty()) Url(steam_id, *url);

    // Delivery commands created by the action arrive in the next sync.
    if (result == "ok") RequestEarlySync();

    if (Bool(reply, "refresh").value_or(false)) {
        menus_.erase(steam_id);
        FetchMenu(steam_id, after ? after : [this, steam_id] { ShowCurrent(steam_id); });
    } else if (after) {
        after();
    }
}

std::vector<MenuOption> Connector::SettingsOptions(uint64_t steam_id) {
    if (!menu_enabled_) return {};
    const auto doc = menus_.find(steam_id);
    if (doc == menus_.end()) {
        FetchMenu(steam_id, nullptr);
        return {};
    }
    const MenuItem* page = doc->second.Find(MenuDocument::kSettingsPageId);
    if (page == nullptr || page->type != ItemType::Page) return {};
    return BuildView(*page, false).options;
}

void Connector::SettingsSelect(uint64_t steam_id, const std::string& key, std::function<void()> reopen) {
    const auto doc = menus_.find(steam_id);
    const MenuItem* item = doc == menus_.end() ? nullptr : doc->second.Find(key);
    if (item == nullptr || item->disabled) return;
    if (item->type == ItemType::Page) return OpenMenu(steam_id, item->id);
    if (item->type == ItemType::Toggle) return PostAction(steam_id, item->id, {{"value", !item->value}}, std::move(reopen));
    if (item->type == ItemType::Button) PostAction(steam_id, item->id, Json::object(), std::move(reopen));
}

void Connector::InvalidateMenu(std::optional<uint64_t> steam_id) {
    if (steam_id) menus_.erase(*steam_id);
    else menus_.clear();
}

std::string Connector::RandomId() {
    char buf[33];
    std::snprintf(buf, sizeof(buf), "%016llx%016llx", static_cast<unsigned long long>(rng_()), static_cast<unsigned long long>(rng_()));
    return buf;
}

}  // namespace flute
