#include "core/text.h"

#include "core/util.h"

#include <algorithm>
#include <cctype>
#include <cstdio>

namespace flute {
namespace {

bool IsSpace(char c) { return c == ' ' || c == '\t' || c == '\r' || c == '\n' || c == '\v' || c == '\f'; }

// {token} scanner shared by placeholders ([a-z0-9_]) and chat colours ([a-zA-Z]).
template <typename Accept, typename Replace>
std::string ReplaceTokens(const std::string& text, Accept accept, Replace replace) {
    std::string out;
    out.reserve(text.size());
    size_t i = 0;
    while (i < text.size()) {
        if (text[i] == '{') {
            size_t j = i + 1;
            while (j < text.size() && accept(text[j])) ++j;
            if (j > i + 1 && j < text.size() && text[j] == '}') {
                const std::string name = text.substr(i + 1, j - i - 1);
                std::string replacement;
                if (replace(name, &replacement)) out += replacement;
                else out.append(text, i, j - i + 1);
                i = j + 1;
                continue;
            }
        }
        out += text[i++];
    }
    return out;
}

bool PlaceholderChar(char c) { return (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_'; }
bool ColourChar(char c) { return std::isalpha(static_cast<unsigned char>(c)) != 0; }

const std::map<std::string, char, ILess>& Colours() {
    static const std::map<std::string, char, ILess> table = {
        {"default", '\x01'}, {"white", '\x01'}, {"darkred", '\x02'}, {"team", '\x03'}, {"green", '\x04'},
        {"lightgreen", '\x05'}, {"olive", '\x05'}, {"lime", '\x06'}, {"red", '\x07'}, {"grey", '\x08'},
        {"gray", '\x08'}, {"yellow", '\x09'}, {"silver", '\x0A'}, {"bluegrey", '\x0A'}, {"blue", '\x0B'},
        {"lightblue", '\x0B'}, {"darkblue", '\x0C'}, {"purple", '\x0E'}, {"magenta", '\x0E'},
        {"lightred", '\x0F'}, {"gold", '\x10'}, {"orange", '\x10'},
    };
    return table;
}

struct PhraseText {
    const char* en;
    const char* ru;
    const char* uk;
};

const std::map<std::string, PhraseText>& Phrases() {
    static const std::map<std::string, PhraseText> table = {
        {"not_configured", {"The server is not connected to the site yet.", "Сервер ещё не подключён к сайту.", "Сервер ще не підключено до сайту."}},
        {"site_unreachable", {"The site is unreachable, try again later.", "Сайт недоступен, попробуйте позже.", "Сайт недоступний, спробуйте пізніше."}},
        {"link_usage", {"Usage: !link CODE - take the code from your profile on the site.", "Использование: !link КОД - код возьмите в профиле на сайте.", "Як прив’язати: !link КОД. Код є у вашому профілі на сайті."}},
        {"link_ok_named", {"Account linked: {green}{0}{default}", "Аккаунт привязан: {green}{0}{default}", "Акаунт прив’язано: {green}{0}{default}"}},
        {"link_pending", {"Almost done: confirm the link on the site.", "Почти готово: подтвердите привязку на сайте.", "Майже готово: підтвердьте прив’язку в профілі на сайті."}},
        {"link_invalid", {"The code is wrong or expired - get a new one on the site.", "Код неверный или истёк - получите новый на сайте.", "Код неправильний або застарів. Візьміть новий на сайті."}},
        {"already_linked", {"This Steam account is already linked to another site account.", "Этот Steam-аккаунт уже привязан к другому аккаунту на сайте.", "Цей Steam-акаунт уже прив’язаний до іншого акаунта на сайті."}},
        {"balance", {"Balance: {green}{0}{default}", "Баланс: {green}{0}{default}", "Баланс: {green}{0}{default}"}},
        {"not_linked", {"Your account is not linked. Type !link CODE (code is in your profile on the site).", "Аккаунт не привязан. Введите !link КОД (код - в профиле на сайте).", "Акаунт не прив’язано. Введіть !link КОД (код є у профілі на сайті)."}},
        {"url", {"{0} {grey}(also printed to your console){default}", "{0} {grey}(продублировано в консоль){default}", "{0} {grey}(також виведено в консоль){default}"}},
        {"login_hint", {"Sign-in link, valid {0} s. Do not share it - it logs in as you.", "Ссылка для входа, действует {0} с. Никому не передавайте - она входит под вашим аккаунтом.", "Посилання для входу, діє {0} с. Нікому його не давайте: з ним входять у ваш акаунт."}},
        {"menu_disabled", {"The menu is turned off on this server.", "Меню на этом сервере отключено.", "Меню на цьому сервері вимкнено."}},
        {"menu_empty", {"The site has no menu for this server.", "Для этого сервера на сайте нет меню.", "Для цього сервера на сайті немає меню."}},
        {"confirm_yes", {"Yes", "Да", "Так"}},
        {"confirm_no", {"No", "Нет", "Ні"}},
        {"banned", {"You are banned from this server: {0}", "Вы забанены на этом сервере: {0}", "Вас забанено на цьому сервері: {0}"}},
        {"gagged", {"You cannot use chat: {0}", "Чат для вас заблокирован: {0}", "Чат для вас заблоковано: {0}"}},
        {"cooldown", {"Please wait a moment.", "Подождите немного.", "Зачекайте трохи."}},
        {"whitelist_denied", {"This server lets in whitelisted players only.", "Этот сервер пускает только по вайтлисту.", "Цей сервер пускає лише гравців з вайтлиста."}},
        {"whitelist_site_down", {"The site is unreachable, so the whitelist cannot let you in now. Try again later.", "Сайт недоступен, вайтлист сейчас не может вас пустить. Попробуйте позже.", "Сайт недоступний, тому вайтлист зараз не може вас пустити. Спробуйте пізніше."}},
        {"settings_entry", {"Site settings", "Настройки сайта", "Налаштування сайту"}},
    };
    return table;
}

// days since 1970-01-01 for a proleptic Gregorian date (H. Hinnant's days_from_civil).
int64_t DaysFromCivil(int64_t y, unsigned m, unsigned d) {
    y -= m <= 2;
    const int64_t era = (y >= 0 ? y : y - 399) / 400;
    const unsigned yoe = static_cast<unsigned>(y - era * 400);
    const unsigned doy = (153 * (m + (m > 2 ? -3 : 9)) + 2) / 5 + d - 1;
    const unsigned doe = yoe * 365 + yoe / 4 - yoe / 100 + doy;
    return era * 146097 + static_cast<int64_t>(doe) - 719468;
}

bool Digits(const std::string& s, size_t at, size_t n, int* out) {
    if (at + n > s.size()) return false;
    int v = 0;
    for (size_t i = at; i < at + n; ++i) {
        if (s[i] < '0' || s[i] > '9') return false;
        v = v * 10 + (s[i] - '0');
    }
    *out = v;
    return true;
}

}  // namespace

bool ILess::operator()(const std::string& a, const std::string& b) const {
    const size_t n = a.size() < b.size() ? a.size() : b.size();
    for (size_t i = 0; i < n; ++i) {
        const int x = std::tolower(static_cast<unsigned char>(a[i]));
        const int y = std::tolower(static_cast<unsigned char>(b[i]));
        if (x != y) return x < y;
    }
    return a.size() < b.size();
}

std::string Lower(std::string s) {
    for (char& c : s) c = char(std::tolower(static_cast<unsigned char>(c)));
    return s;
}

bool StartsWithI(const std::string& s, const std::string& prefix) {
    return s.size() >= prefix.size() && Lower(s.substr(0, prefix.size())) == Lower(prefix);
}

std::string Trim(const std::string& s) {
    size_t b = 0, e = s.size();
    while (b < e && IsSpace(s[b])) ++b;
    while (e > b && IsSpace(s[e - 1])) --e;
    return s.substr(b, e - b);
}

// ---- SteamID ----

constexpr uint64_t kSteamBase = 76561197960265728ULL;

uint32_t AccountId(uint64_t steam_id64) { return static_cast<uint32_t>(steam_id64 - kSteamBase); }

std::string Steam2(uint64_t steam_id64) {
    const uint32_t account = AccountId(steam_id64);
    return "STEAM_1:" + std::to_string(account & 1) + ":" + std::to_string(account >> 1);
}

std::string Steam3(uint64_t steam_id64) { return "[U:1:" + std::to_string(AccountId(steam_id64)) + "]"; }

// ---- placeholders ----

Values PlayerValues(uint64_t steam_id, const OnlinePlayer* online) {
    Values v = {
        {"steamid", std::to_string(steam_id)},
        {"steam2", Steam2(steam_id)},
        {"steam32", Steam3(steam_id)},
        {"accountid", std::to_string(AccountId(steam_id))},
    };
    if (online != nullptr) {
        v["slot"] = std::to_string(online->slot);
        v["userid"] = std::to_string(online->userid);
        v["name"] = online->name;
        v["player"] = online->name;
        v["online"] = "";
    }
    return v;
}

std::string ApplyPlaceholders(const std::string& text, const Values& values) {
    return ReplaceTokens(text, PlaceholderChar, [&](const std::string& name, std::string* out) {
        const auto it = values.find(name);
        if (it == values.end()) return false;
        *out = SanitizeArg(it->second);
        return true;
    });
}

std::vector<std::string> Unresolved(const std::string& text, const Values& values) {
    std::vector<std::string> names;
    ReplaceTokens(text, PlaceholderChar, [&](const std::string& name, std::string*) {
        if (values.count(name) > 0) return false;
        bool seen = false;
        for (const auto& n : names) seen = seen || n == name;
        if (!seen) names.push_back(name);
        return false;
    });
    return names;
}

bool NeedsOnline(const std::vector<std::string>& unresolved) {
    for (const auto& p : unresolved)
        if (p == "slot" || p == "userid" || p == "online") return true;
    return false;
}

std::string SanitizeArg(const std::string& value) {
    std::string s;
    s.reserve(value.size());
    for (size_t i = 0; i < value.size(); ++i) {
        const unsigned char c = static_cast<unsigned char>(value[i]);
        if (c == '"' || c == ';' || c == '\'' || c == '\\' || c == '{' || c == '}' || c < 0x20 || c == 0x7F) continue;
        // C1 control characters (U+0080..U+009F) arrive as 0xC2 0x80..0x9F in UTF-8.
        if (c == 0xC2 && i + 1 < value.size() && (static_cast<unsigned char>(value[i + 1]) & 0xE0) == 0x80) {
            ++i;
            continue;
        }
        s += char(c);
    }
    // `//` starts a console comment that would swallow the rest of the line.
    for (size_t at; (at = s.find("//")) != std::string::npos;) s.erase(at, 1);
    return Trim(s);
}

std::string SiteText(const std::string& text, size_t max) {
    std::string out;
    size_t units = 0;
    bool space = false;
    for (size_t i = 0; i < text.size();) {
        const unsigned char c = static_cast<unsigned char>(text[i]);
        const size_t len = c < 0x80 ? 1 : (c >> 5) == 0x6 ? 2 : (c >> 4) == 0xE ? 3 : (c >> 3) == 0x1E ? 4 : 1;
        const bool c1 = c == 0xC2 && i + 1 < text.size() && (static_cast<unsigned char>(text[i + 1]) & 0xE0) == 0x80;
        if (c <= 0x20 || c == 0x7F || c1) {
            space = !out.empty();
            i += c1 ? 2 : 1;
            continue;
        }
        const size_t need = (len == 4 ? 2 : 1) + (space ? 1 : 0);
        if (units + need > max) break;
        if (space) out += ' ';
        space = false;
        out.append(text, i, std::min(len, text.size() - i));
        units += need;
        i += len;
    }
    return out;
}

// ---- chat ----

std::string ChatRender(const std::string& text) {
    const std::string out = ReplaceTokens(text, ColourChar, [](const std::string& name, std::string* r) {
        const auto it = Colours().find(name);
        if (it == Colours().end()) return false;
        *r = std::string(1, it->second);
        return true;
    });
    // The engine swallows a colour code at the very start of a message, so "{green}[Flute]" would
    // come out white - hence the leading space.
    return !out.empty() && static_cast<unsigned char>(out[0]) < ' ' ? " " + out : out;
}

std::string ChatStrip(const std::string& text) {
    const std::string tokens = ReplaceTokens(text, ColourChar, [](const std::string& name, std::string* r) {
        r->clear();
        return Colours().count(name) > 0;
    });
    std::string out;
    for (char c : tokens)
        if (static_cast<unsigned char>(c) >= ' ' || c == '\n') out += c;
    return out;
}

std::string HtmlEncode(const std::string& text) {
    std::string out;
    for (char c : text) {
        switch (c) {
            case '&': out += "&amp;"; break;
            case '<': out += "&lt;"; break;
            case '>': out += "&gt;"; break;
            case '"': out += "&quot;"; break;
            case '\'': out += "&#39;"; break;
            default: out += c;
        }
    }
    return out;
}

// ---- command guard ----

const std::vector<std::string> kAlwaysBlocked = {
    "alias", "exec", "execifexists", "bind", "sv_cheats", "rcon_password", "rcon",
    "plugin_load", "plugin_unload", "meta", "css_plugins", "sw",
    "css_flute_setup", "sw_flute_setup", "mm_flute_setup",
};

namespace {

// The engine's tokenizer (CUtlBuffer::ParseToken) ends a token at any byte up to the space, at a
// quote and at the break set {}()':, and skips a // comment: `exec"x"`, `quit(` and `quit<VT>` all
// run the first word. Byte for byte the same as CommandGuard.Normalize on the C# side.
bool BreaksToken(unsigned char c) {
    return c <= 0x20 || c == 0x7F || c == '"' || c == '{' || c == '}' || c == '(' || c == ')' || c == '\'' || c == ':';
}

std::string NormalizeStatement(const std::string& line, size_t start, size_t end) {
    const size_t comment = line.find("//", start);
    if (comment < end) end = comment;
    std::string statement;
    bool space = false;
    for (size_t i = start; i < end; ++i) {
        const unsigned char c = static_cast<unsigned char>(line[i]);
        if (BreaksToken(c)) {
            space = !statement.empty();
            continue;
        }
        if (space) statement += ' ';
        space = false;
        statement += char(c >= 'A' && c <= 'Z' ? c + 32 : c);
    }
    return statement;
}

}  // namespace

std::optional<std::string> FindBlocked(const std::string& line, const std::vector<std::string>& blacklist) {
    std::vector<std::string> rules;
    for (const auto* list : {&blacklist, &kAlwaysBlocked})
        for (const auto& b : *list) {
            const std::string r = NormalizeStatement(b, 0, b.size());
            if (!r.empty()) rules.push_back(r);
        }

    size_t start = 0;
    while (start <= line.size()) {
        size_t end = line.find_first_of(";\n\r", start);
        if (end == std::string::npos) end = line.size();

        const std::string statement = NormalizeStatement(line, start, end);
        for (const auto& rule : rules)
            if (statement == rule || statement.compare(0, rule.size() + 1, rule + " ") == 0) return rule;
        start = end + 1;
    }
    return std::nullopt;
}

// ---- phrases ----

std::string SiteLocale(const std::string& language) {
    return StartsWithI(language, "uk") || StartsWithI(language, "ua") ? "uk" : language;
}

std::string Phrase(const std::string& language, const std::string& key, const std::vector<std::string>& args) {
    const auto it = Phrases().find(key);
    if (it == Phrases().end()) return key;
    const std::string locale = SiteLocale(language);
    std::string text = locale == "uk" ? it->second.uk : StartsWithI(locale, "ru") ? it->second.ru : it->second.en;
    for (size_t i = 0; i < args.size(); ++i) {
        const std::string marker = "{" + std::to_string(i) + "}";
        for (size_t at = 0; (at = text.find(marker, at)) != std::string::npos; at += args[i].size())
            text.replace(at, marker.size(), args[i]);
    }
    return text;
}

// ---- time ----

std::string IsoTime(int64_t unix_seconds) {
    // Civil-from-days (Howard Hinnant): no gmtime, which is not thread-safe and differs per platform.
    const int64_t days = unix_seconds >= 0 ? unix_seconds / 86400 : (unix_seconds - 86399) / 86400;
    const int64_t rem = unix_seconds - days * 86400;
    const int64_t z = days + 719468;
    const int64_t era = (z >= 0 ? z : z - 146096) / 146097;
    const int64_t doe = z - era * 146097;
    const int64_t yoe = (doe - doe / 1460 + doe / 36524 - doe / 146096) / 365;
    const int64_t doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
    const int64_t mp = (5 * doy + 2) / 153;
    const int64_t d = doy - (153 * mp + 2) / 5 + 1;
    const int64_t m = mp < 10 ? mp + 3 : mp - 9;
    const int64_t y = yoe + era * 400 + (m <= 2 ? 1 : 0);
    // Room for six full-width numbers: gcc rejects a buffer the worst case would not fit (-Wformat-truncation).
    char buffer[128];
    std::snprintf(buffer, sizeof(buffer), "%04lld-%02lld-%02lldT%02lld:%02lld:%02lldZ", static_cast<long long>(y),
                  static_cast<long long>(m), static_cast<long long>(d), static_cast<long long>(rem / 3600),
                  static_cast<long long>(rem % 3600 / 60), static_cast<long long>(rem % 60));
    return buffer;
}

std::optional<int64_t> ParseTime(const std::string& raw) {
    const std::string s = Trim(raw);
    if (const auto unix = ParseInt(s)) return unix;

    int y, mo, d, h = 0, mi = 0, se = 0;
    if (!Digits(s, 0, 4, &y) || s.size() < 10 || s[4] != '-' || !Digits(s, 5, 2, &mo) || s[7] != '-' || !Digits(s, 8, 2, &d))
        return std::nullopt;
    if (mo < 1 || mo > 12 || d < 1 || d > 31) return std::nullopt;

    size_t i = 10;
    if (i < s.size() && (s[i] == 'T' || s[i] == 't' || s[i] == ' ')) {
        if (!Digits(s, i + 1, 2, &h) || s.size() < i + 6 || s[i + 3] != ':' || !Digits(s, i + 4, 2, &mi))
            return std::nullopt;
        i += 6;
        if (i < s.size() && s[i] == ':') {
            if (!Digits(s, i + 1, 2, &se)) return std::nullopt;
            i += 3;
        }
        if (i < s.size() && (s[i] == '.' || s[i] == ',')) {
            ++i;
            while (i < s.size() && s[i] >= '0' && s[i] <= '9') ++i;
        }
    }

    int64_t offset = 0;  // no zone = UTC, like the C# side (AssumeUniversal)
    if (i < s.size() && (s[i] == 'Z' || s[i] == 'z')) {
        ++i;
    } else if (i < s.size() && (s[i] == '+' || s[i] == '-')) {
        int oh, om = 0;
        if (!Digits(s, i + 1, 2, &oh)) return std::nullopt;
        size_t j = i + 3;
        if (j < s.size() && s[j] == ':') ++j;
        if (j < s.size()) {
            if (!Digits(s, j, 2, &om)) return std::nullopt;
            j += 2;
        }
        offset = (s[i] == '-' ? -1 : 1) * (oh * 3600 + om * 60);
        i = j;
    }
    if (i != s.size() || h > 23 || mi > 59 || se > 60) return std::nullopt;

    return DaysFromCivil(y, unsigned(mo), unsigned(d)) * 86400 + h * 3600 + mi * 60 + se - offset;
}

}  // namespace flute
