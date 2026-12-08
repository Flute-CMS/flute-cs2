<a href="https://flute-cms.com">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset=".github/banner-dark.png">
    <img alt="flute-cs2, плагин для Flute CMS" src=".github/banner-light.png">
  </picture>
</a>

<p align="center">
  Связывает сервер Counter-Strike 2 с сайтом на Flute CMS и записывает демки GOTV. Один плагин на платформу: CounterStrikeSharp, SwiftlyS2 или Metamod. Сервер сам ходит на сайт, без RCON и открытых портов.
</p>

<p align="center">
  <a href="LICENSE"><img alt="License: GPL-3.0" src="https://img.shields.io/badge/license-GPL--3.0-blue"></a>
  <a href="https://github.com/roflmuffin/CounterStrikeSharp"><img alt="CounterStrikeSharp" src="https://img.shields.io/badge/CounterStrikeSharp-%E2%89%A5%201.0.369-555"></a>
  <a href="https://github.com/swiftly-solution/swiftlys2"><img alt="SwiftlyS2" src="https://img.shields.io/badge/SwiftlyS2-%E2%89%A5%201.4.9-555"></a>
  <a href="https://www.metamodsource.net"><img alt="Metamod:Source" src="https://img.shields.io/badge/Metamod%3ASource-2.0-555"></a>
</p>

<p align="center"><a href="README.md">English</a> · <b>Русский</b></p>

<p align="center">
  <img src=".github/demo.gif" width="420" alt="Меню сайта в скине CS2, как его показывает предпросмотр в админке">
</p>

## Что умеет

- <img src=".github/icons/server-square.svg" width="18" height="18" align="top"> При каждой синхронизации передаёт сайту карту, игроков с их табло и матч со счётом.
- <img src=".github/icons/programming.svg" width="18" height="18" align="top"> Выполняет команды сайта: консольные строки, кик, сообщения, баны, блокировки чата и голоса, группы, перезагрузку VIP и админов, экономику. На каждую уходит ответ, у событий есть id, поэтому ничего не засчитывается дважды.
- <img src=".github/icons/bell.svg" width="18" height="18" align="top"> Сообщает об убийствах, раундах, матчах и показателях игроков, а также о банах и блокировках, выданных в игре, с тем, кто их выдал.
- <img src=".github/icons/link-round.svg" width="18" height="18" align="top"> `!link КОД` привязывает аккаунт, `!login` даёт одноразовую ссылку для входа, `!balance` показывает баланс на сайте. Белый список с сайта встроен.
- <img src=".github/icons/flag.svg" width="18" height="18" align="top"> `!report` отправляет жалобу с матчем, раундом, табло игрока и его последними строками чата.
- <img src=".github/icons/widget.svg" width="18" height="18" align="top"> `!menu` и `!settings` открывают меню сайта в центре экрана: W/S двигают курсор, E выбирает, A назад, R закрывает.

Статистика, наказания, жалобы и привилегии это модули внутри плагина, каждый включён по умолчанию; `"enabled": false` в его разделе `config.json` его выключает.

## Что нужно на сайте

