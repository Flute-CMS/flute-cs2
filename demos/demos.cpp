#include <stdio.h>
#include <ctime>
#include <vector>
#include <deque>
#include <string>
#include <memory>
#include <cstdint>
#include <cstring>
#include <cerrno>
#include <atomic>
#include <array>
#include <chrono>
#include <sys/stat.h>
#ifdef _WIN32
// The MSVC CRT has stat, _mkdir and _unlink but no dirent: the one directory scan gets a _findfirst shim.
#include <direct.h>
#include <io.h>
#define S_ISDIR(m) (((m) & _S_IFMT) == _S_IFDIR)
#define mkdir(path, mode) _mkdir(path)
#define unlink _unlink
struct dirent { char d_name[260]; };
struct DIR { intptr_t handle; _finddata_t data; bool first; dirent ent; };
static DIR* opendir(const char* dir)
{
	DIR* d = new DIR;
	d->handle = _findfirst((std::string(dir) + "/*").c_str(), &d->data);
	if (d->handle == -1) { delete d; return nullptr; }
	d->first = true;
	return d;
}
static dirent* readdir(DIR* d)
{
	if (!d->first && _findnext(d->handle, &d->data) != 0) return nullptr;
	d->first = false;
	snprintf(d->ent.d_name, sizeof(d->ent.d_name), "%s", d->data.name);
	return &d->ent;
}
static void closedir(DIR* d)
{
	_findclose(d->handle);
	delete d;
}
#else
#include <dirent.h>
#include <unistd.h>
#endif

// Before any SDK header: on Windows tier0 defines snprintf as _snprintf, which breaks std::snprintf inside json.hpp.
#include <nlohmann/json.hpp>

#include "demos.h"
#include "flute_api.h"
#include "link_signature.h"
#include "metamod_oslink.h"
#include "schemasystem/schemasystem.h"
#include <engine2/igameresourceservice.h>
#include <interfaces/interfaces.h>

using json = nlohmann::json;
using clk  = std::chrono::steady_clock;

struct FileCloser {
	void operator()(FILE* file) const
	{
		if (file) fclose(file);
	}
};

using FileHandle = std::unique_ptr<FILE, FileCloser>;

static FileHandle OpenFile(const char* path, const char* mode)
{
	return FileHandle(fopen(path, mode));
}

static int64_t UnixTimeNow()
{
	return static_cast<int64_t>(std::time(nullptr));
}

// hl2sdk's public/tier0/utlstringtoken.h declares this as PLATFORM_INTERFACE
// (imported from tier0) and the inline CUtlStringToken ctor reads it. Current
// CS2 builds no longer export the global from libtier0.so, so dlopen fails with
// "undefined symbol: g_bUpdateStringTokenDatabase". Provide it here: false is
// the normal production value (no stringtokendatabase.txt bookkeeping).
bool g_bUpdateStringTokenDatabase = false;

Demos g_Demos;
PLUGIN_EXPOSE(Demos, g_Demos);
IVEngineServer2* engine = nullptr;
CGameEntitySystem* g_pGameEntitySystem = nullptr;
CEntitySystem* g_pEntitySystem = nullptr;
CGlobalVars *gpGlobals = nullptr;

ISteamHTTP *g_http = nullptr;
bool g_bSteamReady = false;
std::atomic<bool> g_bUnloading{false};

json g_hMetaInfo;
json g_hRound;
// Players and score as last seen while the map was alive.
json g_hPlayers = json::array();

IUtilsApi* g_pUtils;

int g_iCTScore = 0;
int g_iTScore = 0;

std::string g_szURL;
std::string g_szKey;
bool g_bVoiceCapture = true;
bool g_bVoicePrivacyNotice = true;
bool g_bSourceTVPrepared = false;

// ---------------------------------------------------------------------------
// Tunables
// ---------------------------------------------------------------------------
static constexpr size_t   kChunkSize          = 2 * 1024 * 1024; // 2 MiB
static constexpr uint32_t kHttpNetTimeoutSec  = 30;
static constexpr uint32_t kHttpAbsTimeoutMs   = 120 * 1000;      // 2 min hard cap per request
static constexpr int      kMaxRetriesPerStep  = 5;
static constexpr int      kRetryRoundPauseSec = 120;
static constexpr int      kQueueWarnThreshold = 5;
static constexpr int      kQueueHardCap       = 64;
// The engine flushes and closes the .dem a moment AFTER tv_stoprecord returns.
// Wait for the size to hold steady before uploading (see EnqueueWhenClosed).
static constexpr int      kSettleStableSamples = 3;
static constexpr int64_t  kSettleSampleMs      = 250;
// 30s was not enough: when the stop coincides with a `changelevel`, the engine
// only closes the demo after the next map has finished loading, so the poll
// timed out on a still-empty file and logged "missing or empty after stop".
// The job survived (ScanPending resumed it on the next plugin load), but the
// upload was needlessly deferred to a restart.
static constexpr int64_t  kSettleTimeoutMs     = 180000;
static constexpr int64_t  kVoiceParticipantRefreshSec = 2;
static constexpr size_t   kTrackedSlots        = 256;
// Backoff schedule (seconds) — extended on each retry, capped by table length.
static constexpr int      kBackoffSec[]       = { 2, 5, 15, 30, 60 };

std::array<int64_t, kTrackedSlots> g_iVoiceParticipantLastSeen{};

KHook::Virtual<IServerGameDLL, void> g_hkSteamAPIActivated(
	&IServerGameDLL::GameServerSteamAPIActivated, &g_Demos, &Demos::OnGameServerSteamAPIActivated, nullptr);
KHook::Virtual<IVEngineServer2, bool, CPlayerSlot, CPlayerSlot, bool> g_hkSetClientListening(
	&IVEngineServer2::SetClientListening, &g_Demos, &Demos::SetClientListening, nullptr);
KHook::Virtual<IServerGameDLL, void, bool, bool, bool> g_hkGameFrame(
	&IServerGameDLL::GameFrame, &g_Demos, nullptr, &Demos::GameFrame);

// Repeating polls run from our own GameFrame hook, not by re-queuing through
// NextFrame: some utils builds drain NextFrame until the queue is empty, so a
// callback that re-queues itself spins the main thread until the engine
// watchdog kills the server. A poll returns true to run again next frame.
static std::vector<std::function<bool()>> g_framePolls;

static void PollEachFrame(std::function<bool()> fn)
{
	g_framePolls.push_back(std::move(fn));
}

// ---------------------------------------------------------------------------
// UTF-8 sanitizer — nlohmann::json::dump throws on invalid UTF-8.
// ---------------------------------------------------------------------------
static std::string SanitizeUtf8(const char* s)
{
	std::string out;
	if (!s) return out;
	out.reserve(strlen(s));
	const unsigned char* p = reinterpret_cast<const unsigned char*>(s);
	while (*p) {
		unsigned char c = *p;
		int extra = 0;
		uint32_t cp = 0;
		if (c < 0x80) { extra = 0; cp = c; }
		else if ((c & 0xE0) == 0xC0) { extra = 1; cp = c & 0x1F; }
		else if ((c & 0xF0) == 0xE0) { extra = 2; cp = c & 0x0F; }
		else if ((c & 0xF8) == 0xF0) { extra = 3; cp = c & 0x07; }
		else { ++p; continue; }

		bool ok = true;
		for (int i = 0; i < extra; ++i) {
			unsigned char n = p[1 + i];
			if ((n & 0xC0) != 0x80) { ok = false; break; }
			cp = (cp << 6) | (n & 0x3F);
		}
		if (!ok) { ++p; continue; }
		if (extra == 1 && cp < 0x80)   { p += 2; continue; }
		if (extra == 2 && cp < 0x800)  { p += 3; continue; }
		if (extra == 3 && (cp < 0x10000 || cp > 0x10FFFF)) { p += 4; continue; }
		out.append(reinterpret_cast<const char*>(p), 1 + extra);
		p += 1 + extra;
	}
	return out;
}

