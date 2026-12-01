// Text handling shared by the executor, the integrations and the chat commands.
// Mirrors core/FluteConnect.Core/Text/*.cs and Commands/CommandGuard.cs.
#pragma once

#include "core/host.h"

#include <cstdint>
#include <map>
#include <optional>
#include <string>
#include <vector>

namespace flute {

// Case-insensitive ordering for config maps (the C# side uses OrdinalIgnoreCase dictionaries).
struct ILess {
    bool operator()(const std::string& a, const std::string& b) const;
};
std::string Lower(std::string s);
bool StartsWithI(const std::string& s, const std::string& prefix);
std::string Trim(const std::string& s);

// ---- SteamID ----
uint32_t AccountId(uint64_t steam_id64);
std::string Steam2(uint64_t steam_id64);  // STEAM_1:Y:Z
std::string Steam3(uint64_t steam_id64);  // [U:1:N]

// ---- {placeholder} substitution for console lines ----
//
// The site substitutes what it knows before delivery (PROTOCOL.md 4.1). Only the server knows live
// values - {slot} and {userid} exist while the player is connected and change on reconnect - so
// those are filled here, at execution time. {online} is always empty but only resolvable while the
// player is connected, which marks a template line as online-only. {accountid} is the 32-bit
// account id (Pisex VIP takes it for offline grants).
//
// Every substituted value is sanitised: a player named `x"; quit; "` must not be able to append
// commands to a line the site wrote. The template itself is trusted.
using Values = std::map<std::string, std::string>;

Values PlayerValues(uint64_t steam_id, const OnlinePlayer* online);
// One pass: a value is never read for placeholders of its own. Unknown placeholders stay as typed.
std::string ApplyPlaceholders(const std::string& text, const Values& values);
// Placeholders of the template that `values` cannot fill. Read from the template, never from what
// ApplyPlaceholders made of it: a player named `{steamid}` must not stop a line from running.
std::vector<std::string> Unresolved(const std::string& text, const Values& values = {});
bool NeedsOnline(const std::vector<std::string>& unresolved);
// Drops what the console treats as syntax: " ' ; \ , control characters, `//` comments and braces
// (so a value never reads as a placeholder).
std::string SanitizeArg(const std::string& value);
// A text from the site (reason, moderator, player name) on its way into a console line or a file:
// control characters become spaces, runs of spaces one, cut to `max` UTF-16 units like the C# side,
// never inside a UTF-8 sequence.
std::string SiteText(const std::string& text, size_t max);

// ---- chat ----
// {colour} tokens -> CS2 chat control characters. Unknown tokens stay as typed.
std::string ChatRender(const std::string& text);
// Plain text for consoles and logs.
std::string ChatStrip(const std::string& text);
std::string HtmlEncode(const std::string& text);

// ---- command guard ----
// Commands that run other commands, load code or open the server: blocked whatever the blacklist says.
extern const std::vector<std::string> kAlwaysBlocked;
// First blacklist (or kAlwaysBlocked) rule matching any `;`/newline-separated statement of the line
// (so a forbidden command cannot hide behind an allowed one), or nullopt. Both cores run connect/tests/command-vectors.json.
std::optional<std::string> FindBlocked(const std::string& line, const std::vector<std::string>& blacklist);

// ---- phrases (en/ru/uk), "{0}" style arguments ----
// The site's menu locale for a configured language: "uk" and "ua" both mean Ukrainian, anything else as is.
std::string SiteLocale(const std::string& language);
std::string Phrase(const std::string& language, const std::string& key, const std::vector<std::string>& args = {});

// ---- time ----
// ISO-8601 ("2026-09-24T12:00:00+00:00", "...Z", fractional seconds) or unix seconds -> unix seconds.
std::optional<int64_t> ParseTime(const std::string& text);
// Unix seconds as "2026-10-09T12:00:00Z".
std::string IsoTime(int64_t unix_seconds);

}  // namespace flute
