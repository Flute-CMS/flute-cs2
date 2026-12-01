# Demos: протокол загрузки и метаданные

[English version](reference.md)

Справочник для разработчиков бэкенда. Установка и эксплуатация описаны в [README.ru.md](README.ru.md).

## Протокол загрузки

Плагин шлёт POST-запросы трёх видов на адрес `site`, на сайте Flute это его `/api/v1/demos/upload`. Токен не
передаётся: каждый запрос подписывается им так же, как запросы GameLink, и читаются только ответы, подписанные
сайтом (см. [Аутентификация](#аутентификация)).

```
init  --->  chunk[0]  --->  chunk[1]  --->  ...  --->  chunk[N-1]  --->  complete
```

- Строго по очереди: от одного сервера в каждый момент идёт только один HTTP-запрос. Части идут по порядку,
  потому что большинству приёмников так нужно; параллельного режима нет.
- При временных сбоях (5xx, ошибки сети, тайм-ауты) каждый шаг повторяется до 5 раз с паузами (2/5/15/30/60 с),
  потом задание ждёт 120 секунд и начинает новый круг повторов, пока сервер работает.
- Если `complete` не проходит и после короткого окна повторов, следующий круг начинается с `init` и шлёт части
  заново с `0`. Так идемпотентный бэкенд сам исправляет частичные или несогласованные загрузки.
- Ответ, который сайт не подписал для этого запроса, подписанный 401 и подписанный 429 тоже считаются временными
  сбоями.
- Остальные ответы 4xx окончательные: задание уходит из очереди, а демка остаётся на диске, и следующая загрузка
  плагина попробует снова, когда настройки или бэкенд исправят.
- Перенаправления не выполняются: 3xx окончательный. Указывайте в `site` конечный адрес.

Плагины для CounterStrikeSharp и SwiftlyS2 шлют те же запросы через .NET `HttpClient`, что плагин для Metamod
через Steam `ISteamHTTP`: те же адреса, та же подпись, те же поля формы (UTF-8, form-urlencoded), те же сырые
байты частей.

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

Сервер должен:

1. Выделить место под `upload_id` (например, `mkdir /uploads/<upload_id>/`).
2. Сохранить `json_data` (например, `<upload_id>/metadata.json`).
3. Если `metadata.voice.enabled == true`, пометить загрузку для извлечения голоса после окончания демки.
4. Ответить `200 OK` с `{"ok":true}`, подписанным.

`init` должен быть идемпотентным. Повтор или полный перезапуск для того же `upload_id` должен переиспользовать
или сбрасывать существующий каталог загрузки, а не создавать второй матч.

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

`<n>` означает номер части, считая с нуля. Плагин шлёт части по порядку: `0, 1, 2, …`.

Сервер должен:

1. Дописать тело в `<upload_id>/demo.dem` (или записать по смещению `n * CHUNK_SIZE`).
2. Ответить `200 OK`.

Если сеть потеряла ответ после того, как сервер записал часть, плагин повторит тот же `chunk=N`. Бэкенду стоит
либо писать по смещению (это идемпотентно само по себе), либо запоминать номера принятых частей и пропускать
повторы.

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

Сервер должен:

1. Проверить, что у него есть все `total_chunks` частей.
2. Перенести или закрыть демку (например, переименовать в постоянный путь).
3. Если в метаданных включён голос, запустить извлечение голоса и сохранить отрезки по игрокам и времени до
   уведомления панели (см. [Голос](#голос)). Делать это после того, как загрузка `.dem` завершена, и никогда на
   игровом сервере.
4. Ответить `200 OK`.

После успешного `complete` плагин удаляет локальный `<uuid>.dem` (`.json` остаётся как запись), снимает задание
с очереди и берётся за следующее.

### Аутентификация

Токен берётся из админки Flute (токен сервера) и никогда не отправляется. При K = hex(sha256(token)):

- `X-Flute-Key`: первые 32 шестнадцатеричных символа hex(sha256(K)).
- `X-Flute-Signature`: `"sha256=" + hex(hmac_sha256(K, timestamp + "\n" + "POST" + "\n" + path?query + "\n" + hex(sha256(body)) + "\n" + nonce))`,
  по точной цели запроса (с подкаталогом и строкой запроса) и точным отправленным байтам тела.
- Ответ: `{"signed": "<тело>", "signature": "sha256=" + hex(hmac_sha256(K, "response\n" + nonce + "\n" + status + "\n" + hex(sha256(тело))))}`;
  в `<тело>` лежит `{"ok":true}` или конверт ошибки. На неизвестный токен приходит голый 401, и загрузка
  останавливается.

### Тайм-ауты HTTP

На запрос: 30 секунд без сетевой активности, 120 секунд всего. Их можно поменять в `demos.cpp` (Metamod) или
`core/Demos.Core/Uploader.cs` (CounterStrikeSharp / SwiftlyS2), если бэкенд обрабатывает загрузку синхронно и
ему обычно нужно больше времени. Значения по умолчанию рассчитаны на сервер, который быстро пишет на диск и сразу
отвечает.

## Схема метаданных

Файл `<uuid>.json` и поле `json_data` запроса `init` содержат метаданные матча: это контракт, который бэкенд
хранит, а панель показывает. Ключи отсортированы, отступ 4 пробела, UTF-8 как есть.

### Верхний уровень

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

| Поле | Тип | Откуда |
|---|---|---|
| `demo_uuid` | `uint64` | `time*1e6 + counter`, монотонно |
| `map` | `string` | `gpGlobals->mapname` в момент начала записи |
| `start_time` | `int64` | `time(nullptr)` при запуске `tv_record` |
| `end_time` | `int64` | `time(nullptr)` при `Recorder_Stop` |
| `ct_score` | `int` | сущность `cs_team_manager` с `m_iTeamNum == 3` |
| `t_score` | `int` | `cs_team_manager` с `m_iTeamNum == 2` |
| `match_id` | `string`, необязательно | идентификатор матча, который [FluteCS2Connect](../connect/README.ru.md) сообщает в sync (`match.id`, новый на каждой карте). Берётся при начале записи и сохраняется при восстановлении после сбоя и при загрузке, которая заканчивается на следующей карте. Нет, если FluteCS2Connect не загружен. По нему Flute CMS привязывает демку к матчу. |
| `voice` | `Voice` | состояние записи голоса и соответствие слотов игроков для извлечения голоса |
| `rounds` | `array<Round>` | по записи на каждый раунд (и одна на разминку, если она была) |
| `platform` | `string`, необязательно | `"source"` ([FluteSourceDemos](https://github.com/Flute-CMS/flute-source/blob/main/docs/demos/README.ru.md)) или `"goldsrc"` ([FluteCS16Demos](https://github.com/Flute-CMS/flute-cs16/blob/main/docs/demos/README.ru.md)). Этот плагин для CS2 его не шлёт: отсутствие значит `"cs2"`. |
| `game` | `string`, необязательно | папка игры на Source/GoldSrc (`"csgo"`, `"cstrike"`, `"tf"`, ...). В метаданных CS2 нет. |

Порты для Source (SourceMod) и CS 1.6 (AMX Mod X) загружают по тому же протоколу и с этой же схемой, поэтому
один бэкенд принимает все три. Поля, которых у платформы нет, не пишутся, а не подделываются: у CS 1.6 нет
ассистов и разминки, у Source 1 нет экономической статистики CS2. Порт для CS 1.6 ещё добавляет строку `authid`
в объекты игроков, потому что у клиентов без Steam нет SteamID64 (`"0"`). Каждый порт описывает свои отличия в своём руководстве:
[Source](https://github.com/Flute-CMS/flute-source/blob/main/docs/demos/README.ru.md#отличия-от-cs2),
[CS 1.6](https://github.com/Flute-CMS/flute-cs16/blob/main/docs/demos/README.ru.md#отличия-метаданных-от-cs2). Бэкенду стоит ветвиться по `platform` (и по `game` для названий команд вроде RED/BLU в
TF2), а не считать, что всё пришло из CS2.

### Голос

Звук голоса встроен в загруженный `.dem`; файлов WAV или Opus этот плагин не загружает. Бэкенд читает голосовые
пакеты из демки, группирует их по отправителю и делает из них звук для просмотра.

Путь записи голоса:

```
round_start
-> tv_record addons/data/demos/<uuid>.dem
-> plugin applies tv_enable_dynamic/tv_enable/tv_relayvoice/tv_transmitall
-> IVEngineServer2::SetClientListening hook forces SourceTV receiver to hear real player senders
-> SourceTV writes voice packets into the .dem
-> upload init/chunk/complete sends metadata + raw .dem
-> backend extracts voice packets from the completed .dem
```

Объект `voice`:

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

`participants[]` связывает слот игрока на сервере с SteamID и ником. Извлекатель читает каждый голосовой пакет из
демки, сопоставляет слот отправителя с `participants[].slot`, склеивает соседние пакеты в отрезки речи и пишет
`segments.json` и файлы WAV с отрезками такого вида:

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

Делите по SteamID64, по настраиваемому промежутку между пакетами, по границам раундов (`round_start` /
`round_end`) и по предельной длине отрезка на случай открытого микрофона. Игрок сказал фразу, замолчал и после
промежутка заговорил снова: это две записи для одного SteamID. Если граница раунда приходится на чью-то речь,
текущий отрезок закрывается, а следующий пакет начинает новый.

Пишите WAV, когда отрезок закрывается; в памяти держите только открытые отрезки, а не все пакеты демки. Несколько
говорящих одновременно поддерживаются: пакеты группируются по SteamID64/XUID отправителя, так что 20 игроков,
говорящих разом, дают до 20 независимых открытых отрезков. Игровой сервер звук не декодирует и не смешивает.

### Round

Раунд добавляется в `rounds[]`, когда срабатывает следующий `round_start`, или при остановке записи. Поэтому
последний раунд матча закрывается путём `tv_stoprecord`, а не `round_start`.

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

| Поле | Тип | Примечания |
|---|---|---|
| `round_num` | `int` | `m_totalRoundsPlayed`. Может быть `0`, если правила игры недоступны. |
| `warmup` | `bool` | `true`, если раунд был разминкой (`m_bWarmupPeriod` на round_end) или закончился через `warmup_end`. |
| `winner` | `string` | `"CT"`, `"T"` или `""` (разминка). |
| `time` | `int64` | Время закрытия раунда. |
| `events` | `array<Event>` | Только события `player_death`. Необязательно: в раундах без убийств ключа нет. |
| `chat` | `array<ChatMsg>` | Весь чат раунда, кроме админских команд (`!`/`/`). Необязательно. |
| `players` | `array<Player>` | Снимок статистики в конце раунда. |

Плагин считает `warmup_end` концом раунда с `winner == ""` и `warmup: true`; бэкенду, который ждёт непустого
победителя, стоит обрабатывать разминку отдельно. Последний раунд добавляется в `Recorder_Stop`, поэтому его
`time` равен времени остановки записи, а не настоящему концу раунда; события конца раунда нет.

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

| Поле | Тип | Откуда |
|---|---|---|
| `time` | `int64` | время, когда сработало событие |
| `event` | `string` | имя события (всегда `player_death`) |
| `data.victim` / `data.attacker` | `{ name, steamid64 }` | `pEvent->GetPlayerSlot("userid")` → `CCSPlayerController` |
| `data.assister` | объект или `null` | null, если ассиста не было |
| `data.weapon` | `string` | класс оружия |
| `data.headshot` | `bool` | из события |
| `data.dominated` | `int` | из события |
| `data.revenge` | `int` | из события |
| `data.wipe` | `int` | из события |
| `data.penetrated` | `int` | из события (число прострелов) |
| `data.noscope` | `bool` | из события |
| `data.throughsmoke` | `bool` | из события |
| `data.attackerblinded` | `bool` | из события |
| `data.distance` | `float` | из события (в юнитах) |

SteamID передаются строками, чтобы JS-клиенты не теряли точность. Ники очищаются по UTF-8: неверные
последовательности байтов вырезаются до вставки (иначе `nlohmann::json::dump` бросил бы исключение).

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

Чат пишется только во время записи демки. Команды в стиле админки, начинающиеся с `!` или `/`, отбрасываются.

### Снимок игрока (по раунду)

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

| Поле | Откуда |
|---|---|
| `name`/`steamid64` | `CCSPlayerController::GetPlayerName()` / `m_steamID()` |
| `team` | `m_iTeamNum`: `2 → "T"`, остальное → `"CT"` |
| `data.*` | `m_pActionTrackingServices->m_matchStats().<field>` |

Снимок делается, когда раунд закрывается. Игрока, вышедшего посреди раунда, в снимке этого раунда нет, но его
событие `player_death` останется, потому что события добавляются сразу.

### Чего нет в метаданных

- Ботов: они отфильтровываются из снимков `players`.
- Зрителей и отключившихся слотов (`m_iConnected != PlayerConnected`).
- Слотов дальше `gpGlobals->maxClients` (никакого мусора из лишних ячеек таблицы слотов).
- Позиций игроков и углов прицела по тикам: они внутри самого `.dem`.
