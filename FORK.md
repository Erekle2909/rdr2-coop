# RDR2 Co-op (Erekle fork)

A fork of [BigCheeseThe3st/rdr2-coop](https://github.com/BigCheeseThe3st/rdr2-coop), started from
its 0.9.0-beta.8.7 source (commit 9905ec6) in December 2026 and maintained by Erekle Macharadze.
All credit for the original mod to its author. This fork isn't made or supported by them.
The licence stays GPL-3.0, and LICENSE, NOTICE and the attribution stay as they are.

The idea is to keep upstream's foundation as it is and build on top of it, so the parts below are
the only places the fork goes its own way.

## What differs from upstream

- **No calls to upstream's services.** Log uploads go to this fork's own store (`log-server/`, a
  Cloudflare Worker with D1 on the maintainer's account, `LogShare.DefaultStore`), only after the
  player says yes; `[Testing] LogStore=Off` turns sharing off. The update check and the one-press
  update read this fork's releases, signed with this fork's key (src/Mod/Updater.cs, src/Net/UpdateCheck.cs). Neither the
  mod nor `server/relay.py` has a default online room list, so games are found on the LAN unless
  `ListServer=` / `--list-server` names one you run.
- **Name.** "RDR2 Co-op (Erekle fork)" in the README, NOTICE, README-PLAYERS, the log's first
  line and the F10 menu footer. File, folder and zip names are unchanged, because the loader,
  the updater and setup.py depend on them. Upstream's ko-fi row and Discord pointers are gone,
  and help goes to this repository's issues.
- **Features merged here.** These were sent upstream as PRs #27–#41 and are closed there with
  integration notes: saddle look, AppearAs docs, explosion ragdolls, fire bottles, mission
  waypoint note, F10 hardening, horseback aiming, NPC hit stagger, corpse carrying, wagon
  explosions, fishing, cutscene sync, campfires, horse stowing and tackling. Friendly fire is
  here too, and it's still offered upstream as PR #42.

## Decisions to keep

- `NoticeKind.Campfire = 27`, `NoticeKind.HorseStow = 28`. Upstream's PRs both used 27. If upstream
  ever ships them with other numbers, players mixing the two builds won't see each other's
  campfires or stowed items.
- A hit on a player (`Hit.EntityId == 0`) is a partner's friendly-fire shot only when `Hit.Weapon`
  is above 1, which means a weapon hash, or `weapon_unarmed` for fists. 0 and `Hit.RagdollFlag`
  (1) are NPC hits. `FriendlyFireRules.IsPartnerHit` is the one place that decides this.
- `NoticeKind.Pause = 32` and `NoticeKind.SlowMo = 33` (a pause pauses everyone, shared slow motion, ported
  from upstream 0.9.1-beta.1). Upstream sends them as 28 and 27, which are HorseStow and Campfire here, so an
  upstream player's pause or slow motion doesn't reach this fork's players and the other way round.
- `NoticeKind.Leash = 201`, `Ready = 202`, `MissionCard = 203`, `Drunk = 204` and `PoseFlags.Reloading = 32768`
  come from enzoCayetano's fork, which numbers its own notices from 200 up (200 was its old slow motion and is
  never reused) and its pose flags from the top bit down, so neither fork collides with the other or upstream.
- `PoseFlags.FriendlyFire = 512` advertises the setting. Friendly fire applies only when both
  players have it on.
- The protocol is still 14. Upstream 0.9.0-beta.8.7 players can join, and the newer features
  simply don't show for them.

## Upstream code that isn't used here

`bug-sync/`, `rooms-server/` and `list-server/` are upstream's Cloudflare workers and Discord
tooling, deployed under upstream's accounts. They're kept for reference and so a future
maintainer could deploy their own. Nothing in the mod or the server points at upstream's
deployments. `tools/publish-nexus.py` is upstream's tool for its Nexus page, unused here too.

## The log store

`log-server/` runs as the Worker `rdr2coop-logs` on the maintainer's Cloudflare account
(`https://rdr2coop-logs.erekle-rdr2coop.workers.dev`), keeping logs in the D1 database
`rdr2coop-logs` (upstream used R2, which needs a card on file). Logs older than 30 days are
deleted by a daily cron, and no IP is stored.

- Read: `python tools/fetch-logs.py` lists the last two days, `--days N` more, and
  `python tools/fetch-logs.py <key>` downloads one. It needs the read token in
  `~/.config/rdr2-coop/logs-read-token` (the Worker's `LOG_READ_TOKEN` secret). Back it up with
  the release key; a new one is set with `npx wrangler secret put LOG_READ_TOKEN`.
- Change: edit `log-server/src`, then `npx wrangler deploy` in `log-server/`
  (`npx wrangler login` first on a new machine). The table is in `log-server/schema.sql`.

## Taking fixes from upstream

```
git fetch upstream
git merge upstream/main
```

Upstream publishes one snapshot commit per release, so expect conflicts. In VERSION,
CHANGELOG.md, Updater.cs, UpdateCheck.cs (`ReleaseKey`), LogSender.cs, RoomList.cs /
`DefaultListServer`, relay.py's `DEFAULT_LIST_SERVER`, README*, NOTICE and the F10 footer, keep
this fork's side. Then run all the tests and `python tools/ingame.py ff`.

If `api/` or `host/` changed, the installed loader no longer matches the source, and
`tools/pack-release.py` will refuse to pack it. Build them with `build.sh` (Linux: zig, mono)
before releasing.

## Releasing

1. Bump `VERSION`, then turn `## Unreleased` in CHANGELOG.md into `## <version> (beta, <date>) -
   protocol <n>`. Its first entry becomes the line players see in the update note.
2. Run the tests: `dotnet run --project tests/NetTests.csproj -c Release`,
   `dotnet api/CoreTests/bin/Release/net9.0/CoreTests.dll`, and in `server/`,
   `python -m unittest test_relay`.
3. Test in game: `python tools/ingame.py ff` (it builds, deploys, reloads and checks, with no keys
   to press).
4. Commit, then push main and an annotated `v<version>` tag.
5. Run `python tools/pack-release.py --draft`, look over the draft, then publish it as **latest**
   (not a pre-release), because the update check reads `releases/latest`.
6. Scan the new build's own files on VirusTotal (`RDR2CoopSetup.exe`, `RDR2Coop.asi`, and
   `RDR2Coop.dll`, `RDR2Coop.Core.dll`, `RDR2Coop.Api.dll` from the zip's `RDR2Coop` folder),
   then point README's "Is it safe?" links at the new hashes and add the results to the
   release notes. Files that didn't change keep their old scans.

## The release key

The private key is at `~/.config/rdr2-coop/release-signing.pem`. Its public half is
`UpdateCheck.ReleaseKey`. Keep a backup somewhere safe and never commit it. Without it, no update
can be signed, and every player would have to update by hand to a build with a new key.