// ---------------------------------------------------------------------------
// Atomic file write (.tmp + rename) — never leaves a half-written .json on disk.
// ---------------------------------------------------------------------------
static bool WriteFileAtomic(const char* path, const std::string& body)
{
	std::string tmp = std::string(path) + ".tmp";
	FileHandle f = OpenFile(tmp.c_str(), "wb");
	if (!f) return false;
	size_t w = fwrite(body.data(), 1, body.size(), f.get());
	bool ok = (w == body.size());
	if (fflush(f.get()) != 0) ok = false;
#ifndef _WIN32
	if (fsync(fileno(f.get())) != 0) { /* best-effort */ }
#endif
	f.reset();
	if (!ok) { remove(tmp.c_str()); return false; }
	if (rename(tmp.c_str(), path) != 0) { remove(tmp.c_str()); return false; }
	return true;
}

// ---------------------------------------------------------------------------
// Demo directory — the engine's tv_record does NOT create missing directories,
// it just fails with "CDemoFile::Open: couldn't open file ... for writing".
// Create addons/data/demos up front so a fresh install records out of the box.
// ---------------------------------------------------------------------------
static bool EnsureDir(const char* path)
{
	struct stat st;
	if (stat(path, &st) == 0) return S_ISDIR(st.st_mode);
	if (mkdir(path, 0775) == 0) return true;
	return errno == EEXIST;
}

static bool EnsureDemoDir()
{
	char path[512];
	g_SMAPI->PathFormat(path, sizeof(path), "%s/addons/data", g_SMAPI->GetBaseDir());
	EnsureDir(path);
	g_SMAPI->PathFormat(path, sizeof(path), "%s/addons/data/demos", g_SMAPI->GetBaseDir());
	if (EnsureDir(path)) return true;
	if (g_pUtils) g_pUtils->ErrorLog("[Demos] cannot create demo dir %s (errno=%d)", path, errno);
	return false;
}

// ---------------------------------------------------------------------------
// Player helpers — read directly from CCSPlayerController (no Players API).
// ---------------------------------------------------------------------------
static json& EnsureArray(json& object, const char* key)
{
	json& value = object[key];
	if (value.is_null()) value = json::array();
	return value;
}

static bool IsValidClientSlot(int slot)
{
	if (slot < 0) return false;
	return !gpGlobals || slot < gpGlobals->maxClients;
}

static CCSPlayerController* PlayerControllerFromSlot(int slot)
{
	if (!IsValidClientSlot(slot)) return nullptr;
	return CCSPlayerController::FromSlot(slot);
}

static const char* PlayerTeamName(CCSPlayerController* ctrl)
{
	return ctrl && ctrl->m_iTeamNum() == 2 ? "T" : "CT";
}

static bool IsRealPlayer(int slot)
{
	if (!gpGlobals) return false;
	CCSPlayerController* ctrl = PlayerControllerFromSlot(slot);
	if (!ctrl) return false;
	if (ctrl->m_iConnected() != PlayerConnectedState::PlayerConnected) return false;
	if (ctrl->IsBot()) return false;
	return true;
}

static bool IsSourceTV(int slot)
{
	// SchemaEntity does not expose the HLTV flag on CCSPlayerController.
	// SourceTV/GOTV is a non-real receiver; forcing only non-real receivers keeps
	// normal player-to-player voice rules intact while ensuring TV records voice.
	return gpGlobals && slot >= 0 && slot < gpGlobals->maxClients && !IsRealPlayer(slot);
}

static std::string PlayerNameSafe(int slot)
{
	CCSPlayerController* ctrl = PlayerControllerFromSlot(slot);
	if (!ctrl) return {};
	return SanitizeUtf8(ctrl->GetPlayerName());
}

static uint64 PlayerSteamId(int slot)
{
	CCSPlayerController* ctrl = PlayerControllerFromSlot(slot);
	if (!ctrl) return 0;
	return ctrl->m_steamID();
}

static json PlayerReference(int slot)
{
	json player = json::object();
	player["name"] = PlayerNameSafe(slot);
	player["steamid64"] = std::to_string(PlayerSteamId(slot));
	return player;
}

static void RememberVoiceParticipant(int slot, bool force = false)
{
	if (!g_bVoiceCapture || g_hMetaInfo["demo_uuid"].is_null()) return;
	if (!IsRealPlayer(slot)) return;

	int64_t now = UnixTimeNow();
	if (!force && slot >= 0 && static_cast<size_t>(slot) < g_iVoiceParticipantLastSeen.size()) {
		if (now - g_iVoiceParticipantLastSeen[static_cast<size_t>(slot)] < kVoiceParticipantRefreshSec) {
			return;
		}
		g_iVoiceParticipantLastSeen[static_cast<size_t>(slot)] = now;
	}

	CCSPlayerController* ctrl = PlayerControllerFromSlot(slot);
	if (!ctrl) return;
	uint64 steam = ctrl->m_steamID();
	if (steam == 0) return;

	json& voice = g_hMetaInfo["voice"];
	if (voice.is_null()) voice = json::object();
	json& participants = EnsureArray(voice, "participants");

	std::string steamid = std::to_string(steam);
	std::string name = PlayerNameSafe(slot);
	const char* team = PlayerTeamName(ctrl);

	for (auto& participant : participants) {
		if (participant.value("steamid64", "") == steamid) {
			participant["name"] = name;
			participant["slot"] = slot;
			participant["team"] = team;
			participant["last_seen_time"] = now;
			return;
		}
	}

	json participant;
	participant["steamid64"] = steamid;
	participant["name"] = name;
	participant["slot"] = slot;
	participant["team"] = team;
	participant["first_seen_time"] = now;
	participant["last_seen_time"] = now;
	participants.push_back(std::move(participant));
}

static void CaptureVoiceParticipants()
{
	if (!gpGlobals || !g_bVoiceCapture || g_hMetaInfo["demo_uuid"].is_null()) return;
	for (int i = 0; i < gpGlobals->maxClients; ++i) {
		RememberVoiceParticipant(i, /*force=*/true);
	}
}

static void ApplySourceTVAutoConfig(bool force = false)
{
	if (!engine) return;
	if (g_bSourceTVPrepared && !force) return;

	// tv_record writes nothing while SourceTV is off, so these two go out with voice capture off too.
	engine->ServerCommand("tv_enable_dynamic 1\n");
	engine->ServerCommand("tv_enable 1\n");
	if (g_bVoiceCapture) {
		engine->ServerCommand("tv_relayvoice 1\n");
		engine->ServerCommand("tv_transmitall 1\n");
	}
	g_bSourceTVPrepared = true;
}

static void InitVoiceMetadata()
{
	g_iVoiceParticipantLastSeen.fill(0);

	if (!g_bVoiceCapture) {
		g_hMetaInfo["voice"] = {
			{ "enabled", false },
			{ "storage", "none" },
			{ "reason", "disabled_by_config" }
		};
		return;
	}

	g_hMetaInfo["voice"] = {
		{ "enabled", true },
		{ "storage", "embedded_in_sourcetv_demo" },
		{ "capture_source", "SourceTV/GOTV" },
		{ "sourcetv_listen_all", true },
		{ "server_auto_config", json::array({
			"tv_enable_dynamic 1",
			"tv_enable 1",
			"tv_relayvoice 1",
			"tv_transmitall 1"
		}) },
		{ "separation", {
			{ "stage", "postprocess_demo" },
			{ "speaker_key", "voice packet sender slot mapped through participants[].slot/steamid64" },
			{ "timing_key", "demo tick mapped to match timeline by the demo parser" },
			{ "recommended_output", "voice_segments[] grouped by steamid64 with start_tick/end_tick/start_seconds/end_seconds and audio path" }
		} },
		{ "playback_console", {
			{ "tv_listen_voice_indices", "-1" },
			{ "tv_listen_voice_indices_h", "-1" }
		} },
		{ "privacy_notice_required", g_bVoicePrivacyNotice },
		{ "participants", json::array() }
	};
	CaptureVoiceParticipants();
}

