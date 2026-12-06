# FluteCS2Connect

Connects a Counter-Strike 2 server to a [Flute CMS](https://github.com/Flute-CMS) site over the Flute Game
Link API. There is no RCON and no open port: the server always calls the site.

[Русская версия](README.ru.md)

FluteCS2Connect is the one connection to the site: sync, a command queue with acks, events with ids, request
signing, signed answers, account linking and the site menu. It reports the map, the players with their
scoreboard, the match and its score, and runs raw console commands, kicks and messages. Statistics, sanctions,
reports and privileges are built in as modules, and other plugins (Demos) get a local API.

## Modules

Four modules are built into the plugin, so there is nothing separate to install. Each is on by default and has
its own section in `config.json`; `"enabled": false` in that section turns it off (then `*_flute_reload` is not
enough: restart the server or reload the plugin).

| Module (section) | What it does | Site modules that use it |
|---|---|---|
| [`sanctions`](#sanctions) | `ban.apply`, `ban.lift`, `comms.gag`, `comms.mute`, `comms.unblock` from the site; bans and chat/voice blocks issued in the game go to the site with who issued them. | Sentinel |
| [`privileges`](#privileges) | `group.add`, `group.remove`, `vip.reload`, `admin.reload`, `economy.deposit`, `economy.withdraw`; the list of the server's groups and the groups granted to each player. | GiveCore, Rewards, Shop |
| [`reports`](#reports) | `!report`: a player reports a player; the report carries the match, the round, the suspect's scoreboard and their last chat lines. | Reports |
| [`stats`](#statistics) | Kills (attacker, assister, weapon, headshot), rounds, matches and player figures as events. | Stats |

The site is told what the server can do in every sync (`platform.capabilities.actions`) and offers only that
for this server. A module that is off registers nothing: for the site it is the same as not installed.

## Platforms

One plugin for each of three platforms. The C# targets share their logic; the native one is a C++ port of the
same behaviour. All three talk to the same GameLink API of the site.

| Platform | Needs | Archive |
|---|---|---|
| [CounterStrikeSharp](https://github.com/roflmuffin/CounterStrikeSharp) | 1.0.369 or newer (.NET 10) | `flute-cs2-css-<v>.zip` |
| [SwiftlyS2](https://github.com/swiftly-solution/swiftlys2) | 1.4.9 or newer | `flute-cs2-swiftly-<v>.zip` |
| Metamod:Source | 2.0 with KHook, 2.0.0-git1460 or newer (plugin API 18), and Pisex [cs2-menus / utils](https://github.com/Pisex/cs2-menus) built for the same Metamod | `flute-cs2-metamod-linux-<v>.zip`, `flute-cs2-metamod-windows-<v>.zip` |

For CS2 1.42.0.1, use CounterStrikeSharp 1.0.381 or SwiftlyS2 1.5.4.
For the native variant, use a build with the November 24, 2026 S2SDK, Metamod:Source 2.0.0-git1491,
and the Linux `utils.zip` asset updated November 24 in [cs2-menus 1.9.2](https://github.com/Pisex/cs2-menus/releases/tag/1.9.2). On Windows, use utils built for the same game ABI.

The Metamod plugin is built on Pisex `utils` (cs2-menus) and requires it: it provides chat, commands, events,
timers and menus without gamedata. The stock cs2-menus 1.9.1 release is built for plugin API 17; an API-18
Metamod needs KHook builds of `utils` and AdminSystem. The release has a Linux and a Windows build; building
from source is described in `connect/metamod/README.md`.

## Install

1. On the site, open Admin → Servers → your server → GameLink and press Reset token. Copy the
   `flute_srv_…` token; it is shown only once.
2. Unpack the archive for your platform into `game/csgo/`, keeping its folders:

   | Platform | What the archive puts where |
   |---|---|
   | CounterStrikeSharp | `addons/counterstrikesharp/plugins/FluteCS2Connect/` and `addons/counterstrikesharp/shared/FluteConnect.Api/` |
   | SwiftlyS2 | `addons/swiftlys2/plugins/FluteCS2Connect/` (the API contract is inside, in `resources/exports/`) |
   | Metamod | `addons/FluteCS2Connect/` and `addons/metamod/FluteCS2Connect.vdf`; install Pisex `utils` as well |

3. Start the server and run in the server console:

   | Platform | Command |
   |---|---|
   | CounterStrikeSharp | `css_flute_setup "https://your-site.com" flute_srv_…` |
   | SwiftlyS2 | `sw_flute_setup "https://your-site.com" flute_srv_…` |
   | Metamod | `mm_flute_setup "https://your-site.com" flute_srv_…` |

   Within a few seconds it prints `Connected to … (server #N)`. `*_flute_status` shows the connection and the
   line `Extensions: …` with every module that registered actions, groups or sync data (Sanctions, Privileges).
   Stats and Reports only send events and are not listed there.

GameLink setup on the server page in the Flute admin (Servers → server → Plugins):

![GameLink setup in the Flute admin](../images/connect-en.webp)

Players link their game account in their profile: Settings → Linked accounts → Get code.

![Linking a game account in the profile](../images/profile-link-en.gif)

## Commands

| Command | Part | What it does |
|---|---|---|
| `css_flute_setup` / `sw_flute_setup` / `mm_flute_setup <url> <token>` | core | Connects the server to the site. Server console or RCON only, never from the game |
| `*_flute_status`, `*_flute_reload` | core | Connection state; re-read `config.json` |
| `!link CODE` | core | Claims a link code from the site profile. The account owner then confirms the link on the site; the plugin says "linked" only when the site does. |
| `!balance`, `!login` | core | Site balance; a one-time sign-in link, valid for 10 minutes |
| `!menu`, `!settings` | core | The menu defined on the site and its settings page. On CounterStrikeSharp and SwiftlyS2 it is a centre-screen list: W/S move the cursor, E picks, A goes back, R closes. On Metamod these names belong to cs2-menus: use `!flute` / `/menu` and `/settings`. |
| `!report` | module `reports` | Pick a player, pick a reason. One report per player in 5 minutes, three in 10. |

## Configuration

One `config.json`, created on first start, holds the connection and a section per module. Comments (`//`) and
trailing commas are allowed; a broken file is reported and left alone, and the plugin runs on defaults.

| Platform | Where |
|---|---|
| CounterStrikeSharp | `addons/counterstrikesharp/configs/plugins/FluteCS2Connect/config.json` (state in `data/`) |
| SwiftlyS2 | `addons/swiftlys2/configs/plugins/FluteCS2Connect/config.json` (state in the plugin data dir) |
| Metamod | `addons/configs/FluteCS2Connect/config.json` (state in `addons/FluteCS2Connect/data/`) |

The file holds the server token and is kept at mode `600`. After editing, run `*_flute_reload`.

| Key | Default | Meaning |
|---|---|---|
| `url`, `token` | not set | Site root and server token (set by `flute_setup`) |
| `allow_insecure_http` | `false` | Allow an `http://` site URL. Only for a site on the same machine. |
| `sync_interval_seconds` | `10` | Used until the site answers. The site's `next_sync` wins after that, clamped to `min_…`/`max_sync_interval_seconds` (3…120). |
| `http_timeout_seconds`, `max_backoff_seconds` | `10`, `120` | Network limits. Failures back off exponentially with jitter and respect `Retry-After`. |
| `language` | `en` | Language of player messages and of the site menu: `en`, `ru` or `uk` (Ukrainian, `ua` works too) |
| `chat_prefix` | `{green}[Flute]{default}` | Colour tokens: `{green}`, `{red}`, `{gold}`, `{grey}`, … |
| `allow_raw_commands` | `false` | Allow raw console commands from the site |
| `command_blacklist` | `rcon_password`, `rcon`, `sv_password`, `quit`, `exit`, `_restart`, `restart`, `killserver`, `exec`, `alias`, `sv_cheats`, `writeid`, `writeip`, `meta`, `css_plugins`, `sw`, `*_flute_setup` | Commands the site may never run. Every statement of a line (split on `;` or newline) is checked. `alias`, `exec`, `execifexists`, `bind`, `sv_cheats`, `rcon_password`, `rcon`, `plugin_load`, `plugin_unload`, `meta`, `css_plugins`, `sw` and `*_flute_setup` are blocked whatever this list says. |
| `events` | `player.join`, `player.quit`, `map.start` | The core's own events. Add `chat.message` to forward chat. Events of the modules are not listed here. |
| `menu_renderer` | `auto` | CounterStrikeSharp only: `auto` is the centre-screen menu (W/S, E, A, R), `chat` the numbered chat menu |
| `commands` | `link`, `balance`, `login`, `menu`, `settings` | Names of the player commands |
| `admin_permission` | `@css/root` | Permission a player needs for `flute_status` and `flute_reload` (`@admin/root` from AdminSystem on Metamod) |
| `debug` | `false` | Log every executed command |

The sections `stats`, `sanctions`, `reports` and `privileges` hold the modules' settings, each with
`"enabled"` first; their keys are listed under each module below. A module without its own `"language"` speaks
the connection's. The module texts exist in English and Russian only: a language starting with `ru` gives
Russian, anything else (`uk` included) English.

```json
{
  "url": "https://your-site.com",
  "token": "flute_srv_…",
  "language": "en",
  "stats": { "enabled": true },
  "reports": { "enabled": true, "command": "report" },
  "sanctions": { "enabled": false }
}
```

The modules keep their state in the plugin's data folder: `data/` next to the config on CounterStrikeSharp, the
plugin data dir on SwiftlyS2, `addons/FluteCS2Connect/data/` on Metamod.

## What the site receives

Every sync: `platform` (game, software, plugin version, `capabilities`), `metrics` (`map`, `hostname`, …),
`match` (`id`, new on every map; `map`, `started_at`, `round`, `teams[]` with `key` `ct`/`t`, `name`,
`score`), and for each player `identity`, `name`, `ping`, `stats` (`kills`, `deaths`, `assists`, `headshots`,
`score`, `team` = `ct`/`t`/`spec`/`none`, `connected_seconds`) and `extra.flutecs2 {slot, userid}`.

Events carry an `id` each and are sent in batches of at most 100. While the site is unreachable they wait in
memory (up to 5000, the oldest are dropped first) and a batch that got no answer is sent again under the same
ids, so the site counts each event once. They do not survive a server restart.

Raw console lines may use live placeholders only the server knows: `{userid}`, `{slot}`, `{name}`, filled in
when the command runs, with quotes, `;` and control characters stripped from the values. A command for a
player who is not on the server is acked `deferred` and kept on the site.

## Whitelist

Built in, nothing to install. The site turns it on per server; while it is off the plugin asks nothing. When a
player with an authenticated SteamID joins, the plugin asks the site for the player's card and shows the player
out with the site's message if the card says `whitelist.allowed = false`. Answers are kept 30 seconds and
dropped at once when the site raises the list's revision (`data.whitelist.revision` of a sync); the site's
action `whitelist.enforce` drops them all and checks everyone online. While the site cannot be reached,
`data.whitelist.on_site_down` decides: `cached` lets in whoever the site last let in and nobody unknown, `deny`
lets nobody in. The last state and who was let in are kept in `whitelist.json` in the data folder, so a
restart while the site is down changes nothing.

## Sanctions

Module `sanctions`: bans and chat/voice blocks in both directions. The site's `ban.apply`, `ban.lift`,
`comms.gag`, `comms.mute` and `comms.unblock` run on the server, and bans, gags and mutes issued in the game go
to the site with who issued them.

### Admin plugin

Optional. The site's actions run through the server's admin plugin, by its console commands:

| Admin plugin | Platform | From the site | Reported to the site |
|---|---|---|---|
| `simpleadmin`: CS2-SimpleAdmin | CounterStrikeSharp | ban/addban/unban, gag/mute (online and offline) | ban, gag, mute, silence when issued; it has no event for a lift |
| `iksadmin`: IKS Admin | CounterStrikeSharp | ban/addban/unban, gag/mute | ban, gag, mute, silence: issued and lifted |
| `admins`: SwiftlyS2-Plugins/Admins | SwiftlyS2 | ban/unban, gag/mute | ban, gag, mute: issued and lifted (a lift carries no admin) |
| `adminsystem`: Pisex AdminSystem | Metamod | ban/unban, gag/mute | ban, gag, mute, silence: issued and lifted |

Without an admin plugin the module keeps its own list: `ban.apply` kicks the player and refuses them on every
connect, a gag swallows chat, a mute silences voice. The list is kept in `sanctions.json` in the data folder.

### Settings

| Key | Default | Meaning |
|---|---|---|
| `language` | the connection's | What a banned or gagged player is told: `en` or `ru` |
| `integrations` | `{}` | Per admin plugin: `"auto"` (use if installed), `"on"`, `"off"` |
| `custom_integrations` | `{}` | Override single commands of a built-in integration or add your own admin plugin |

### What goes to the site

`ban.issued`, `ban.lifted`, `comms.issued`, `comms.lifted` come from the admin plugin's own events, never from
typed commands; a sanction that simply ran out is not reported. Each event names who issued it (`admin` as a
Steam identity, `admin_name`) when the admin plugin says so. A sanction the site itself ordered comes back from
the admin plugin as the same event within 30 seconds. It is sent with the site's punishment number (`ref`) as
a confirmation, or not at all when the site gave none, so the site never counts its own punishment twice. The
ack of `ban.apply` is `done` once the command was handed to the admin plugin; what the admin plugin did with it
is not checked.

### Metamod: AdminSystem

Detected by `addons/admin_system`. `mm_ban` / `mm_gag` / `mm_mute` take the slot of an online player and a
SteamID64 offline; seconds, 0 = permanent. Ban and comms templates also get `{admin}` (the site moderator's name,
`Flute` when the site sends none) and `{ref}` (the site's handle of the sanction, may be empty). The built-in
`adminsystem` lines use neither: these commands take no admin argument, so a sanction from the site is recorded
there as "Console". The placeholders are for `custom_integrations`.

With AdminSystem loaded (found through its `IAdminApi` and re-checked every second) its bans, gags, mutes and
silences are reported with `source: adminsystem`:

- `admin` / `admin_name` are sent when the callback names a slot that holds an admin right now; the console and
  offline cases carry neither. Silence is reported as gag + mute, its lift as `all`.
- A block that ran out is not reported: AdminSystem signals it like a console unblock, so the expiry polled a
  second earlier decides.
- `mm_as_reload_punish <steamid64>` makes AdminSystem announce that player's existing punishments again; those
  arrive as new `*.issued` events.
- AdminSystem cannot drop a callback. `meta unload` of FluteCS2Connect while AdminSystem stays loaded leaves it
  calling unloaded code on the next punishment: restart the server instead.

Without AdminSystem a mute works through utils' `HookIsHearingClient`.

## Privileges

Module `privileges`: groups, VIP and in-game currency. `group.add`, `group.remove`, `vip.reload`,
`admin.reload`, `economy.deposit` and `economy.withdraw` run on the server, and every sync tells the site which
groups the server has and which were granted to each player.

### VIP, admin, shop and ranks plugins

Optional, each on its own. A group or a currency goes to the plugin that owns it:

| Integration | Platform | Used for |
|---|---|---|
| `vipcore`: VIP-Core (partiusfabaa) | CounterStrikeSharp | `vip_adduser`/`vip_deleteuser`, `vip_reload` |
| `simpleadmin`, `iksadmin` | CounterStrikeSharp | `admin:` groups: `addadmin`/`deladmin`, `am_add`; reload |
| `shopcore`: Shop-Core (Ganter1234) | CounterStrikeSharp | `add_credits`/`take_credits` |
| `levelsranks`: Levels Ranks (ABKAM) | CounterStrikeSharp | `lvl_giveexp` (the `exp` currency) |
| `vipcore`, `admins`, `shopcore` (SwiftlyS2-Plugins) | SwiftlyS2 | VIP groups, admin removal and reload, credits (online players only) |
| `vip`, `adminsystem`, `shop`, `levelsranks` (Pisex) | Metamod | see [Metamod: the Pisex plugins](#metamod-the-pisex-plugins) |

An unprefixed group is a group of the framework itself: on CounterStrikeSharp `@flag` is a permission and
anything else a `#group`; on SwiftlyS2 a permission. Metamod has no permission groups of its own, so such a
grant is only recorded and reported in `players[].groups`. Framework groups are re-applied on every join.

### Settings

| Key | Default | Meaning |
|---|---|---|
| `integrations` | `{}` | Per plugin: `"auto"` (use if installed), `"on"`, `"off"` |
| `custom_integrations` | `{}` | Override single commands of a built-in integration or add your own plugin |
| `group_routing` | `vip:`→vip, `admin:`→admin, `""`→native | Where a group goes, by its prefix: `vip:gold` is group `gold` of the VIP plugin |
| `admin_immunity` | `0` | Immunity passed to admin plugins with `admin:` groups |
| `allow_privileged_groups` | `false` | Off: `group.add` refuses a group that is one of `privileged_permissions`, has a `*` in it, or (CounterStrikeSharp, `admin_groups.json`) carries one of them. Whoever controls the site cannot make anyone root on the server. |
| `privileged_permissions` | `@css/root`, `@css/rcon` | What counts as privileged, without case |
| `currencies` | `""`/`credits`→credits, `exp`→exp | Where `economy.*` goes, by the `currency` argument |
| `groups` | `[]` | Groups of this server the site offers in its group picker, spelled as `group.add` takes them: `"vip:gold"`, `"admin:moder"`, `"#css/vip"` |

Groups granted from the site are kept in `grants.json` in the data folder.

### What the site is told

Result of a delivery: `done` means the command was handed to the plugin that owns the group, or the framework
group was set. No VIP/admin/shop plugin for that group or currency gives `failed: unsupported_action`, so the
site knows the purchase was not delivered. A line that needs the player online is acked `deferred`. A bad group
name or date gives `failed: invalid_args`. Whether the VIP plugin accepted the group name is not checked: it has
no answer to read.

Group lists: `capabilities.groups` is `groups` from the config, plus `admin_groups.json` of CounterStrikeSharp and
the group table of VIP-Core when they can be read, plus every group ever granted here. `players[].groups` is the
framework's own groups of the player plus what this module granted them (by the name the site used). Without
this module FluteCS2Connect does not send `players[].groups` at all: an incomplete list would read on the site as
a lost group.

`economy.*` is declared only while a shop or ranks plugin is installed.

### Metamod: the Pisex plugins

Detected by path under `csgo/`, overridable per operation in `custom_integrations`:

| Name | Detect | Notes |
|---|---|---|
| `adminsystem` | `addons/admin_system` | `group.add admin:<x>` passes `<x>` as the flags string (`admin:@admin/ban`, or a flag name from its core.ini); numeric group ids need an override. Reload per player: `mm_as_reload_admin`. |
| `vip` | `addons/vip` | `vip_give <accountid> <seconds> <group>` (time before group) online and offline; offline needs a 9-11 digit account id. `vip_remove` is online-only (deferred otherwise). |
| `levelsranks` | `addons/lr_modules/lr_ge.{so,dll}` | `lr_giveexp "STEAM_1:Y:Z" <amount>`; positive only, so exp withdrawals are not offered. |
| `shop` | `addons/shop_modules/rcon_commands.{so,dll}` | `mm_shop_give/take_currency <steamid> credits <amount>`; another currency needs an override. |

## Reports

Module `reports`: `!report` in chat. A player picks a player and a reason, and the report goes to the site.

| Key | Default | Meaning |
|---|---|---|
| `language` | the connection's | Menu and chat texts: `en` or `ru` |
| `command` | `report` | The chat command |
| `reasons` | `cheat`, `abuse`, `grief`, `other` | Code → `{ "en": …, "ru": … }`. The code is what the site receives; these four are its categories. |
| `same_target_seconds` | `300` | One report about the same player per this many seconds |
| `max_reports`, `window_seconds` | `3`, `600` | At most this many reports in this many seconds from one player |
| `chat_lines` | `20` | Last chat lines of the reported player sent with the report (0 = none, at most 20) |

Chat is kept in memory only, per player, and leaves the server only with a report about that player. The event
is `chat.report` with `target`, `target_name`, `reason`, `map`, `match_id`, `round`, `tick`,
`target_stats {kills, deaths, headshots}` and `recent_chat[] {at, text, team}`.

## Statistics

Module `stats`: kills, rounds, matches and player figures as events in the canonical form of the GameLink
protocol. It has no settings besides `"enabled"`.

It sends `player.death` (attacker, assister, weapon, headshot, where the fatal hit landed, how the kill was
made), `round.end`, `match.start`, `match.end` and `player.stats`; nothing during warmup, nothing counted for a
bot. A drawn round has an empty `winner`, so the site counts it for nobody. The scoreboard numbers of each
player (`players[].stats`) and the match block of the sync come from FluteCS2Connect itself and need no module.

`player.death` of a kill by an enemy carries `tags`, taken from the game's `player_death`: `first_blood` (the
first such kill of the round the plugin sees; deaths of bots are not sent, so a bot's death does not take it),
`no_scope`, `thru_smoke`, `wallbang` (`penetrated` > 0), `blind` (the attacker was flashed), `domination`,
`revenge`. A kill with none of them has no `tags`.

`player.stats` is what one player did since their previous `player.stats`, as deltas. A word that did not move
is left out, and a player with nothing is not sent:

| Word | From |
|---|---|
| `shots` | `weapon_fire`, without knives, grenades, the bomb and the healthshot |
| `hits`, `damage` | `player_hurt` of an enemy (teams from FluteCS2Connect's player list); `hits` without knives and grenades, `damage` is `dmg_health`, a killing blow counted up to the health the victim had left |
| `mvp` | `round_mvp` |
| `bombs_planted`, `bombs_defused`, `bombs_exploded` | `bomb_planted`, `bomb_defused`, `bomb_exploded` (to the one who planted) |
| `hostages` | `hostage_rescued` |
| `teamkills`, `suicides` | `player_death`: the site does not count these deaths as kills |

Kills, headshots and weapons are never repeated here: they are in `player.death`. The event goes after
`round.end`, when the player leaves (`player_disconnect`), before the map changes and when the plugin unloads,
through FluteCS2Connect's queue, with `match_id` and `round`:

```json
{"type": "player.stats", "id": "<bridge id>", "identity": {"type": "steam", "value": "76561198000000002"},
 "data": {"counters": {"shots": 2, "hits": 2, "damage": 69, "mvp": 1}, "match_id": "c1f0c1f0c1f0c1f0", "round": 14}}
```

The event `id` is assigned by FluteCS2Connect: extension API 1 has no way to set one. It is given once, when the
event is queued, and a batch sent again carries the same ids, so it adds once. The module empties a player's
counters when it queues them, so one span is never queued twice.

## Plugins on top of FluteCS2Connect

Another plugin (Demos is one) can ask FluteCS2Connect for its local API:

| Platform | How |
|---|---|
| CounterStrikeSharp | reference `FluteConnect.Api` (do not ship it); `new PluginCapability<IFluteConnect>(FluteApi.Capability).Get()` in `OnAllPluginsLoaded` |
| SwiftlyS2 | reference `FluteConnect.Api` (do not ship it); `interfaces.GetSharedInterface<IFluteConnect>(FluteApi.SharedInterface)` in `UseSharedInterface` |
| Metamod | include `connect/metamod/include/flute_api.h`; `g_SMAPI->MetaFactory(FLUTE_CONNECT_INTERFACE, &ret, nullptr)`, asked again every second |

| Operation | Meaning |
|---|---|
| `RegisterAction(owner, name, handler)` | An action the site may send. The name appears in `capabilities.actions`; FluteCS2Connect acks what the handler returns. |
| `SendEvent(type, steamId, name, data)` | Queues an event; FluteCS2Connect assigns the id, batches and resends |
| `OnSyncData(owner, key, handler)` | `data.<key>` of a sync answer, whenever it changed |
| `SetMetric(key, value)` | A scalar in `metrics` of every sync |
| `SetPlayerExtra(owner, ns, provider)` | `players[].extra.<ns>` |
| `GetPlayer…(steamId)` | The site's card of a player, cached for a minute |
| `SetGroups`, `Match`, `Players`, `ShowMenu`, `Reply` | Group lists for the sync; the current match; the players as the sync reports them; a menu drawn by FluteCS2Connect; a chat line with its prefix |
| `Unregister(owner)` | Drops everything the plugin registered |

The built-in modules use the same API (`connect/modules/*`).

## Troubleshooting

| Symptom (`*_flute_status` → Last error) | Cause and fix |
|---|---|
| `Site: not configured` | Run `*_flute_setup <url> <token>` in the server console. |
| `Usage: …_flute_setup` or `Unknown command 'https'` | The console dropped everything after `//`. Put the address in quotes or type it without `https://`: `css_flute_setup your-site.com flute_srv_…`. |
| `the site does not know this server's key` | The token was reset or revoked. Get a new one in the admin panel and run setup again. |
| `unsigned_answer` | The answer carried no valid signature. Nothing from such an answer is run. |
| `signature rejected` | The server clock is off by more than 60 s. |
| `bad_response: the site did not answer with JSON` | The URL points somewhere else, or a proxy page is in the way. Use the site root without `/api`. |
| `network_error` / `timeout` | The server cannot reach the site. The plugin keeps retrying and backs off up to `max_backoff_seconds`. |
| `too_many_requests` | Several servers share one token. Give each server its own. |
| The site does not offer bans / groups for the server | The module is off (`"enabled": false`) or the separate plugin it replaces is still installed: the log says which. The action is missing from `capabilities.actions`. |
| `unsupported_action` for `group.add vip:…` or `economy.*` | No matching plugin was detected; force it with `"integrations": {"vipcore": "on"}` in the `privileges` section. |
| An integration uses the wrong syntax | The plugin's commands were renamed; override them in `custom_integrations`. |

## Build from source

```bash
cd connect
./build.sh [version]                     # C#: tests of the core and every module + dist/FluteCS2Connect_{cssharp,swiftly}_<v>.zip
make -C metamod -f Makefile.tests && metamod/build-tests/flute_tests            # engine-free C++ of the core
make -f ext/Makefile.tests SRC=modules/stats/metamod && modules/stats/metamod/build-tests/flute_tests   # and of a module
```

Without a local .NET SDK: `docker run --rm -v "$PWD":/src -w /src mcr.microsoft.com/dotnet/sdk:10.0 ./build.sh`.

The native plugin needs hl2sdk, Metamod:Source and the Steam Runtime 3 container: see `connect/metamod/README.md`
and `.github/workflows/ci.yml`, which pins every commit and container the release is built from.

Layout of `connect/`:

```
api/           FluteConnect.Api: the local API for other plugins (C#)
core/          platform-agnostic C#: HTTP client, signing, sync loop, queue, menu, extension hub, config (+ tests)
cssharp/       the CounterStrikeSharp plugin
swiftly/       the SwiftlyS2 plugin
metamod/       the core in C++ (src/core engine-free, src/mm the Metamod layer), include/flute_api.h, the build tree
modules/       stats, sanctions, reports, privileges: core/ (C# logic), cssharp/, swiftly/, metamod/ (C++), tests/
ext/           what the modules share: integration templates, test fakes, native helpers
```

## Not yet tested

No test loads the plugin into a game server and the Metamod build has never been loaded on one, so the in-game parts (menus, chat hooks, game events, the command templates for admin, VIP, shop and ranks plugins) have not been checked on a live server.
