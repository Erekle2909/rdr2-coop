# True co-op progress

Work takes place on `feat/true-coop-experience`. The branch starts at `f8eb7ab`, the published cutscene feature tip, which includes the current fork main `a16d101`. The shared Windows checkout and its unpublished commits are separate.

| Phase | Verification status | Commit |
| --- | --- | --- |
| 0 · Developer bridge, watchdog and live bots | Passed | `93db072` |
| 1 · Posse HUD and objective text | Passed | `b9655f2` |
| 2 · Combat, aggro, lasso and difficulty | Passed | `bb01aab` |
| 3 · Loot and shared law | Passed | `5169105` |
| 4 · Companion identity, revive and team interactions | Offline gate passed | `692a24c` |
| 5 · Posse jobs | Offline gate passed | `60e963b` |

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

## Phase 2 verification

- The offline harness reported `SCORECARD (offline): 10/10 PASSED`, `209 passed, 0 failed` network tests and `15 passed, 0 failed` core tests. Both four-player simulations reached four peers. The lossy relay dropped 226 of 4,940 packets. Both Release targets built with zero warnings and errors.
- One Phase 1 executable (`1cb6cf3`) and three current executables continued exchanging movement, downed state and NPC death after the older peer received the optional cut-free action and duplicate kill notices.
- In a running RDR2 host with two controllable guests, Balanced difficulty raised a spawned gunman's maximum health from 75 to 105 and accuracy from 60 to 68. It targeted both the host and a guest. A guest shot reduced its health to 85. The observer saw the live hogtie, the host released the captive at 75 HP, and the guest who finished it received exactly one kill confirmation.
- The stand-in's native lasso throw missed. At 5.05 seconds the game confirmed a physical rope attached to both the guest's stand-in and the NPC, and the observer received the correct holder ID. Releasing it removed the rope at both ends and cleared the observer's holder. The combined run recorded 0 alerts across 42 watchdog samples and restored the installed DLL and INI. Local evidence is in `combat-20261204-051121/result.json`.

## Phase 3 verification

- The offline harness reported `SCORECARD (offline): 10/10 PASSED`, `213 passed, 0 failed` network tests and `15 passed, 0 failed` core tests. The four-player lossy simulation dropped 226 of 4,944 packets. Both Release builds passed with zero warnings and errors.
- On the Python and built-in relays, two simultaneous earners paid 750 and 325 cents to the same recipient. Retries after a lost acknowledgement paid zero extra. Range, opt-out, stale offers, witness provenance, reconnects and repeated crime reports passed. Both relays also passed with an actual Phase 2 executable in the fourth seat.
- In the running game, a nearby test partner sent a 25-cent share that credited the native wallet exactly once. The distant partner and sender received zero. The live run restored the installed files and released the port. Local evidence is in `loot-20261204-053045/result.json`.
- The native corpse and pickup fixtures did not yield a positive wallet change. Natural loot collection, register and safe interactions, and the visible law response to a witnessed crime remain for a gameplay check.

## Phase 4 verification

- The offline harness reported `SCORECARD (offline): 10/10 PASSED`, `216 passed, 0 failed` network tests and `15 passed, 0 failed` core tests. The lossy four-player simulation dropped 226 of 4,961 packets. Both Release builds passed.
- Four real relay clients received the rest question. One guest declined and all four stayed put. When all three guests agreed on fast travel, each of the four clients applied the destination once. Additional regressions cover a missing vote, stale rounds, arrivals, departures and waypoint-follow toggling.
- In a two-client relay session, walking out of reach cancelled a revive. The patient stayed down, then recovered 3,032 ms into a second attempt. A tonic transfer moved each inventory by exactly one. The offline bot harness also checks interrupted revives, timing and supplies.
- The first appearance trial exited RDR2 on a native call before the guest received a role. The corrected build removes the undocumented native from the inspection path. Fourteen focused appearance assertions passed, including the rejection of ambiguous head changes. In-game appearance, exact restoration, kneeling and inventory measurements are pending.

## Phase 5 verification

- The standalone network suite reported `218 passed, 0 failed`. The Python relay suite reported `Ran 24 tests` and `OK`. The full offline scorecard passed `10/10`, including both Release targets and all 15 core tests.
- Both four-player relay simulations ran for 17 seconds and reached four seats. The clean run received 159, 159, 52 and 62 snapshots. The lossy run received 136, 136, 40 and 53 snapshots with 226 of 4,952 packets dropped. Both invited participants received their invitation in each run.
- The 113 focused job and custody assertions cover six camp-to-sheriff routes, scaled groups, guest requests, delivery of live and dead targets, courier movement and session identity, unilateral disconnects, host changes, story aborts and duplicate payouts. The controlled UDP guest also requested a hideout through the host's normal job receiver.

Next verification is the running game. Exercise companion casting and restoration, a timed assist and supply exchange, `autotest.py --tier live`, then a guest-requested job, revive and reconnect on one relay.
