#include "sanctions.h"

#include <algorithm>

namespace flute {
namespace {

// Admin plugins that count in minutes treat 0 as permanent: round up so 30 s is not forever.
std::string Minutes(int64_t seconds) { return std::to_string(seconds == 0 ? 0 : (seconds + 59) / 60); }

Json Args(const FluteActionCall& c) { return ParseJson(c.args_json).value_or(Json::object()); }

Values Penalty(const FluteActionCall& c, const Json& args, int64_t seconds, const std::string& reason) {
    Values v = CallValues(c);
    v["seconds"] = std::to_string(seconds);
    v["minutes"] = Minutes(seconds);
    // Site texts reach a console line here and the local list on disk: no control characters, bounded length.
    const std::string clean = SiteText(reason, 128);
    v["reason"] = clean.empty() ? "Flute" : clean;
    // A site that sends neither must not leave a template with these placeholders unresolved.
    const std::string admin = SiteText(Str(args, "admin").value_or(""), 64);
    v["admin"] = admin.empty() ? "Flute" : admin;
    v["ref"] = SiteText(Str(args, "ref").value_or(""), 64);
    return v;
}


}  // namespace

Json Sanctions::DefaultConfig() {
    return {{"language", "en"}, {"integrations", Json::object()}, {"custom_integrations", Json::object()}};
}

Sanctions::Sanctions(IFluteConnectApi& api, Server server, std::function<void(uint64_t, const std::string&)> kick,
                     const Json& config, std::string state_path, std::function<int64_t()> now)
    : api_(api),
      kick_(std::move(kick)),
      language_(Str(config, "language").value_or("en")),
      state_path_(std::move(state_path)),
      now_(std::move(now)),
      integrations_(MakeRegistry(std::move(server), config)) {
    std::string text;
    if (state_path_.empty() || !ReadFile(state_path_, &text)) return;
    const auto list = ParseJson(text);
    if (!list || !list->is_array()) return;
    for (const auto& x : *list) {
        LocalSanction s;
        s.steam_id = ParseUint(Str(x, "steam_id").value_or("")).value_or(0);
        s.type = Str(x, "type").value_or("");
        s.reason = Str(x, "reason").value_or("");
        s.until = Int(x, "until");
        s.ref = Str(x, "ref").value_or("");
        s.admin = Str(x, "admin").value_or("");
        if (s.steam_id != 0 && !s.type.empty()) local_.push_back(s);
    }
}

void Sanctions::Attach() {
    integrations_.Refresh();
    api_.RegisterAction(kName, "ban.apply", [this](const FluteActionCall& c) { return Ban(c); });
    api_.RegisterAction(kName, "ban.lift", [this](const FluteActionCall& c) { return Unban(c); });
    api_.RegisterAction(kName, "comms.gag", [this](const FluteActionCall& c) { return Block(c, "gag"); });
    api_.RegisterAction(kName, "comms.mute", [this](const FluteActionCall& c) { return Block(c, "mute"); });
    api_.RegisterAction(kName, "comms.unblock", [this](const FluteActionCall& c) { return Unblock(c); });
    // The privileges extension offers the same action; whoever registered first keeps it.
    api_.RegisterAction(kName, "admin.reload", [this](const FluteActionCall& c) {
        integrations_.RunAll(op::kAdminReload, c.steam_id != 0 ? CallValues(c) : Values{});
        return FluteActionResult::Ok();
    });
}

// ------------------------------------------------------------------ the site's actions

FluteActionResult Sanctions::Ban(const FluteActionCall& c) {
    if (c.steam_id == 0) return FluteActionResult::Fail("invalid_args");
    const Json args = Args(c);
    const int64_t seconds = std::max<int64_t>(0, Int(args, "duration").value_or(0));
    const std::string reason = SiteText(Str(args, "reason").value_or(""), 128);
    const Values values = Penalty(c, args, seconds, reason);

    if (integrations_.RunFirst(op::kBan, values) || integrations_.RunFirst(op::kBanOffline, values)) {
        ExpectEcho(c.steam_id, "ban", false, Str(args, "ref").value_or(""));
    } else {
        AddLocal(c, args, "ban", seconds);
        if (c.online) kick_(c.steam_id, Phrase("banned", reason));
    }
    return FluteActionResult::Ok();
}

FluteActionResult Sanctions::Unban(const FluteActionCall& c) {
    if (c.steam_id == 0) return FluteActionResult::Fail("invalid_args");
    const Json args = Args(c);
    if (integrations_.RunFirst(op::kUnban, Penalty(c, args, 0, Str(args, "reason").value_or(""))))
        ExpectEcho(c.steam_id, "ban", true, Str(args, "ref").value_or(""));
    RemoveLocal(c.steam_id, "ban");
    return FluteActionResult::Ok();
}

FluteActionResult Sanctions::Block(const FluteActionCall& c, const std::string& type) {
    if (c.steam_id == 0) return FluteActionResult::Fail("invalid_args");
    const Json args = Args(c);
    const int64_t seconds = std::max<int64_t>(0, Int(args, "duration").value_or(0));
    const Values values = Penalty(c, args, seconds, Str(args, "reason").value_or(""));
    const bool gag = type == "gag";

    if (integrations_.RunFirst(gag ? op::kGag : op::kMute, values) ||
        integrations_.RunFirst(gag ? op::kGagOffline : op::kMuteOffline, values)) {
        ExpectEcho(c.steam_id, type, false, Str(args, "ref").value_or(""));
    } else {
        // The Metamod layer asks IsVoiceMuted()/OnChat() on every message, so the sanction takes
        // effect at once and survives reconnects without an engine call here.
        AddLocal(c, args, type, seconds);
    }
    return FluteActionResult::Ok();
}

FluteActionResult Sanctions::Unblock(const FluteActionCall& c) {
    if (c.steam_id == 0) return FluteActionResult::Fail("invalid_args");
    const Json args = Args(c);
    const std::string type = Str(args, "type").value_or("all");
    if (type != "gag" && type != "mute" && type != "all") return FluteActionResult::Fail("invalid_args");
    const Values values = Penalty(c, args, 0, Str(args, "reason").value_or(""));
    const std::string ref = Str(args, "ref").value_or("");

    if (type != "mute") {
        if (integrations_.RunFirst(op::kUngag, values)) ExpectEcho(c.steam_id, "gag", true, ref);
        RemoveLocal(c.steam_id, "gag");
    }
    if (type != "gag") {
        if (integrations_.RunFirst(op::kUnmute, values)) ExpectEcho(c.steam_id, "mute", true, ref);
        RemoveLocal(c.steam_id, "mute");
    }
    return FluteActionResult::Ok();
}

// ------------------------------------------------------------------ what happens on the server

void Sanctions::Report(const SanctionReport& s) {
    if (s.steam_id == 0) return;
    Json data = Json::object();
    auto echo = TakeEcho(s.steam_id, s.type == "all" ? "gag" : s.type, s.lifted);
    if (s.type == "all") {
        // One "silence lifted" answers both halves of our unblock.
        const auto mute = TakeEcho(s.steam_id, "mute", s.lifted);
        if (!echo || (echo->empty() && mute)) echo = mute ? mute : echo;
    }
    if (echo) {
        // Our own action without a ref: the site has nothing to match it with and would count a second sanction.
        if (echo->empty()) return;
        data["ref"] = *echo;
    }
    const bool ban = s.type == "ban";
    if (!ban) data["type"] = s.type;
    if (!s.lifted) {
        data["reason"] = s.reason;
        data["duration"] = std::max<int64_t>(0, s.seconds);
    }
    if (s.admin) data["admin"] = {{"type", "steam"}, {"value", std::to_string(*s.admin)}};
    if (!s.admin_name.empty()) data["admin_name"] = s.admin_name;
    if (!s.source.empty()) data["source"] = s.source;
    api_.SendEvent((std::string(ban ? "ban" : "comms") + (s.lifted ? ".lifted" : ".issued")).c_str(), s.steam_id,
                   s.name.c_str(), Dump(data).c_str());
}

std::optional<std::string> Sanctions::OnPlayerJoined(uint64_t steam_id) {
    if (const LocalSanction* ban = Active(steam_id, "ban")) return Phrase("banned", ban->reason);
    return std::nullopt;
}

bool Sanctions::OnChat(uint64_t steam_id) {
    const LocalSanction* gag = Active(steam_id, "gag");
    if (gag == nullptr) return false;
    api_.Reply(steam_id, Phrase("gagged", gag->reason).c_str());
    return true;
}

bool Sanctions::IsVoiceMuted(uint64_t steam_id) const { return Active(steam_id, "mute") != nullptr; }

const LocalSanction* Sanctions::Active(uint64_t steam_id, const std::string& type) const {
    const int64_t now = now_();
    for (const auto& s : local_)
        if (s.steam_id == steam_id && s.type == type && (!s.until || *s.until > now)) return &s;
    return nullptr;
}

// ------------------------------------------------------------------ local list and echoes

void Sanctions::AddLocal(const FluteActionCall& c, const Json& args, const std::string& type, int64_t seconds) {
    RemoveLocal(c.steam_id, type);
    local_.push_back({c.steam_id, type, SiteText(Str(args, "reason").value_or(""), 128),
                      seconds == 0 ? std::nullopt : std::optional<int64_t>(now_() + seconds),
                      Str(args, "ref").value_or(""), SiteText(Str(args, "admin").value_or(""), 64)});
    Save();
}

bool Sanctions::RemoveLocal(uint64_t steam_id, const std::string& type) {
    const size_t before = local_.size();
    local_.erase(std::remove_if(local_.begin(), local_.end(), [&](const LocalSanction& s) {
        return s.steam_id == steam_id && s.type == type;
    }), local_.end());
    if (local_.size() == before) return false;
    Save();
    return true;
}

void Sanctions::Save() {
    const int64_t now = now_();
    local_.erase(std::remove_if(local_.begin(), local_.end(), [&](const LocalSanction& s) { return s.until && *s.until <= now; }), local_.end());
    if (state_path_.empty()) return;
    Json list = Json::array();
    for (const auto& s : local_) {
        Json x = {{"steam_id", std::to_string(s.steam_id)}, {"type", s.type}, {"reason", s.reason}};
        if (s.until) x["until"] = *s.until;
        if (!s.ref.empty()) x["ref"] = s.ref;
        if (!s.admin.empty()) x["admin"] = s.admin;
        list.push_back(x);
    }
    MakeDirs(DirName(state_path_));
    AtomicWrite(state_path_, Dump(list, 2), /*owner_only=*/false);
}

void Sanctions::ExpectEcho(uint64_t steam_id, const std::string& type, bool lifted, const std::string& ref) {
    TakeEcho(steam_id, type, lifted);
    echoes_.push_back({steam_id, type, lifted, ref, now_() + kEchoWindow});
}

std::optional<std::string> Sanctions::TakeEcho(uint64_t steam_id, const std::string& type, bool lifted) {
    const int64_t now = now_();
    echoes_.erase(std::remove_if(echoes_.begin(), echoes_.end(), [&](const Echo& e) { return e.until < now; }), echoes_.end());
    for (auto it = echoes_.begin(); it != echoes_.end(); ++it) {
        if (it->steam_id != steam_id || it->type != type || it->lifted != lifted) continue;
        std::string ref = it->ref;
        echoes_.erase(it);  // one action causes one event: a match uses the entry up
        return ref;
    }
    return std::nullopt;
}

std::string Sanctions::Phrase(const char* key, const std::string& arg) const {
    const bool ru = StartsWithI(language_, "ru");
    const std::string banned = ru ? "Вы забанены на этом сервере: " : "You are banned from this server: ";
    const std::string gagged = ru ? "Чат для вас заблокирован: " : "You cannot use chat: ";
    return (std::string(key) == "banned" ? banned : gagged) + arg;
}

}  // namespace flute
