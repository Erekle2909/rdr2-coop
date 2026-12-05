# RDR2 Co-op (Erekle fork)

> **Project status: paused indefinitely.** v0.9.0-beta.27 is the final planned release. The mod stays
> available and keeps working as it does today. Why, and the technical barriers for anyone who wants to
> continue: [docs/PROJECT-STATUS.md](docs/PROJECT-STATUS.md). Forks and issues are welcome (GPL-3.0).

**Play Red Dead Redemption 2's story mode with up to 3 friends.** Join the host's world and
story missions: ride together, fight side by side, join mission parties and revive each other.
Unofficial mod, early beta. Built on ScriptHookRDR2DotNet V2, so it runs alongside other
script mods such as enRage.

[![Latest release](https://img.shields.io/github/v/release/Erekle2909/rdr2-coop?label=download&color=b22222)](https://github.com/Erekle2909/rdr2-coop/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/Erekle2909/rdr2-coop/total?color=8b5a2b)](https://github.com/Erekle2909/rdr2-coop/releases)
[![Licence: GPL-3.0](https://img.shields.io/badge/licence-GPL--3.0-555)](LICENSE)
[![Support on Patreon](https://img.shields.io/badge/support-Patreon-f96854)](https://patreon.com/ErekleTheThird)

> **Not familiar with GitHub?** Use the **[One-Click Download & Visual Setup Page](https://erekle2909.github.io/rdr2-coop/)** instead (direct Windows download + Host/Friend & Playit/Tailscale tabs).

> **Enjoying the mod?** It is and will stay free. If you would like to say thanks, you can [support it on Patreon](https://patreon.com/ErekleTheThird).

![Two players at a camp: the host and a second player, with their name over them](art/screenshots/coop-partner.jpg)

## What this fork adds
Everything from upstream, plus:
- **Mission dialogue for guests**: the talk during the host's story missions
  (the ride to a job, the banter, the orders) plays in guests' games too, with voices and subtitles.
- **Mission objectives on guests' maps**: where the host's mission sends you
  shows as a yellow marker, with a GPS route to it.
- **Play over the internet without opening a port**: automatic **UDP hole punching** across most
  CGNATs and double routers (contributed by [@RAZORRZR0](https://github.com/RAZORRZR0)), plus
  built-in **Playit** and **Tailscale** support when an ISP uses strict symmetric NAT.
- **Friendly fire** (optional, both players opt in), **tackling and grappling** a partner.
- **Shared campfires**, pelts and bodies on a partner's horse, saddle changes, horse stowing.
- **Cutscenes stay in sync**, with the scene's own actors standing in when needed.
- **One-press, signed updates** from this fork's releases, and a Windows installer that sets up
  ScriptHookRDR2 for you.

Full list: [CHANGELOG.md](CHANGELOG.md). How the fork differs from upstream and why: [FORK.md](FORK.md).

## Quick start
> **New here or stuck on CGNAT / blocked port forwarding?** Use the **[One-Click Download & Visual Setup Page](https://erekle2909.github.io/rdr2-coop/)** or read **[INSTALL-GUIDE.md](INSTALL-GUIDE.md)** (also inside the zip as `INSTALL-GUIDE.txt`).

1. Download `RDR2-Coop-<version>.zip` from [the setup page](https://erekle2909.github.io/rdr2-coop/) or [Releases](https://github.com/Erekle2909/rdr2-coop/releases/latest) (do **not** download `Source code`).
2. Right-click the zip -> **Extract All** to a normal folder (not inside the game folder), then double-click `RDR2CoopSetup.exe`: pick **Hosting** or **Joining**, enter your name, password, and Playit/host address, and click **Install / Update**. Every player does this; the one whose story you play hosts.
3. Load a story save (past Chapter 1 to join someone). Friends join via the saved address or press `F10` twice -> `F` to type the host's address.

Something wrong? [Open an issue](https://github.com/Erekle2909/rdr2-coop/issues) with
`scripts/RDR2Coop.log` from your game folder (F10 > More > "Save logs to the Desktop" zips it for you).

## Credits
Based on [BigCheeseThe3st/rdr2-coop](https://github.com/BigCheeseThe3st/rdr2-coop)
0.9.0-beta.8.7; this fork is maintained by Erekle Macharadze. All credit for the
original mod to its author; this fork isn't made or supported by them, so please
report its problems here, not upstream.

- **Thanks to [enzoCayetano](https://github.com/enzoCayetano/rdr2-coop)**, whose fork of this one gave back the mission ready check, the mission leash, the mission complete card, partners' reloads and drunkenness, and the weapon wheel staying out of shared slow motion (see CHANGELOG.md).
- **Huge shout-out to [@RAZORRZR0](https://github.com/RAZORRZR0)** ([PR #4](https://github.com/Erekle2909/rdr2-coop/pull/4)) for designing and building direct CGNAT UDP hole punching (`src/Net/Punch.cs`), `:`-free address entry for in-game keyboards, password-box address guards, and the 20-second no-answer check — letting most CGNAT and double-NAT groups connect directly with zero extra software.

## Download
From [Releases](https://github.com/Erekle2909/rdr2-coop/releases):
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
- Everything in the downloads is built from the source in this repository (GPL-3.0); you can
  read it, build it yourself (BUILDING.md) and compare.
- `RDR2CoopSetup.exe` does not have a paid code-signing certificate, and Windows may show
  a warning. Pause and confirm that you downloaded it from [this fork's release page](https://github.com/Erekle2909/rdr2-coop/releases/latest),
  then review the release notes and version-specific security information before deciding
  whether to run it. It writes to the game folder you pick; ScriptHookRDR2 it downloads from
  its author's site, checks against a known checksum and keeps a copy in `%LOCALAPPDATA%\rdr2-coop`.
- The in-game update installs only files signed with this fork's key, so a changed or
  swapped download is refused.
- **Historical VirusTotal results for 0.9.0-beta.12** (the rest of that zip is Microsoft's .NET
  runtime). These results apply to the linked file hashes, not to later releases: [RDR2Coop.asi](https://www.virustotal.com/gui/file/776f69e16f771547f644ec80f678f59b4ecfd6515d1242471efb9668b59dfeba),
  [RDR2Coop.dll](https://www.virustotal.com/gui/file/68d97b1e22365a988a074242a2f7ec8a60dc9e8f0e8afe7e743cc027f34d25b1),
  [RDR2Coop.Core.dll](https://www.virustotal.com/gui/file/83b831c7ed144f685165da2b5410cc8002e1551d563d3e1cb4a2c4d0edfb3135) and
  [RDR2Coop.Api.dll](https://www.virustotal.com/gui/file/4b880a6fa76c83ec9d52c1d67648e8ec8bd731f79d1f1fdbd63ff55777c83340):
  nothing found. [RDR2CoopSetup.exe](https://www.virustotal.com/gui/file/7683dd6382c45ca37d859739cb18692de26371b959a6eade45ef27467f80abe0):
  1 of 69 engines (VirIT: "Trojan.Win32.MSIL_Heur.A", reported to its maker as a false positive
  on 1 Dec 2026); the other 68 found nothing. Its source is `tools/WinSetup/RDR2CoopSetup.cs`.
- Besides the games you join or host, your router (UPnP) and a `ListServer=` you set yourself,
  the mod talks to public STUN (`stun.l.google.com` / `stun.cloudflare.com`) and a hashed
  `ntfy.sh` signaling topic for direct CGNAT hole punching (`HolePunch=No` turns both off),
  to GitHub (to check for and install signed updates; `AutoUpdate=No` makes updates manual and `UpdateCheck=No` turns checks off) and, if you
  say yes when it asks, to the fork's log store: logs go with addresses, server names and user
  folders removed (README-PLAYERS.txt, "IN GAME").

## Install
- **Windows:** extract the mod zip anywhere (not in the game folder) and double-click
  `RDR2CoopSetup.exe` in it. The setup window finds the game (Steam, Rockstar or Epic), installs or updates
  ScriptHookRDR2, installs the mod, and lets you pick Hosting/Joining, name, server/Playit address, and password. Run it again to change settings or click **Uninstall**. Details: `README-WINDOWS.txt`.

  ![The Windows installer asking its questions](art/screenshots/windows-installer.png)
- **Linux (Steam + Proton):** unpack the mod zip and the Linux installer zip in the same place and run `python3 setup.py` in
  it. It finds the game, sets up the script hooks, asks your name, the server,
  the room password and whether you usually host. Nothing to install in the Proton
  prefix: the mod brings its own .NET (only the enRage option needs .NET 4.8 there). `python3 setup.py --uninstall`
  takes it all out again. Then set the Steam launch options to
  `WINEDLLOVERRIDES="dinput8=n,b" %command%`.
- **By hand (either):** put ScriptHookRDR2's `dinput8.dll` and `ScriptHookRDR2.dll`
  in the game folder (the one with RDR2.exe), then `RDR2Coop.asi` and the
  `RDR2Coop` folder from the mod zip into the same folder, and
  `scripts/RDR2Coop.ini` into the game's `scripts` folder (make it if it isn't
  there; keep your old ini if you have one: your settings are in it). Details:
  "INSTALL" in README-PLAYERS.txt.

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
`dist/scripts/` holds only the ini. This fork's releases come from `python tools/pack-release.py`
(Windows; `--draft` also makes the GitHub draft): the mod built here, the loader and runtime from
an installed 0.9.0-beta.8.7, signed with the fork's key. Upstream's `tools/make-release.sh` needs
the private enRage build.
Solo test: start the game as host, then
`mono build/FakePlayer.exe 127.0.0.1 27460 <password> partner walk|run|ride` (more modes at the top of
`tools/FakePlayer.cs`). Insert reloads scripts in-game.

## Help, ideas, bugs
[Issues](https://github.com/Erekle2909/rdr2-coop/issues), with `scripts/RDR2Coop.log` from your game folder (and `RDR2Coop.Host.log` + `RDR2Coop.Core.log` if the mod didn't start).

## Licence
GPL-3.0 (see LICENSE; third-party notes in NOTICE). Building it yourself: BUILDING.md.
