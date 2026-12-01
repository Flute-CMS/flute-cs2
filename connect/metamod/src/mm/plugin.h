#pragma once

#include <ISmmPlugin.h>

#include "version_gen.h"

// No engine hooks of our own: every engine touchpoint (commands, chat, events, timers, menus,
// player info) goes through cs2-menus `utils`, which already hooks all of it for every Pisex
// plugin. That keeps this plugin independent of SourceHook vs KHook - see README.md.
class FlutePlugin final : public ISmmPlugin, public IMetamodListener {
public:
    bool Load(PluginId id, ISmmAPI* ismm, char* error, size_t maxlen, bool late) override;
    bool Unload(char* error, size_t maxlen) override;
    void AllPluginsLoaded() override;
    // IMetamodListener: extension plugins ask for FLUTE_CONNECT_INTERFACE here.
    void* OnMetamodQuery(const char* iface, int* ret) override;

    const char* GetAuthor() override { return PLUGIN_AUTHOR; }
    const char* GetName() override { return PLUGIN_DISPLAY_NAME; }
    const char* GetDescription() override { return PLUGIN_DESCRIPTION; }
    const char* GetURL() override { return PLUGIN_URL; }
    const char* GetLicense() override { return PLUGIN_LICENSE; }
    const char* GetVersion() override { return PLUGIN_FULL_VERSION; }
    const char* GetDate() override { return __DATE__; }
    const char* GetLogTag() override { return PLUGIN_LOGTAG; }
};

extern FlutePlugin g_FlutePlugin;

PLUGIN_GLOBALVARS();
