# Demos

[Русская версия](README.ru.md)

CS2 plugin that records GOTV demos, captures per-round metadata (kills, assists, chat, scores) and uploads
everything to an HTTP endpoint, normally a Flute CMS site. It is meant for match archives, anti-cheat review and
tournaments.

There is one plugin for each of three CS2 frameworks; pick the one your server already runs. All three speak the
same upload protocol and write the same metadata JSON ([reference.md](reference.md)), so one backend serves every
server.

| Framework | Directory | Language | Release archive | Installs to |
|---|---|---|---|---|
| Metamod:Source 2.x (+ [cs2-menus](https://github.com/Pisex/cs2-menus) Utils API) | `demos/` (`demos.cpp`) | C++ | `flute-cs2-demos-metamod-linux-<v>.zip` (Windows: `-windows-`) | `addons/demos/`, `addons/metamod/demos.vdf` |
| [CounterStrikeSharp](https://github.com/roflmuffin/CounterStrikeSharp) ≥ 1.0.369 | `cssharp/` | C# (.NET 10) | `flute-cs2-demos-css-<v>.zip` | `addons/counterstrikesharp/plugins/Demos/` |
| [SwiftlyS2](https://github.com/swiftly-solution/swiftlys2) ≥ 1.4.9 | `swiftly/` | C# (.NET 10) | `flute-cs2-demos-swiftly-<v>.zip` | `addons/swiftlys2/plugins/Demos/` |

For CS2 1.42.0.1, use CounterStrikeSharp 1.0.381 or SwiftlyS2 1.5.4.
For the native variant, use a build with the November 24, 2026 S2SDK, Metamod:Source 2.0.0-git1491,
and the Linux `utils.zip` asset updated November 24 in [cs2-menus 1.9.2](https://github.com/Pisex/cs2-menus/releases/tag/1.9.2). On Windows, use utils built for the same game ABI.

The two C# plugins are thin adapters over one shared, framework-free library (`core/Demos.Core`) that holds the
recorder, the metadata builder and the uploader; its unit tests run on any machine.

What it does:

- Records a `.dem` per match, starting on `round_start` with no admin action.
- Writes per-round JSON metadata: kills, assists, headshots, damage, equipment value, chat messages.
- Makes SourceTV hear real players during the recording, so voice packets are embedded in the `.dem`, and applies
  the needed TV/voice cvars itself. The metadata maps voice participants (slot, SteamID) for per-player audio
  segmentation on the backend.
- Uploads in 2 MiB chunks streamed from disk (no whole-file buffering, no temp chunk files), with retries
  (5 per step: 2/5/15/30/60 s) and per-request timeouts (30 s idle, 120 s absolute).
- Drops empty recordings: an idle server records its warmup forever, so a recording no real player ever joined
  is deleted instead of uploaded, on a normal stop and on crash recovery alike.
- Recovers after a crash: `<uuid>.json` + `<uuid>.dem` survive restarts and are uploaded on the next plugin load.
  The metadata snapshot is refreshed every round, so a recovered match keeps its roster.
- Warns when more than 5 uploads are queued and logs an error at 64; jobs are queued either way.
- Passes any UTF-8 (emoji, Cyrillic, any nickname or chat line); invalid bytes are stripped.
- Prints the queue state with `demos_status` in the console or over RCON.
- With [FluteCS2Connect](../connect/README.md) on the server, the metadata carries `match_id`, the match the site
  already knows from sync; without it the field is left out.

## Requirements

- CS2 dedicated server, x86_64. The Metamod plugin ships for Linux and Windows.
- One of: Metamod:Source 2.x + [Pisex/cs2-menus](https://github.com/Pisex/cs2-menus) (Utils API), CounterStrikeSharp ≥ 1.0.369, SwiftlyS2 ≥ 1.4.9.
- A reachable HTTP(S) endpoint that implements the upload protocol (`init/chunk/complete` requests, see [reference.md](reference.md)).
- Optional: [FluteCS2Connect](../connect/README.md) of the same framework, for `match_id`. It is no build or install
  dependency: the plugin looks it up when a recording starts.

## Install

Install one build per server. GOTV writes one file at a time: when another recorder (an older Demos on another
framework, a match plugin) sends `tv_record <file>`, Demos closes its own recording without `tv_stoprecord` and
stays idle until that one stops. Two builds would also share `addons/data/demos`, so the crash-recovery scan of
one would upload the other's leftovers.

The archives never contain a config: it holds the token.

### Metamod:Source

1. Install [cs2-menus](https://github.com/Pisex/cs2-menus) (Utils API).
2. Download `flute-cs2-demos-metamod-linux-<v>.zip` (Windows: `-windows-`) from the [Releases](https://github.com/Flute-CMS/flute-cs2/releases)
   page and extract it into `game/csgo/`. The archive holds an `addons/` folder:
   `addons/demos/demos.so` (`demos.dll` on Windows) and `addons/metamod/demos.vdf`.
3. Start the server once: it creates `game/csgo/addons/configs/demos.ini` with empty values. Fill them in:
   ```
   "Demos"
   {
       "site"   "https://your-backend.example/upload.php"
       "token"  "your-secret-key"
   }
   ```
   On Flute CMS both are in the admin: Servers → your server → Demos tab.
4. Restart the server (or `meta load addons/demos/demos`). Verify: `meta list` → `Demos (1.0.0) by FlamesONE`.

### CounterStrikeSharp

1. Extract `flute-cs2-demos-css-<v>.zip` into `game/csgo/` → `addons/counterstrikesharp/plugins/Demos/Demos.dll`.
2. Start the server once: `addons/counterstrikesharp/configs/plugins/Demos/Demos.json` is created. Set `site` and `token`.
3. `css_plugins reload Demos` (or restart). Verify: `css_plugins list` shows `Demos`.

### SwiftlyS2

1. Extract `flute-cs2-demos-swiftly-<v>.zip` into `game/csgo/` → `addons/swiftlys2/plugins/Demos/Demos.dll`.
2. Start the server once: `addons/swiftlys2/configs/plugins/Demos/config.json` is created. Set `site` and `token`.
3. Restart the server (or reload the plugin through SwiftlyS2's plugin manager).

The next `round_start` starts a recording. Match end, `changelevel` or `cs_win_panel_match` stops it and queues the
upload.

## Configuration

The config is read once, when the plugin loads.

| Framework | File | Format |
|---|---|---|
| Metamod | `addons/configs/demos.ini` | Source-style KeyValues |
| CounterStrikeSharp | `addons/counterstrikesharp/configs/plugins/Demos/Demos.json` | JSON |
| SwiftlyS2 | `addons/swiftlys2/configs/plugins/Demos/config.json` | JSON |

The JSON files have the same keys as `demos.ini`:

```jsonc
{
    "site": "https://demos.example.com/upload.php",
    "token": "a-real-secret-rotated-quarterly",
    "voice_capture": true,          // true/false, 1/0 or "1"/"0"
    "voice_privacy_notice": true
}
```

A missing JSON file is created with this template (uploads disabled until `site` is set). A JSON file that does not
parse (comments and trailing commas are fine) is reported and left untouched; uploads stay disabled until it is
fixed.

| Key | Required | Default | Description |
|---|---|---|---|
| `site` | yes (for upload) | `""` | Full URL of the upload endpoint, on a Flute site its `/api/v1/demos/upload`. Must start with `http://` or `https://`. The plugin appends `?action=init`, `?action=chunk&upload_id=…&chunk=N`, `?action=complete` to this base. |
| `token` | yes (for upload) | `""` | The server token from the Flute admin panel. Never sent: every request is signed with it ([reference.md](reference.md#authentication)). |
| `voice_capture` | no | `"1"` | Set to `0` only if you intentionally want demos without voice. |
| `voice_privacy_notice` | no | `"1"` | Metadata flag for dashboards and backends to show an explicit player-facing notice that demo and voice chat are recorded. |

Leave `voice_capture` and `voice_privacy_notice` out unless you need to change them. On plugin load and before every
managed recording the plugin applies the SourceTV defaults it needs:

```
tv_enable_dynamic 1
tv_enable 1
tv_relayvoice 1
tv_transmitall 1
```

The checks below apply to both formats:

| Condition | Plugin behaviour |
|---|---|
| `site` empty | Uploads disabled. Demos still record locally. Console prints `uploads disabled, demos will be kept locally`. |
| `site` doesn't start with `http://` or `https://` | Uploads disabled. Error logged. `g_szURL` cleared. |
| `token` empty or equal to the placeholder `some_secret_key` | Warning logged. Uploads still attempted; the site will refuse them. |
| `voice_capture` is `0` | Voice listen-all hook is disabled and only `tv_enable_dynamic 1` / `tv_enable 1` are applied (no recording without SourceTV). Demos still record, but SourceTV may not contain player voice unless the server or game mode already makes TV hear it. |
| `demos.ini` missing | The plugin creates it with empty `site` and `token` and says so in the console. Demos are kept locally until both are set. |

To apply changes: `css_plugins reload Demos` on CounterStrikeSharp, reload the plugin on SwiftlyS2, or a restart. On
Metamod (`meta list` shows the plugin id):

```
meta unload <id>
meta load addons/demos/demos
```

### Local-only mode

`site` set to `""` is a supported mode. The plugin records `<uuid>.dem`, writes `<uuid>.json` next to it, skips the
upload pipeline entirely and never fails, retries or fills the log. Use it to ship demos out of band (rsync, an S3
cron job) instead of through the built-in HTTP uploader.

### Compile-time tunables

These are `constexpr` in `demos.cpp` and have the same values in `core/Demos.Core/Uploader.cs` (`Tunables`) for the C#
plugins. Recompile after editing.

| Constant | Default | Effect |
|---|---|---|
| `kChunkSize` | `2 * 1024 * 1024` | Bytes per chunk POST. Larger means fewer requests but more buffer RAM and a longer per-request timeout window. |
| `kHttpNetTimeoutSec` | `30` | Seconds without network activity before the request is aborted. |
| `kHttpAbsTimeoutMs` | `120 000` | Hard cap per request (init/chunk/complete), so a stuck server cannot hang the queue. |
| `kMaxRetriesPerStep` | `5` | Retries per step before the long pause. |
| `kRetryRoundPauseSec` | `120` | Pause after a transient step exhausts `kMaxRetriesPerStep`; the same queued job then keeps retrying while the server stays online. |
| `kBackoffSec` | `{2, 5, 15, 30, 60}` | Backoff schedule per retry attempt. |
| `kQueueWarnThreshold` | `5` | Backlog at which a warning is logged on every enqueue. |
| `kQueueHardCap` | `64` | Backlog at which an error is logged (jobs are still queued). |

## Commands

All commands run from the server console or over RCON (slot `0` is the server). A player cannot trigger them.

`tv_record` starts a GOTV recording and gives it a fresh UUID.

- Without arguments the plugin generates a UUID, calls `tv_record "addons/data/demos/<uuid>.dem"` and seeds the
  metadata JSON. This runs by itself on the first `round_start` when nothing is recording.
- With arguments the plugin steps aside and lets the engine handle the original `tv_record` (so `tv_record demo.dem`
  works as before), and the metadata pipeline does not start.
- It refuses when a recording is already in progress (logs `Demo recording already in progress.`) or when
  `gpGlobals` isn't initialised yet (logs `gpGlobals not ready, ignoring tv_record`).

`tv_stoprecord` closes the current recording, writes `<uuid>.json`, queues the upload and lets the engine stop GOTV.
It runs by itself on the `cs_win_panel_match` event, on `OnMapEnd` and on
`changelevel/map/host_workshop_map/ds_workshop_changelevel`, and can be called by hand at any time. Afterwards
`<uuid>.dem` and `<uuid>.json` are in `addons/data/demos/` and the upload job is in the queue. A successful upload
removes the `.dem`; the `.json` stays as a record.

`changelevel` / `map` / `host_workshop_map` / `ds_workshop_changelevel` are hooked, not overridden. Before the engine
switches the map, the plugin stops the active recording synchronously (`tv_stoprecord` + `Recorder_Stop`), so the
upload is queued before the map unloads.

`demos_status` prints the upload queue:

```
[Demos] queue=2 running=1 steam_ready=1 voice_capture=1 url=https://demos.example.com/upload.php
  uuid=1729012345000001 stage=1 chunk=12 retries=0 waiting=0 bytes=25165824/52428800
  uuid=1729012999000002 stage=0 chunk=0 retries=2 waiting=1 bytes=0/8388608
```

| Field | Meaning |
|---|---|
| `queue` | total number of jobs (including the one currently uploading) |
| `running` | `1` if the upload worker owns the front queue item |
| `steam_ready` | `1` if `ISteamHTTP` is initialised (server logged into Steam) |
| `voice_capture` | `1` if SourceTV voice listen-all capture is enabled |
| `url` | current upload base URL, or `(disabled)` if `site` is empty |
| `stage` | `0=Init`, `1=Chunk`, `2=Complete`, `3=Done` |
| `chunk` | next chunk index to send (`12` = 12 chunks already accepted) |
| `retries` | retry count for the current step; resets when the long retry pause starts |
| `waiting` | `1` if the front job is waiting for retry/backoff instead of sending |
| `bytes` | uploaded / total |

On CounterStrikeSharp and SwiftlyS2 the commands have the same names and behaviour:

- `tv_record`, `tv_stoprecord` and the map-change commands are intercepted as server console commands before they
  run (CounterStrikeSharp `AddCommandListener`, SwiftlyS2 `OnCommandExecuteHook`). Only the server console, RCON or
  the plugin itself trigger them.
- `demos_status` is registered under that exact name (SwiftlyS2: registered raw, no `sw_` prefix) and answers the
  server console and RCON only. Its output is the same; `steam_ready` is always `1` because these builds upload with
  .NET `HttpClient`, not `ISteamHTTP`.
- Unloading or hot-reloading the plugin stops the running recording first (metadata finalised, files kept); the
  next load resumes the upload.

There is no `demos_resume` (the startup `ScanPending()` resumes leftovers), no `demos_reload` (reload the plugin,
see [Configuration](#configuration)) and no `demos_flush` (uploads run all the time while the server is up; on a hot
unload, requests in flight are cancelled and the demos resume on the next load).

## What gets uploaded

Per match, three requests reach the backend:

1. Metadata JSON, sent with `init`: map, start and end time, scores, per-round kills, chat and players, and voice
   extraction hints.
2. Binary chunks, sent with `chunk`: the raw `.dem` file in 2 MiB pieces.
3. The `complete` signal: all chunks have arrived.

The backend assembles the chunks into a `.dem` and stores the metadata. Wire format, signing and the metadata
fields are in [reference.md](reference.md).

## Voice

While a demo records, the plugin makes SourceTV/GOTV hear all real players, so the voice packets SourceTV receives
are written into the `.dem`. This follows the `CS2-FixDemoVoiceChat` approach inside the recorder. No extra cvars
are needed: the plugin applies the SourceTV defaults listed in [Configuration](#configuration).

Voice is not uploaded as separate files and the plugin does not decode Opus/Steam voice in the game server. The
backend extracts it from the finished `.dem` after `complete` (see [reference.md](reference.md#voice)).

The plugin keeps the voice packets SourceTV actually receives and the demo writer records. It cannot restore
packets the client never sent, packets dropped before SourceTV, or audio lost because the server or the recording
crashed before the packet was written. Valve matchmaking demos generally contain no voice packets. Player slots
can be reused after a disconnect, so the backend should key on SteamID and take timing from the demo's ticks.

To hear voice in the CS2 client, run these before loading the demo:

```
tv_listen_voice_indices -1
tv_listen_voice_indices_h -1
playdemo yourdemo.dem
```

While `voice_capture` is on, the match records player voice. A suitable notice for the server rules:

```
This server records demos and voice chat for replay and moderation.
```

Keep `voice_privacy_notice` on unless the notice is handled elsewhere.

## Differences between the frameworks

The recording triggers, the upload protocol, the retry, timeout and backlog numbers, crash recovery, the
empty-recording drop and the JSON schema are the same everywhere. What differs is how each framework reaches the
engine:

| | Metamod | CounterStrikeSharp / SwiftlyS2 |
|---|---|---|
| HTTP | Steam `ISteamHTTP`, waits for the Steam login (`steam_ready`) | .NET `HttpClient` on a worker thread, no Steam dependency; `demos_status` always reports `steam_ready=1` |
| SourceTV voice | hooks `IVEngineServer2::SetClientListening` and forces every `SetClientListening(tv, player)` call | a listen override "SourceTV hears player" set when a player joins, speaks, or a round starts |
| `voice.participants` | refreshed from the voice hook every frame | refreshed on join, voice packet, round start/end and stop |
| Config | `addons/configs/demos.ini` (KeyValues) | JSON with the same keys (`true`/`false` or `1`/`0`) |
| Plugin unload / hot reload | the running recording keeps going without metadata | the running recording is stopped and finalised, then resumed from disk on the next load |
| Metadata key order | nlohmann (sorted, 4-space indent) | the same: sorted keys, 4-space indent, raw UTF-8 |

## Files on disk

Every framework records into `game/csgo/addons/data/demos/`, created on first start:

```
<uuid>.dem            raw GOTV recording (deleted after successful upload)
<uuid>.json           metadata (kept indefinitely as a historical record)
<uuid>.json.tmp       transient — present only during atomic write, leftover indicates a crash mid-write
```

A `<uuid>.dem` with its `<uuid>.json` is a resume candidate: on plugin load `ScanPending()` finds these pairs and
queues their uploads again.

## Monitoring

`demos_status` (see [Commands](#commands)) suits a monitoring dashboard; poll it every 30-60 s:

```bash
rcon "demos_status"
```

The plugin logs to the console. Send `srcds` stdout/stderr to a log aggregator and alert on:

- `[Demos] upload backlog: N jobs queued`: enqueueing while 5 or more jobs are pending.
- `[Demos] upload queue at hard cap (64)`: the backlog exploded; investigate now.
- `[Demos] upload retry K/5 in Ns (...)`: a transient backend failure. One or two are fine; a constant stream means
  the backend is down.
- `[Demos] upload aborted (...) uuid=X after K retries`: a terminal failure. The demo stays on disk for the next
  load.
- `[Demos] upload OK uuid=X bytes=Y in Zs`: a finished upload.

Disk usage:

```bash
du -sh /path/to/csgo/addons/data/demos/
ls -1 /path/to/csgo/addons/data/demos/*.dem | wc -l    # pending (unsent) demo count
ls -1 /path/to/csgo/addons/data/demos/*.json | wc -l   # historical metadata count
```

A `.dem` count that keeps growing means uploads aren't completing: check `demos_status` and the backend. When the
game server runs out of disk, `WriteFileAtomic` fails, the error is logged and the demo is lost.

## Recovery

Uploads go one request at a time. A transient failure (5xx, network error, timeout, an unsigned answer, a signed
401 or 429) is retried 5 times with backoff, then the job pauses 120 s and starts another round, for as long as
the server stays online. Other 4xx answers, including the bare 401 an unknown token gets, are terminal: the job leaves the queue and the
demo stays on disk. A
pair left on disk is uploaded again from `init` by `ScanPending()` on the next plugin load. On Metamod `ScanPending`
also runs from `OnGameServerSteamAPIActivated`: while Steam is not logged in, uploads are deferred with a warning
and resume when the server reconnects to Steam.

Server crashed mid-upload: nothing to do. The next plugin load uploads every leftover pair `init → chunk[0..N] → complete`
from the start; a backend that writes chunks at their offset handles the repeat.

Backend was down: the queued job keeps retrying in 120-second rounds and goes through once the backend is back.
To retry at once, reload the plugin:

```
meta unload <id>
meta load addons/demos/demos
```

Wrong `token`, every upload aborts with 401: fix the config, then reload the plugin. `ScanPending` picks up
everything that was abandoned.

A `.dem` without its `.json`: the server crashed between `tv_record` starting and `Recorder_Stop` running. The
recording is intact but has no metadata, and `ScanPending` skips it. Usually it is easier to upload the `.dem` out
of band. To recover it through the plugin:

1. Move the `.dem` to a safe place.
2. Write a minimal `.json` with `demo_uuid`, `map`, `start_time`, `end_time`, empty `rounds`.
3. Put both files back in `addons/data/demos/`.
4. Reload the plugin.

Leftover `.json.tmp` files: a crash during `WriteFileAtomic`. The `.tmp` is incomplete; delete it. The matching
`.json` either doesn't exist (crash before the rename) or is the previous good version (the rename is atomic).

```bash
find /path/to/addons/data/demos -name '*.tmp' -delete
```

## Retention

The plugin never deletes the `.json` files. Clean up with cron:

```bash
# Daily cron — drop metadata older than 90 days
find /path/to/addons/data/demos -name '*.json' -mtime +90 -delete

# Weekly cron — drop unsent demos older than 7 days (assume backend is permanently broken)
find /path/to/addons/data/demos -name '*.dem' -mtime +7 -delete
# WARNING: this deletes recordings that haven't successfully uploaded. Be sure first.
```

## Troubleshooting

| Symptom | Likely cause | Action |
|---|---|---|
| `meta list` doesn't show Demos | `.vdf` missing or wrong path | Check that `addons/metamod/demos.vdf` and `addons/demos/demos.so` exist |
| Plugin loads but `tv_record` doesn't start on `round_start` | `Pisex/cs2-menus` not loaded, so `Utils API` is missing | Look for the Utils plugin in `meta list`; without it Demos exits at `AllPluginsLoaded` |
| All uploads stuck at `stage=0` (Init) | The backend does not accept `init` | `demos_status` and the server log show the reason the site gave (`the site refused: …`); check the site's error log |
| Uploads go through but `complete` always returns 503 | The backend's size check fails, so chunks are not assembled correctly | Check that chunks land at `n * CHUNK_SIZE` offsets and the `total_size` stored on `init` |
| `demos_status` shows `steam_ready=0` for minutes after start | The server hasn't logged into Steam (Game Server Login Token issue) | Check `sv_setsteamaccount`, the GSLT, the firewall to Steam |
| Demo records fine but is corrupt on the backend | The receiver writes chunks out of order | Write each chunk at offset `n * CHUNK_SIZE`, or lock the file (`flock()`) while appending |
| Upload OK in the logs but the file on the backend has the wrong size | `kHttpAbsTimeoutMs` too low for very large demos and slow backends | Raise `kHttpAbsTimeoutMs` in `demos.cpp` and rebuild, or use smaller chunks |
| The server crashes on `meta unload` | A pending NextFrame retry callback ran after Unload | `g_bUnloading` guards all callbacks, so this should not happen; report it with the `coredump` |

Per upload of a 60-minute match (about 80 MiB, 40 chunks): about 50 ms of sequential disk read, 42 requests
(`init`, 40 chunks, `complete`), about 10-20 s wall time to a 1 Gbps backend. The main thread does one `read` and
one JSON serialisation per chunk callback, on the order of milliseconds. Chunks go one after another on purpose:
most receivers need them in order. Parallel chunk POSTs (for example S3 multipart) are not supported.

## Build from source

Commands and paths below are relative to the `demos/` folder of the repository.

### Metamod:Source

Needs Ubuntu 20.04 (or an equivalent with gcc-9), Python 3, AMBuild, setuptools 45.2.0, a Metamod:Source checkout
(`$MMS_PATH`), an S2SDK (cs2) checkout (`$HL2SDK_ROOT/hl2sdk-cs2`) and [Pisex/SchemaEntity](https://github.com/Pisex/SchemaEntity)
(schema accessors such as `CCSPlayerController` and `CTeam`, build time only) next to `demos/`. Names and
SteamIDs are read directly from `CCSPlayerController`.

```bash
pip install git+https://github.com/alliedmodders/ambuild
export MMS_PATH=/path/to/metamod-source
export HL2SDK_ROOT=/path/to/sdks    # must contain hl2sdk-cs2/
git clone https://github.com/Pisex/SchemaEntity ../SchemaEntity

git -C ../SchemaEntity checkout e7965b3c83ec684d44584ee6457c5482ee5d9db1
bash prepare-schemaentity.sh ../SchemaEntity

mkdir build && cd build
python3 ../configure.py \
  --sdks=cs2 \
  --targets=x86_64 \
  --enable-optimize \
  --hl2sdk-manifests=$MMS_PATH/hl2sdk-manifests \
  --mms_path=$MMS_PATH \
  --hl2sdk-root=$HL2SDK_ROOT
ambuild
```

The output is `build/package/addons/demos/demos.so` and `build/package/addons/metamod/demos.vdf`.

### CounterStrikeSharp and SwiftlyS2

Needs the .NET 10 SDK; runs on Linux, Windows and macOS (the framework APIs are compile-time references only).

```bash
./build.sh              # C#: core tests → CounterStrikeSharp + SwiftlyS2 builds → dist/Demos_{cssharp,swiftly}_<v>.zip
```

| Path | What |
|---|---|
| `core/Demos.Core` | recorder, metadata JSON, uploader, config; no framework dependency |
| `core/Demos.Core.Tests` | xUnit: chunking, retry schedule, terminal 4xx, recovery scan, JSON/UTF-8, config |
| `cssharp/` | CounterStrikeSharp adapter (built against 1.0.369, the first .NET 10 build) |
| `swiftly/` | SwiftlyS2 adapter (built against SwiftlyS2.CS2 1.4.9) |

## Uninstall

```bash
rm <csgo-root>/game/csgo/addons/metamod/demos.vdf
rm -r <csgo-root>/game/csgo/addons/demos
# Optionally: archive demos before removing
rm -r <csgo-root>/game/csgo/addons/data/demos
```

Metamod skips the plugin on the next launch.

## License

GPL-3.0, see [LICENSE](../../LICENSE).
