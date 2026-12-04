# True co-op progress

Work takes place on `feat/true-coop-experience`. The branch starts at `f8eb7ab`, the published cutscene feature tip, which includes the current fork main `a16d101`. The shared Windows checkout and its unpublished commits are separate.

| Phase | Verification status | Commit |
| --- | --- | --- |
| 0 · Developer bridge, watchdog and live bots | Passed | `93db072` |
| 1 · Posse HUD and objective text | Pending | Pending |
| 2 · Combat, aggro, lasso and difficulty | Pending | Pending |
| 3 · Loot and shared law | Pending | Pending |
| 4 · Companion identity, revive and team interactions | Pending | Pending |
| 5 · Posse jobs | Pending | Pending |

## Phase 0 verification

- The .NET 9 and .NET Framework 4.8 Release builds succeeded with 0 warnings and 0 errors.
- The offline harness reported `SCORECARD (offline): 10/10 PASSED`. Its network suite reported `202 passed, 0 failed` and its core suite reported `15 passed, 0 failed`. Both four-player simulations reached four peers. The lossy run dropped 214 of 4,632 packets.
- `python -m unittest test_relay` reported `Ran 24 tests` and `OK`. The controllable-bot regression passed movement, down/revive, scoped hits, crime and reconnect over UDP.
- A running Windows RDR2 host accepted two consecutive DLL reloads. On each reload, `/state` and the file bridge both returned host, `/nearby` returned 17 entities, `/net` reported protocol 14 and `/watchdog` reported 0 alerts. `tools/winshot.py` captured the game. Restoring the original DLL and INI was verified byte-for-byte, and the listener released port 27469.

Next work is Phase 1 in `src/Mod/PosseHud.cs` and `src/Mod/MissionObjectives.cs`. Verify a normal and a downed teammate in the same game capture and exercise the objective-text wire format.
