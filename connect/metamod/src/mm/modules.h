// The modules built into the plugin (modules/*/metamod/plugin.cpp). The bridge starts each one whose
// section of config.json lets it, once cs2-menus and the connector are there, and stops it on unload.
// Start takes the module's settings and the path of its state file. All on the game thread.
#pragma once

#include "core/util.h"

#include <string>

namespace flute::modules {

namespace stats {
Json Defaults();
void Start(const Json& settings, const std::string& state_path);
void Stop();
void Tick();
}  // namespace stats

namespace sanctions {
Json Defaults();
void Start(const Json& settings, const std::string& state_path);
void Stop();
void Tick();
}  // namespace sanctions

namespace reports {
Json Defaults();
void Start(const Json& settings, const std::string& state_path);
void Stop();
void Tick();
}  // namespace reports

namespace privileges {
Json Defaults();
void Start(const Json& settings, const std::string& state_path);
void Stop();
void Tick();
}  // namespace privileges

}  // namespace flute::modules
