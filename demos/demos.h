#ifndef _INCLUDE_METAMOD_SOURCE_STUB_PLUGIN_H_
#define _INCLUDE_METAMOD_SOURCE_STUB_PLUGIN_H_

#include <ISmmPlugin.h>
#include "utlvector.h"
#include "ehandle.h"
#include <engine2/isource2server.h>
#include <engine2/ivengineserver2.h>
#include <entity2/entitysystem.h>
#include "igameevents.h"
#include <steam/steam_gameserver.h>
#include "vector.h"
#include <deque>
#include <functional>
#include <utlstring.h>
#include <tier0/keyvalues.h>
#include "CGameRules.h"
#include "CTeam.h"
#include "CCSPlayerController.h"
#include "include/menus.h"

class Demos final : public ISmmPlugin, public IMetamodListener
{
public:
	bool Load(PluginId id, ISmmAPI* ismm, char* error, size_t maxlen, bool late);
	bool Unload(char* error, size_t maxlen);
	void AllPluginsLoaded();
private:
	const char* GetAuthor();
	const char* GetName();
	const char* GetDescription();
	const char* GetURL();
	const char* GetLicense();
	const char* GetVersion();
	const char* GetDate();
	const char* GetLogTag();
public:
	KHook::Return<void> OnGameServerSteamAPIActivated(IServerGameDLL* pThis);
	KHook::Return<void> GameFrame(IServerGameDLL* pThis, bool simulating, bool bFirstTick, bool bLastTick);
	KHook::Return<bool> SetClientListening(IVEngineServer2* pThis, CPlayerSlot iReceiver, CPlayerSlot iSender, bool bListen);
};

#endif //_INCLUDE_METAMOD_SOURCE_STUB_PLUGIN_H_
