# FluteCS2Connect - Metamod:Source target

The native (C++) build of FluteCS2Connect for servers that run Metamod:Source without CounterStrikeSharp or
SwiftlyS2. Same behaviour as the C# code, implemented again on purpose: the shared contract is the GameLink
API of the site, not shared code. What it does and its
settings are in the [main README](../../docs/connect/README.md). The four built-in modules (stats,
sanctions, reports, privileges) are compiled into the same `.so` from `../modules/*/metamod`.

## Requirements

- Metamod:Source 2.0 **with KHook** (plugin API 18, 2.0.0-git1460 or newer), the same generation
  the [Demos](../../docs/demos/README.md) plugin is built for, so both load on one server.
- cs2-menus by Pisex (the `utils` plugin, https://github.com/Pisex/cs2-menus): a hard dependency
  of this target only. It is what every Pisex plugin (AdminSystem, VIP, Levels Ranks, Shop) already
  runs on, and it provides chat/console commands, chat and game-event hooks, timers, player info,
  menus and Panorama toasts. Without it the plugin logs one error line and stays inactive.
  1.9.0+ adds toasts, HUD toggles/descriptions and the plugin's entries in its `!settings` menu; older
  versions still work without those (the calls are gated on `IUtilsApi::GetVersion()`, because the
  new methods sit at the end of its vtables).

An API-18 Metamod refuses API-17 plugins, so `utils` (and AdminSystem, if you use it) must be KHook
builds too; the stock cs2-menus 1.9.1 release is still an API-17 SourceHook binary. The plugin hooks
nothing itself (utils does), so the Metamod generation is one line: `MMS_REF` in
`.github/workflows/ci.yml`. `src/mm` has been syntax-checked against both generations.

## Layout

```
src/core/   the bridge, engine-free C++17 (config, signer, state, executor, menu, connector, extension hub)
src/mm/     the Metamod layer: ISmmPlugin, cs2-menus wiring, ISteamHTTP, the scoreboard reader, starting the modules
include/    flute_api.h (the extension API), vendored cs2-menus menus.h (1.9.0) and AdminSystem admin.h
vendor/     nlohmann/json 3.12.0, doctest 2.4.12 (single headers)
tests/      doctest suites for src/core, with a fake Host

../modules/*/metamod/   the modules: <name>.cpp engine-free logic, test_<name>.cpp, plugin.cpp their Metamod side
../ext/Shared/native/   what the modules share: integration templates, ext_host.h
../ext/Makefile.tests   the engine-free logic of one module and its tests (SRC=modules/<name>/metamod)
```

The extension API: the bridge answers `FLUTE_CONNECT_INTERFACE` (`IFluteConnectApi001`, `include/flute_api.h`)
through `OnMetamodQuery` once cs2-menus is there. Another plugin (Demos) asks for it every second and re-binds when
the pointer changes, so the load order does not matter and either plugin may be reloaded. JSON crosses the
boundary as text.

The scoreboard: ping, team, kills, deaths, assists, headshots and score of a player, the team scores,
the round counter and the warmup flag are read through the schema system by class and field name
(`src/mm/scoreboard.cpp`): no gamedata file and no hard-coded offsets; a field the game renamed reads as 0.

Files on the server (paths under `game/csgo/`):

| what | path |
|---|---|
| binary | `addons/<Plugin>/bin/{linuxsteamrt64,win64}/<Plugin>.{so,dll}` |
| loader | `addons/metamod/<Plugin>.vdf` |
| config with the module sections (created on first run, mode 600) | `addons/configs/FluteCS2Connect/config.json` |
| the bridge's queue, acks and 24 h dedupe | `addons/FluteCS2Connect/data/state.json` |

## Commands

Server console or RCON only: `mm_flute_setup <url> <token>`. Server console or a player with
`admin_permission` in AdminSystem (default `@admin/root`): `mm_flute_status`, `mm_flute_reload`.

Chat (`!` or `/`): `!link CODE`, `!balance`, `!login`, `!flute` / `/menu`, `/settings`, and
`!report` (module `reports`). Two
default names belong to cs2-menus, and utils calls every plugin registered for a name, so sharing
one would open two menus at once: `!menu` is its menu-type picker (`MenuChangeCommand`), and with
1.9.0+ `!settings` is its unified settings menu, and the site's `core.settings` toggles appear inside
it instead. Renaming `commands.menu`/`commands.settings` in config.json registers both `!` and `/`
forms. Chat command names are read at load; renaming them needs a plugin reload.

## Integrations (Pisex ecosystem)

AdminSystem, VIP, Shop and Levels Ranks are driven by the modules: see "Metamod" in
[Sanctions](../../docs/connect/README.md#sanctions) and [Privileges](../../docs/connect/README.md#privileges).

## Signed answers

ISteamHTTP does not promise to check the site's TLS certificate (Steamworks can only be asked to on
Windows and macOS, and the plugin does not ask), so the token never goes on the wire: every request
carries the token's key id, a signature and a fresh `X-Flute-Nonce`, and every answer is verified
(HMAC-SHA256 with the server token's key) before a byte of it is parsed. There is no other mode. An
`http://` URL is refused unless `allow_insecure_http` is `true`.

An answer without a valid signature is treated as a network failure: nothing from it
runs, queued commands, acks and events are kept, and the sync backs off. `mm_flute_status` then
shows `the answer was not signed by the site`: the site is too old (update it), or something between
the server and the site rewrites the answer. A bare `401` reads `the site does not know this server's
key`: the token was reset or revoked.

## Build

The engine-free logic and its tests, any OS with a C++17 compiler:

```
make -f Makefile.tests -j8 && ./build-tests/flute_tests
make -f Makefile.tests noexcept-check   # as the game build compiles it: c++20, -fno-exceptions
make -f Makefile.tests sources-check    # AMBuilder lists every core file
```

(macOS 27 Command Line Tools ship a broken `libSystem.tbd`; link with an older SDK:
`SDKROOT=/Library/Developer/CommandLineTools/SDKs/MacOSX26.5.sdk make -f Makefile.tests`.)

The plugin itself needs S2SDK (cs2 branch at `S2SDK_REF`), hl2sdk-manifests, Metamod:Source and AMBuild. CI
(`.github/workflows/ci.yml`, which pins each of them by commit) builds it on Linux in the SteamRT3 container
and on Windows with MSVC, checks the `CreateInterface` export and zips `flute-cs2-metamod-linux-<version>.zip`
and `flute-cs2-metamod-windows-<version>.zip`, each with the `.vdf` of its platform. On Linux:

```
export HL2SDKCS2=/path/to/hl2sdk        # cs2 branch
# hl2sdk-manifests next to metamod/, mmsource-2.0 (MMS_REF from the workflow) somewhere above
mkdir build && cd build && python ../configure.py --enable-optimize --sdks cs2 && ambuild
# build/package/cs2/...
```

On any machine with Docker (macOS and arm64 included, under emulation), from the repository root, with
S2SDK, hl2sdk-manifests and metamod-source (at `MMS_REF`) checked out next to each other in `$DEPS`:

```
docker run --rm --platform linux/amd64 -v "$PWD":/repo -v "$DEPS":/deps -e HL2SDKCS2=/deps/hl2sdk \
  ghcr.io/source2ze/build-containers:steamrt3 bash -c "mkdir -p /repo/metamod/build && cd /repo/metamod/build && \
  python3 ../configure.py --enable-optimize --sdks cs2 --hl2sdk-manifests /deps/hl2sdk-manifests --mms_path /deps/metamod-source && ambuild"
```

`AMBuildScript` adds hl2sdk's `public/tier1` to the include path itself: `icvar.h` includes
`utllinkedlist.h` by its bare name and hl2sdk-manifests stopped listing that folder in October 2026.

## Not yet tested

The Metamod plugin is built and linked for Linux and Windows, but it has not yet been loaded on a game server.
