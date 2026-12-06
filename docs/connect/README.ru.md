# FluteCS2Connect

Связывает сервер Counter-Strike 2 с сайтом на [Flute CMS](https://github.com/Flute-CMS) по API Flute GameLink.
RCON и открытые порты не нужны: сервер всегда сам обращается к сайту.

[English version](README.md)

FluteCS2Connect держит единственное соединение с сайтом: sync, очередь команд с подтверждениями, события с
идентификаторами, подпись запросов, подписанные ответы, привязку аккаунта и меню сайта. Он сообщает карту,
игроков с их таблицей счёта, матч и счёт, исполняет консольные команды, кик и сообщения. Статистика, наказания,
жалобы и привилегии встроены модулями, а другим плагинам (Demos) он даёт локальный API.

## Модули

В плагин встроены четыре модуля, отдельно ставить ничего не нужно. Каждый включён по умолчанию и держит свой
раздел в `config.json`; `"enabled": false` в этом разделе его выключает (`*_flute_reload` тут не хватит:
перезапустите сервер или перезагрузите плагин).

| Модуль (раздел) | Что делает | Модули сайта |
|---|---|---|
| [`sanctions`](#наказания) | `ban.apply`, `ban.lift`, `comms.gag`, `comms.mute`, `comms.unblock` с сайта; баны и блокировки чата и голоса, выданные в игре, уходят на сайт с тем, кто их выдал. | Sentinel |
| [`privileges`](#привилегии) | `group.add`, `group.remove`, `vip.reload`, `admin.reload`, `economy.deposit`, `economy.withdraw`; список групп сервера и группы, выданные каждому игроку. | GiveCore, Rewards, Shop |
| [`reports`](#жалобы) | `!report`: жалоба игрока на игрока с матчем, раундом, счётом подозреваемого и его последними сообщениями в чате. | Reports |
| [`stats`](#статистика) | Убийства (кто, с чьей помощью, из чего, в голову ли), раунды, матчи и показатели игроков в виде событий. | Stats |

В каждом sync сайт узнаёт, что сервер умеет (`platform.capabilities.actions`), и предлагает для него только
это. Выключенный модуль ничего не регистрирует: для сайта это то же, что не установленный.

## Платформы

По одному плагину на каждую из трёх платформ. У C#-сборок общая логика, нативная повторяет то же поведение на
C++. Все три работают с одним и тем же API GameLink сайта.

| Платформа | Требуется | Архив |
|---|---|---|
| [CounterStrikeSharp](https://github.com/roflmuffin/CounterStrikeSharp) | 1.0.369 или новее (.NET 10) | `flute-cs2-css-<v>.zip` |
| [SwiftlyS2](https://github.com/swiftly-solution/swiftlys2) | 1.4.9 или новее | `flute-cs2-swiftly-<v>.zip` |
| Metamod:Source | 2.0 с KHook, 2.0.0-git1460 или новее (API плагинов 18), и [cs2-menus / utils](https://github.com/Pisex/cs2-menus) от Pisex, собранный под тот же Metamod | `flute-cs2-metamod-linux-<v>.zip`, `flute-cs2-metamod-windows-<v>.zip` |

Для CS2 1.42.0.1 используйте CounterStrikeSharp 1.0.381 или SwiftlyS2 1.5.4.
Для нативного варианта используйте сборку с S2SDK от 24 ноября 2026, Metamod:Source 2.0.0-git1491
и Linux-архивом `utils.zip` из [cs2-menus 1.9.2](https://github.com/Pisex/cs2-menus/releases/tag/1.9.2), обновлённым 24 ноября. Для Windows нужен utils, собранный под тот же игровой ABI.

Плагин для Metamod построен на `utils` (cs2-menus) от Pisex и без него не работает: `utils` даёт чат, команды,
события, таймеры и меню без gamedata. Релиз cs2-menus 1.9.1 собран под API 17; Metamod с API 18 требует сборок
`utils` и AdminSystem под KHook. В релизе есть сборки под Linux и Windows; сборка из исходников описана в
`connect/metamod/README.md`.

## Установка

1. На сайте откройте Админка → Серверы → сервер → GameLink и нажмите «Сбросить токен». Скопируйте токен
   `flute_srv_…`, он показывается один раз.
2. Распакуйте архив для вашей платформы в `game/csgo/`, сохранив папки:

   | Платформа | Что куда кладёт архив |
   |---|---|
   | CounterStrikeSharp | `addons/counterstrikesharp/plugins/FluteCS2Connect/` и `addons/counterstrikesharp/shared/FluteConnect.Api/` |
   | SwiftlyS2 | `addons/swiftlys2/plugins/FluteCS2Connect/` (контракт API лежит внутри, в `resources/exports/`) |
   | Metamod | `addons/FluteCS2Connect/` и `addons/metamod/FluteCS2Connect.vdf`; также нужен `utils` от Pisex |

3. Запустите сервер и выполните в консоли сервера:

   | Платформа | Команда |
   |---|---|
   | CounterStrikeSharp | `css_flute_setup "https://ваш-сайт.ru" flute_srv_…` |
   | SwiftlyS2 | `sw_flute_setup "https://ваш-сайт.ru" flute_srv_…` |
   | Metamod | `mm_flute_setup "https://ваш-сайт.ru" flute_srv_…` |

   Через несколько секунд появится `Connected to … (server #N)`. `*_flute_status` показывает состояние связи и
   строку `Extensions: …` с модулями, которые зарегистрировали действия, группы или данные синхронизации
   (Sanctions, Privileges). Stats и Reports только шлют события, в этой строке их нет.

Подключение GameLink на странице сервера в админке Flute (Серверы → сервер → Плагины):

![Подключение GameLink в админке Flute](../images/connect-ru.webp)

Игроки привязывают игровой аккаунт в профиле: Настройки → Привязанные аккаунты → «Получить код».

![Привязка игрового аккаунта в профиле](../images/profile-link-ru.gif)

## Команды

| Команда | Часть | Что делает |
|---|---|---|
| `css_flute_setup` / `sw_flute_setup` / `mm_flute_setup <url> <токен>` | ядро | Подключает сервер к сайту. Только из консоли сервера или по RCON, из игры нельзя |
| `*_flute_status`, `*_flute_reload` | ядро | Состояние связи; перечитать `config.json` |
| `!link КОД` | ядро | Заявляет код привязки из профиля на сайте. Владелец аккаунта подтверждает привязку на сайте; плагин пишет «привязан», только когда это говорит сайт. |
| `!balance`, `!login` | ядро | Баланс на сайте; одноразовая ссылка входа на 10 минут |
| `!menu`, `!settings` | ядро | Меню, заданное на сайте, и страница настроек. На CounterStrikeSharp и SwiftlyS2 это список по центру экрана: W/S двигают курсор, E выбирает, A возвращает назад, R закрывает. На Metamod эти имена заняты cs2-menus: используйте `!flute` / `/menu` и `/settings`. |
| `!report` | модуль `reports` | Выбрать игрока, выбрать причину. Одна жалоба на игрока в 5 минут, три за 10. |

## Настройки

Один `config.json` создаётся при первом запуске и хранит подключение и по разделу на модуль. Комментарии (`//`) и
запятые в конце допустимы. О сломанном файле плагин сообщает, не трогает его и работает на значениях по
умолчанию.

| Платформа | Где |
|---|---|
| CounterStrikeSharp | `addons/counterstrikesharp/configs/plugins/FluteCS2Connect/config.json` (состояние в `data/`) |
| SwiftlyS2 | `addons/swiftlys2/configs/plugins/FluteCS2Connect/config.json` (состояние в каталоге данных плагина) |
| Metamod | `addons/configs/FluteCS2Connect/config.json` (состояние в `addons/FluteCS2Connect/data/`) |

В файле лежит токен сервера, права на него `600`. После правки выполните `*_flute_reload`.

| Ключ | По умолчанию | Смысл |
|---|---|---|
| `url`, `token` | не заданы | Адрес сайта и токен сервера (ставит `flute_setup`) |
| `allow_insecure_http` | `false` | Разрешить адрес сайта на `http://`. Только если сайт на той же машине. |
| `sync_interval_seconds` | `10` | Действует, пока сайт не ответил. Дальше работает `next_sync` сайта в границах `min_…`/`max_sync_interval_seconds` (3…120). |
| `http_timeout_seconds`, `max_backoff_seconds` | `10`, `120` | Сетевые пределы. Повторы идут с растущей паузой и случайным разбросом, `Retry-After` учитывается. |
| `language` | `en` | Язык сообщений игрокам и меню с сайта: `en`, `ru` или `uk` (украинский, подойдёт и `ua`) |
| `chat_prefix` | `{green}[Flute]{default}` | Цвета: `{green}`, `{red}`, `{gold}`, `{grey}`, … |
| `allow_raw_commands` | `false` | Разрешить сайту консольные команды |
| `command_blacklist` | `rcon_password`, `rcon`, `sv_password`, `quit`, `exit`, `_restart`, `restart`, `killserver`, `exec`, `alias`, `sv_cheats`, `writeid`, `writeip`, `meta`, `css_plugins`, `sw`, `*_flute_setup` | Команды, которые сайт не исполнит никогда. Проверяется каждая часть строки (деление по `;` и переводу строки). `alias`, `exec`, `execifexists`, `bind`, `sv_cheats`, `rcon_password`, `rcon`, `plugin_load`, `plugin_unload`, `meta`, `css_plugins`, `sw` и `*_flute_setup` запрещены всегда, что бы ни стояло в списке. |
| `events` | `player.join`, `player.quit`, `map.start` | События самого ядра. Чтобы пересылать чат, добавьте `chat.message`. События модулей здесь не перечисляются. |
| `menu_renderer` | `auto` | Только CounterStrikeSharp: `auto` показывает меню по центру экрана (W/S, E, A, R), `chat` нумерованное меню в чате |
| `commands` | `link`, `balance`, `login`, `menu`, `settings` | Имена команд игроков |
| `admin_permission` | `@css/root` | Право игрока на `flute_status` и `flute_reload` (на Metamod `@admin/root` из AdminSystem) |
| `debug` | `false` | Писать в лог каждую исполненную команду |

Разделы `stats`, `sanctions`, `reports` и `privileges` хранят настройки модулей, первым в каждом стоит
`"enabled"`; их ключи описаны у каждого модуля ниже. Модуль без своего `"language"` говорит на языке
подключения. Тексты модулей есть только на английском и русском: язык, начинающийся с `ru`, даёт русский, любой
другой (и `uk` тоже) английский.

```json
{
  "url": "https://ваш-сайт.ru",
  "token": "flute_srv_…",
  "language": "ru",
  "stats": { "enabled": true },
  "reports": { "enabled": true, "command": "report" },
  "sanctions": { "enabled": false }
}
```

Модули хранят состояние в папке данных плагина: `data/` рядом с настройками на CounterStrikeSharp, каталог
данных плагина на SwiftlyS2, `addons/FluteCS2Connect/data/` на Metamod.

## Что получает сайт

Каждый sync: `platform` (игра, платформа, версия плагина, `capabilities`), `metrics` (`map`, `hostname`, …),
`match` (`id`, новый на каждой карте; `map`, `started_at`, `round`, `teams[]` с `key` `ct`/`t`, `name`,
`score`), а по каждому игроку `identity`, `name`, `ping`, `stats` (`kills`, `deaths`, `assists`, `headshots`,
`score`, `team` = `ct`/`t`/`spec`/`none`, `connected_seconds`) и `extra.flutecs2 {slot, userid}`.

У каждого события есть `id`, уходят они пачками не больше 100. Пока сайт недоступен, события ждут в памяти (до
5000, первыми выбрасываются самые старые), а пачка, на которую не пришёл ответ, уходит снова с теми же `id`,
поэтому сайт посчитает каждое событие один раз. Перезапуск сервера очередь не переживает.

В консольных командах работают подстановки, которые знает только сервер: `{userid}`, `{slot}`, `{name}`. Они
заполняются при исполнении, из значений вырезаются кавычки, `;` и управляющие символы. Команда игроку, которого
нет на сервере, получает ответ `deferred` и остаётся на сайте.

## Вайтлист

Встроен, ставить ничего не нужно. Сайт включает его для каждого сервера отдельно; пока он выключен, плагин
ничего не спрашивает. Когда заходит игрок с подтверждённым SteamID, плагин запрашивает его карточку на сайте и
выводит игрока с сообщением сайта, если в карточке `whitelist.allowed = false`. Ответы хранятся 30 секунд и
сбрасываются сразу, когда сайт поднимает ревизию списка (`data.whitelist.revision` в синхронизации); действие
сайта `whitelist.enforce` сбрасывает все ответы и перепроверяет всех в сети. Пока сайт недоступен, решает
`data.whitelist.on_site_down`: `cached` пускает тех, кого сайт пускал в последний раз, и никого незнакомого,
`deny` не пускает никого. Последнее состояние и список пущенных лежат в `whitelist.json` в папке данных, так что
перезапуск при недоступном сайте ничего не меняет.

## Наказания

Модуль `sanctions`: баны и блокировки чата и голоса в обе стороны. `ban.apply`, `ban.lift`, `comms.gag`,
`comms.mute` и `comms.unblock` сайта исполняются на сервере, а баны, гаги и муты, выданные в игре, уходят на
сайт с тем, кто их выдал.

### Админка

Не обязательна. Действия сайта исполняются через админку сервера, её консольными командами:

| Админка | Платформа | С сайта | На сайт |
|---|---|---|---|
| `simpleadmin`: CS2-SimpleAdmin | CounterStrikeSharp | ban/addban/unban, гаг/мут (онлайн и офлайн) | бан, гаг, мут, сайленс при выдаче; события снятия у неё нет |
| `iksadmin`: IKS Admin | CounterStrikeSharp | ban/addban/unban, гаг/мут | бан, гаг, мут, сайленс: выдача и снятие |
| `admins`: SwiftlyS2-Plugins/Admins | SwiftlyS2 | ban/unban, гаг/мут | бан, гаг, мут: выдача и снятие (кто снял, не сообщает) |
| `adminsystem`: AdminSystem от Pisex | Metamod | ban/unban, гаг/мут | бан, гаг, мут, сайленс: выдача и снятие |

Без админки модуль ведёт свой список: `ban.apply` кикает игрока и не пускает его при каждом входе, гаг глушит
чат, мут глушит голос. Список лежит в `sanctions.json` в папке данных.

### Настройки

| Ключ | По умолчанию | Смысл |
|---|---|---|
| `language` | как у подключения | Что видит забаненный или лишённый чата игрок: `en` или `ru` |
| `integrations` | `{}` | По каждой админке: `"auto"` (если установлена), `"on"`, `"off"` |
| `custom_integrations` | `{}` | Переопределить отдельные команды встроенной интеграции или добавить свою админку |

### Что уходит на сайт

`ban.issued`, `ban.lifted`, `comms.issued`, `comms.lifted` берутся только из событий самой админки, не из
набранных команд; наказание, которое просто истекло, не сообщается. В событии указано, кто выдал (`admin` как
идентичность Steam, `admin_name`), если админка это говорит. Наказание, которое заказал сам сайт, возвращается от
админки тем же событием в течение 30 секунд. Оно уходит с номером наказания сайта (`ref`) как подтверждение либо
не уходит вовсе, если сайт номера не дал, поэтому своё наказание сайт дважды не посчитает. Ответ `done` на
`ban.apply` означает, что команда передана админке; что админка с ней сделала, не проверяется.

### Metamod: AdminSystem

Определяется по `addons/admin_system`. `mm_ban` / `mm_gag` / `mm_mute` принимают слот игрока онлайн и SteamID64
офлайн; срок в секундах, 0 значит навсегда. В шаблоны банов и блокировок подставляются ещё `{admin}` (имя
модератора сайта, `Flute`, если сайт его не прислал) и `{ref}` (номер наказания на сайте, может быть пустым).
Встроенные строки `adminsystem` ими не пользуются: у этих команд нет аргумента «кто выдал», поэтому наказание с
сайта записывается там как «Console». Подстановки нужны для `custom_integrations`.

Когда AdminSystem загружен (ищется через его `IAdminApi`, проверяется раз в секунду), его баны, гаги, муты и
сайленсы уходят на сайт с `source: adminsystem`:

- `admin` / `admin_name` шлются, когда обработчик называет слот, в котором сейчас сидит админ; для консоли и
  офлайна их нет. Сайленс сообщается как гаг + мут, его снятие как `all`.
- Истёкшая блокировка не сообщается: AdminSystem сообщает о ней так же, как о снятии из консоли, поэтому решает
  срок, прочитанный секундой раньше.
- `mm_as_reload_punish <steamid64>` заставляет AdminSystem заново объявить наказания игрока; они приходят новыми
  событиями `*.issued`.
- AdminSystem не умеет отписывать обработчик. После `meta unload` FluteCS2Connect при загруженном AdminSystem
  следующее наказание вызовет выгруженный код, поэтому перезапускайте сервер.

Без AdminSystem мут работает через `HookIsHearingClient` из utils.

## Привилегии

Модуль `privileges`: группы, VIP и игровая валюта. `group.add`, `group.remove`, `vip.reload`, `admin.reload`,
`economy.deposit` и `economy.withdraw` исполняются на сервере, а в каждом sync сайт узнаёт, какие группы есть на
сервере и какие выданы каждому игроку.

### VIP-плагин, админка, магазин и ранги

Не обязательны, каждый сам по себе. Группа или валюта уходит тому плагину, которому принадлежит:

| Интеграция | Платформа | Для чего |
|---|---|---|
| `vipcore`: VIP-Core (partiusfabaa) | CounterStrikeSharp | `vip_adduser`/`vip_deleteuser`, `vip_reload` |
| `simpleadmin`, `iksadmin` | CounterStrikeSharp | группы `admin:`: `addadmin`/`deladmin`, `am_add`; перечитывание |
| `shopcore`: Shop-Core (Ganter1234) | CounterStrikeSharp | `add_credits`/`take_credits` |
| `levelsranks`: Levels Ranks (ABKAM) | CounterStrikeSharp | `lvl_giveexp` (валюта `exp`) |
| `vipcore`, `admins`, `shopcore` (SwiftlyS2-Plugins) | SwiftlyS2 | VIP-группы, снятие админа и перечитывание, кредиты (только игрокам онлайн) |
| `vip`, `adminsystem`, `shop`, `levelsranks` (Pisex) | Metamod | см. [Metamod: плагины Pisex](#metamod-плагины-pisex) |

Группа без префикса принадлежит самой платформе: на CounterStrikeSharp `@флаг` означает право, остальное
`#группа`; на SwiftlyS2 это право. У Metamod своих групп прав нет, поэтому такая выдача только запоминается и
сообщается в `players[].groups`. Группы платформы выдаются заново при каждом входе.

### Настройки

| Ключ | По умолчанию | Смысл |
|---|---|---|
| `integrations` | `{}` | По каждому плагину: `"auto"` (если установлен), `"on"`, `"off"` |
| `custom_integrations` | `{}` | Переопределить отдельные команды встроенной интеграции или добавить свой плагин |
| `group_routing` | `vip:`→vip, `admin:`→admin, `""`→native | Куда идёт группа, по её префиксу: `vip:gold` означает группу `gold` VIP-плагина |
| `admin_immunity` | `0` | Иммунитет, передаваемый админке с группами `admin:` |
| `allow_privileged_groups` | `false` | Выключено: `group.add` не выдаёт группу из `privileged_permissions`, группу со `*` и (CounterStrikeSharp, `admin_groups.json`) группу, в которой есть такое право. Через сайт никого не сделать root на сервере. |
| `privileged_permissions` | `@css/root`, `@css/rcon` | Что считается привилегией, без учёта регистра |
| `currencies` | `""`/`credits`→credits, `exp`→exp | Куда идёт `economy.*`, по аргументу `currency` |
| `groups` | `[]` | Группы сервера, которые сайт предложит в выборе группы, в том виде, как их принимает `group.add`: `"vip:gold"`, `"admin:moder"`, `"#css/vip"` |

Группы, выданные с сайта, лежат в `grants.json` в папке данных.

### Что узнаёт сайт

Результат доставки: `done` значит, что команда передана плагину, которому принадлежит группа, либо группа
платформы выставлена. Если под эту группу или валюту нет VIP-плагина, админки или магазина, ответ
`failed: unsupported_action`, и сайт знает, что покупка не доставлена. Строке нужен игрок онлайн, тогда ответ
`deferred`. Плохое имя группы или дата дают `failed: invalid_args`. Принял ли VIP-плагин имя группы, не
проверяется: ответа у него нет.

Списки групп: `capabilities.groups` состоит из `groups` из настроек, `admin_groups.json` CounterStrikeSharp и
таблицы групп VIP-Core, когда их удаётся прочитать, и всего, что здесь когда-либо выдавалось. `players[].groups`
содержит группы игрока на самой платформе и выданные ему этим модулем (под тем именем, которым пользуется сайт).
Без модуля FluteCS2Connect не шлёт `players[].groups` вовсе: неполный список сайт прочитал бы как потерянную
группу.

`economy.*` объявляется, только пока установлен магазин или плагин рангов.

### Metamod: плагины Pisex

Определяются по пути внутри `csgo/`, каждая операция переопределяется в `custom_integrations`:

| Имя | Признак | Примечания |
|---|---|---|
| `adminsystem` | `addons/admin_system` | `group.add admin:<x>` передаёт `<x>` как строку флагов (`admin:@admin/ban` или имя флага из его core.ini); числовым идентификаторам групп нужно переопределение. Перечитать игрока: `mm_as_reload_admin`. |
| `vip` | `addons/vip` | `vip_give <accountid> <секунды> <группа>` (время перед группой), онлайн и офлайн; офлайн нужен account id из 9–11 цифр. `vip_remove` работает только онлайн (иначе `deferred`). |
| `levelsranks` | `addons/lr_modules/lr_ge.{so,dll}` | `lr_giveexp "STEAM_1:Y:Z" <сумма>`; сумма только положительная, поэтому списание опыта не предлагается. |
| `shop` | `addons/shop_modules/rcon_commands.{so,dll}` | `mm_shop_give/take_currency <steamid> credits <сумма>`; другая валюта задаётся переопределением. |

## Жалобы

Модуль `reports`: команда `!report` в чате. Игрок выбирает игрока и причину, и жалоба уходит на сайт.

| Ключ | По умолчанию | Смысл |
|---|---|---|
| `language` | как у подключения | Тексты меню и чата: `en` или `ru` |
| `command` | `report` | Команда в чате |
| `reasons` | `cheat`, `abuse`, `grief`, `other` | Код → `{ "en": …, "ru": … }`. Сайт получает код; эти четыре кода совпадают с его категориями. |
| `same_target_seconds` | `300` | Одна жалоба на одного игрока за столько секунд |
| `max_reports`, `window_seconds` | `3`, `600` | Не больше стольких жалоб за столько секунд от одного игрока |
| `chat_lines` | `20` | Сколько последних сообщений цели приложить к жалобе (0 не прикладывать, не больше 20) |

Чат держится только в памяти, по каждому игроку, и покидает сервер лишь вместе с жалобой на этого игрока.
Событие называется `chat.report`, в нём `target`, `target_name`, `reason`, `map`, `match_id`, `round`, `tick`,
`target_stats {kills, deaths, headshots}` и `recent_chat[] {at, text, team}`.

## Статистика

Модуль `stats`: убийства, раунды, матчи и цифры игроков в виде событий в каноничной форме протокола GameLink.
Других настроек, кроме `"enabled"`, у него нет.

Он шлёт `player.death` (кто, с чьей помощью, из чего, в голову ли, куда пришёлся смертельный удар, как убил),
`round.end`, `match.start`, `match.end` и `player.stats`. На разминке он ничего не шлёт, за ботов ничего не
считает. У раунда вничью `winner` пустой, и сайт не засчитывает его никому. Таблицу счёта игроков
(`players[].stats`) и блок матча в sync шлёт сам FluteCS2Connect, модуль для них не нужен.

`player.death` убийства противником несёт `tags` из игрового `player_death`: `first_blood` (первое такое убийство
раунда, которое видит плагин; смерти ботов не отправляются, поэтому убийство бота его не забирает), `no_scope`,
`thru_smoke`, `wallbang` (`penetrated` > 0), `blind` (убийца был ослеплён), `domination`, `revenge`. Если меток
нет, нет и `tags`.

`player.stats` показывает, что игрок сделал после своего прошлого `player.stats`, приращениями. Слово, которое
не сдвинулось, не уходит, игрок без изменений не отправляется:

| Слово | Откуда |
|---|---|
| `shots` | `weapon_fire`, без ножей, гранат, бомбы и шприца |
| `hits`, `damage` | `player_hurt` по противнику (команды из списка игроков FluteCS2Connect); `hits` без ножей и гранат, `damage` берётся из `dmg_health`, смертельный удар не больше здоровья, которое оставалось у жертвы |
| `mvp` | `round_mvp` |
| `bombs_planted`, `bombs_defused`, `bombs_exploded` | `bomb_planted`, `bomb_defused`, `bomb_exploded` (тому, кто заложил) |
| `hostages` | `hostage_rescued` |
| `teamkills`, `suicides` | `player_death`: сайт не считает такие смерти убийствами |

Убийства, хедшоты и оружие здесь не повторяются: они есть в `player.death`. Событие уходит после `round.end`,
при выходе игрока (`player_disconnect`), перед сменой карты и при выгрузке плагина, через очередь
FluteCS2Connect, с `match_id` и `round`:

```json
{"type": "player.stats", "id": "<id моста>", "identity": {"type": "steam", "value": "76561198000000002"},
 "data": {"counters": {"shots": 2, "hits": 2, "damage": 69, "mvp": 1}, "match_id": "c1f0c1f0c1f0c1f0", "round": 14}}
```

`id` события ставит FluteCS2Connect: в API расширений 1 задать свой нельзя. Он выдаётся один раз, когда событие
встаёт в очередь, и повторно отправленная пачка несёт те же id, так что событие засчитывается один раз. Модуль
обнуляет счётчики игрока, как только поставил их в очередь, поэтому один отрезок дважды в очередь не попадает.

## Плагины поверх FluteCS2Connect

Другой плагин (например, Demos) может попросить у FluteCS2Connect его локальный API:

| Платформа | Как |
|---|---|
| CounterStrikeSharp | сослаться на `FluteConnect.Api` (с плагином не поставлять); `new PluginCapability<IFluteConnect>(FluteApi.Capability).Get()` в `OnAllPluginsLoaded` |
| SwiftlyS2 | сослаться на `FluteConnect.Api` (с плагином не поставлять); `interfaces.GetSharedInterface<IFluteConnect>(FluteApi.SharedInterface)` в `UseSharedInterface` |
| Metamod | подключить `connect/metamod/include/flute_api.h`; `g_SMAPI->MetaFactory(FLUTE_CONNECT_INTERFACE, &ret, nullptr)`, спрашивать раз в секунду |

| Операция | Смысл |
|---|---|
| `RegisterAction(owner, name, handler)` | Действие, которое может прислать сайт. Имя появляется в `capabilities.actions`; FluteCS2Connect подтверждает то, что вернул обработчик. |
| `SendEvent(type, steamId, name, data)` | Ставит событие в очередь; `id`, пачки и повторы берёт на себя FluteCS2Connect |
| `OnSyncData(owner, key, handler)` | `data.<key>` из ответа sync, когда оно изменилось |
| `SetMetric(key, value)` | Скаляр в `metrics` каждого sync |
| `SetPlayerExtra(owner, ns, provider)` | `players[].extra.<ns>` |
| `GetPlayer…(steamId)` | Карточка игрока с сайта, кэш на минуту |
| `SetGroups`, `Match`, `Players`, `ShowMenu`, `Reply` | Списки групп для sync; текущий матч; игроки, как их сообщает sync; меню, нарисованное FluteCS2Connect; строка в чат с его префиксом |
| `Unregister(owner)` | Снимает всё, что плагин зарегистрировал |

Встроенные модули пользуются тем же API (`connect/modules/*`).

## Если что-то не так

| Признак (`*_flute_status` → Last error) | Причина и что делать |
|---|---|
| `Site: not configured` | Выполните `*_flute_setup <url> <токен>` в консоли сервера. |
| `Usage: …_flute_setup` или `Unknown command 'https'` | Консоль отрезала всё после `//`. Возьмите адрес в кавычки или напишите его без `https://`: `css_flute_setup ваш-сайт.ru flute_srv_…`. |
| `the site does not know this server's key` | Токен сброшен или отозван. Возьмите новый в админке и выполните setup заново. |
| `unsigned_answer` | В ответе нет верной подписи. Из такого ответа ничего не исполняется. |
| `signature rejected` | Часы сервера расходятся с сайтом больше чем на 60 с. |
| `bad_response: the site did not answer with JSON` | Адрес ведёт не туда либо мешает страница прокси. Нужен корень сайта без `/api`. |
| `network_error` / `timeout` | Сервер не достаёт до сайта. Плагин повторяет с паузой до `max_backoff_seconds`. |
| `too_many_requests` | Несколько серверов на одном токене. Дайте каждому серверу свой. |
| Сайт не предлагает баны или группы для сервера | Модуль выключен (`"enabled": false`) или ещё стоит отдельный плагин, который он заменяет; в логе сказано, что именно. Действия нет в `capabilities.actions`. |
| `unsupported_action` на `group.add vip:…` или `economy.*` | Подходящий плагин не найден; включите его принудительно: `"integrations": {"vipcore": "on"}` в разделе `privileges`. |
| Интеграция шлёт команду не в том виде | Команды плагина переименованы; переопределите их в `custom_integrations`. |

## Сборка из исходников

```bash
cd connect
./build.sh [версия]                      # C#: тесты ядра и всех модулей + dist/FluteCS2Connect_{cssharp,swiftly}_<v>.zip
make -C metamod -f Makefile.tests && metamod/build-tests/flute_tests            # C++ ядра без движка
make -f ext/Makefile.tests SRC=modules/stats/metamod && modules/stats/metamod/build-tests/flute_tests   # и модуля
```

Без .NET SDK на машине: `docker run --rm -v "$PWD":/src -w /src mcr.microsoft.com/dotnet/sdk:10.0 ./build.sh`.

Нативному плагину нужны hl2sdk, Metamod:Source и контейнер Steam Runtime 3: см. `connect/metamod/README.md` и
`.github/workflows/ci.yml`, где закреплены все коммиты и контейнеры, из которых собирается релиз.

Состав `connect/`:

```
api/           FluteConnect.Api: локальный API для других плагинов (C#)
core/          C# без привязки к платформе: HTTP-клиент, подпись, цикл sync, очередь, меню, хаб расширений, настройки (+ тесты)
cssharp/       плагин для CounterStrikeSharp
swiftly/       плагин для SwiftlyS2
metamod/       ядро на C++ (src/core без движка, src/mm — слой Metamod), include/flute_api.h, дерево сборки
modules/       stats, sanctions, reports, privileges: core/ (логика на C#), cssharp/, swiftly/, metamod/ (C++), tests/
ext/           общее для модулей: шаблоны интеграций, подделки для тестов, нативные помощники
```

## Что ещё не проверено

Ни один тест не загружает плагин в игровой сервер, а сборка для Metamod ни разу на нём не запускалась, поэтому игровая часть (меню, перехват чата, игровые события, шаблоны команд для админки, VIP-плагина, магазина и рангов) на живом сервере не проверена.
