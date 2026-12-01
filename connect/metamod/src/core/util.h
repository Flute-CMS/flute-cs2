// JSON and file helpers that are safe in the game build.
//
// The game build uses -fno-exceptions (all of hl2sdk does). In that mode nlohmann/json calls
// std::abort() wherever it would throw: get<T>() on the wrong type, at(), value() on a non-object,
// dump() of invalid UTF-8. A player name cut mid-sequence or a typo in config.json would take the
// whole server down. So the core never calls those directly: it goes through the helpers below,
// which check the type first, parse with allow_exceptions=false and dump with the replace handler.
#pragma once

#include <nlohmann/json.hpp>

#include <cstdint>
#include <optional>
#include <string>

namespace flute {

using Json = nlohmann::json;

// Lenient parse: // and /* */ comments and trailing commas are accepted (config.json and state.json
// are edited by humans). nullopt on any error.
std::optional<Json> ParseJson(const std::string& text);
// Why ParseJson failed ("line 3, column 7: ..."), for the log.
std::string JsonError(const std::string& text);

// Never aborts: invalid UTF-8 is replaced with U+FFFD.
std::string Dump(const Json& value, int indent = -1);

// Field readers: nullopt when the field is missing or has a type that cannot mean the thing asked.
// Str() also renders numbers and booleans (the wire sends `"amount": 5` and `"amount": "5"`).
std::optional<std::string> Str(const Json& object, const char* key);
std::optional<int64_t> Int(const Json& object, const char* key);
std::optional<double> Num(const Json& object, const char* key);
std::optional<bool> Bool(const Json& object, const char* key);
const Json* Field(const Json& object, const char* key);

// Strict numeric parsing without exceptions (std::stoll would abort in the game build).
std::optional<int64_t> ParseInt(const std::string& text);
std::optional<uint64_t> ParseUint(const std::string& text);
std::optional<double> ParseNumber(const std::string& text);

bool ReadFile(const std::string& path, std::string* out);
// tmp + rename, so a crash mid-write never leaves half a file. owner_only = chmod 600 (token inside).
bool AtomicWrite(const std::string& path, const std::string& content, bool owner_only);
bool MakeDirs(const std::string& dir);
bool PathExists(const std::string& path);
std::string DirName(const std::string& path);

}  // namespace flute
