# True co-op progress

Work takes place on `feat/true-coop-experience`. The branch starts at `f8eb7ab`, the published cutscene feature tip, which includes the current fork main `a16d101`. The shared Windows checkout and its unpublished commits are separate.

| Phase | Verification status | Commit |
| --- | --- | --- |
| 0 · Developer bridge, watchdog and live bots | Passed | `93db072` |
| 1 · Posse HUD and objective text | Passed | `b9655f2` |
| 2 · Combat, aggro, lasso and difficulty | Pending | Pending |
| 3 · Loot and shared law | Pending | Pending |
| 4 · Companion identity, revive and team interactions | Pending | Pending |
| 5 · Posse jobs | Pending | Pending |

## Phase 0 verification

- The .NET 9 and .NET Framework 4.8 Release builds succeeded with 0 warnings and 0 errors.
- The offline harness reported `SCORECARD (offline): 10/10 PASSED`. Its network suite reported `202 passed, 0 failed` and its core suite reported `15 passed, 0 failed`. Both four-player simulations reached four peers. The lossy run dropped 214 of 4,632 packets.
- `python -m unittest test_relay` reported `Ran 24 tests` and `OK`. The controllable-bot regression passed movement, down/revive, scoped hits, crime and reconnect over UDP.
- A running Windows RDR2 host accepted two consecutive DLL reloads. On each reload, `/state` and the file bridge both returned host, `/nearby` returned 17 entities, `/net` reported protocol 14 and `/watchdog` reported 0 alerts. `tools/winshot.py` captured the game. Restoring the original DLL and INI was verified byte-for-byte, and the listener released port 27469.

## Phase 1 verification

- Both Release targets built with 0 warnings and 0 errors. The network suite reported `206 passed, 0 failed`. HUD tests also passed 13 assertions including the final name-tag exclusion at 16:9 and 21:9.
- On the live three-player host, Pine showed partial health at 6 m while River showed a downed alert at 8 m and an off-screen bearing. The visible health, alert, routine feed and game prompts occupied separate areas after fixing the two overlapping long notices found during the first run.
- A live guest received “Meet Uncle at camp”, changed to “Reach the wagon” and cleared the prompt. A second capture verified that a world-space name tag no longer draws across the objective. The prompt source in this test was the noncombat bot fixture. A real story mission's wording depends on the cached objective exposed by the game.
- The live runs restored both installed files and released the developer port. Visual evidence was retained locally under `hud-20261204-043348` and `objective-20261204-043726`. Phase 0's legacy four-peer bot regression addendum is `e7ba3dd`.

Next work is Phase 2 in `src/Mod/MirrorWorld.cs` and `src/Mod/OwnedWorld.cs`: guest hit feedback, fair hostile targets, NPC lasso/hogtie replication, and guarded difficulty scaling. Verify protocol compatibility, a four-player simulation and a live hostile encounter.