static void GetTeamScore()
{
	std::vector<CEntityInstance*> teams = UTIL_FindEntityByClassnameAll("cs_team_manager");
	for (auto* e : teams) {
		CTeam* pTeam = (CTeam*)e;
		if (!pTeam) continue;
		if      (pTeam->m_iTeamNum() == 3) g_iCTScore = pTeam->m_iScore();
		else if (pTeam->m_iTeamNum() == 2) g_iTScore  = pTeam->m_iScore();
	}
}

// UUID — int64 monotonic-ish: time*1e6 + counter. Survives restarts collision-free
// for any realistic call rate, and never overflows int63.
static uint64_t GenerateUUID()
{
	static uint64_t s_counter = 0;
	uint64_t t = static_cast<uint64_t>(UnixTimeNow());
	return t * 1000000ULL + (++s_counter % 1000000ULL);
}

static void Observe()
{
	if (!gpGlobals) return;
	GetTeamScore();
	json players = json::array();

	for (int i = 0; i < gpGlobals->maxClients; ++i) {
		if (!IsRealPlayer(i)) continue;

		CCSPlayerController* ctrl = PlayerControllerFromSlot(i);
		if (!ctrl) continue;
		CCSPlayerController_ActionTrackingServices* ats = ctrl->m_pActionTrackingServices();
		if (!ats) continue;

		json playerInfo = PlayerReference(i);
		playerInfo["team"] = PlayerTeamName(ctrl);

		json data = json::object();
		// Schema accessors are non-const; can't bind via `const auto&`.
		data["kills"]            = ats->m_matchStats().m_iKills();
		data["deaths"]           = ats->m_matchStats().m_iDeaths();
		data["assists"]          = ats->m_matchStats().m_iAssists();
		data["damage"]           = ats->m_matchStats().m_iDamage();
		data["equipment_value"]  = ats->m_matchStats().m_iEquipmentValue();
		data["money_saved"]      = ats->m_matchStats().m_iMoneySaved();
		data["kill_reward"]      = ats->m_matchStats().m_iKillReward();
		data["live_time"]        = ats->m_matchStats().m_iLiveTime();
		data["headshot_kills"]   = ats->m_matchStats().m_iHeadShotKills();
		data["objective"]        = ats->m_matchStats().m_iObjective();
		data["cash_earned"]      = ats->m_matchStats().m_iCashEarned();
		data["utility_damage"]   = ats->m_matchStats().m_iUtilityDamage();
		data["enemies_flashed"]  = ats->m_matchStats().m_iEnemiesFlashed();
		playerInfo["data"] = std::move(data);

		players.push_back(std::move(playerInfo));
		RememberVoiceParticipant(i);
	}
	g_hPlayers = std::move(players);
}

static void FlushCurrentRound()
{
	// A round is kept once it ended (round_end/warmup_end set "winner") or saw a
	// kill or a chat line — not only when it had kills, which silently dropped
	// kill-less rounds from rounds[]. Only the empty round right after tv_record
	// is skipped. is_object()/empty() read without inserting a null key.
	if (!g_hRound.is_object() || g_hRound.empty()) return;
	g_hRound["players"] = g_hPlayers;
	g_hRound["time"] = UnixTimeNow();
	g_hMetaInfo["rounds"].push_back(g_hRound);
	g_hRound = json::object();
}

// ===========================================================================
// HTTP upload pipeline — single state machine on the main thread.
//
// Per-job lifecycle:
//   Init  -> Chunk[0..N-1] -> Complete -> Done
//
// Each step is retried on failure with exponential backoff (kBackoffSec).
// Retries are scheduled via NextFrame polling against steady_clock — no extra
// timer tracking required.
//
// All HTTP calls happen on the main thread because ISteamHTTP is not
// thread-safe. Steam dispatches the HTTPRequestCompleted callback on the main
// thread as well, so CCallResult is safe.
//
// Persistence: every started recording writes <uuid>.json to disk. On plugin
// load, ScanPending() walks the demo dir, finds <uuid>.dem + <uuid>.json
// pairs, and re-enqueues uploads. Successful Complete deletes the .dem; the
// .json is kept as a historical record.
// ===========================================================================
namespace upload {

struct Job {
	std::string url_base;
	std::string token;
	std::string nonce;         // of the request in flight: its answer must be signed for it
	std::string request_body;  // kept until the request is done
	std::string demo_uuid;
	std::string demo_path;
	std::string json_payload;
	int64_t total_size = 0;

	FileHandle src;
	int chunk_index = 0;
	std::vector<uint8_t> buffer;
	HTTPRequestHandle hReq = INVALID_HTTPREQUEST_HANDLE;
	CCallResult<Job, HTTPRequestCompleted_t> call;

	enum class Stage { Init, Chunk, Complete, Done } stage = Stage::Init;
	int retry_count = 0;
	bool retry_waiting = false;
	int64_t bytes_uploaded = 0;
	clk::time_point started_at;

	// Demo file is removed only on a clean Complete (see Finish).
	~Job() = default;

