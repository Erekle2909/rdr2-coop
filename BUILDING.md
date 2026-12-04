# Building RDR2 Co-op from source

Everything compiled in the download comes from this repository:

| File in the download | Source | Built by |
|---|---|---|
| `RDR2Coop.asi` (the loader: hosts .NET 9 inside the game, replaces ScriptHookRDR2DotNet's native part) | `host/RDR2Coop.cpp` | `host/build.sh` (zig, cross-compiled; `host/` says the version) |
| `RDR2Coop/RDR2Coop.Core.dll` (script scheduling, natives, memory, keys, log) | `api/Core` (port of ScriptHookRDR2DotNet V2's core) | `api/Core/RDR2Coop.Core.csproj` |
| `RDR2Coop/RDR2Coop.Api.dll` (the RDR2, RDR2.Native, RDR2.Math, RDR2.UI API) | `api/Api` (port of ScriptHookRDR2DotNet V2's scripting_v3) | `api/Api/RDR2Coop.Api.csproj` |
| `RDR2Coop/RDR2Coop.dll` (the mod, .NET 9) | `src/Net`, `src/Mod` | `src/RDR2Coop.csproj` (target `net9.0`) |
| `RDR2Coop/runtime/` (the .NET 9 runtime, laid out as a dotnet install) | Microsoft's runtime pack (MIT; its licence files are in there) | `host/make-runtime.sh` |
| `shdn/scripts/RDR2Coop.dll` (the mod for ScriptHookRDR2DotNet, .NET Framework 4.8; enRage hosts) | `src/Net`, `src/Mod` | `build.sh` (mono csc) / `src/RDR2Coop.csproj` (target `net48`) |
| `RDR2CoopSetup.exe` (Windows installer) | `tools/WinSetup` | `tools/WinSetup/RDR2CoopSetup.csproj` |
| `setup.py`, `server/relay.py`, `server/setup-server.sh` (installer and server downloads) | as is (Python / shell, not compiled) | - |

`api/` is a port of ScriptHookRDR2DotNet V2 by crosire and Halen84 (zlib licence:
`api/LICENSE`, `api/NOTICE`; shipped as `RDR2Coop/NOTICE.txt`). Not in the download
(third-party, players get them from their authors):
- ScriptHookRDR2 by Alexander Blade, https://www.dev-c.com/rdr2/scripthookrdr2/
- ScriptHookRDR2DotNet V2 2.2.0 (only the enRage version of the mod needs it),
  https://github.com/Halen84/ScriptHookRDR2DotNet-V2/releases/tag/2.2.0
The installers fetch them if missing and check their SHA-256.

## Build (Linux, the way releases are made)

Needs the .NET 9 SDK, zig (the version named in `host/`; it cross-compiles the
loader for Windows) and mono (for the .NET Framework 4.8 build and its tests).

```
./build.sh
```
Builds both versions of the mod, the loader and the runtime folder into `dist/`,
laid out as the game folder: `dist/RDR2Coop.asi`, `dist/RDR2Coop/`,
`dist/scripts/RDR2Coop.ini`, `dist/shdn/scripts/RDR2Coop.dll`. It runs the tests
on the way (below). Only the mod: `dotnet build src/RDR2Coop.csproj -c Release`
(both targets; `-f net9.0` or `-f net48` for one).

## Release

This fork's releases: `python tools/pack-release.py [--draft]` on Windows (FORK.md has the
steps). What follows is upstream's Linux script, kept for when the full toolchain is at hand.

`tools/make-release.sh` builds the download zips in `release/upload`, and for the
in-game update (src/Mod/Updater.cs) signs the two mod builds with the release key
(`~/.config/rdr2-coop/release-signing.pem`, or `RELEASE_KEY=`) and writes `latest.txt`.
Put `RDR2Coop.dll` + `RDR2Coop.dll.sig` (the ScriptHookRDR2DotNet build; the name
must not change, every older install updates from it), `RDR2Coop.net9.dll` +
`RDR2Coop.net9.dll.sig` (the main build) and `latest.txt` on every GitHub release
with the zips: players' mods find the newest version through
`releases/latest/download/latest.txt`. The one-press update replaces only the mod
DLL; a release that changes the loader, Core, Api or the runtime says "download the
zip / run the installer again" in its CHANGELOG line. Keep a backup of the key:
without it no release can be signed, and players would have to update by hand to a
mod built with a new key.

`SKIP_BUILD=1 tools/make-release.sh` packs whatever `dist/` holds (to test the zips).

## Tests

`./build.sh` runs them all: `tests/NetTests` (mod and network protocol) under mono
and under dotnet, `api/CoreTests` (the script host) under dotnet, and the server's
`python3 -m unittest test_relay` in `server/`.

## Dev bridge (automated in-game testing)

A local HTTP bridge into the running game for test tools. It is **off** for players: it only starts when the
game folder has `scripts\RDR2Coop.devbridge` (a test tool makes and removes it; the mod notices within 2 s,
no reload) or the settings say `[Testing] DevBridge=Yes`. It listens on `127.0.0.1:27469` only
(`[Testing] DevBridgePort=` to change), wants the header `X-RDR2Coop-Dev: 1` on every request, and refuses
browser requests. Requests run on the game's script tick; the listener's threads never call the game.

    python tools/rdr2_mcp.py on                    # flag file: bridge on
    python tools/rdr2_mcp.py state                 # player, mission, screen, HostWorld, mirrors, pools
    python tools/rdr2_mcp.py nearby 60             # peds, puppets, mirrors, horses, vehicles near us
    python tools/rdr2_mcp.py net                   # roster, packets, partners' drift, recent notices
    python tools/rdr2_mcp.py watchdog              # invariant violations
    python tools/rdr2_mcp.py cmd "tp -283 790 118" # the file bridge's commands (status, goto, tp, heal, menu)
    python tools/rdr2_mcp.py deploy                # build, copy in, hot-reload, wait for the bridge
    python tools/rdr2_mcp.py mcp                   # the same as MCP tools (stdio)

Endpoints: `GET /ping /state /nearby?radius=&limit= /net /watchdog /global?index=&count= /log?after=&max=`,
`POST /cmd` (commands in the body, one per line), `POST /watchdog?on=0|1&reset=1`.

Actions (POST, query parameters; what the bridge spawned goes again when it stops or the mod reloads):
`/act/move?x&y[&z]&speed=1|2|3` (or `stop=1`), `/act/combat?action=equip|aim|shoot|fight|hostiles|stop|down|heal`
`&target=<handle>|hostile|nearest&weapon=WEAPON_...&ms=`, `/act/prompt?control=INPUT_...|0x..&ms=` (holds a control),
`/act/interact?action=mount|dismount|enter|exit|menu`, `/world/spawn?kind=lawman|gang|townsman|wolf|horse|wagon|coach|cart`
`&count=&dist=&hostile=0|1&model=&weapon=&health=&accuracy=`, `/world/clear`, `/world/env?hour=&weather=&godmode=0|1&clear=<m>&heal=1`,
`/mission/list`, `/mission/launch?name=<script>` (travels to its start; the game's own trigger starts it),
`GET /mission/story` (every story mission: flow record, state, replayable), `/mission/replay?name=<script>` (a finished
mission through the game's own Replay Mission launcher, `pause_menu_replay_launcher` with the flow record as its
argument, put in Global_43890 as the pause menu does), `/mission/fail` (our player dies, so the game's fail screen comes
up; refused in cutscenes), `/mission/cancel` (that screen's Cancel Mission, which ends a replay and brings the story
back; the screen ignores synthetic keys), `/world/env?autopilot=1`.
`/mission/skip-checkpoint` answers 501 for now: the retail game has no debug skip to call.

`python tools/devbridge_smoke.py` runs the whole loop with no keyboard: deploy and hot-reload, three hostile
lawmen, our player shoots them, `/nearby` and `/watchdog` checked, screenshots in `.ingame/<time>-devbridge/`.

The watchdog runs while the bridge is on (or with `[Testing] Watchdog=Yes`) and logs `watchdog: <rule>: ...`
to `RDR2Coop.log`: `black_screen` (black over 12 s outside a cutscene, loading screen, story swap, or being
down), `mirror_pool_climb` / `hidden_pool_climb` (up 40+ in 2 minutes without falling), `puppet_drift`
(a stand-in 15 m off its player's fresh position for 3 s), `saveguard_stuck` (saves guarded 60 s with no
host story), `tick_error` (an error in the tick).

The file bridge (`scripts\RDR2Coop.cmd` -> `RDR2Coop.status.json`) works as before.

Live bots: `FakePlayer ... partner --live [--name Bot1] [--model cs_charlessmith]` takes JSON-line
commands on stdin (follow, move, weapon, aim, shoot, shootplayer, crime, down, up, revive, health, notice, world,
status, disconnect, reconnect, quit; see tools/ControlMode.cs) and prints JSON-line events (joined, roster, notice,
party, hit, shot, arrived, status, error). `python tools/bots_live.py soak` runs two of them beside our player for
60 s: a fight with three hostiles, one bot down and revived, one dropped and reconnected, and zero watchdog alerts.

`python tools/story_sweeper.py [--all | --missions a,b | --list]` replays finished story missions one after another
with a bot guest following, walks to objective markers and shoots back, and records cutscenes, dialogue, checkpoints,
what the guest heard and watchdog alerts; 45 s without progress gives a screenshot and state dump, then the mission is
failed and cancelled, and the next one starts once the story is back. It copies the save folder first, and
stops if the story doesn't come back (then close the game without saving). Report: `.ingame/<time>-sweep/sweep_report.md`.

`python tools/playtest.py [--round N | --missions a,b | --free | --plan]` is the same with a person at the keyboard:
they play each mission as host while a bot guest follows, and the tool only watches. Per mission it keeps a timeline
(cutscenes, fades, dialogue, checkpoints, deaths, fail screens, freezes), a sample a second of the player and the
guest's stand-in (seen or not, drift), nearby people every 10 s, the mod log, what the guest heard, and screenshots at
scene changes and problems. A stand-in missing or unseen outside a scene, or a guest gone quiet, is written down as a
problem. F8 marks a moment (state dump + screenshot), starts the next mission between missions, and held for 2 s ends
the session. Report: `.ingame/<time>-playtest/playtest_report.md`; progress across sessions in
`.ingame/playtest-progress.json`. `/net` now says whether each stand-in is visible, and `POST /world/say` puts a
line in the mod's feed.
