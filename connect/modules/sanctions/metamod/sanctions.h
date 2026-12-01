// Bans and chat/voice blocks, both ways (PROTOCOL.md 5, 6.1). Mirrors Sanctions/core/Sanctions.cs:
//  - the site's ban.apply / ban.lift / comms.* run through the server's admin plugin, or - without
//    one - through a local list the plugin enforces itself (kick on join, swallowed chat, muted voice);
//  - a sanction an admin issued in the game is reported to the site with who issued it;
//  - the admin plugin's own announcement of what we just asked it for is recognised and sent back
//    with the site's `ref` (or not at all), so the site never counts its own punishment twice.
// Engine-free: the Metamod layer is plugin.cpp.
#pragma once

#include "integrations.h"
#include "flute_api.h"

#include <cstdint>
#include <functional>
#include <optional>
#include <string>
#include <vector>

namespace flute {

// What the admin system reports as issued or lifted.
struct SanctionReport {
    uint64_t steam_id = 0;
    std::string name;
    std::string type;  // "ban" | "gag" | "mute"; "all" only when lifted
    bool lifted = false;
    std::string reason;
    int64_t seconds = 0;            // 0 = permanent
    std::optional<uint64_t> admin;  // nullopt = the console or the admin system itself
    std::string admin_name;
    std::string source;
};

struct LocalSanction {
    uint64_t steam_id = 0;
    std::string type;  // "ban" | "gag" | "mute"
    std::string reason;
    std::optional<int64_t> until;  // unix seconds; nullopt = permanent
    std::string ref;               // the site's punishment number, may be empty
    std::string admin;             // the site moderator who issued it, may be empty
};

class Sanctions {
public:
    static constexpr const char* kName = "FluteCS2Sanctions";
    static constexpr int64_t kEchoWindow = 30;

    // `kick` drops an online player with a reason. `state_path` empty keeps the list in memory (tests).
    Sanctions(IFluteConnectApi& api, Server server, std::function<void(uint64_t, const std::string&)> kick,
              const Json& config, std::string state_path, std::function<int64_t()> now);

    static Json DefaultConfig();

    // Call on load and on every map start: plugins come and go with the map.
    void Attach();

    // Never call this for a typed command: only the admin system knows the sanction happened.
    void Report(const SanctionReport& report);

    // A kick reason when a local ban applies.
    std::optional<std::string> OnPlayerJoined(uint64_t steam_id);
    // true = swallow the message (local gag); the player is told why.
    bool OnChat(uint64_t steam_id);
    bool IsVoiceMuted(uint64_t steam_id) const;
    const LocalSanction* Active(uint64_t steam_id, const std::string& type) const;

private:
    struct Echo {
        uint64_t steam_id = 0;
        std::string type;
        bool lifted = false;
        std::string ref;
        int64_t until = 0;
    };

    FluteActionResult Ban(const FluteActionCall& c);
    FluteActionResult Unban(const FluteActionCall& c);
    FluteActionResult Block(const FluteActionCall& c, const std::string& type);
    FluteActionResult Unblock(const FluteActionCall& c);
    void AddLocal(const FluteActionCall& c, const Json& args, const std::string& type, int64_t seconds);
    bool RemoveLocal(uint64_t steam_id, const std::string& type);
    void Save();
    void ExpectEcho(uint64_t steam_id, const std::string& type, bool lifted, const std::string& ref);
    // The ref of the matching action (empty when it had none), nullopt when nothing matches.
    std::optional<std::string> TakeEcho(uint64_t steam_id, const std::string& type, bool lifted);
    std::string Phrase(const char* key, const std::string& arg) const;

    IFluteConnectApi& api_;
    std::function<void(uint64_t, const std::string&)> kick_;
    std::string language_, state_path_;
    std::function<int64_t()> now_;
    IntegrationRegistry integrations_;
    std::vector<LocalSanction> local_;
    std::vector<Echo> echoes_;  // never saved: after a restart nothing can echo
};

}  // namespace flute
