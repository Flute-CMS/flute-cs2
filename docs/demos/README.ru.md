# Demos

[English version](README.md)

Плагин CS2 записывает GOTV-демки, собирает данные по каждому раунду (убийства, ассисты, чат, счёт) и загружает
всё на HTTP-адрес, обычно на сайт Flute CMS. Он нужен для архива матчей, проверки на читы и турниров.

Плагин есть для каждого из трёх фреймворков CS2; берите тот, на котором уже работает сервер. Все три говорят по
одному протоколу загрузки и пишут одинаковый JSON с метаданными ([reference.ru.md](reference.ru.md)), поэтому
один бэкенд обслуживает все серверы.

| Фреймворк | Каталог | Язык | Архив релиза | Куда ставится |
|---|---|---|---|---|
| Metamod:Source 2.x (+ [cs2-menus](https://github.com/Pisex/cs2-menus) Utils API) | `demos/` (`demos.cpp`) | C++ | `flute-cs2-demos-metamod-linux-<v>.zip` (Windows: `-windows-`) | `addons/demos/`, `addons/metamod/demos.vdf` |
| [CounterStrikeSharp](https://github.com/roflmuffin/CounterStrikeSharp) ≥ 1.0.369 | `cssharp/` | C# (.NET 10) | `flute-cs2-demos-css-<v>.zip` | `addons/counterstrikesharp/plugins/Demos/` |
| [SwiftlyS2](https://github.com/swiftly-solution/swiftlys2) ≥ 1.4.9 | `swiftly/` | C# (.NET 10) | `flute-cs2-demos-swiftly-<v>.zip` | `addons/swiftlys2/plugins/Demos/` |

Для CS2 1.42.0.1 используйте CounterStrikeSharp 1.0.381 или SwiftlyS2 1.5.4.
Для нативного варианта используйте сборку с S2SDK от 24 ноября 2026, Metamod:Source 2.0.0-git1491
и Linux-архивом `utils.zip` из [cs2-menus 1.9.2](https://github.com/Pisex/cs2-menus/releases/tag/1.9.2), обновлённым 24 ноября. Для Windows нужен utils, собранный под тот же игровой ABI.

Оба плагина на C# служат тонкими адаптерами над одной общей библиотекой без привязки к фреймворку
(`core/Demos.Core`): в ней запись, сборка метаданных и загрузчик. Её юнит-тесты запускаются на любой машине.

Что делает плагин:

- Пишет `.dem` на каждый матч, начиная с `round_start`, без действий админа.
- Пишет JSON с метаданными по раундам: убийства, ассисты, хедшоты, урон, стоимость снаряжения, сообщения чата.
- Заставляет SourceTV слышать живых игроков во время записи, поэтому голосовые пакеты попадают в `.dem`, и сам
  выставляет нужные квары TV и голоса. В метаданных есть соответствие участников голоса (слот, SteamID) для
  нарезки звука по игрокам на бэкенде.
- Загружает демку частями по 2 MiB прямо с диска (без чтения файла целиком и без временных файлов частей), с
  повторами (5 на шаг: 2/5/15/30/60 с) и тайм-аутами на запрос (30 с без активности, 120 с всего).
- Выбрасывает пустые записи: простаивающий сервер бесконечно пишет разминку, поэтому запись, на которую не зашёл
  ни один живой игрок, удаляется, а не загружается. Так и при обычной остановке, и при восстановлении после сбоя.
- Восстанавливается после падения: `<uuid>.json` + `<uuid>.dem` переживают перезапуск и загружаются при
  следующей загрузке плагина. Снимок метаданных обновляется каждый раунд, поэтому восстановленный матч
  сохраняет состав.
- Предупреждает, когда в очереди больше 5 загрузок, и пишет ошибку на 64; задания встают в очередь в любом
  случае.
- Пропускает любой UTF-8 (эмодзи, кириллицу, любые ники и сообщения); неверные байты вырезаются.
- Показывает состояние очереди командой `demos_status` в консоли или по RCON.
- Если на сервере стоит [FluteCS2Connect](../connect/README.ru.md), в метаданных есть `match_id`, матч, который
  сайт уже знает из sync; без него поле не пишется.

## Требования

- Выделенный сервер CS2, x86_64. Плагин для Metamod выходит под Linux и Windows.
- Одно из: Metamod:Source 2.x + [Pisex/cs2-menus](https://github.com/Pisex/cs2-menus) (Utils API), CounterStrikeSharp ≥ 1.0.369, SwiftlyS2 ≥ 1.4.9.
- Доступный HTTP(S)-адрес, который реализует протокол загрузки (запросы `init/chunk/complete`, см. [reference.ru.md](reference.ru.md)).
- Необязательно: [FluteCS2Connect](../connect/README.ru.md) под тот же фреймворк, для `match_id`. Для сборки и
  установки он не нужен: плагин ищет его, когда начинается запись.

## Установка

Ставьте одну сборку на сервер. GOTV пишет один файл за раз: когда другой рекордер (старый Demos на другом
фреймворке, плагин матчей) отправляет `tv_record <file>`, Demos закрывает свою запись без `tv_stoprecord` и ждёт,
пока та не остановится. Две сборки к тому же делили бы `addons/data/demos`, и проверка после сбоя одной загрузила
бы остатки другой.

Настроек в архивах нет никогда: в них лежит токен.

### Metamod:Source

1. Установите [cs2-menus](https://github.com/Pisex/cs2-menus) (Utils API).
2. Скачайте `flute-cs2-demos-metamod-linux-<v>.zip` (Windows: `-windows-`) со страницы [Releases](https://github.com/Flute-CMS/flute-cs2/releases)
   и распакуйте в `game/csgo/`. В архиве лежит папка `addons/`:
   `addons/demos/demos.so` (`demos.dll` на Windows) и `addons/metamod/demos.vdf`.
3. Запустите сервер один раз: появится `game/csgo/addons/configs/demos.ini` с пустыми значениями. Заполните их:
   ```
   "Demos"
   {
       "site"   "https://your-backend.example/upload.php"
       "token"  "your-secret-key"
   }
   ```
   На Flute CMS оба значения есть в админке: Серверы → ваш сервер → вкладка «Демки».
4. Перезапустите сервер (или `meta load addons/demos/demos`). Проверка: `meta list` → `Demos (1.0.0) by FlamesONE`.

### CounterStrikeSharp

1. Распакуйте `flute-cs2-demos-css-<v>.zip` в `game/csgo/` → `addons/counterstrikesharp/plugins/Demos/Demos.dll`.
2. Запустите сервер один раз: появится `addons/counterstrikesharp/configs/plugins/Demos/Demos.json`. Задайте `site` и `token`.
3. `css_plugins reload Demos` (или перезапуск). Проверка: `css_plugins list` показывает `Demos`.

### SwiftlyS2

1. Распакуйте `flute-cs2-demos-swiftly-<v>.zip` в `game/csgo/` → `addons/swiftlys2/plugins/Demos/Demos.dll`.
2. Запустите сервер один раз: появится `addons/swiftlys2/configs/plugins/Demos/config.json`. Задайте `site` и `token`.
3. Перезапустите сервер (или перезагрузите плагин через менеджер плагинов SwiftlyS2).

Следующий `round_start` начинает запись. Конец матча, `changelevel` или `cs_win_panel_match` её останавливают и
ставят загрузку в очередь.

## Настройки

Настройки читаются один раз, при загрузке плагина.

| Фреймворк | Файл | Формат |
|---|---|---|
| Metamod | `addons/configs/demos.ini` | KeyValues в стиле Source |
| CounterStrikeSharp | `addons/counterstrikesharp/configs/plugins/Demos/Demos.json` | JSON |
| SwiftlyS2 | `addons/swiftlys2/configs/plugins/Demos/config.json` | JSON |

В JSON те же ключи, что в `demos.ini`:

```jsonc
{
    "site": "https://demos.example.com/upload.php",
    "token": "a-real-secret-rotated-quarterly",
    "voice_capture": true,          // true/false, 1/0 or "1"/"0"
    "voice_privacy_notice": true
}
```

Если JSON-файла нет, он создаётся по этому шаблону (загрузка выключена, пока не задан `site`). Если файл не
разбирается (комментарии и запятые в конце допустимы), плагин сообщает об этом и не трогает файл; загрузка
выключена, пока его не исправят.

| Ключ | Обязателен | По умолчанию | Описание |
|---|---|---|---|
| `site` | да (для загрузки) | `""` | Полный адрес приёмника загрузок, на сайте Flute это его `/api/v1/demos/upload`. Должен начинаться с `http://` или `https://`. Плагин добавляет к нему `?action=init`, `?action=chunk&upload_id=…&chunk=N`, `?action=complete`. |
| `token` | да (для загрузки) | `""` | Токен сервера из админки Flute. Не отправляется: им подписывается каждый запрос ([reference.ru.md](reference.ru.md#аутентификация)). |
| `voice_capture` | нет | `"1"` | Ставьте `0`, только если сознательно нужны демки без голоса. |
| `voice_privacy_notice` | нет | `"1"` | Флаг в метаданных: панелям и бэкендам показать игрокам явное уведомление, что демка и голосовой чат записываются. |

`voice_capture` и `voice_privacy_notice` лучше не указывать, если менять их не нужно. При загрузке плагина и перед
каждой управляемой записью плагин сам выставляет нужные настройки SourceTV:

```
tv_enable_dynamic 1
tv_enable 1
tv_relayvoice 1
tv_transmitall 1
```

Проверки ниже одинаковы для обоих форматов:

| Условие | Что делает плагин |
|---|---|
| `site` пуст | Загрузка выключена. Демки по-прежнему пишутся локально. В консоли: `uploads disabled, demos will be kept locally`. |
| `site` не начинается с `http://` или `https://` | Загрузка выключена. Ошибка в журнале. `g_szURL` очищается. |
| `token` пуст или равен заглушке `some_secret_key` | Предупреждение в журнале. Загрузка всё равно пробуется; сайт её отклонит. |
| `voice_capture` равен `0` | Перехват «слышать всех» выключен, выставляются только `tv_enable_dynamic 1` / `tv_enable 1` (без SourceTV записи нет). Демки пишутся, но голоса игроков в SourceTV может не быть, если сервер или режим игры сам не даёт TV их слышать. |
| Нет `demos.ini` | Плагин создаёт его с пустыми `site` и `token` и пишет об этом в консоль. Пока оба не заданы, демки остаются на сервере. |

Чтобы применить изменения: `css_plugins reload Demos` на CounterStrikeSharp, перезагрузка плагина на SwiftlyS2
или перезапуск сервера. На Metamod (`meta list` показывает id плагина):

```
meta unload <id>
meta load addons/demos/demos
```

### Только локально

Режим с `site`, равным `""`, поддерживается полностью. Плагин пишет `<uuid>.dem` и рядом `<uuid>.json`, совсем не
запускает загрузку и не засоряет журнал ошибками и повторами. Подходит, чтобы вывозить демки своим способом
(rsync, cron с S3) вместо встроенного HTTP-загрузчика.

### Константы сборки

Это `constexpr` в `demos.cpp`, с теми же значениями в `core/Demos.Core/Uploader.cs` (`Tunables`) для плагинов на
C#. После правки нужна пересборка.

| Константа | По умолчанию | Что даёт |
|---|---|---|
| `kChunkSize` | `2 * 1024 * 1024` | Байт в одном POST части. Больше значит меньше запросов, но больше памяти под буфер и дольше окно тайм-аута на запрос. |
| `kHttpNetTimeoutSec` | `30` | Секунд без сетевой активности, после которых запрос обрывается. |
| `kHttpAbsTimeoutMs` | `120 000` | Жёсткий предел на запрос (init/chunk/complete), чтобы зависший сервер не держал очередь. |
| `kMaxRetriesPerStep` | `5` | Повторов на шаг до длинной паузы. |
| `kRetryRoundPauseSec` | `120` | Пауза после того, как временный сбой исчерпал `kMaxRetriesPerStep`; потом то же задание повторяется дальше, пока сервер работает. |
| `kBackoffSec` | `{2, 5, 15, 30, 60}` | Паузы между повторами. |
| `kQueueWarnThreshold` | `5` | Размер очереди, при котором каждое добавление пишет предупреждение. |
| `kQueueHardCap` | `64` | Размер очереди, при котором пишется ошибка (задания всё равно встают в очередь). |

## Команды

Все команды выполняются из консоли сервера или по RCON (слот `0` означает сервер). Игрок их вызвать не может.

`tv_record` начинает запись GOTV и даёт ей новый UUID.

- Без аргументов плагин создаёт UUID, вызывает `tv_record "addons/data/demos/<uuid>.dem"` и заводит JSON с
  метаданными. Это происходит само на первом `round_start`, если ничего не пишется.
- С аргументами плагин не вмешивается и отдаёт исходный `tv_record` движку (так `tv_record demo.dem` работает как
  раньше), а метаданные не собираются.
- Команда отказывает, если запись уже идёт (в журнале `Demo recording already in progress.`) или `gpGlobals` ещё
  не готов (в журнале `gpGlobals not ready, ignoring tv_record`).

`tv_stoprecord` закрывает текущую запись, пишет `<uuid>.json`, ставит загрузку в очередь и даёт движку
остановить GOTV. Срабатывает сама на событии `cs_win_panel_match`, на `OnMapEnd` и на
`changelevel/map/host_workshop_map/ds_workshop_changelevel`, вручную её можно вызвать в любой момент. После неё
`<uuid>.dem` и `<uuid>.json` лежат в `addons/data/demos/`, а задание загрузки стоит в очереди. Успешная загрузка
удаляет `.dem`; `.json` остаётся как запись.

`changelevel` / `map` / `host_workshop_map` / `ds_workshop_changelevel` перехватываются, но не подменяются. До
того как движок сменит карту, плагин синхронно останавливает активную запись (`tv_stoprecord` +
`Recorder_Stop`), чтобы загрузка встала в очередь до выгрузки карты.

`demos_status` выводит очередь загрузки:

```
[Demos] queue=2 running=1 steam_ready=1 voice_capture=1 url=https://demos.example.com/upload.php
  uuid=1729012345000001 stage=1 chunk=12 retries=0 waiting=0 bytes=25165824/52428800
  uuid=1729012999000002 stage=0 chunk=0 retries=2 waiting=1 bytes=0/8388608
```

| Поле | Смысл |
|---|---|
| `queue` | всего заданий (включая то, что грузится сейчас) |
| `running` | `1`, если загрузчик держит первое задание очереди |
| `steam_ready` | `1`, если `ISteamHTTP` готов (сервер вошёл в Steam) |
| `voice_capture` | `1`, если запись голоса через SourceTV включена |
| `url` | текущий адрес загрузки или `(disabled)`, если `site` пуст |
| `stage` | `0=Init`, `1=Chunk`, `2=Complete`, `3=Done` |
| `chunk` | номер следующей части (`12` значит, что 12 частей уже приняты) |
| `retries` | число повторов текущего шага; сбрасывается, когда начинается длинная пауза |
| `waiting` | `1`, если первое задание ждёт повтора, а не отправляет |
| `bytes` | загружено / всего |

На CounterStrikeSharp и SwiftlyS2 команды называются и работают так же:

- `tv_record`, `tv_stoprecord` и команды смены карты перехватываются как консольные команды сервера до
  исполнения (CounterStrikeSharp `AddCommandListener`, SwiftlyS2 `OnCommandExecuteHook`). Вызвать их могут только
  консоль сервера, RCON или сам плагин.
- `demos_status` зарегистрирована ровно под этим именем (SwiftlyS2: без префикса `sw_`) и отвечает только консоли
  сервера и RCON. Вывод тот же; `steam_ready` всегда `1`, потому что эти сборки грузят через .NET `HttpClient`, а
  не `ISteamHTTP`.
- Выгрузка или горячая перезагрузка плагина сначала останавливает идущую запись (метаданные дописываются, файлы
  остаются); следующая загрузка плагина продолжает загрузку демки.

Команд `demos_resume` (остатки подхватывает `ScanPending()` при старте), `demos_reload` (перезагрузите плагин, см.
[Настройки](#настройки)) и `demos_flush` (загрузка идёт всё время, пока сервер работает; при горячей выгрузке
текущие запросы отменяются, и демки продолжают грузиться при следующей загрузке) нет.

## Что загружается

На каждый матч на бэкенд приходят три вида запросов:

1. JSON с метаданными в `init`: карта, время начала и конца, счёт, убийства, чат и игроки по раундам, подсказки
   для извлечения голоса.
2. Двоичные части в `chunk`: сырой файл `.dem` кусками по 2 MiB.
3. Сигнал `complete`: все части дошли.

Бэкенд собирает части обратно в `.dem` и сохраняет метаданные. Формат запросов, подпись и поля метаданных описаны
в [reference.ru.md](reference.ru.md).

## Голос

Пока пишется демка, плагин заставляет SourceTV/GOTV слышать всех живых игроков, и голосовые пакеты, которые
получает SourceTV, попадают в `.dem`. Это подход `CS2-FixDemoVoiceChat`, встроенный в запись. Дополнительные
квары не нужны: плагин сам выставляет настройки SourceTV, перечисленные в [Настройках](#настройки).

Голос не загружается отдельными файлами, и плагин не декодирует Opus/Steam voice на игровом сервере. Бэкенд
извлекает его из готового `.dem` после `complete` (см. [reference.ru.md](reference.ru.md#голос)).

Плагин сохраняет те голосовые пакеты, которые SourceTV действительно получил и которые записала демка. Он не
восстановит пакеты, которые клиент не отправил, пакеты, потерянные до SourceTV, и звук, пропавший из-за падения
сервера или записи до того, как пакет был записан. В демках матчмейкинга Valve голосовых пакетов обычно нет.
Слоты игроков после выхода могут переиспользоваться, поэтому бэкенду стоит опираться на SteamID, а время брать из
тиков демки.

Чтобы слышать голос в клиенте CS2, перед загрузкой демки выполните:

```
tv_listen_voice_indices -1
tv_listen_voice_indices_h -1
playdemo yourdemo.dem
```

Пока `voice_capture` включён, матч записывает голос игроков. Подходящее уведомление для правил сервера:

```
This server records demos and voice chat for replay and moderation.
```

Не выключайте `voice_privacy_notice`, если уведомление не показывается другим способом.

## Отличия фреймворков

Условия начала и конца записи, протокол загрузки, числа повторов, тайм-аутов и очереди, восстановление после
сбоя, удаление пустых записей и схема JSON везде одинаковы. Отличается только то, как каждый фреймворк достаёт до
движка:

| | Metamod | CounterStrikeSharp / SwiftlyS2 |
|---|---|---|
| HTTP | Steam `ISteamHTTP`, ждёт входа в Steam (`steam_ready`) | .NET `HttpClient` в рабочем потоке, без зависимости от Steam; `demos_status` всегда показывает `steam_ready=1` |
| Голос SourceTV | перехватывает `IVEngineServer2::SetClientListening` и форсирует каждый вызов `SetClientListening(tv, player)` | переопределение «SourceTV слышит игрока», которое ставится, когда игрок заходит, говорит или начинается раунд |
| `voice.participants` | обновляется из перехвата голоса каждый кадр | обновляется при входе, голосовом пакете, начале и конце раунда и остановке |
| Настройки | `addons/configs/demos.ini` (KeyValues) | JSON с теми же ключами (`true`/`false` или `1`/`0`) |
| Выгрузка / горячая перезагрузка | идущая запись продолжается без метаданных | идущая запись останавливается и дописывается, а при следующей загрузке продолжается с диска |
| Порядок ключей в метаданных | nlohmann (по алфавиту, отступ 4 пробела) | так же: ключи по алфавиту, отступ 4 пробела, UTF-8 как есть |

## Файлы на диске

Все фреймворки пишут в `game/csgo/addons/data/demos/`, папка создаётся при первом запуске:

```
<uuid>.dem            raw GOTV recording (deleted after successful upload)
<uuid>.json           metadata (kept indefinitely as a historical record)
<uuid>.json.tmp       transient — present only during atomic write, leftover indicates a crash mid-write
```

Пару из `<uuid>.dem` и `<uuid>.json` можно продолжить: при загрузке плагина `ScanPending()` находит
такие пары и снова ставит их загрузку в очередь.

## Наблюдение

`demos_status` (см. [Команды](#команды)) подходит для панели наблюдения; опрашивайте раз в 30–60 с:

```bash
rcon "demos_status"
```

Плагин пишет в консоль. Отправляйте stdout/stderr `srcds` в сборщик журналов и настройте оповещения на строки:

- `[Demos] upload backlog: N jobs queued`: задание добавляется, когда в очереди 5 или больше.
- `[Demos] upload queue at hard cap (64)`: очередь разрослась, разбирайтесь сразу.
- `[Demos] upload retry K/5 in Ns (...)`: временный сбой бэкенда. Один-два нормально; непрерывный поток значит,
  что бэкенд лежит.
- `[Demos] upload aborted (...) uuid=X after K retries`: окончательный отказ. Демка остаётся на диске до
  следующей загрузки плагина.
- `[Demos] upload OK uuid=X bytes=Y in Zs`: загрузка завершена.

Место на диске:

```bash
du -sh /path/to/csgo/addons/data/demos/
ls -1 /path/to/csgo/addons/data/demos/*.dem | wc -l    # pending (unsent) demo count
ls -1 /path/to/csgo/addons/data/demos/*.json | wc -l   # historical metadata count
```

Если число `.dem` всё растёт, загрузки не доходят до конца: проверьте `demos_status` и бэкенд. Если на игровом
сервере кончилось место, `WriteFileAtomic` падает, ошибка пишется в журнал, а демка теряется.

## Восстановление

Загрузка идёт по одному запросу за раз. Временный сбой (5xx, ошибка сети, тайм-аут, неподписанный ответ,
подписанный 401 или 429) повторяется 5 раз с паузами, потом задание ждёт 120 с и начинает новый круг, и так
сколько угодно, пока сервер работает. Остальные ответы 4xx, в том числе голый 401 на неизвестный
токен, окончательные: задание уходит из очереди, демка остаётся на диске. Оставшуюся на диске пару `ScanPending()` загружает заново с `init` при следующей загрузке
плагина. На Metamod `ScanPending` запускается ещё и из `OnGameServerSteamAPIActivated`: пока сервер не вошёл в
Steam, загрузки откладываются с предупреждением и продолжаются, когда сервер снова подключится к Steam.

Сервер упал посреди загрузки: делать ничего не нужно. Следующая загрузка плагина грузит каждую оставшуюся пару
`init → chunk[0..N] → complete` с начала; бэкенд, который пишет части по смещению, спокойно принимает повтор.

Бэкенд лежал: задание в очереди повторяется кругами по 120 секунд и пройдёт, когда бэкенд поднимется. Чтобы
повторить сразу, перезагрузите плагин:

```
meta unload <id>
meta load addons/demos/demos
```

Неверный `token`, каждая загрузка обрывается с 401: исправьте настройки и перезагрузите плагин. `ScanPending`
подхватит всё брошенное.

`.dem` без своего `.json`: сервер упал между началом `tv_record` и `Recorder_Stop`. Запись цела, но метаданных
нет, и `ScanPending` её пропускает. Обычно проще загрузить `.dem` своим способом. Чтобы восстановить её через
плагин:

1. Перенесите `.dem` в безопасное место.
2. Напишите минимальный `.json` с `demo_uuid`, `map`, `start_time`, `end_time` и пустым `rounds`.
3. Верните оба файла в `addons/data/demos/`.
4. Перезагрузите плагин.

Остались файлы `.json.tmp`: сбой во время `WriteFileAtomic`. `.tmp` неполный, удалите его. Соответствующего
`.json` либо нет (сбой до переименования), либо это предыдущая целая версия (переименование атомарно).

```bash
find /path/to/addons/data/demos -name '*.tmp' -delete
```

## Хранение

Плагин никогда не удаляет файлы `.json`. Чистите их по cron:

```bash
# Daily cron — drop metadata older than 90 days
find /path/to/addons/data/demos -name '*.json' -mtime +90 -delete

# Weekly cron — drop unsent demos older than 7 days (assume backend is permanently broken)
find /path/to/addons/data/demos -name '*.dem' -mtime +7 -delete
# WARNING: this deletes recordings that haven't successfully uploaded. Be sure first.
```

## Если что-то не так

| Признак | Вероятная причина | Что делать |
|---|---|---|
| `meta list` не показывает Demos | Нет `.vdf` или путь неверный | Проверьте, что есть `addons/metamod/demos.vdf` и `addons/demos/demos.so` |
| Плагин загружен, но `tv_record` не начинается на `round_start` | Не загружен `Pisex/cs2-menus`, значит, нет `Utils API` | Найдите плагин Utils в `meta list`; без него Demos завершается на `AllPluginsLoaded` |
| Все загрузки застряли на `stage=0` (Init) | Бэкенд не принимает `init` | `demos_status` и журнал сервера показывают причину, которую назвал сайт (`the site refused: …`); посмотрите журнал ошибок сайта |
| Загрузки проходят, но `complete` всегда отвечает 503 | Проверка размера на бэкенде не сходится, части собираются неверно | Проверьте, что части ложатся по смещениям `n * CHUNK_SIZE`, и `total_size`, сохранённый на `init` |
| `demos_status` показывает `steam_ready=0` несколько минут после старта | Сервер не вошёл в Steam (проблема с Game Server Login Token) | Проверьте `sv_setsteamaccount`, GSLT, файрвол до Steam |
| Демка пишется нормально, но на бэкенде битая | Приёмник пишет части не по порядку | Пишите каждую часть по смещению `n * CHUNK_SIZE` или блокируйте файл (`flock()`) на время дописывания |
| В журнале загрузка прошла, но размер файла на бэкенде не тот | `kHttpAbsTimeoutMs` мал для очень больших демок и медленных бэкендов | Увеличьте `kHttpAbsTimeoutMs` в `demos.cpp` и пересоберите или уменьшите части |
| Сервер падает на `meta unload` | Отложенный повтор через NextFrame сработал после Unload | `g_bUnloading` охраняет все обработчики, так быть не должно; сообщите об ошибке с `coredump` |

На одну загрузку 60-минутного матча (около 80 MiB, 40 частей): около 50 мс последовательного чтения с диска, 42
запроса (`init`, 40 частей, `complete`), около 10–20 с до бэкенда на 1 Гбит/с. Основной поток делает одно
`read` и одну сериализацию JSON на часть, это миллисекунды. Части идут строго одна за другой: большинству
приёмников они нужны по порядку. Параллельная отправка частей (например, multipart в S3) не поддерживается.

## Сборка из исходников

Команды и пути ниже даны относительно папки `demos/` репозитория.

### Metamod:Source

Нужны Ubuntu 20.04 (или аналог с gcc-9), Python 3, AMBuild, setuptools 45.2.0, исходники Metamod:Source
(`$MMS_PATH`), S2SDK (cs2) (`$HL2SDK_ROOT/hl2sdk-cs2`) и [Pisex/SchemaEntity](https://github.com/Pisex/SchemaEntity)
(доступ к схемам вроде `CCSPlayerController` и `CTeam`, только при сборке) рядом с `demos/`. Ники и SteamID
читаются прямо из `CCSPlayerController`.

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

Результат: `build/package/addons/demos/demos.so` и `build/package/addons/metamod/demos.vdf`.

### CounterStrikeSharp и SwiftlyS2

Нужен .NET 10 SDK; собирается на Linux, Windows и macOS (API фреймворков нужны только при компиляции).

```bash
./build.sh              # C#: тесты core → сборка CounterStrikeSharp и SwiftlyS2 → dist/Demos_{cssharp,swiftly}_<v>.zip
```

| Путь | Что |
|---|---|
| `core/Demos.Core` | запись, JSON с метаданными, загрузчик, настройки; без зависимости от фреймворка |
| `core/Demos.Core.Tests` | xUnit: деление на части, расписание повторов, окончательный 4xx, поиск оставшихся демок, JSON/UTF-8, настройки |
| `cssharp/` | адаптер CounterStrikeSharp (собран под 1.0.369, первую сборку на .NET 10) |
| `swiftly/` | адаптер SwiftlyS2 (собран под SwiftlyS2.CS2 1.4.9) |

## Удаление

```bash
rm <csgo-root>/game/csgo/addons/metamod/demos.vdf
rm -r <csgo-root>/game/csgo/addons/demos
# Optionally: archive demos before removing
rm -r <csgo-root>/game/csgo/addons/data/demos
```

При следующем запуске Metamod пропустит плагин.

## Лицензия

GPL-3.0, см. [LICENSE](../../LICENSE).
