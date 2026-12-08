<a href="https://flute-cms.com">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset=".github/banner-dark.png">
    <img alt="flute-cs2, plugin for Flute CMS" src=".github/banner-light.png">
  </picture>
</a>

<p align="center">
  Connects a Counter-Strike 2 server to a Flute CMS site and records GOTV demos. One plugin per platform: CounterStrikeSharp, SwiftlyS2 or Metamod. The server calls the site, no RCON, no open ports.
</p>

<p align="center">
  <a href="LICENSE"><img alt="License: GPL-3.0" src="https://img.shields.io/badge/license-GPL--3.0-blue"></a>
  <a href="https://github.com/roflmuffin/CounterStrikeSharp"><img alt="CounterStrikeSharp" src="https://img.shields.io/badge/CounterStrikeSharp-%E2%89%A5%201.0.369-555"></a>
  <a href="https://github.com/swiftly-solution/swiftlys2"><img alt="SwiftlyS2" src="https://img.shields.io/badge/SwiftlyS2-%E2%89%A5%201.4.9-555"></a>
  <a href="https://www.metamodsource.net"><img alt="Metamod:Source" src="https://img.shields.io/badge/Metamod%3ASource-2.0-555"></a>
</p>

<p align="center"><b>English</b> · <a href="README.ru.md">Русский</a></p>

<p align="center">
  <img src=".github/demo.gif" width="420" alt="The site menu in the CS2 skin, as the admin panel previews it">
</p>

## Features

- <img src=".github/icons/server-square.svg" width="18" height="18" align="top"> Sends the site the map, the players with their scoreboard, and the match with its score on every sync.
- <img src=".github/icons/programming.svg" width="18" height="18" align="top"> Runs site commands: console lines, kicks, messages, bans, chat and voice blocks, groups, VIP and admin reload, economy. Each one is acked, events carry ids, so nothing counts twice.
- <img src=".github/icons/bell.svg" width="18" height="18" align="top"> Reports kills, rounds, matches and player figures, plus bans and blocks issued in game with who issued them.
- <img src=".github/icons/link-round.svg" width="18" height="18" align="top"> `!link CODE` links the account, `!login` gives a one-time sign-in link, `!balance` shows the site balance. Whitelist from the site is built in.
- <img src=".github/icons/flag.svg" width="18" height="18" align="top"> `!report` sends a report with the match, the round, the target's scoreboard and last chat lines.
- <img src=".github/icons/widget.svg" width="18" height="18" align="top"> `!menu` and `!settings` open the site menu in the centre of the screen: W/S move, E picks, A goes back, R closes.

Statistics, sanctions, reports and privileges are modules inside the plugin, each on by default; `"enabled": false` in its section of `config.json` turns it off.

## What the site needs

| Plugin feature | Site module | Price |
|---|---|---|
| Account linking, sign-in link, site balance, site menu, online players | Flute core | free |
| Bans, mutes and gags | [Sentinel](https://flute-cms.com) | paid |
| Player statistics | [Stats](https://flute-cms.com) | free |
| Player reports | [Reports](https://flute-cms.com) | paid |
| Granting groups and privileges | [GiveCore](https://flute-cms.com) | free |
| Demos: recording, viewing, 2D and 3D replay | [Demos](https://flute-cms.com) | paid |
| Whitelist | [Whitelist](https://flute-cms.com) | free |

## Requirements

| Platform | Needs |
|---|---|
| CounterStrikeSharp | 1.0.369 or newer (.NET 10) |
| SwiftlyS2 | 1.4.9 or newer |
| Metamod:Source | 2.0 with KHook, 2.0.0-git1460 or newer, and Pisex [cs2-menus / utils](https://github.com/Pisex/cs2-menus) built for the same Metamod |

## Install

1. On the site: Admin → Servers → your server → **GameLink** → **Reset token**, copy the `flute_srv_…` token (it is shown once).
2. Download the archive for your platform from [Releases](https://github.com/Flute-CMS/flute-cs2/releases) and unpack it into `game/csgo/`:

   | Platform | Archive |
   |---|---|
   | CounterStrikeSharp | `flute-cs2-css-1.0.0.zip` |
   | SwiftlyS2 | `flute-cs2-swiftly-1.0.0.zip` |
   | Metamod | `flute-cs2-metamod-linux-1.0.0.zip` or `flute-cs2-metamod-windows-1.0.0.zip`, plus Pisex `utils` |

3. Start the server and run in the server console (`sw_flute_setup` on SwiftlyS2, `mm_flute_setup` on Metamod):

   ```
   css_flute_setup "https://your-site.example" flute_srv_xxxxxxxx
   ```

4. Within a few seconds it prints `Connected to … (server #N)`. `*_flute_status` shows the connection.

## Settings

One `config.json`, created on first start, holds the connection and a section per module (`stats`, `sanctions`, `reports`, `privileges`). Run `*_flute_reload` after editing. The keys you change first:

| Key | Default | Meaning |
|---|---|---|
| `language` | `en` | player messages and the site menu: `en`, `ru` or `uk` |
| `allow_raw_commands` | `false` | allow raw console commands from the site |
| `allow_insecure_http` | `false` | allow an `http://` site address (only for a site on this machine) |
| `privileges.allow_privileged_groups` | `false` | let the site grant groups with `@css/root`, `@css/rcon` or `*` |
| `events` | `player.join`, `player.quit`, `map.start` | the core's own events; add `chat.message` to forward chat |

The token never leaves the server: every request carries the key id and a signature, and the plugin runs nothing from an unsigned answer. `*_flute_setup` works only in the server console.

Where the file lives on each platform, every key, the modules and the local API for other plugins: [docs/connect](docs/connect/README.md).

## Demos

Viewing and handling demos on the site needs the paid [Demos](https://flute-cms.com) module.

A separate plugin records GOTV demos, adds per-round metadata (kills, assists, headshots, damage, chat, scores) and uploads them to the site in 2 MiB chunks, retrying and resuming after a crash. With FluteCS2Connect on the server the demo carries the match id the site already knows.

<p align="center">
  <img src=".github/demo-replay.gif" width="720" alt="A recorded CS2 match in the site's 3D replay">
</p>

1. Download `flute-cs2-demos-css-1.0.0.zip`, `flute-cs2-demos-swiftly-1.0.0.zip`, `flute-cs2-demos-metamod-linux-1.0.0.zip` or `flute-cs2-demos-metamod-windows-1.0.0.zip` from [Releases](https://github.com/Flute-CMS/flute-cs2/releases) and unpack it into `game/csgo/`.
2. Set `site` and `token`: in the config the plugin creates on first start: `addons/configs/demos.ini` on Metamod, its JSON config on CounterStrikeSharp and SwiftlyS2.
3. Restart the server. The next round start begins a recording; match end or `changelevel` stops it and uploads it.

Install, configuration, voice and operations: [docs/demos](docs/demos/README.md). Upload protocol and metadata schema: [docs/demos/reference.md](docs/demos/reference.md).

## Links

[Flute CMS](https://flute-cms.com) · [All plugins](https://github.com/Flute-CMS) · [Connect docs](docs/connect/README.md) · [Demos docs](docs/demos/README.md) · License: [GPL-3.0](LICENSE)
