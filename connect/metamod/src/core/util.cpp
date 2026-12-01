#include "core/util.h"

#include <cerrno>
#include <cstdio>
#include <cstdlib>
#include <fstream>
#include <sstream>
#include <sys/stat.h>

#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#include <direct.h>
#include <windows.h>
#else
#include <unistd.h>
#endif

namespace flute {
namespace {

// Index of the next character that is neither whitespace nor inside a comment.
size_t SkipBlank(const std::string& s, size_t i) {
    while (i < s.size()) {
        const char c = s[i];
        if (c == ' ' || c == '\t' || c == '\r' || c == '\n') {
            ++i;
        } else if (c == '/' && i + 1 < s.size() && s[i + 1] == '/') {
            while (i < s.size() && s[i] != '\n') ++i;
        } else if (c == '/' && i + 1 < s.size() && s[i + 1] == '*') {
            const size_t end = s.find("*/", i + 2);
            i = end == std::string::npos ? s.size() : end + 2;
        } else {
            break;
        }
    }
    return i;
}

// nlohmann 3.12 has comments but no trailing commas; drop a comma whose next meaningful character
// closes the object/array. Strings are copied verbatim.
std::string StripTrailingCommas(const std::string& s) {
    std::string out;
    out.reserve(s.size());
    bool in_string = false;
    for (size_t i = 0; i < s.size(); ++i) {
        const char c = s[i];
        if (in_string) {
            out += c;
            if (c == '\\' && i + 1 < s.size()) out += s[++i];
            else if (c == '"') in_string = false;
            continue;
        }
        if (c == '"') in_string = true;
        if (c == '/' && i + 1 < s.size() && (s[i + 1] == '/' || s[i + 1] == '*')) {
            const size_t end = SkipBlank(s, i);
            out.append(s, i, end - i);
            i = end - 1;
            continue;
        }
        if (c == ',') {
            const size_t next = SkipBlank(s, i + 1);
            if (next < s.size() && (s[next] == '}' || s[next] == ']')) continue;
        }
        out += c;
    }
    return out;
}

// Collects the first parse error without exceptions (sax_parse reports through parse_error).
struct ErrorCollector : nlohmann::json_sax<Json> {
    std::string message;
    bool null() override { return true; }
    bool boolean(bool) override { return true; }
    bool number_integer(number_integer_t) override { return true; }
    bool number_unsigned(number_unsigned_t) override { return true; }
    bool number_float(number_float_t, const string_t&) override { return true; }
    bool string(string_t&) override { return true; }
    bool binary(binary_t&) override { return true; }
    bool start_object(std::size_t) override { return true; }
    bool key(string_t&) override { return true; }
    bool end_object() override { return true; }
    bool start_array(std::size_t) override { return true; }
    bool end_array() override { return true; }
    bool parse_error(std::size_t, const std::string&, const nlohmann::detail::exception& ex) override {
        message = ex.what();
        return false;
    }
};

}  // namespace

std::optional<Json> ParseJson(const std::string& text) {
    Json parsed = Json::parse(StripTrailingCommas(text), nullptr, /*allow_exceptions=*/false, /*ignore_comments=*/true);
    if (parsed.is_discarded()) return std::nullopt;
    return parsed;
}

std::string JsonError(const std::string& text) {
    ErrorCollector sax;
    Json::sax_parse(StripTrailingCommas(text), &sax, nlohmann::json::input_format_t::json, true, true);
    // "[json.exception.parse_error.101] parse error at line 3, column 7: ..." -> from "line" on.
    const size_t at = sax.message.find("line ");
    return at == std::string::npos ? sax.message : sax.message.substr(at);
}

std::string Dump(const Json& value, int indent) {
    return value.dump(indent, ' ', false, Json::error_handler_t::replace);
}

const Json* Field(const Json& object, const char* key) {
    if (!object.is_object()) return nullptr;
    const auto it = object.find(key);
    return it == object.end() || it->is_null() ? nullptr : &*it;
}

std::optional<std::string> Str(const Json& object, const char* key) {
    const Json* v = Field(object, key);
    if (v == nullptr) return std::nullopt;
    if (v->is_string()) return v->get<std::string>();
    if (v->is_number() || v->is_boolean()) return Dump(*v);
    return std::nullopt;
}

std::optional<int64_t> Int(const Json& object, const char* key) {
    const Json* v = Field(object, key);
    if (v == nullptr) return std::nullopt;
    if (v->is_number_integer()) return v->get<int64_t>();
    if (v->is_string()) return ParseInt(v->get<std::string>());
    return std::nullopt;
}

std::optional<double> Num(const Json& object, const char* key) {
    const Json* v = Field(object, key);
    if (v == nullptr) return std::nullopt;
    if (v->is_number()) return v->get<double>();
    if (v->is_string()) return ParseNumber(v->get<std::string>());
    return std::nullopt;
}

std::optional<bool> Bool(const Json& object, const char* key) {
    const Json* v = Field(object, key);
    if (v == nullptr) return std::nullopt;
    if (v->is_boolean()) return v->get<bool>();
    if (v->is_number()) return v->get<double>() != 0;
    if (v->is_string()) {
        const std::string s = v->get<std::string>();
        if (s == "1" || s == "true") return true;
        if (s == "0" || s == "false") return false;
    }
    return std::nullopt;
}

std::optional<int64_t> ParseInt(const std::string& text) {
    if (text.empty()) return std::nullopt;
    errno = 0;
    char* end = nullptr;
    const long long n = std::strtoll(text.c_str(), &end, 10);
    if (errno != 0 || end != text.c_str() + text.size()) return std::nullopt;
    return static_cast<int64_t>(n);
}

std::optional<uint64_t> ParseUint(const std::string& text) {
    if (text.empty() || text[0] < '0' || text[0] > '9') return std::nullopt;
    errno = 0;
    char* end = nullptr;
    const unsigned long long n = std::strtoull(text.c_str(), &end, 10);
    if (errno != 0 || end != text.c_str() + text.size()) return std::nullopt;
    return static_cast<uint64_t>(n);
}

std::optional<double> ParseNumber(const std::string& text) {
    if (text.empty()) return std::nullopt;
    // strtod honours the C locale; the server never changes it, and the wire uses '.' anyway.
    char* end = nullptr;
    const double n = std::strtod(text.c_str(), &end);
    if (end != text.c_str() + text.size() || n != n) return std::nullopt;
    return n;
}

bool ReadFile(const std::string& path, std::string* out) {
    std::ifstream in(path.c_str(), std::ios::binary);
    if (!in.is_open()) return false;
    std::ostringstream buffer;
    buffer << in.rdbuf();
    *out = buffer.str();
    return true;
}

bool AtomicWrite(const std::string& path, const std::string& content, bool owner_only) {
    const std::string tmp = path + ".tmp";
    {
        std::ofstream out(tmp.c_str(), std::ios::binary | std::ios::trunc);
        if (!out.is_open()) return false;
        out << content;
        if (!out.good()) return false;
    }
#ifdef _WIN32
    (void)owner_only;
    return MoveFileExA(tmp.c_str(), path.c_str(), MOVEFILE_REPLACE_EXISTING) != 0;
#else
    if (owner_only) chmod(tmp.c_str(), S_IRUSR | S_IWUSR);
    return std::rename(tmp.c_str(), path.c_str()) == 0;
#endif
}

bool PathExists(const std::string& path) {
    struct stat info;
    return stat(path.c_str(), &info) == 0;
}

bool MakeDirs(const std::string& dir) {
    for (size_t i = 1; i <= dir.size(); ++i) {
        if (i != dir.size() && dir[i] != '/' && dir[i] != '\\') continue;
        const std::string part = dir.substr(0, i);
        if (part.empty() || part.back() == ':' || PathExists(part)) continue;
#ifdef _WIN32
        if (_mkdir(part.c_str()) != 0 && errno != EEXIST) return false;
#else
        if (mkdir(part.c_str(), 0755) != 0 && errno != EEXIST) return false;
#endif
    }
    return true;
}

std::string DirName(const std::string& path) {
    const size_t at = path.find_last_of("/\\");
    return at == std::string::npos ? std::string() : path.substr(0, at);
}

}  // namespace flute