	void Start();
	void RunCurrentStep();
	void StepInit();
	void StepChunk();
	void StepComplete();
	bool Send(const std::string& url, const char* content_type, std::string body);
	void OnHttpDone(HTTPRequestCompleted_t* res, bool ioFailure);
	void Release();
	void ScheduleRetry(const char* why, int statusCode);
	void Fail(const char* why);
	const char* StageName() const;
};

static std::deque<std::unique_ptr<Job>> g_jobs;
static bool g_running = false;
static bool g_pending_tick = false;
static clk::time_point g_retry_at;

static void Pump();
static void ArmTick();

static void Enqueue(std::unique_ptr<Job> job)
{
	if (g_jobs.size() >= static_cast<size_t>(kQueueHardCap)) {
		g_pUtils->ErrorLog("[Demos] upload queue at hard cap (%d) — job uuid=%s queued anyway, demos dir may bloat",
		                   kQueueHardCap, job->demo_uuid.c_str());
	} else if (g_jobs.size() >= static_cast<size_t>(kQueueWarnThreshold)) {
		Msg("[Demos] upload backlog: %zu jobs queued\n", g_jobs.size() + 1);
	}
	g_jobs.push_back(std::move(job));
	if (!g_running) Pump();
}

static void Pump()
{
	if (g_running || g_jobs.empty()) return;
	g_running = true;
	g_jobs.front()->started_at = clk::now();
	g_jobs.front()->Start();
}

static void FinishNow(bool keepDemo)
{
	if (g_jobs.empty()) { g_running = false; return; }
	auto& job = g_jobs.front();
	auto elapsed = std::chrono::duration_cast<std::chrono::seconds>(clk::now() - job->started_at).count();
	if (!keepDemo) {
		// Successful upload: drop the .dem (json record stays).
		remove(job->demo_path.c_str());
		Msg("[Demos] upload OK uuid=%s bytes=%lld in %llds (chunks=%d)\n",
		    job->demo_uuid.c_str(), (long long)job->bytes_uploaded,
		    (long long)elapsed, job->chunk_index);
	}
	g_jobs.pop_front();
	g_running = false;
	if (!g_jobs.empty()) Pump();
}

static bool g_finish_pending = false;
static bool g_finish_keep    = false;

// Finish() is reached from Job::OnHttpDone — i.e. from inside the job's own
// CCallResult while Steam is still dispatching it. Popping the deque there frees
// the object whose method is on the stack (and destroys the CCallResult
// mid-dispatch), so hand the teardown to the next frame instead.
static void Finish(bool keepDemo)
{
	if (g_jobs.empty()) { g_running = false; return; }

	g_finish_keep = keepDemo;
	if (g_finish_pending || g_bUnloading.load()) return;
	g_finish_pending = true;

	g_pUtils->NextFrame([]() {
		g_finish_pending = false;
		if (g_bUnloading.load()) return;
		FinishNow(g_finish_keep);
	});
}

static void ArmTick()
{
	if (g_pending_tick || g_bUnloading.load()) return;
	g_pending_tick = true;
	PollEachFrame([]() {
		if (!g_bUnloading.load() && g_running && !g_jobs.empty()) {
			auto& job = g_jobs.front();
			if (job->stage != Job::Stage::Done && job->retry_waiting) {
				if (clk::now() < g_retry_at) return true;
				g_pending_tick = false;
				job->retry_waiting = false;
				job->RunCurrentStep();
				return false;
			}
		}
		g_pending_tick = false;
		return false;
	});
}

void Job::Release()
{
	if (hReq != INVALID_HTTPREQUEST_HANDLE) {
		if (g_http) g_http->ReleaseHTTPRequest(hReq);
		hReq = INVALID_HTTPREQUEST_HANDLE;
	}
}

void Job::Fail(const char* why)
{
	if (g_pUtils) g_pUtils->ErrorLog("[Demos] upload aborted (%s) uuid=%s after %d retries",
	                                  why, demo_uuid.c_str(), retry_count);
	Release();
	stage = Stage::Done;
	// Keep .dem on disk so a future plugin load can resume.
	Finish(/*keepDemo=*/true);
}

void Job::ScheduleRetry(const char* why, int statusCode)
{
	Release();
	if (retry_count >= kMaxRetriesPerStep) {
		retry_count = 0;
		retry_waiting = true;
		if (stage == Stage::Complete) {
			stage = Stage::Init;
			chunk_index = 0;
			bytes_uploaded = 0;
			if (src) rewind(src.get());
		}
		g_retry_at = clk::now() + std::chrono::seconds(kRetryRoundPauseSec);
		g_pUtils->ErrorLog("[Demos] upload still failing; parking for %ds (%s, http=%d) uuid=%s stage=%s",
		                   kRetryRoundPauseSec, why, statusCode, demo_uuid.c_str(), StageName());
		ArmTick();
		return;
	}
	int delay = kBackoffSec[retry_count];
	++retry_count;
	retry_waiting = true;
	g_pUtils->ErrorLog("[Demos] upload retry %d/%d in %ds (%s, http=%d) uuid=%s stage=%s",
	                   retry_count, kMaxRetriesPerStep, delay, why, statusCode,
	                   demo_uuid.c_str(), StageName());
	g_retry_at = clk::now() + std::chrono::seconds(delay);
	ArmTick();
}

void Job::Start()
{
	if (!g_bSteamReady || !g_http) { Fail("steam http not ready"); return; }
	src = OpenFile(demo_path.c_str(), "rb");
	if (!src) { Fail("open demo file"); return; }
	if (fseek(src.get(), 0, SEEK_END) != 0) { Fail("seek demo end"); return; }
	long size = ftell(src.get());
	if (size < 0) { Fail("tell demo size"); return; }
	total_size = static_cast<int64_t>(size);
	rewind(src.get());
	if (total_size <= 0) { Fail("demo file empty"); return; }
	stage = Stage::Init;
	retry_count = 0;
	chunk_index = 0;
	bytes_uploaded = 0;
	RunCurrentStep();
}

void Job::RunCurrentStep()
{
	retry_waiting = false;
	switch (stage) {
		case Stage::Init:     StepInit();     break;
		case Stage::Chunk:    StepChunk();    break;
		case Stage::Complete: StepComplete(); break;
		case Stage::Done:                     break;
	}
}

static void ApplyTimeouts(HTTPRequestHandle h)
{
	g_http->SetHTTPRequestNetworkActivityTimeout(h, kHttpNetTimeoutSec);
	g_http->SetHTTPRequestAbsoluteTimeoutMS(h, kHttpAbsTimeoutMs);
}

// X-Flute-Timestamp is strictly increasing per process: the site takes each signature once.
static flute::Signer g_signer;

// The body is built here, not by Steam's form parameters: the signature covers its exact bytes. Each
// attempt, a retry too, is a new request with its own timestamp and nonce.
bool Job::Send(const std::string& url, const char* content_type, std::string body)
{
	request_body = std::move(body);
	nonce = demolink::NewNonce();
	const int64_t now = std::chrono::duration_cast<std::chrono::milliseconds>(std::chrono::system_clock::now().time_since_epoch()).count();
	hReq = g_http->CreateHTTPRequest(k_EHTTPMethodPOST, url.c_str());
	ApplyTimeouts(hReq);
	for (const auto& [name, value] : demolink::Headers(token, g_signer.Next(now), url, request_body, nonce))
		g_http->SetHTTPRequestHeaderValue(hReq, name.c_str(), value.c_str());
	g_http->SetHTTPRequestRawPostBody(hReq, content_type, reinterpret_cast<uint8*>(request_body.data()), (uint32)request_body.size());

	SteamAPICall_t hCall;
	if (!g_http->SendHTTPRequest(hReq, &hCall)) return false;
	call.Set(hCall, this, &Job::OnHttpDone);
	return true;
}

void Job::StepInit()
{
	const std::string body = demolink::FormEncode({{"upload_id", demo_uuid}, {"json_data", json_payload}, {"total_size", std::to_string(total_size)}});
	if (!Send(url_base + "?action=init", "application/x-www-form-urlencoded", body)) ScheduleRetry("send init", -1);
}

void Job::StepChunk()
{
	if (!src) { Fail("no source"); return; }
	// Seek to the chunk we owe (idempotent on retry).
	const auto offset = static_cast<long>(static_cast<int64_t>(chunk_index) * static_cast<int64_t>(kChunkSize));
	if (fseek(src.get(), offset, SEEK_SET) != 0) {
		Fail("seek demo"); return;
	}
	buffer.resize(kChunkSize);
	size_t bytesRead = fread(buffer.data(), 1, kChunkSize, src.get());
	if (bytesRead == 0) { stage = Stage::Complete; retry_count = 0; StepComplete(); return; }
	buffer.resize(bytesRead);

	const std::string url = url_base + "?action=chunk&upload_id=" + demo_uuid + "&chunk=" + std::to_string(chunk_index);
	if (!Send(url, "application/octet-stream", std::string(buffer.begin(), buffer.end()))) ScheduleRetry("send chunk", -1);
}

void Job::StepComplete()
{
	const std::string body = demolink::FormEncode({{"upload_id", demo_uuid}, {"total_chunks", std::to_string(chunk_index)}});
	if (!Send(url_base + "?action=complete", "application/x-www-form-urlencoded", body)) ScheduleRetry("send complete", -1);
}

// An answer is a short JSON envelope: a longer one is not the site's and is not read.
static constexpr uint32 kMaxAnswerBytes = 64 * 1024;

void Job::OnHttpDone(HTTPRequestCompleted_t* res, bool ioFailure)
{
	const int status = res ? static_cast<int>(res->m_eStatusCode) : -1;
	// Transport failures (no response, ioFailure, !m_bRequestSuccessful) arrive with m_eStatusCode 0.
	const bool answered = res && !ioFailure && res->m_bRequestSuccessful && status > 0;
	std::string text;
	uint32 size = 0;
	if (answered && g_http->GetHTTPResponseBodySize(hReq, &size) && size > 0 && size <= kMaxAnswerBytes) {
		text.resize(size);
		if (!g_http->GetHTTPResponseBodyData(hReq, reinterpret_cast<uint8*>(text.data()), size)) text.clear();
	}
	Release();
	request_body.clear();

	const char* label = StageName();
	if (!answered) { ScheduleRetry(label, status); return; }

	// Unsigned answers and signed 5xx retry; a refusal the site signed, or the bare 401 of an unknown key, is terminal.
	std::string why;
	const int verdict = demolink::Open(token, nonce, status, text, &why);
	if (!why.empty()) g_pUtils->ErrorLog("[Demos] %s: %s uuid=%s", label, why.c_str(), demo_uuid.c_str());
	if (verdict < 0 || verdict >= 500) { ScheduleRetry(label, status); return; }
	if (verdict < 200 || verdict >= 300) {
		char buf[128];
		snprintf(buf, sizeof(buf), "%s http=%d (terminal)", label, status);
		Fail(buf);
		return;
	}

	// Success — advance.
	switch (stage) {
		case Stage::Init:
			stage = Stage::Chunk;
			retry_count = 0;
			StepChunk();
			break;
		case Stage::Chunk:
			bytes_uploaded += static_cast<int64_t>(buffer.size());
			++chunk_index;
			retry_count = 0;
			StepChunk();
			break;
		case Stage::Complete:
			stage = Stage::Done;
			Finish(/*keepDemo=*/false);
			break;
		case Stage::Done:
			Finish(/*keepDemo=*/false);
			break;
	}
}

// ---------------------------------------------------------------------------
// Deferred queueing — Recorder_Stop runs inside the tv_stoprecord hook, i.e.
// BEFORE the engine has finished writing and closed the demo. Queueing there
// pins total_size to a stale snapshot while the chunk reader later streams the
// final, larger file; the backend then sees a size mismatch and rejects
// `complete` forever. Poll until the file size stops changing, then queue.
// ---------------------------------------------------------------------------
struct SettleState {
	std::string uuid;
	std::string path;
	std::string payload;
	int64_t last_size = -1;
	int stable = 0;
	bool discard = false;   // true: удаляем файл, а не грузим
	clk::time_point next_sample;
	clk::time_point deadline;
};

// Returns true while the file is still settling.
static bool SettleTick(const std::shared_ptr<SettleState>& st)
{
	if (g_bUnloading.load() || !st) return false;

	const auto now = clk::now();
	if (now >= st->next_sample) {
		st->next_sample = now + std::chrono::milliseconds(kSettleSampleMs);

		struct stat fs;
		const int64_t size = (stat(st->path.c_str(), &fs) == 0)
			? static_cast<int64_t>(fs.st_size) : -1;

		if (size > 0 && size == st->last_size) ++st->stable;
		else st->stable = 0;
		st->last_size = size;

		const bool timedOut = now >= st->deadline;
		if (st->stable >= kSettleStableSamples || timedOut) {
			if (st->discard) {
				// unlink прямо в Recorder_Stop бесполезен: tv_stoprecord уходит
				// в очередь команд движка и тот пересоздаёт файл уже после нас
				unlink(st->path.c_str());
				return false;
			}
			if (size <= 0) {
				g_pUtils->ErrorLog("[Demos] demo file missing or empty after stop: %s", st->path.c_str());
				return false;
			}
			if (timedOut) {
				g_pUtils->ErrorLog("[Demos] demo still growing after %llds — uploading %lld bytes as-is",
				                   (long long)(kSettleTimeoutMs / 1000), (long long)size);
			}
			auto job = std::make_unique<Job>();
			job->url_base     = g_szURL;
			job->token        = g_szKey;
			job->demo_uuid    = st->uuid;
			job->demo_path    = st->path;
			job->json_payload = st->payload;
			Enqueue(std::move(job));
			return false;
		}
	}

	return true;
}

static void SettleWhenClosed(std::shared_ptr<SettleState> st)
{
	if (SettleTick(st)) PollEachFrame([st]() { return SettleTick(st); });
}

static void EnqueueWhenClosed(std::string uuid, std::string demoPath, std::string payload)
{
	auto st = std::make_shared<SettleState>();
	st->uuid = std::move(uuid);
	st->path = std::move(demoPath);
	st->payload = std::move(payload);
	st->next_sample = clk::now();
	st->deadline = clk::now() + std::chrono::milliseconds(kSettleTimeoutMs);
	SettleWhenClosed(std::move(st));
}

static void DiscardWhenClosed(std::string demoPath)
{
	auto st = std::make_shared<SettleState>();
	st->path = std::move(demoPath);
	st->discard = true;
	st->next_sample = clk::now();
	st->deadline = clk::now() + std::chrono::milliseconds(kSettleTimeoutMs);
	SettleWhenClosed(std::move(st));
}

// Walk the demo directory once at startup; re-enqueue any orphaned uploads
// that survived a crash or a previous Steam-not-ready.
static void ScanPending()
{
	if (g_szURL.empty() || !g_bSteamReady || !g_http) return;

	char dir[512];
	g_SMAPI->PathFormat(dir, sizeof(dir), "%s/addons/data/demos", g_SMAPI->GetBaseDir());

	DIR* d = opendir(dir);
	if (!d) return;

	int resumed = 0;
	int dropped = 0;
	while (struct dirent* ent = readdir(d)) {
		const char* n = ent->d_name;
		size_t len = strlen(n);
		if (len < 5) continue;
		if (strcmp(n + len - 4, ".dem") != 0) continue;

		std::string uuid(n, len - 4);
		char demoPath[1024], jsonPath[1024];
		snprintf(demoPath, sizeof(demoPath), "%s/%s",        dir, n);
		snprintf(jsonPath, sizeof(jsonPath), "%s/%s.json",   dir, uuid.c_str());

		struct stat st;
		if (stat(jsonPath, &st) != 0) {
			// .dem без .json — брошенная запись (сброшенная как пустая или
			// оборванная до снапшота метаданных). Резюмировать её нечем, а
			// оставлять нельзя: на idle-сервере такие файлы растут часами.
			unlink(demoPath);
			++dropped;
			continue;
		}

		FileHandle f = OpenFile(jsonPath, "rb");
		if (!f) continue;
		if (fseek(f.get(), 0, SEEK_END) != 0) continue;
		long sz = ftell(f.get());
		if (sz < 0) continue;
		rewind(f.get());
		std::string body;
		body.resize(static_cast<size_t>(sz));
		if (fread(body.data(), 1, body.size(), f.get()) != body.size()) continue;

		// Тот же критерий, что и при штатной остановке: пустой список участников
		// значит, что за всю запись не подключился ни один живой игрок. Матч,
		// оборванный крашем, сюда не попадёт — снапшот обновляется каждый раунд.
		if (g_bVoiceCapture) {
			bool sawRealPlayers = false;
			try {
				const json meta = json::parse(body);
				const auto voice = meta.find("voice");
				if (voice != meta.end() && voice->is_object()) {
					const auto parts = voice->find("participants");
					sawRealPlayers = parts != voice->end() && parts->is_array() && !parts->empty();
				}
			} catch (const std::exception&) {
				sawRealPlayers = true;  // нечитаемый json — не наше дело выбрасывать демку
			}

			if (!sawRealPlayers) {
				unlink(demoPath);
				unlink(jsonPath);
				++dropped;
				continue;
			}
		}

		auto job = std::make_unique<Job>();
		job->url_base     = g_szURL;
		job->token        = g_szKey;
		job->demo_uuid    = uuid;
		job->demo_path    = demoPath;
		job->json_payload = std::move(body);
		Enqueue(std::move(job));
		++resumed;
	}
	closedir(d);

	if (resumed > 0) Msg("[Demos] resumed %d pending upload(s) on startup\n", resumed);
	if (dropped > 0) Msg("[Demos] removed %d orphaned demo file(s) with no metadata\n", dropped);
}

} // namespace upload