| Функция плагина | Модуль сайта | Цена |
|---|---|---|
| Привязка аккаунта, ссылка для входа, баланс, меню сайта, игроки онлайн | Ядро Flute | бесплатный |
| Баны, муты и гэги | [Sentinel](https://flute-cms.com) | платный |
| Статистика игроков | [Stats](https://flute-cms.com) | бесплатный |
| Жалобы на игроков | [Reports](https://flute-cms.com) | платный |
| Выдача групп и привилегий | [GiveCore](https://flute-cms.com) | бесплатный |
| Демки: запись, просмотр, 2D- и 3D-повтор | [Demos](https://flute-cms.com) | платный |
| Белый список | [Whitelist](https://flute-cms.com) | бесплатный |

## Требования

| Платформа | Что нужно |
|---|---|
| CounterStrikeSharp | 1.0.369 или новее (.NET 10) |
| SwiftlyS2 | 1.4.9 или новее |
| Metamod:Source | 2.0 с KHook, 2.0.0-git1460 или новее, и [cs2-menus / utils](https://github.com/Pisex/cs2-menus) от Pisex, собранный под тот же Metamod |

## Установка

1. На сайте: Админка → Серверы → ваш сервер → **GameLink** → **Сбросить токен**, скопируйте токен `flute_srv_…` (он показывается один раз).
2. Скачайте архив для своей платформы из [Releases](https://github.com/Flute-CMS/flute-cs2/releases) и распакуйте в `game/csgo/`:

   | Платформа | Архив |
   |---|---|
   | CounterStrikeSharp | `flute-cs2-css-1.0.0.zip` |
   | SwiftlyS2 | `flute-cs2-swiftly-1.0.0.zip` |
   | Metamod | `flute-cs2-metamod-linux-1.0.0.zip` или `flute-cs2-metamod-windows-1.0.0.zip`, плюс `utils` от Pisex |

3. Запустите сервер и выполните в консоли сервера (`sw_flute_setup` в SwiftlyS2, `mm_flute_setup` в Metamod):

   ```
   css_flute_setup "https://ваш-сайт.example" flute_srv_xxxxxxxx
   ```

4. Через несколько секунд появится `Connected to … (server #N)`. `*_flute_status` показывает состояние связи.

## Настройки

Один `config.json` создаётся при первом запуске: в нём связь с сайтом и раздел на каждый модуль (`stats`, `sanctions`, `reports`, `privileges`). После правки выполните `*_flute_reload`. Что меняют в первую очередь:

| Ключ | По умолчанию | Смысл |
|---|---|---|
| `language` | `en` | язык сообщений игрокам и меню сайта: `en`, `ru` или `uk` |
| `allow_raw_commands` | `false` | разрешить сайту консольные команды |
| `allow_insecure_http` | `false` | разрешить адрес сайта с `http://` (только для сайта на этой же машине) |
| `privileges.allow_privileged_groups` | `false` | разрешить сайту выдавать группы с `@css/root`, `@css/rcon` или `*` |
| `events` | `player.join`, `player.quit`, `map.start` | собственные события ядра; добавьте `chat.message`, чтобы пересылать чат |

Токен не покидает сервер: в каждом запросе id ключа и подпись, а из неподписанного ответа плагин ничего не выполняет. `*_flute_setup` работает только в консоли сервера.

Где лежит файл на каждой платформе, все ключи, модули и локальный API для других плагинов: [docs/connect](docs/connect/README.ru.md).

## Демки

Для просмотра и работы демок на сайте нужен платный модуль [Demos](https://flute-cms.com).

Отдельный плагин записывает демки GOTV, добавляет данные по раундам (убийства, помощи, хедшоты, урон, чат, счёт) и загружает их на сайт частями по 2 МиБ, с повторами и продолжением после падения. Если на сервере есть FluteCS2Connect, демка несёт id матча, который сайт уже знает.

<p align="center">
  <img src=".github/demo-replay.gif" width="720" alt="Записанный матч CS2 в 3D-повторе на сайте">
</p>

1. Скачайте `flute-cs2-demos-css-1.0.0.zip`, `flute-cs2-demos-swiftly-1.0.0.zip`, `flute-cs2-demos-metamod-linux-1.0.0.zip` или `flute-cs2-demos-metamod-windows-1.0.0.zip` из [Releases](https://github.com/Flute-CMS/flute-cs2/releases) и распакуйте в `game/csgo/`.
2. Укажите `site` и `token`: в конфиге, который плагин создаёт при первом запуске: `addons/configs/demos.ini` для Metamod, JSON-конфиг плагина для CounterStrikeSharp и SwiftlyS2.
3. Перезапустите сервер. Со следующего старта раунда начнётся запись; конец матча или `changelevel` её останавливает и загружает.

Установка, настройки, голос и эксплуатация: [docs/demos](docs/demos/README.ru.md). Протокол загрузки и схема данных: [docs/demos/reference.ru.md](docs/demos/reference.ru.md).

## Ссылки

[Flute CMS](https://flute-cms.com) · [Все плагины](https://github.com/Flute-CMS) · [Документация связи](docs/connect/README.ru.md) · [Документация демок](docs/demos/README.ru.md) · Лицензия: [GPL-3.0](LICENSE)
