# Story co-op for two to four players

In free roam, either the host or a guest can choose **Gang hideout clear** or **Posse bounty hunt** from the co-op menu. Press F10 twice with the default key bindings. Every participant gets the camp marker and the same objective. The person who requested the job determines which nearby camp is selected.

| Job | Duo / trio / quad | Finish | Each eligible player receives |
| --- | --- | --- | --- |
| Gang hideout clear | 6 / 8 / 10 outlaws | Defeat the camp's tracked outlaws | $35 |
| Posse bounty hunt | 1 target plus 2 / 3 / 4 guards | Deliver the actual target at the marked sheriff | $60 alive and hogtied, $45 dead |

The host creates the encounter when the camp enters streaming range. Any participant can fight or carry the bounty. Job progress survives a guest leaving. An arriving player can join an active job. A story mission or change of host ends the encounter and removes its actors. Job payments require a client that supports the optional job messages.

## Story missions and team play

- Guests prepare the host's cutscene and cast, follow host pause or skip, and return to play on release. A mission companion can keep their assigned role through the scene. A guest with companion appearance enabled can wear the assigned companion's face and outfit during gameplay.
- The posse HUD shows teammate health, distance, off-screen direction, downed alerts and roles. The host shares its short objective text when available. Original mission scripts still determine which story prompts need the host.
- Armed encounters can split enemy attention. Guests receive hit feedback and confirmation when the owner verifies a kill. Lasso, hogtie and cut-free actions update the owner's NPC and the other guests' copies.
- A nearby partner can start a timed revive with F7. The helper kneels and sees progress. F7 again, movement, injury or losing contact can interrupt it. Beside a healthy partner, F7 offers one tonic or six revolver rounds from the giver's inventory.
- The host can ask everyone to rest until 06:00 or travel to a fixed waypoint. Each guest answers Y or N. A missing answer, refusal, roster change or conflicting activity cancels the trip. Guests can toggle the host's GPS route separately.
- Free-roam loot can credit a matching share to nearby partners. The finder keeps their cash. Internal grants and duplicate messages are excluded. Shared law also requires a witness and a nearby eligible partner.

## Settings and controls

| INI section | Key and default | In-game control |
| --- | --- | --- |
| HUD | `PosseHud=Yes` | F10 menu → More → Posse HUD |
| Gameplay | `CompanionAppearance=Yes` | Use the INI to turn off the local companion look |
| Gameplay | `DifficultyScale=Balanced` | INI options are Off, Balanced and Hard |
| Gameplay | `SplitAggro=Yes` | Controls shared targeting of eligible armed enemies |
| Gameplay | `SharedLoot=Yes`, `PosseLootPercent=100` | Matching share per eligible partner within 75 m |
| Gameplay | `SharedLaw=No` | F10 menu → More → Shared law |
| Keys | `Revive=F7` | Timed assist, cancel or supplies |
| Keys | `FollowHostWaypoint=OemCloseBrackets` | `]` on a US keyboard, or F10 menu → More → Follow host waypoint |
| Gameplay / Convenience | `Cutscenes=Yes`, `MissionObjectives=Yes`, `Waypoint=Yes` | Existing mission and route controls |
| Testing | `DevBridge=No`, `Watchdog=No` | Opt-in local HTTP on 127.0.0.1:27469 and runtime diagnostics |

**Rest with the posse**, **Fast travel with the posse**, **Gang hideout clear** and **Posse bounty hunt** appear in the F10 co-op menu when available. The jobs use the existing Protocol 14 relay. The file command bridge remains available.

## Verification

The final offline scorecard passed 10/10 in 107.2 seconds. Both game targets built, 218 network tests and 15 core tests passed, and the Python relay passed all 24 tests. Both simulations reached four clients. The lossy simulation dropped 226 of 4,944 packets.

A live four-seat cutscene test used one running copy of RDR2 with three simulated peers. With advance preparation, 33 fresh samples of the guest's native MUD3_INT timeline had a median offset of 18 ms ahead of the estimated host time. Without preparation, the corresponding run was 482 ms behind. The native timeline stayed still in all eight paused samples of each run and resumed on release. This measures one scene on loopback.

The running game showed the posse HUD, changed and cleared the shared objective, split a gunman's attention between the host and guest, and confirmed a guest kill exactly once. A nearby partner's 25-cent share credited the real wallet once. In a subsequent guest session, the player took on Charles's head drawable and returned to the exact original head and outfit on the same player handle. The appearance run recorded 60 watchdog samples and zero alerts. Its screen capture showed only the cursor, so the face check used native rendered-component measurements.

The final live scorecard passed 6/6. The relay recorded RDR2 as host, three guests joining, and a guest leaving and reclaiming its seat. Two separate soaks cleared Six Point Cabin. In the final 90.42-second run, a guest requested the job, another reconnected, and both guests defeated the eight outlaws. The host's wallet increased by $35 and each guest recorded exactly one $35 credit. The downed guest recovered after 2.949 seconds. All 178 watchdog samples in the soak interval passed and the mod log recorded zero exceptions. The original plugin and settings were restored byte-for-byte and reloaded after the test.

The separate support check confirmed the helper's native kneeling animation, cancellation when the patient moved away, and completion after 2.940 seconds on the patient's clock. Six rounds went from the real host's inventory to the partner and back (197 → 191 → 197), followed by a tonic (3 → 2 → 3). The run recorded zero alerts across 27 watchdog samples.

A guest also requested a bounty, hogtied the living target, and switched the posse objective to the Valentine sheriff. Simulating a story start removed all four job actors and paid nobody. The lasso-first run recorded zero alerts across 40 watchdog samples. An earlier attempt that repeatedly jumped the guest to a fleeing target triggered one stand-in drift alert before the hogtie succeeded. A full horseback delivery on two game installations remains a playtest item.

## A 15-minute human playtest

| Time | In-game check |
| --- | --- |
| 0–5 min | Put two rendered clients in the same story scene. Observe lip sync and framing, pause and skip once, then check both players regain control and the guest's original face returns. Repeat a different scene or chapter when testing a release. |
| 5–10 min | Loot a corpse or register and note each wallet before and after. Trigger a witnessed crime with shared law on for one partner and off for another. Check the native wanted response. |
| 10–15 min | Have a guest carry a live bounty on horseback beyond the host's streaming range and deliver it. Check the rider, mount, captive and payout on both screens. If testing supplies, share a tonic and check both satchels. |

Bespoke single-player activities such as herding, fishing and house-building retain their mission-specific behavior. The automated coverage measures shared state, the relay and selected native game scenarios. Full multi-PC audiovisual alignment across the entire story remains unmeasured.
