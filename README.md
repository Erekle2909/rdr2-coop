# RDR2 Co-op (Enzo's fork)

Play Red Dead Redemption 2's story mode with up to 3 friends. Join the host's world and
story missions: ride together, fight side by side, join mission parties and revive each other.
Unofficial mod, early beta. Built on ScriptHookRDR2DotNet V2, so it runs alongside other
script mods such as enRage.

This fork is maintained by [enzoCayetano](https://github.com/enzoCayetano). It is based on
[Erekle's fork](https://github.com/Erekle2909/rdr2-coop) at 0.9.0-beta.21, which in turn is
built on [BigCheeseThe3st/rdr2-coop](https://github.com/BigCheeseThe3st/rdr2-coop). All credit
for the original mod to its author.

[![Licence: GPL-3.0](https://img.shields.io/badge/licence-GPL--3.0-555)](LICENSE)

> **No packaged release yet.** Build it yourself ([BUILDING.md](BUILDING.md)) or install by
> hand (see **Install** below). Releases, when made, come from this repository's Releases page.

![Two players at a camp: the host and a second player, with their name over them](art/screenshots/coop-partner.jpg)

## What this fork adds
Everything from upstream and Erekle's fork, plus:

- **A menu in the game's own style**: the F10 side panel uses the game's ink, selection frame,
  tick boxes and scroll arrows, and its own fonts; co-op notes arrive as the game's right-side
  notifications, and partners' names sit over their heads as the game's own markers.
- **Settings in the menu**: the everyday ini settings are rows in the F10 Settings tab and save
  as you change them.
- **Partners see me as**: pick the story character your partners see you as.
- **Shared slow motion**: one player's Dead Eye or weapon wheel slows every game.

Inherited from Erekle's fork: mission dialogue for guests, mission objectives on their maps,
UDP hole punching and Playit/Tailscale support, friendly fire, tackling, shared campfires.

Full list: [CHANGELOG.md](CHANGELOG.md). How this fork differs from upstream and why: [FORK.md](FORK.md).

## Screenshots

**The F10 menu** is a side panel on the game's own materials, so the world stays visible beside it. The chosen row wears the game's red ink frame, on/off settings are tick boxes, and the arrows and "11 of 42" show there is more of the list.

![The Settings tab: the chosen row in the game's selection frame, tick boxes beside each setting, both scroll arrows and "11 of 42"](art/screenshots/coop-menu.jpg)

**Pick-lists** use the same panel, such as choosing the character your partners see or how much money to hand over.

!["Partners see me as" as a pick-list in the same side panel](art/screenshots/pick-list.jpg)

**Partners' names** use the game's overhead markers, so they read like the game's own.

![A partner across the yard with "Bot1" over their head](art/screenshots/name-tags.jpg)

**A downed partner** gets the game's revive marker, and a note says how to help.

![A downed partner with the revive marker over them and the note "Press F7 to revive Bot1"](art/screenshots/revive-note.jpg)

## Quick start
> **New here or stuck on CGNAT / blocked port forwarding?** Read **[INSTALL-GUIDE.md](INSTALL-GUIDE.md)**.

1. Build the mod ([BUILDING.md](BUILDING.md)) or, once a release exists, download
   `RDR2-Coop-<version>.zip` from this repository's Releases (not `Source code`).
2. Install it (see **Install** below). Every player does this; the one whose story you play hosts.
3. Load a story save (past Chapter 1 to join someone). Friends join via the saved address or press `F10` twice -> `F` to type the host's address.

Something wrong? [Open an issue](https://github.com/enzoCayetano/rdr2-coop/issues) with
`scripts/RDR2Coop.log` from your game folder (F10 > More > "Save logs to the Desktop" zips it for you).

**Community Discord:** setup help and finding a posse: https://discord.gg/tYCKrxd7au

## Credits
Maintained by [enzoCayetano](https://github.com/enzoCayetano). Based on
[Erekle's fork](https://github.com/Erekle2909/rdr2-coop) at 0.9.0-beta.21, which is based on
[BigCheeseThe3st/rdr2-coop](https://github.com/BigCheeseThe3st/rdr2-coop) 0.9.0-beta.8.7.
All credit for the original mod to its author; please report this fork's problems here, not
upstream.

- **Huge shout-out to [@RAZORRZR0](https://github.com/RAZORRZR0)** ([PR #4](https://github.com/Erekle2909/rdr2-coop/pull/4)) for designing and building direct CGNAT UDP hole punching (`src/Net/Punch.cs`), `:`-free address entry for in-game keyboards, password-box address guards, and the 20-second no-answer check, letting most CGNAT and double-NAT groups connect directly with zero extra software.
- The text alignment and selection frame in the menu are adapted from [RDR2-Native-Menu-Base](https://github.com/Halen84/RDR2-Native-Menu-Base) (MIT; licence in `NOTICE`).

## Download
No packaged release yet. When one is made here it comes from
[Releases](https://github.com/enzoCayetano/rdr2-coop/releases), built with
`python tools/pack-release.py`:
- `RDR2-Coop-<version>.zip`: the mod, with the Windows installer (`RDR2CoopSetup.exe`) inside.
- `RDR2-Coop-Server-<version>.zip`: the standalone server.
- `RDR2-Coop-Linux-Installer-<version>.zip`: the Linux installer (`python3 setup.py`).

This fork doesn't ship the unofficial enRage co-op patch.

You also need ScriptHookRDR2 (https://www.dev-c.com/rdr2/scripthookrdr2/) —
nothing else: the mod brings its own .NET and script host. The installers set
ScriptHookRDR2 up if it's missing. Don't install ScriptHookRDR2DotNet
(ScriptHookRDRDotNet.asi): with it there, it runs enRage instead and the
co-op link is off.

### Is it safe?
- Everything is built from the source in this repository (GPL-3.0); you can read it, build it
  yourself (BUILDING.md) and compare. There is no packaged download here yet, so nothing to
  trust beyond the source.
- This fork has **no update check, no automatic install and no log upload**: they are off, and
  the mod does not contact a release or log server. `UpdateCheck` and `AutoUpdate` stay in the
  ini for anyone who wants to turn the inherited updater back on, but a build from this repo
  ships them off.
- Besides the games you join or host, your router (UPnP) and a `ListServer=` you set yourself,
  the mod talks to public STUN (`stun.l.google.com` / `stun.cloudflare.com`) and a hashed
  `ntfy.sh` signaling topic for direct CGNAT hole punching (`HolePunch=No` turns both off).
  Logs stay on your PC (`scripts/RDR2Coop.log`), unless you save and share them yourself
  (F10 > More > "Save logs to the Desktop").

## Install
- **By hand (either OS):** put ScriptHookRDR2's `dinput8.dll` and `ScriptHookRDR2.dll`
  in the game folder (the one with RDR2.exe), then `RDR2Coop.asi` and the
  `RDR2Coop` folder into the same folder, and `scripts/RDR2Coop.ini` into the game's
  `scripts` folder (make it if it isn't there; keep your old ini if you have one: your
  settings are in it). Details: "INSTALL" in README-PLAYERS.txt.
- **Windows installer:** built by `python tools/pack-release.py` and shipped inside a release
  zip as `RDR2CoopSetup.exe`. It finds the game (Steam, Rockstar or Epic), installs or updates
  ScriptHookRDR2, installs the mod, and lets you pick Hosting/Joining, name, server/Playit
  address, and password. Run it again to change settings or click **Uninstall**. Details:
  `README-WINDOWS.txt`. It has no paid code-signing certificate, so Windows may warn.
- **Linux (Steam + Proton):** unpack the mod zip and the Linux installer zip in the same place
  and run `python3 setup.py` in it. It finds the game, sets up the script hooks, asks your name,
  the server, the room password and whether you usually host. Nothing to install in the Proton
  prefix: the mod brings its own .NET (only the enRage option needs .NET 4.8 there).
  `python3 setup.py --uninstall` takes it all out again. Then set the Steam launch options to
  `WINEDLLOVERRIDES="dinput8=n,b" %command%`.

Over the internet when the host's provider shares their address (CGNAT) or port forwarding is blocked: **Playit** (only the host installs it; create a **Custom UDP** tunnel to `127.0.0.1:27460` and put the address in `ShareAddress=`) or **Tailscale** (everyone installs it, signs in to their own account and accepts a private device-sharing invitation from the host; create a separate invitation for each friend). Guests join with `F10` twice -> `F` and the address. Full step-by-step walkthrough: **[INSTALL-GUIDE.md](INSTALL-GUIDE.md)** (and "PLAYING OVER THE INTERNET" in `README-PLAYERS.txt`).

Load a story save; a subtitle says when you've joined. Settings live in
`scripts/RDR2Coop.ini`, the logs in `scripts/` (`RDR2Coop.log` the mod, `RDR2Coop.Host.log` the loader,
`RDR2Coop.Core.log` the script host) in the game folder.

Everyone loads their own save, and the host's story is the one you share: the player whose
story you want to play hosts, and the others come along. Joining does not advance a guest's
own campaign, but changes to their cash, items and horse may still be saved. A save
still in Chapter 1 keeps you in the snowy mountains with the map locked, so to join someone, be
past Chapter 1 (finish it, or load a save from the start of Chapter 2). A host in Chapter 1 is
fine: the mission party (F10 twice) brings friends to them.

## Server
The host's game runs it: `RunServer=Yes` in their RDR2Coop.ini (`src/Net/Relay.cs`,
with UPnP from `src/Net/Upnp.cs`); friends point `Server=` at the host, or find it with
the in-game server browser (F10 twice): servers on their network answer a broadcast, and
with `ListServer=` set to an online room list (`list-server/`, a Cloudflare Worker you can
deploy yourself; `src/Net/RoomList.cs` is the game's side), hosts with `Public=Yes`
appear there too. There is no default list: without one, games are found on the LAN.

For an always-on room there's the standalone `server/relay.py` (Python 3, no
dependencies; Windows, macOS or Linux): `python3 relay.py --password YOUR-PASSWORD`
(Windows: `py relay.py ...`; `--name`, `--public` for the browser), and forward UDP
port 27460 for friends over the internet. See `server/README-SERVER.md` (Windows
steps, `setup-server.sh` service install, security).

The first player in hosts (PreferHost=Yes takes over when the host leaves, and gets
the role back after dropping out, unless the stand-in prefers hosting too); every
game runs the area around its player and shares it when players are within 150 m
(the host's game first).

## Build
`./build.sh` compiles the ScriptHookRDR2DotNet build `dist/shdn/scripts/RDR2Coop.dll`
with mono's csc against the .NET 4.8 reference assemblies, the .NET 9 build
`dist/RDR2Coop.asi` (the loader, `host/`) + `dist/RDR2Coop/` (the API port `api/`, the
mod and the runtime), builds `build/FakePlayer.exe` and runs the tests (no game needed).
`dist/scripts/` holds only the ini. Releases made from this repo come from `python tools/pack-release.py`
(Windows; `--draft` also makes the GitHub draft): the mod built here, the loader and runtime from
an installed 0.9.0-beta.8.7, signed with the release key. Upstream's `tools/make-release.sh` needs
the private enRage build.
Solo test: start the game as host, then
`mono build/FakePlayer.exe 127.0.0.1 27460 <password> partner walk|run|ride` (more modes at the top of
`tools/FakePlayer.cs`). Insert reloads scripts in-game.

## Help, ideas, bugs
[Community Discord](https://discord.gg/tYCKrxd7au) for setup help, finding players and ideas.

[Issues](https://github.com/enzoCayetano/rdr2-coop/issues), with `scripts/RDR2Coop.log` from your game folder (and `RDR2Coop.Host.log` + `RDR2Coop.Core.log` if the mod didn't start).

## Licence
GPL-3.0 (see LICENSE; third-party notes in NOTICE). Building it yourself: BUILDING.md.
