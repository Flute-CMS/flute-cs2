#include "core/config.h"
#include "temp.h"

#include <doctest.h>

using namespace flute;

namespace {

const Json kDefaults = {{"language", "en"}, {"limit", 3}};

Json Read(const std::string& path) {
    std::string text;
    ReadFile(path, &text);
    return ParseJson(text).value_or(Json());
}

std::string Fresh(const std::string& name, const std::string& language = "en") {
    const std::string path = test::TempPath(name);
    Config c;
    c.token = "flute_srv_x";
    c.language = language;
    SaveConfig(path, c);
    return path;
}

}  // namespace

TEST_CASE("a missing module section is written with the defaults and speaks the language of the connection") {
    const std::string path = Fresh("modules_defaults.json", "ru");
    const auto settings = LoadModuleSection(path, "reports", kDefaults);
    REQUIRE(settings);
    CHECK(Str(*settings, "language") == std::optional<std::string>("ru"));
    CHECK(Int(*settings, "limit") == std::optional<int64_t>(3));
    CHECK(Dump(Read(path)["reports"]) == R"({"enabled":true,"limit":3})");
    CHECK(Str(Read(path), "token") == std::optional<std::string>("flute_srv_x"));
}

TEST_CASE("a module switched off stays off") {
    const std::string path = Fresh("modules_off.json");
    CHECK(LoadModuleSection(path, "stats", Json::object()));
    CHECK(Bool(Read(path)["stats"], "enabled") == std::optional<bool>(true));

    Json root = Read(path);
    root["stats"]["enabled"] = false;
    AtomicWrite(path, Dump(root), true);
    CHECK_FALSE(LoadModuleSection(path, "stats", Json::object()));
}

TEST_CASE("setup saving the config keeps every module section") {
    const std::string path = Fresh("modules_setup.json");
    LoadModuleSection(path, "reports", kDefaults);
    std::string error;
    Config c = LoadConfig(path, &error);
    c.url = "https://other.test";
    SaveConfig(path, c);
    CHECK(Int(Read(path)["reports"], "limit") == std::optional<int64_t>(3));
    CHECK(Str(Read(path), "url") == std::optional<std::string>("https://other.test"));
}

TEST_CASE("a broken config is left alone and the module runs on defaults") {
    const std::string path = test::TempPath("modules_broken.json");
    AtomicWrite(path, "{ broken", false);
    const auto settings = LoadModuleSection(path, "reports", kDefaults);
    REQUIRE(settings);
    CHECK(Int(*settings, "limit") == std::optional<int64_t>(3));
    std::string text;
    ReadFile(path, &text);
    CHECK(text == "{ broken");
}