static void PrintDemosStatus()
{
	Msg("[Demos] queue=%zu running=%d steam_ready=%d voice_capture=%d url=%s\n",
	    upload::g_jobs.size(), static_cast<int>(upload::g_running), static_cast<int>(g_bSteamReady),
	    static_cast<int>(g_bVoiceCapture),
	    g_szURL.empty() ? "(disabled)" : g_szURL.c_str());
	for (auto& job : upload::g_jobs) {
		Msg("  uuid=%s stage=%s chunk=%d retries=%d waiting=%d bytes=%lld/%lld\n",
		    job->demo_uuid.c_str(), job->StageName(), job->chunk_index,
		    job->retry_count, static_cast<int>(job->retry_waiting), (long long)job->bytes_uploaded,
		    (long long)job->total_size);
	}
}

const char* upload::Job::StageName() const
{
	switch (stage) {
		case Stage::Init:     return "init";
		case Stage::Chunk:    return "chunk";
		case Stage::Complete: return "complete";
		case Stage::Done:     return "done";
	}
	return "?";
}

static void DemosStatusCommand()
{
	PrintDemosStatus();
}

// FCVAR_RELEASE is required for the command to exist at all on a release engine
// build — without it CS2 strips it and the console answers "Unknown command".
static ConCommand g_DemosStatusCommand("demos_status", DemosStatusCommand,
                                       "Print Demos upload queue state.",
                                       FCVAR_GAMEDLL | FCVAR_RELEASE | FCVAR_SERVER_CAN_EXECUTE);

