# RDR2 Co-op (Enzo's fork)

A fork of [Erekle's fork](https://github.com/Erekle2909/rdr2-coop) at 0.9.0-beta.21, itself a
fork of [BigCheeseThe3st/rdr2-coop](https://github.com/BigCheeseThe3st/rdr2-coop) started from
its 0.9.0-beta.8.7 source. Maintained by enzoCayetano. All credit for the original mod to its
author; this fork isn't made or supported by either upstream.
The licence stays GPL-3.0, and LICENSE, NOTICE and the attribution stay as they are.

The idea is to keep the foundation from upstream and Erekle's fork as it is and build on top of
it, so the parts below are where this fork goes its own way.

## What this fork adds

- **The co-op UI in the game's own look.** Partners' names use the game's overhead markers, and
  co-op notes go out as the game's right-side notifications. The F10 menu and the pick-lists are
  a side panel on the game's ink, header plaque, red selection frame, tick boxes and scroll
  arrows, in its own fonts (`src/Mod/SidePanel.cs`, `src/Mod/Ui.cs`).
- **Settings in the menu.** Everyday ini settings are rows in the F10 Settings tab, saved as they
  change (`src/Mod/SettingsTab.cs`).
- **Partners see me as.** Pick the story character your partners see you as.
- **Shared slow motion.** One player's Dead Eye or weapon wheel slows every game.

## What differs from upstream (inherited from Erekle's fork)

- **No calls to upstream's services.** The mod and `server/relay.py` have no default online room
  list, so games are found on the LAN unless `ListServer=` / `--list-server` names one you run.
  Upstream's ko-fi row and Discord pointers are gone, and help goes to this repository's issues.
- **Name.** "RDR2 Co-op (Enzo's fork)" in the README, README-PLAYERS, INSTALL-GUIDE and
  FORK (NOTICE keeps the lineage). File, folder and zip names are unchanged, because the loader
  and `setup.py` depend on them.
- **Features merged there.** These were sent upstream as PRs #27–#41 and are closed there with
  integration notes: saddle look, AppearAs docs, explosion ragdolls, fire bottles, mission
  waypoint note, F10 hardening, horseback aiming, NPC hit stagger, corpse carrying, wagon
  explosions, fishing, cutscene sync, campfires, horse stowing and tackling. Friendly fire is
  offered upstream as PR #42.
- **Updates and logs are off.** `UpdateCheck=No`, `AutoUpdate=No` and `LogStore=Off` ship in
  `RDR2Coop.ini`: this fork never phones home. Players update by hand, the same way they
  installed it, and keep the group on the same version. The inherited updater and log sender
  stay in the source (`src/Mod/Updater.cs`, `src/Mod/LogSender.cs`) but do nothing while those
  settings are off.

## Decisions to keep

- `NoticeKind.Campfire = 27`, `NoticeKind.HorseStow = 28`. Upstream's PRs both used 27. If upstream
  ever ships them with other numbers, players mixing the two builds won't see each other's
  campfires or stowed items.
- A hit on a player (`Hit.EntityId == 0`) is a partner's friendly-fire shot only when `Hit.Weapon`
  is above 1, which means a weapon hash, or `weapon_unarmed` for fists. 0 and `Hit.RagdollFlag`
  (1) are NPC hits. `FriendlyFireRules.IsPartnerHit` is the one place that decides this.
- `PoseFlags.FriendlyFire = 512` advertises the setting. Friendly fire applies only when both
  players have it on.
- The protocol is still 14. Upstream 0.9.0-beta.8.7 players can join, and the newer features
  simply don't show for them.

## Upstream code that isn't used here

`bug-sync/`, `rooms-server/`, `list-server/` and `log-server/` are upstream's and Erekle's
Cloudflare workers and Discord tooling, deployed under their accounts. They're kept for
reference and so a future maintainer could deploy their own. Nothing in the mod or the server
points at their deployments. `tools/publish-nexus.py` is upstream's tool for its Nexus page,
unused here too.

## Taking fixes from upstream

```text
git fetch erekle
git merge erekle/main
git fetch upstream
git merge upstream/main
```

Both publish one snapshot commit per release, so expect conflicts. In VERSION, CHANGELOG.md,
Updater.cs, UpdateCheck.cs (`ReleaseKey`), LogSender.cs, RoomList.cs / `DefaultListServer`,
relay.py's `DEFAULT_LIST_SERVER`, README*, NOTICE and the F10 footer, keep this fork's side.
Then run all the tests and `python tools/ingame.py ff`.

If `api/` or `host/` changed, the installed loader no longer matches the source, and
`tools/pack-release.py` will refuse to pack it. Build them with `build.sh` (Linux: zig, mono)
before releasing.

## Releasing

No release has been published yet. When you make one:

1. Bump `VERSION`, then turn `## Unreleased` in CHANGELOG.md into `## <version> (beta, <date>) -
   protocol <n>`.
2. Run the tests: `dotnet run --project tests/NetTests.csproj -c Release`,
   `dotnet api/CoreTests/bin/Release/net9.0/CoreTests.dll`, and in `server/`,
   `python -m unittest test_relay`.
3. Test in game: `python tools/ingame.py ff` (it builds, deploys, reloads and checks, with no keys
   to press).
4. Commit, then push main and an annotated `v<version>` tag.
5. Run `python tools/pack-release.py --draft`, look over the draft, then publish it.
6. Put the download on the repository's Releases page and keep the release notes honest: the
   fork does not update itself, so players must install the new build by hand.

## The release key

Erekle's updater reads `UpdateCheck.ReleaseKey` and only installs builds signed with the matching
private key. With `UpdateCheck=No` and `AutoUpdate=No` this fork never runs that path, so the key
is only needed if you turn the inherited updater back on. If you do, keep the private key out of
the repository, back it up, and remember that a lost key means every player has to update by hand
to a build with a new one.
