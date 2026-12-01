# Demos: upload protocol and metadata

[Русская версия](reference.ru.md)

Reference for backend developers. Installation and operation are in [README.md](README.md).

## Upload protocol

The plugin POSTs three kinds of requests to the `site` URL, on a Flute site its `/api/v1/demos/upload`. The token
never travels: every request is signed with it as GameLink requests are, and only answers the site signed are
read (see [Authentication](#authentication)).

```
init  --->  chunk[0]  --->  chunk[1]  --->  ...  --->  chunk[N-1]  --->  complete
```

- Strictly sequential: only one HTTP request is in flight per server at any time. Chunks go in order because most
  receivers need them in order; there is no parallel mode.
- Each step retries up to 5 times with backoff (2/5/15/30/60 s) on transient failures (5xx, network errors,
  timeouts), then parks for 120 seconds and starts another retry round while the server stays online.
- If `complete` keeps failing after the short retry window, the next retry round restarts from `init` and resends
  chunks from `0`, so an idempotent backend can repair partial or inconsistent uploads without operator action.
- An answer the site did not sign for the request, a signed 401 and a signed 429 count as transient failures too.
- Other 4xx responses are terminal: the job leaves the live queue and the demo stays on disk for the next plugin
  load to retry after the configuration or backend issue is fixed.
- Redirects are not followed: a 3xx is terminal. Point `site` at the final URL.

The CounterStrikeSharp and SwiftlyS2 plugins send the same requests with .NET `HttpClient` as the Metamod plugin
does with Steam `ISteamHTTP`: same URLs, same signature, same form fields (UTF-8, form-urlencoded), same raw chunk
bytes.

### init

```
POST <site>?action=init
Headers:
  Content-Type:      application/x-www-form-urlencoded
  X-Flute-Key:       <key id of the token>
  X-Flute-Timestamp: <unix ms>
  X-Flute-Nonce:     <fresh per request>
  X-Flute-Signature: sha256=<hmac over this request>
Body (form-urlencoded):
  upload_id=<uuid>            uint64 as decimal string, e.g. "1729012345000001"
  json_data=<metadata json>   the full metadata blob, see Metadata schema
  total_size=<bytes>          int64 as decimal string, total demo file size
```

The server should:

1. Reserve storage for `upload_id` (e.g. `mkdir /uploads/<upload_id>/`).
2. Persist `json_data` (e.g. `<upload_id>/metadata.json`).
3. If `metadata.voice.enabled == true`, mark the upload for voice extraction after the demo is complete.
4. Reply `200 OK` with `{"ok":true}`, signed.

`init` must be idempotent. A retry or full restart for the same `upload_id` should reuse or reset the existing
upload directory instead of creating a duplicate match.

### chunk

```
POST <site>?action=chunk&upload_id=<uuid>&chunk=<n>
Headers:
  Content-Type:      application/octet-stream
  X-Flute-Key:       <key id of the token>
  X-Flute-Timestamp: <unix ms>
  X-Flute-Nonce:     <fresh per request>
  X-Flute-Signature: sha256=<hmac over this request>
Body: raw bytes (≤ 2 MiB)
```

`<n>` is the 0-based chunk index. The plugin sends chunks in order: `0, 1, 2, …`.

The server should:

1. Append (or write at offset `n * CHUNK_SIZE`) the body to `<upload_id>/demo.dem`.
2. Reply `200 OK`.

If the network drops the response after the server wrote the chunk, the plugin retries the same `chunk=N`. The
backend should either use offset writes (idempotent by construction) or track received chunk indices and skip
duplicates.

### complete

```
POST <site>?action=complete
Headers:
  Content-Type:      application/x-www-form-urlencoded
  X-Flute-Key:       <key id of the token>
  X-Flute-Timestamp: <unix ms>
  X-Flute-Nonce:     <fresh per request>
  X-Flute-Signature: sha256=<hmac over this request>
Body (form-urlencoded):
  upload_id=<uuid>
  total_chunks=<n>            decimal string, the total number of chunks the plugin sent
```

The server should:

1. Verify it has all `total_chunks` chunks.
2. Move or finalise the demo (e.g. rename to a permanent path).
3. If voice is enabled in metadata, run a voice extraction job and store per-player, per-timing segments before
   notifying the dashboard (see [Voice](#voice)). Run it after the `.dem` upload is complete, never on the game
   server.
4. Reply `200 OK`.

On a successful `complete` the plugin removes the local `<uuid>.dem` (the `.json` stays as a record), pops the job
from the queue and starts the next one.

### Authentication

The token is the server token from the Flute admin panel and is never sent. With K = hex(sha256(token)):

- `X-Flute-Key`: the first 32 hex characters of hex(sha256(K)).
- `X-Flute-Signature`: `"sha256=" + hex(hmac_sha256(K, timestamp + "\n" + "POST" + "\n" + path?query + "\n" + hex(sha256(body)) + "\n" + nonce))`,
  over the exact request target (sub-folder and query included) and the exact body bytes sent.
- The answer is `{"signed": "<body>", "signature": "sha256=" + hex(hmac_sha256(K, "response\n" + nonce + "\n" + status + "\n" + hex(sha256(body))))}`;
  `<body>` is `{"ok":true}` or an error envelope. An unknown token gets a bare 401, which stops the upload.

### HTTP timeouts

Per request: 30 seconds without network activity, 120 seconds absolute. Change them in `demos.cpp` (Metamod) or
`core/Demos.Core/Uploader.cs` (CounterStrikeSharp / SwiftlyS2) if the backend processes uploads synchronously and
routinely needs more time. The defaults assume the server writes to disk fast and replies at once.

## Metadata schema

The `<uuid>.json` file and the `json_data` field of `init` hold the per-match metadata: the contract the backend
stores and the dashboard renders. Keys are sorted, indented by 4 spaces, raw UTF-8.

### Top level

```jsonc
{
  "demo_uuid":  1729012345000001,   // uint64, also the filename stem
  "map":        "de_dust2",         // map name at the start of the recording
  "start_time": 1729012345,         // unix timestamp (int64), recording start
  "end_time":   1729012999,         // unix timestamp (int64), recording stop
  "ct_score":   13,                 // final CT round wins (int)
  "t_score":    11,                 // final T  round wins (int)
  "match_id":   "c1f0a2b3d4e5f607", // optional, FluteCS2Connect's sync.match.id
  "voice":      { /* Voice */ },     // SourceTV voice capture/extraction contract
  "rounds":     [ /* Round[] */ ]
}
```

| Field | Type | Source |
|---|---|---|
| `demo_uuid` | `uint64` | `time*1e6 + counter`, monotonic |
| `map` | `string` | `gpGlobals->mapname` snapshotted at recording start |
| `start_time` | `int64` | `time(nullptr)` when `tv_record` ran |
| `end_time` | `int64` | `time(nullptr)` when `Recorder_Stop` ran |
| `ct_score` | `int` | `cs_team_manager` entity with `m_iTeamNum == 3` |
| `t_score` | `int` | `cs_team_manager` with `m_iTeamNum == 2` |
| `match_id` | `string`, optional | the match id [FluteCS2Connect](../connect/README.md) reports in sync (`match.id`, new on every map), taken when the recording starts and kept through crash recovery and an upload that finishes on a later map. Absent when FluteCS2Connect is not loaded. Flute CMS links the demo to that match by it. |
| `voice` | `Voice` | capture status and player slot mapping for voice extraction |
| `rounds` | `array<Round>` | one entry per round (and one for warmup if it ran) |
| `platform` | `string`, optional | `"source"` ([FluteSourceDemos](https://github.com/Flute-CMS/flute-source/blob/main/docs/demos/README.md)) or `"goldsrc"` ([FluteCS16Demos](https://github.com/Flute-CMS/flute-cs16/blob/main/docs/demos/README.md)). This CS2 plugin does not send it: absent means `"cs2"`. |
| `game` | `string`, optional | game folder on Source/GoldSrc (`"csgo"`, `"cstrike"`, `"tf"`, ...). Absent from CS2 metadata. |

The Source (SourceMod) and CS 1.6 (AMX Mod X) ports upload with the same protocol and this schema, so one backend
receives all three. Fields a platform cannot provide are omitted rather than faked: CS 1.6 has no assists and no
warmup, Source 1 has none of the CS2 economy stats. The CS 1.6 port also adds an `authid` string to player objects
because non-Steam clients have no SteamID64 (`"0"`). Each port lists its differences in its guide:
[Source](https://github.com/Flute-CMS/flute-source/blob/main/docs/demos/README.md#differences-from-cs2),
[CS 1.6](https://github.com/Flute-CMS/flute-cs16/blob/main/docs/demos/README.md#metadata-differences-from-cs2). Backends should branch on `platform` (and `game` for team labels such as TF2 RED/BLU) instead
of assuming CS2.

### Voice

Voice audio is embedded in the uploaded `.dem`; this plugin uploads no WAV or Opus files. The backend reads the
voice packets from the demo, groups them by sender and produces the voice assets for the viewer.

The capture path:

```
round_start
-> tv_record addons/data/demos/<uuid>.dem
-> plugin applies tv_enable_dynamic/tv_enable/tv_relayvoice/tv_transmitall
-> IVEngineServer2::SetClientListening hook forces SourceTV receiver to hear real player senders
-> SourceTV writes voice packets into the .dem
-> upload init/chunk/complete sends metadata + raw .dem
-> backend extracts voice packets from the completed .dem
```

The `voice` object:

```jsonc
{
  "enabled": true,
  "storage": "embedded_in_sourcetv_demo",
  "capture_source": "SourceTV/GOTV",
  "sourcetv_listen_all": true,
  "server_auto_config": [
    "tv_enable_dynamic 1",
    "tv_enable 1",
    "tv_relayvoice 1",
    "tv_transmitall 1"
  ],
  "separation": {
    "stage": "postprocess_demo",
    "speaker_key": "voice packet sender slot mapped through participants[].slot/steamid64",
    "timing_key": "demo tick mapped to match timeline by the demo parser",
    "recommended_output": "voice_segments[] grouped by steamid64 with start_tick/end_tick/start_seconds/end_seconds and audio path"
  },
  "playback_console": {
    "tv_listen_voice_indices": "-1",
    "tv_listen_voice_indices_h": "-1"
  },
  "privacy_notice_required": true,
  "participants": [
    {
      "steamid64": "76561197960287930",
      "name": "Player",
      "slot": 3,
      "team": "CT",
      "first_seen_time": 1729012345,
      "last_seen_time": 1729012570
    }
  ]
}
```

`participants[]` maps the live server slot to SteamID and name. The extractor reads each voice packet from the
demo, maps its sender slot to `participants[].slot`, decodes adjacent packets into speech ranges and writes
`segments.json` plus WAV files, with segments like:

```jsonc
{
  "voice_segments": [
    {
      "steamid64": "76561197960287930",
      "slot": 3,
      "start_tick": 12800,
      "end_tick": 13120,
      "start_seconds": 100.0,
      "end_seconds": 102.5,
      "audio_path": "voice/76561197960287930/0001.wav"
    }
  ]
}
```

Split by SteamID64, by a configurable packet gap, by round boundaries (`round_start` / `round_end`) and by a
maximum segment length that guards against an open mic. A player who says one phrase, stops, then speaks again
after the gap gives two entries for the same SteamID. When a round boundary falls while someone is talking, close
the active segment and start a new one with the next packet.

Write the WAV when each segment closes; only the voice ranges still open need to be buffered, not every packet of
the demo. Simultaneous speakers are supported: packets are grouped by sender SteamID64/XUID, so 20 players talking
at once become up to 20 independent active segments. The game server does not decode or mix audio.

### Round

A round is appended to `rounds[]` when the next `round_start` fires, or at recording stop. So the last round of a
match is finalised by the `tv_stoprecord` path, not by `round_start`.

```jsonc
{
  "round_num": 13,                  // CCSGameRules::m_totalRoundsPlayed
  "warmup":    false,               // true for the warmup round
  "winner":    "CT",                // "CT" | "T" | "" (empty for warmup_end)
  "time":      1729012567,          // unix ts when this round was finalised
  "events":    [ /* Event[] */ ],   // optional, only present if events fired
  "chat":      [ /* ChatMsg[] */ ], // optional
  "players":   [ /* Player[] */ ]   // snapshot taken at round end
}
```

| Field | Type | Notes |
|---|---|---|
| `round_num` | `int` | `m_totalRoundsPlayed`. May be `0` if game rules are unavailable. |
| `warmup` | `bool` | `true` if this round was warmup (`m_bWarmupPeriod` at round_end), or if the round ended via `warmup_end`. |
| `winner` | `string` | `"CT"`, `"T"`, or `""` (warmup). |
| `time` | `int64` | Wall clock at round finalisation. |
| `events` | `array<Event>` | Only `player_death` events. Optional: the key is absent for rounds with no kills. |
| `chat` | `array<ChatMsg>` | All in-round chat that wasn't an admin command (`!`/`/`). Optional. |
| `players` | `array<Player>` | Snapshot of stats at round end. |

The plugin treats `warmup_end` as a round end with `winner == ""` and `warmup: true`; a backend that expects a
non-empty winner should special-case warmup rounds. The final round is appended during `Recorder_Stop`, so its
`time` is the recording stop time, not the real round end; no round-end event is emitted.

### Event (player_death)

```jsonc
{
  "time":  1729012570,
  "event": "player_death",
  "data": {
    "victim":   { "name": "...", "steamid64": "765..." },
    "attacker": { "name": "...", "steamid64": "765..." },
    "assister": { "name": "...", "steamid64": "765..." },   // or null
    "weapon":          "ak47",
    "headshot":        true,
    "dominated":       0,
    "revenge":         0,
    "wipe":            0,
    "penetrated":      0,
    "noscope":         false,
    "throughsmoke":    false,
    "attackerblinded": false,
    "distance":        12.5
  }
}
```

| Field | Type | Source |
|---|---|---|
| `time` | `int64` | wall clock when the event fired |
| `event` | `string` | event name (always `player_death`) |
| `data.victim` / `data.attacker` | `{ name, steamid64 }` | `pEvent->GetPlayerSlot("userid")` → `CCSPlayerController` |
| `data.assister` | object or `null` | null if no assister |
| `data.weapon` | `string` | weapon classname |
| `data.headshot` | `bool` | from event |
| `data.dominated` | `int` | from event |
| `data.revenge` | `int` | from event |
| `data.wipe` | `int` | from event |
| `data.penetrated` | `int` | from event (wallbang count) |
| `data.noscope` | `bool` | from event |
| `data.throughsmoke` | `bool` | from event |
| `data.attackerblinded` | `bool` | from event |
| `data.distance` | `float` | from event (units) |

SteamIDs are sent as strings to keep their precision in JS clients. Names are UTF-8 sanitised: invalid byte
sequences are stripped before insertion (otherwise `nlohmann::json::dump` would throw).

### ChatMsg

```jsonc
{
  "name":      "Player",
  "steamid64": "76561197960287930",
  "message":   "ez win",
  "time":      1729012575,
  "team":      false             // true for team-chat
}
```

Chat is recorded only while a demo is active. Admin-style commands starting with `!` or `/` are filtered out.

### Player snapshot (per round)

```jsonc
{
  "name":      "Player",
  "steamid64": "76561197960287930",
  "team":      "CT",                  // "CT" | "T"
  "data": {
    "kills":           5,
    "deaths":          2,
    "assists":         1,
    "damage":          412,
    "equipment_value": 4700,
    "money_saved":     0,
    "kill_reward":     1500,
    "live_time":       72,
    "headshot_kills":  3,
    "objective":       0,
    "cash_earned":     2400,
    "utility_damage":  44,
    "enemies_flashed": 2
  }
}
```

| Field | Source |
|---|---|
| `name`/`steamid64` | `CCSPlayerController::GetPlayerName()` / `m_steamID()` |
| `team` | `m_iTeamNum` mapped: `2 → "T"`, anything else → `"CT"` |
| `data.*` | `m_pActionTrackingServices->m_matchStats().<field>` |

The snapshot is taken when the round is finalised. A player who disconnected mid-round is absent from that
round's snapshot, but their `player_death` event still appears, because events are appended live.

### What is not included

- Bots are filtered out of `players` snapshots.
- Spectators and disconnected slots (`m_iConnected != PlayerConnected`) are skipped.
- Slots beyond `gpGlobals->maxClients` are skipped (no garbage from over-allocated slot tables).
- Per-tick player positions and aim angles: those are inside the `.dem` itself.