// ---------------------------------------------------------------------------
// Recording lifecycle
// ---------------------------------------------------------------------------
KHook::Return<void> Demos::OnGameServerSteamAPIActivated(IServerGameDLL*)
{
	g_http = SteamGameServerHTTP();
	g_bSteamReady = (g_http != nullptr);

	// Steam HTTP is now usable — pick up anything left over from a crash.
	if (g_bSteamReady) upload::ScanPending();
	return {KHook::Action::Ignore};
}

KHook::Return<void> Demos::GameFrame(IServerGameDLL*, bool, bool, bool)
{
	if (g_framePolls.empty() || g_bUnloading.load()) return {KHook::Action::Ignore};

	// A poll may add new ones (a failed step arms a retry), so run a snapshot.
	auto polls = std::move(g_framePolls);
	g_framePolls.clear();
	for (auto& poll : polls)
		if (poll()) g_framePolls.push_back(std::move(poll));
	return {KHook::Action::Ignore};
}

KHook::Return<bool> Demos::SetClientListening(IVEngineServer2* pThis, CPlayerSlot iReceiver, CPlayerSlot iSender, bool bListen)
{
	if (!g_bVoiceCapture || g_hMetaInfo["demo_uuid"].is_null()) {
		return {KHook::Action::Ignore, bListen};
	}

	int receiver = iReceiver.Get();
	int sender = iSender.Get();
	if (receiver == sender || !IsSourceTV(receiver) || !IsRealPlayer(sender)) {
		return {KHook::Action::Ignore, bListen};
	}

	RememberVoiceParticipant(sender);
	// Re-run the call with bListen forced on so SourceTV hears the player.
	return KHook::Recall(&IVEngineServer2::SetClientListening, KHook::Return<bool>{KHook::Action::Ignore, true},
	                     pThis, iReceiver, iSender, true);
}

// FluteCS2Connect is optional and may load, unload or reload at any time: asked on every
// recording start, the pointer is never kept.
static std::string FluteMatchId()
{
	int ret = META_IFACE_FAILED;
	auto* flute = static_cast<IFluteConnectApi*>(g_SMAPI->MetaFactory(FLUTE_CONNECT_INTERFACE, &ret, nullptr));
	if (ret == META_IFACE_FAILED || flute == nullptr) return "";
	const json match = json::parse(flute->Match(), nullptr, false);
	if (!match.is_object()) return "";
	const auto id = match.find("id");
	return id != match.end() && id->is_string() ? SanitizeUtf8(id->get_ref<const std::string&>().c_str()) : "";
}

// Metadata is normally written when recording stops. If the server dies mid-match
// that never happens, leaving a .dem with no .json — and ScanPending skips those,
// so the demo is lost. Write a provisional record at start (overwritten on stop)
// so an interrupted match is still resumable.
static void WriteMetaSnapshot()
{
	if (g_hMetaInfo["demo_uuid"].is_null()) return;

	char path[512];
	g_SMAPI->PathFormat(path, sizeof(path), "%s/addons/data/demos/%llu.json",
	                    g_SMAPI->GetBaseDir(),
	                    (unsigned long long)g_hMetaInfo["demo_uuid"].get<uint64_t>());

	try {
		WriteFileAtomic(path, g_hMetaInfo.dump(4));
	} catch (const std::exception& e) {
		g_pUtils->ErrorLog("[Demos] provisional json dump failed: %s", e.what());
	}
}

static void ResetRecording()
{
	g_hMetaInfo.clear();
	g_hPlayers = json::array();
	g_iVoiceParticipantLastSeen.fill(0);
	g_iCTScore = 0;
	g_iTScore = 0;
}

// mapGone: map end, also on shutdown. The game's entities may already be freed, and reading them
// then crashes the server, so the recording closes with what was seen last.
static void Recorder_Stop(bool mapGone = false)
{
	if (g_hMetaInfo["demo_uuid"].is_null()) return;
	if (!mapGone) {
		CaptureVoiceParticipants();
		Observe();
	}
	FlushCurrentRound();
	g_hMetaInfo["ct_score"] = g_iCTScore;
	g_hMetaInfo["t_score"]  = g_iTScore;
	g_hMetaInfo["end_time"] = UnixTimeNow();

	uint64_t uuid = g_hMetaInfo["demo_uuid"].get<uint64_t>();
	std::string uuid_str = std::to_string(uuid);

	char szJsonPath[512], szDemoPath[512];
	g_SMAPI->PathFormat(szJsonPath, sizeof(szJsonPath),
	                    "%s/addons/data/demos/%s.json",
	                    g_SMAPI->GetBaseDir(), uuid_str.c_str());
	g_SMAPI->PathFormat(szDemoPath, sizeof(szDemoPath),
	                    "%s/addons/data/demos/%s.dem",
	                    g_SMAPI->GetBaseDir(), uuid_str.c_str());

	// An idle matchmaking server fires round_start during warmup and then keeps
	// recording forever: nobody ever connects, the .dem grows for hours and is
	// finally uploaded as hundreds of megabytes of an empty server. Participants
	// only ever hold real players (IsRealPlayer + steamid != 0), so an empty list
	// means there is nothing worth keeping. Trust that signal only while voice
	// capture is on — with it disabled the list is empty by construction.
	bool sawRealPlayers = false;
	if (g_hMetaInfo.contains("voice") && g_hMetaInfo["voice"].is_object()) {
		const json& parts = g_hMetaInfo["voice"]["participants"];
		sawRealPlayers = parts.is_array() && !parts.empty();
	}

	if (g_bVoiceCapture && !sawRealPlayers) {
		Msg("[Demos] discarding %s — no players connected during the recording\n", uuid_str.c_str());
		unlink(szJsonPath);
		upload::DiscardWhenClosed(szDemoPath);
		ResetRecording();
		return;
	}

	std::string jsonString;
	try { jsonString = g_hMetaInfo.dump(4); }
	catch (const std::exception& e) {
		g_pUtils->ErrorLog("[Demos] json dump failed: %s", e.what());
		ResetRecording();
		return;
	}

	if (!WriteFileAtomic(szJsonPath, jsonString)) {
		g_pUtils->ErrorLog("[Demos] failed to write %s", szJsonPath);
	}

	if (g_szURL.empty()) {
		Msg("[Demos] upload skipped (URL not configured) — kept %s/.dem on disk\n", szJsonPath);
	} else if (!g_bSteamReady || !g_http) {
		g_pUtils->ErrorLog("[Demos] upload deferred: Steam HTTP not ready — will resume on next ScanPending");
	} else {
		// queued once the engine has actually finished writing the .dem
		upload::EnqueueWhenClosed(uuid_str, szDemoPath, std::move(jsonString));
	}

	ResetRecording();
}

// The .dem another recorder told the engine to write (a second Demos build, a match plugin):
// GOTV has one recording, so this plugin stays idle until that one stops.
static std::string g_sForeignDemo;

static std::string OwnDemoPath(uint64_t uuid)
{
	return "addons/data/demos/" + std::to_string(uuid) + ".dem";
}

static void OnMapEnd()
{
	g_sForeignDemo.clear();
	if (!g_hMetaInfo["demo_uuid"].is_null()) {
		engine->ServerCommand("tv_stoprecord\n");
		Recorder_Stop(/*mapGone=*/true);
	}
}

static void StartupServer()
{
	g_pGameEntitySystem = GameEntitySystem();
	g_pEntitySystem     = g_pUtils->GetCEntitySystem();
	gpGlobals           = g_pUtils->GetCGlobalVars();
}

bool Demos::Load(PluginId id, ISmmAPI* ismm, char* error, size_t maxlen, bool late)
{
	PLUGIN_SAVEVARS();

	GET_V_IFACE_CURRENT(GetEngineFactory, g_pCVar, ICvar, CVAR_INTERFACE_VERSION);
	GET_V_IFACE_ANY(GetEngineFactory, g_pSchemaSystem, ISchemaSystem, SCHEMASYSTEM_INTERFACE_VERSION);
	GET_V_IFACE_ANY(GetServerFactory, g_pSource2Server, ISource2Server, INTERFACEVERSION_SERVERGAMEDLL);
	GET_V_IFACE_CURRENT(GetEngineFactory, engine, IVEngineServer2, INTERFACEVERSION_VENGINESERVER);
	GET_V_IFACE_ANY(GetEngineFactory, g_pFullFileSystem, IFileSystem, FILESYSTEM_INTERFACE_VERSION);
	GET_V_IFACE_CURRENT(GetEngineFactory, g_pGameResourceServiceServer, IGameResourceService, GAMERESOURCESERVICESERVER_INTERFACE_VERSION);

	g_hkSteamAPIActivated.Add(g_pSource2Server);
	g_hkSetClientListening.Add(engine);
	g_hkGameFrame.Add(g_pSource2Server);

	g_SMAPI->AddListener(this, this);
	ConVar_Register(FCVAR_RELEASE | FCVAR_GAMEDLL);
	return true;
}

bool Demos::Unload(char *error, size_t maxlen)
{
	g_bUnloading.store(true);

	g_hkSteamAPIActivated.Remove(g_pSource2Server);
	g_hkSetClientListening.Remove(engine);
	g_hkGameFrame.Remove(g_pSource2Server);
	g_framePolls.clear();

	// Cancel any in-flight HTTP. Demos stay on disk → resume on next load.
	if (g_http) {
		for (auto& job : upload::g_jobs) {
			if (job->hReq != INVALID_HTTPREQUEST_HANDLE) {
				g_http->ReleaseHTTPRequest(job->hReq);
				job->hReq = INVALID_HTTPREQUEST_HANDLE;
			}
		}
	}
	upload::g_jobs.clear();
	upload::g_running = false;

	if (g_pUtils) g_pUtils->ClearAllHooks(g_PLID);
	ConVar_Unregister();
	return true;
}

// ---------------------------------------------------------------------------
// Game events
// ---------------------------------------------------------------------------
static void OnRoundEnd(const char* szName, IGameEvent* pEvent, bool bDontBroadcast)
{
	if (g_hMetaInfo["demo_uuid"].is_null()) return;
	bool isWarmupEnd = (szName[0] == 'w');
	g_hRound["winner"]    = isWarmupEnd ? "" : (pEvent->GetInt("winner") == 2 ? "T" : "CT");
	auto* rules = g_pUtils->GetCCSGameRules();
	g_hRound["warmup"]    = isWarmupEnd ? true : (rules ? rules->m_bWarmupPeriod() : false);
	g_hRound["round_num"] = rules ? rules->m_totalRoundsPlayed() : 0;
	g_pUtils->NextFrame([]() { if (!g_hMetaInfo["demo_uuid"].is_null()) Observe(); });
}

static void OnRoundStart(const char* szName, IGameEvent* pEvent, bool bDontBroadcast)
{
	if (!g_hMetaInfo["demo_uuid"].is_null()) {
		CaptureVoiceParticipants();
		Observe();
		FlushCurrentRound();
		// Снапшот пишется раз в раунд, а не только на старте записи: если сервер
		// упадёт или уйдёт в рестарт посреди матча, на диске останется состав и
		// сыгранные раунды. Без этого восстановленная запись приезжала с пустыми
		// метаданными — её нельзя было ни привязать к матчу, ни отличить от
		// записи простаивающего сервера.
		WriteMetaSnapshot();
	} else {
		g_pUtils->NextFrame([]() { engine->ServerCommand("tv_record\n"); });
	}
}

static void OnWinPanelMatch(const char* szName, IGameEvent* pEvent, bool bDontBroadcast)
{
	engine->ServerCommand("tv_stoprecord\n");
}

static void OnPlayerDeath(const char* szName, IGameEvent* pEvent, bool bDontBroadcast)
{
	if (g_hMetaInfo["demo_uuid"].is_null()) return;

	int slotVictim   = pEvent->GetPlayerSlot("userid").Get();
	int slotAttacker = pEvent->GetPlayerSlot("attacker").Get();
	int slotAssister = pEvent->GetPlayerSlot("assister").Get();

	json eventData;
	eventData["time"]  = UnixTimeNow();
	eventData["event"] = szName;
	eventData["data"]  = json::object();

	eventData["data"]["victim"] = PlayerReference(slotVictim);
	eventData["data"]["attacker"] = PlayerReference(slotAttacker);

	if (IsValidClientSlot(slotAssister)) {
		eventData["data"]["assister"] = PlayerReference(slotAssister);
	} else {
		eventData["data"]["assister"] = nullptr;
	}

	eventData["data"]["weapon"]          = pEvent->GetString("weapon");
	eventData["data"]["headshot"]        = pEvent->GetBool("headshot");
	eventData["data"]["dominated"]       = pEvent->GetInt("dominated");
	eventData["data"]["revenge"]         = pEvent->GetInt("revenge");
	eventData["data"]["wipe"]            = pEvent->GetInt("wipe");
	eventData["data"]["penetrated"]      = pEvent->GetInt("penetrated");
	eventData["data"]["noscope"]         = pEvent->GetBool("noscope");
	eventData["data"]["throughsmoke"]    = pEvent->GetBool("throughsmoke");
	eventData["data"]["attackerblinded"] = pEvent->GetBool("attackerblinded");
	eventData["data"]["distance"]        = pEvent->GetFloat("distance");

	EnsureArray(g_hRound, "events").push_back(std::move(eventData));
}

static bool ChatListener(int iSlot, const char* szContent, bool bTeam)
{
	if (!szContent || !*szContent) return true;
	if (g_hMetaInfo["demo_uuid"].is_null()) return true;
	if (szContent[0] == '!' || szContent[0] == '/') return true;
	if (!IsRealPlayer(iSlot)) return true;

	json chatMessage = PlayerReference(iSlot);
	chatMessage["message"]   = SanitizeUtf8(szContent);
	chatMessage["time"]      = UnixTimeNow();
	chatMessage["team"]      = bTeam;

	EnsureArray(g_hRound, "chat").push_back(std::move(chatMessage));
	return true;
}

static void LoadConfig()
{
	KeyValues* hKv = new KeyValues("Demos");
	const char* pszPath = "addons/configs/demos.ini";
	if (!hKv->LoadFromFile(g_pFullFileSystem, pszPath)) {
		delete hKv;
		// A first install has no config: leave one to fill instead of an error that names a file nobody has.
		char full[512];
		g_SMAPI->PathFormat(full, sizeof(full), "%s/addons/configs", g_SMAPI->GetBaseDir());
		EnsureDir(full);
		g_SMAPI->PathFormat(full, sizeof(full), "%s/%s", g_SMAPI->GetBaseDir(), pszPath);
		struct stat st;
		if (stat(full, &st) != 0 && WriteFileAtomic(full,
			"// Both values are on the site: admin -> Servers -> this server -> Demos tab.\n"
			"\"Demos\"\n{\n"
			"    \"site\"   \"\"\n"
			"    \"token\"  \"\"\n"
			"}\n")) {
			Msg("[Demos] created %s: fill in 'site' and 'token' from the site admin (Servers -> server -> Demos), then restart\n", pszPath);
		} else {
			g_pUtils->ErrorLog("[Demos] Failed to load %s — uploads will be disabled", pszPath);
		}
		ApplySourceTVAutoConfig();
		return;
	}
	g_szURL = hKv->GetString("site",  "");
	g_szKey = hKv->GetString("token", "");
	g_bVoiceCapture = hKv->GetInt("voice_capture", 1) != 0;
	g_bVoicePrivacyNotice = hKv->GetInt("voice_privacy_notice", 1) != 0;
	delete hKv;

	if (g_szURL.empty()) {
		Msg("[Demos] config: 'site' empty — uploads disabled, demos will be kept locally\n");
	} else if (g_szURL.compare(0, 7, "http://") != 0 && g_szURL.compare(0, 8, "https://") != 0) {
		g_pUtils->ErrorLog("[Demos] config: 'site' must start with http:// or https:// (got %s)", g_szURL.c_str());
		g_szURL.clear();
	} else if (g_szKey.empty() || g_szKey == "some_secret_key") {
		g_pUtils->ErrorLog("[Demos] config: 'token' empty or default — server will likely reject uploads");
	}

	ApplySourceTVAutoConfig();

	Msg("[Demos] voice capture: %s%s\n",
	    g_bVoiceCapture ? "enabled" : "disabled",
	    (g_bVoiceCapture && g_bVoicePrivacyNotice) ? ", privacy notice required" : "");
}

void Demos::AllPluginsLoaded()
{
	char error[64];
	int ret;

	g_pUtils = (IUtilsApi *)g_SMAPI->MetaFactory(Utils_INTERFACE, &ret, NULL);
	if (ret == META_IFACE_FAILED) {
		g_SMAPI->Format(error, sizeof(error), "Missing Utils system plugin");
		ConColorMsg(Color(255, 0, 0, 255), "[%s] %s\n", GetLogTag(), error);
		std::string sBuffer = "meta unload " + std::to_string(g_PLID);
		engine->ServerCommand(sBuffer.c_str());
		return;
	}

	LoadConfig();
	EnsureDemoDir();

	g_pUtils->StartupServer(g_PLID, StartupServer);
	g_pUtils->MapEndHook(g_PLID, OnMapEnd);
	g_pUtils->HookEvent(g_PLID, "cs_win_panel_match", OnWinPanelMatch);
	g_pUtils->HookEvent(g_PLID, "round_start",  OnRoundStart);
	g_pUtils->HookEvent(g_PLID, "round_end",    OnRoundEnd);
	g_pUtils->HookEvent(g_PLID, "warmup_end",   OnRoundEnd);
	g_pUtils->HookEvent(g_PLID, "player_death", OnPlayerDeath);
	g_pUtils->AddChatListenerPre(g_PLID, ChatListener);

	if (!gpGlobals) StartupServer();

	// If Steam was already up by the time we attached (hot-reload), scan now.
	if (g_bSteamReady) upload::ScanPending();

	g_pUtils->RegCommand(g_PLID, { "tv_record" }, { }, [](int iSlot, const char* szContent) {
		CCommand arg;
		arg.Tokenize(szContent);
		if (arg.ArgC() > 1) {
			const bool recording = !g_hMetaInfo["demo_uuid"].is_null();
			if (recording && OwnDemoPath(g_hMetaInfo["demo_uuid"].get<uint64_t>()) == arg.Arg(1)) {
				Msg("[Demos] tv_record: passing through to engine (extra args).\n");
				return false;
			}
			// Another recorder: GOTV switches to its file. No tv_stoprecord, it would stop theirs.
			g_sForeignDemo = arg.Arg(1);
			if (recording) {
				Msg("[Demos] another recorder took GOTV (%s): this recording ends here.\n", arg.Arg(1));
				Recorder_Stop();
			} else {
				Msg("[Demos] another recorder is writing GOTV (%s): Demos waits until it stops.\n", arg.Arg(1));
			}
			return false;
		}
		// Already recording: another recorder may hook the bare command too, so it is not swallowed.
		if (!g_hMetaInfo["demo_uuid"].is_null()) {
			Msg("[Demos] Demo recording already in progress.\n");
			return false;
		}
		if (!g_sForeignDemo.empty()) return true;
		if (!gpGlobals) {
			Msg("[Demos] gpGlobals not ready, ignoring tv_record.\n");
			return true;
		}
		Msg("[Demos] Starting demo recording...\n");
		if (!EnsureDemoDir()) {
			Msg("[Demos] demo directory unavailable — recording aborted.\n");
			return true;
		}
		ApplySourceTVAutoConfig(/*force=*/true);

		uint64_t uuid = GenerateUUID();
		char szMapName[256];
		g_SMAPI->Format(szMapName, sizeof(szMapName), "%s", gpGlobals->mapname);
		g_hMetaInfo["demo_uuid"]  = uuid;
		g_hMetaInfo["map"]        = szMapName;
		g_hMetaInfo["start_time"] = UnixTimeNow();
		g_hMetaInfo["rounds"]     = json::array();
		// Taken once: the upload may finish on the next map, when the bridge already reports a new match.
		const std::string matchId = FluteMatchId();
		if (!matchId.empty()) g_hMetaInfo["match_id"] = matchId;
		InitVoiceMetadata();

		engine->ServerCommand(("tv_record \"" + OwnDemoPath(uuid) + "\"\n").c_str());

		// resumable from this moment on, even if the server never reaches stop
		WriteMetaSnapshot();
		return true;
	});

	g_pUtils->RegCommand(g_PLID, { "tv_stoprecord" }, {}, [](int iSlot, const char* szContent) {
		g_sForeignDemo.clear();
		Msg("[Demos] Stopping demo recording...\n");
		Recorder_Stop();
		return false; // let engine actually stop GOTV
	});

	g_pUtils->RegCommand(g_PLID, { "changelevel", "map", "host_workshop_map", "ds_workshop_changelevel" },
	                     {}, [](int iSlot, const char* szContent) {
		g_sForeignDemo.clear();
		if (!g_hMetaInfo["demo_uuid"].is_null()) {
			engine->ServerCommand("tv_stoprecord\n");
			Recorder_Stop();
		}
		return false;
	});

	// Diagnostic command — print upload queue state to console / RCON.
	g_pUtils->RegCommand(g_PLID, { "demos_status" }, {}, [](int iSlot, const char* szContent) {
		PrintDemosStatus();
		return true;
	});
}

///////////////////////////////////////
const char* Demos::GetLicense()     { return "GPL"; }
const char* Demos::GetVersion()     { return "1.0.2"; }
const char* Demos::GetDate()        { return __DATE__; }
const char* Demos::GetLogTag()      { return "Demos"; }
const char* Demos::GetAuthor()      { return "FlamesONE"; }
const char* Demos::GetDescription() { return "GOTV demo recorder + HTTP uploader"; }
const char* Demos::GetName()        { return "Demos"; }
const char* Demos::GetURL()         { return "https://discord.gg/g798xERK5Y"; }
