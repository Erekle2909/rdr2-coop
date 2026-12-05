# Story mission co-op verification

The fork detects **119 script IDs** across its 79 main records and 40 additional story or honor scripts. Sixteen script IDs have mission-specific runtime captures. Fourteen produced named scenes and guest notices. Two replays reached a recorded mission end with a native host and a bot guest. The reviewed evidence establishes **zero full four-pillar passes**. The definition calls for a release test and a real two-player session. No paired game-client capture in this set meets that standard. A script ID identifies a runtime unit. A journal mission can span several scripts. [Fork mission inventory](https://github.com/Erekle2909/rdr2-coop/blob/294c1a9b7e19ff0c6bff3f53484e46dcae8c2f45/src/Mod/MissionProbe.cs#L15-L52) · [Four-pillar acceptance criteria](https://github.com/Erekle2909/rdr2-coop/blob/f9218f646e698c17b22234d535f5e7413fa57bc6/docs/COOP-DEFINITION.md)

The baseline is fork main `294c1a9` (beta.26). PR #25 at `f9218f6` supplies the criteria and project-wide estimates. Upstream main `dbb876b` documents one host's story with up to three guests. Each result below retains its tested build or fixture type. [Fork baseline](https://github.com/Erekle2909/rdr2-coop/tree/294c1a9b7e19ff0c6bff3f53484e46dcae8c2f45) · [PR #25](https://github.com/Erekle2909/rdr2-coop/pull/25) · [Upstream game model](https://github.com/BigCheeseThe3st/rdr2-coop/blob/dbb876b5572fcad1c3956d7a5cab0b0f20f0154a/README.md#L45-L54)

## What was observed

One continuous duo playthrough can supply evidence for many rows. At each objective, record the guest action, the host's native objective change, and the result on both screens. Run automated regressions for shared behaviors such as guest damage, carrying, cutscene exit and checkpoint restoration. Use a separate replay when a mission introduces a new objective rule, a party-size issue appears, or an existing check fails. A deliberate party wipe belongs in a checkpoint or failure test. Mission completion and cutscene visibility can be observed during ordinary play.

| ID | Environment and outcome | Limits of the observation |
|---|---|---|
| A | Beta.25, native host and one bot. `mudtown2` ended after 358 s with 3 scene transitions, 900 guest cutscene notices and 0 watchdog alerts. The host's first sample after each scene showed the partner visible at alpha 255, 1.0–1.1 s after the preceding sample. The first `hunting1` run lost the bridge at 391 s with the game still running. | Failure to maintain telemetry interrupted the first hunting run. The successful brawl replay establishes host progression. Guest hit attribution, guest visuals and who advanced each objective remain open. |
| B | Beta.25, native host and one bot. A `hunting1` replay ended after 1,469 s with 6 named scenes, 12 checkpoint changes, 10 guest objective notices and 0 watchdog alerts. The partner was visible after all six scenes. Arthur fired the bow and carried the dead rabbit back to camp. The guest followed unarmed and received “Pick up the rabbit,” “Go to Hosea” and “Set up the camp.” | Checkpoint changes include resets. The script accepts Arthur carrying the rabbit back. This run contains no guest kill, native horse-cargo receipt or guest-rendered scene. |
| C | Three isolated stow checks. The first recorded a guest shot killing a rabbit and a rejected stow because the host horse was too far away. Two free-roam checks failed at guest kill confirmation. | The first check reported no running story mission. None establishes a guest stow advancing the `hunting1` objective. The in-mission assertion is pending. |
| D | Native host with one, two and three controlled guests, `installed-20261204-210204/{2,3,4}.jsonl`. The first guest sent arrival from 1,322 m, 1,005 m and 1,125 m from the host, respectively. The host launched each replay. Its screen reported `MUD3_INT`. All six guest observations across the three runs received a matching start and end, with final sequences 376, 378 and 371. | The host published no active start markers in these captures. The requests did not establish a natural story start. Guest render, placement and restored input require another game client. |
| E | The private UDP fixture passed at 2, 3 and 4 seats. The scripted host observed the guest at a marker first. Each intended seat received the named scene, end, fresh run, objective updates and new checkpoint serial. | The host supplied the marker, scene and retry states. This verifies message delivery and ordering. It cannot establish a native trigger, checkpoint restore or guest screen result. |
| F | The December 3 sweep captured 13 named replays. Eleven reached a named scene with at least one guest scene notice. None of these replays reported a successful mission finish. Four missions triggered the stand-in drift condition in PR #25’s automated combat gate. | A timed-out pilot sometimes had no suitable objective to act on. A stalled run alone does not establish a guest-action bug. Historical drift fails the named watchdog condition and leaves hit and kill attribution open. |
| G | A native Story host and one, two or three relay guests completed `MUD3_INT`, went down as a party and retried checkpoint 0. Each guest received one intro start and end. Arthur resumed with control and visibility at the same wagon objective in all three runs. All six guest observations received the new retry serial. | Guests sent movement inputs for the post-scene proximity check. Guest camera, input restoration and automatic placement need an independent game client. Entry used the completed mission's replay. |
| H | On a Chapter 2 save offering Uncle's mission, the guest arrived 32.1 m ahead of Arthur. One host confirmation used Uncle's native Wake prompt. `MUD3_INT` started 6.2 seconds after the request. Of 486 host observations, 50 showed the same grounded guest at the edge of the shot. The other 436 recorded deliberate hiding. The same stand-in was visible and unfrozen 0.156 seconds after the scene. | The connected party timed out at 200 seconds. The wagon was tipped and no Valentine objective reached the guest. The host reported the main mission later, after the guest disconnected and the original build was restored. The capture cannot distinguish what delayed the handoff or tipped the wagon. |
| I | Natural Chapter 2 start, native host and two guest bots. Both guests arrived with Arthur 32.1 m away and received one intro start and end. At the 200-second deadline Arthur had no control or wagon objective. At 240.8 seconds a normal 0.85-second forward input cleared the active spawn sequence. By 241.9 seconds the main mission was running with both guests still connected. | The original wagon had rolled 140 degrees. Its driver seat was empty and the five required cast entries were unassigned. No Valentine objective or playable retry followed. One frozen guest's ankle rose from 9.4 cm to 28.7 cm in 0.47 seconds. The visual check failed. |
| J | A hunting duo completed the saddle transfer and reached checkpoint 1. Two native retries returned there. After the third failure the game offered to skip to checkpoint 2. The mission thread exited while that offer remained open. | The checker stopped before choosing Skip. It returned to free roam. No rabbit was reached. |
| K | Revised natural Chapter 2 starts at 2, 3 and 4 seats. A guest reached Uncle's offered marker with Arthur 32.6 m away. After host consent and Wake, the intro wagon passed into the main mission. Every guest received one scene start and end. After a party failure the host chose Retry Checkpoint. Arthur returned visible and controllable at checkpoint 0 with the original Valentine waypoint. Each guest reported that waypoint and the changed host checkpoint serial. | One game rendered each scene. In the trio, both host-side stand-ins automatically reappeared beside Arthur. The duo and quad used guest movement commands for the later proximity check. Guest-side rendering, local player placement, independent checkpoint restoration and guest control remain unverified. The mission checks ended at the restored checkpoint. |
| L | In a hunting duo, the host selected the game's offered skip at checkpoint 1, completed the native stable tutorial at checkpoint 2, then retried checkpoint 3 twice with the guest connected. The game offered checkpoint 4. | RDR2 displayed `FFFFFFFF` before the checker selected the skip to checkpoint 4. The crash site matched an earlier failure on the ride to Valentine. Its cause remains unknown. Neither run reached a guest rabbit pickup. |
| M | A duo saddled the Shire and rode with Hosea toward Valentine for about eight minutes, without a checkpoint skip. The game reported `FFFFFFFF` on the approach to the stable. | A third Windows crash report recorded the same breakpoint in the game executable. This signature also appeared before these changes. The available reports contain no call stack. The run ended before any guest rabbit action. |
| N | In a `mudtown2` duo replay, the host selected the offered skips from checkpoints 0 to 1 and 1 to 2. Arthur stayed idle during the first outdoor exchange with Tommy. Three guest punches reduced Tommy from 100 to 50 health. The host recorded the guest's third hit taking him from 60 to 50. The same living Tommy advanced from native fight stage 1 to 2. The replay returned to Story. | The guest used relay punches. A guest game must still verify the input, animation and impact on its own screen. The second health threshold and the remainder of the fight were outside this run. |
| O | A hunting duo took the offered skip to Valentine, completed the stable tutorial and rode out with Hosea at checkpoint 3. Hosea waited at the uphill turn. Arthur's mounted path took the east road and separated from him. The native mission failed and the replay returned to Story. | The guest remained connected through the stable. This route did not reach the rabbit objective. |
| P | On build `5099cd0`, two-, three- and four-seat replays reached the Valentine wagon and recovered its waypoint, host retry serial and “Ride to Valentine” on the host and every guest. The new fixed duo mark appeared in two shots, at approximately 3.0–7.5 s and 28.4–31.6 s. The host saw the same grounded stand-in in 52 of 488 samples and restored it in 0.156 s. In the quad, each guest passed the framing and footing check (51, 83 and 66 of 483 samples), with all three restored in 0.157 s. | One game rendered each scene. The duo's longest hidden interval was about 45 s. The trio failed the framing check when a visible guest's upper body reached normalized screen height 0.069, above the permitted 0.08 top edge. The trio's checkpoint and shared text still passed. |
| Q | After the camera-framing fix in `725a216`, a three-seat replay reached the wagon in 90.47 s and passed the same independent host visual check. The two original stand-ins were visible, grounded and clear of the rig in 53 and 63 of 486 samples. Both were visible and unfrozen within 0.156 s of the scene ending. The host and both guests again received “Ride to Valentine” on checkpoint retry. | The longest hidden intervals for the two stand-ins were 45.3 s and 34.6 s. The two guest screens were not rendered. |
| R | Replays on `16ec2ee` reached the wagon in 89.86 s for two seats and 82.56 s for four. The duo's stand-in passed the framing check in 47 of 478 samples. Both parties recovered “Ride to Valentine” on every seat after retry. The original stand-ins were visible and unfrozen within 0.156 s in both runs. | In the quad, two partners appeared in 65 and 54 of 481 samples. The third appeared in only two samples, below the three-sample minimum. The four-seat visual check failed. |
| S | In three- and four-seat loopback tests, two or three guest bots picked up replicas of the same rabbit just before the host fixture enabled the pickup objective. The normal host rules awarded one guest that exact body. The other guests saw the winner, and a second rabbit of the same model could be carried independently. A delayed stow from the losing guest was refused. After the winner disconnected, a new pickup could claim the first rabbit. | The host used the production pickup rules with fixture bodies. These runs establish which guest can deliver a carcass. The native pickup animation, horse cargo and Story objective require game observations. [Relay test](../tools/test_carry_relay.py) |
| T | A native guest joined a local host fixture. The guest tracked the same rabbit from life to a grounded carcass, approached to one metre and reported it within pickup range. The fixture refused the input because the Python relay omitted the authenticated host build from its player list. The relay fix preserves that field through a seat change and supports clients that omit it. | The game displayed campfire actions. The fixture never sent pickup input. This observation establishes guest-side replication and leaves pickup, horse delivery and `hunting1` progression open. [Relay regression](../server/test_relay.py) |
| V | A native `hunting1` Story host and one relay guest took the ordinary ride. The guest joined the party, received the `RCHNT1_INT` start and end, objective text and a waypoint. Arthur transferred the saddle and advanced to checkpoint 1. The final native sample was at 606 s. | The game displayed `ERROR:FFFFFFFF` about 133 m from the Valentine stable. The run ended before the guest had a rabbit to shoot, carry or stow. The host started the replay. |
| W | In the completed hunting replay (B), the rabbit search marker cleared while “Hunt a rabbit” was still active. The rocks marker after planting bait also disappeared as Arthur approached, then returned at the same coordinates. Replaying 13 recorded positions while the rocks marker existed kept it visible at all 13 with the fix, up from 7. Processing 708 archived guest objective messages from 11 sessions also corrected 48 malformed saddle instructions. | These results cover the shared map and objective text. The older replay still attributes the rabbit kill and carry to Arthur. |
| X | A guest reached Javier's saloon first. Arthur's player accepted the invitation. The main mission started 163 s after consent, in the same second as a separate walk command toward the doorway. The host broadcast `MUD2_INT` one second later. In the subsequent brawl the host logged a mission failure. A connected guest received an empty objective and its next instruction arrived 76 s later. | The corrected sender uses the game's localized failure reason or title while the host's menu is open, with a generic fallback, then restores the objective on retry. The revised guest-first handoff and guest display still require a game observation. |

The revised natural starts in K had the following results. Opening time runs from host consent to the playable wagon objective. Visibility counts are host samples for each individual stand-in. Restoration time runs from the last scene sample to the first observation of all original stand-ins visible and unfrozen.

| Seats | Opening time | Visible edge samples per guest | Stand-ins restored | Native checkpoint retry |
|---|---:|---|---:|---|
| 2 | 83.12 s | 19 of 487 | 0.171 s | The guest reported the Valentine waypoint and host retry serial 2. The host's objective text field was empty in the restore sample. |
| 3 | 83.19 s | 19 and 30 of 486 | 0.156 s | Both guests reported the Valentine waypoint and host retry serial 2. The host's restored objective read “Ride to Valentine.” Before any guest movement command, the original stand-ins were visible and unfrozen 4.5 m and 3.6 m from Arthur after the opening. |
| 4 | 84.12 s | 20, 45 and 44 of 487 | 0.157 s | All three guests reported the Valentine waypoint and host retry serial 2. The host's restored objective read “Ride to Valentine.” |

Run the scene and checkpoint test with `--seats 2 3 4` for the replay or add `--entry marker` on a save offering Uncle's mission. [MUD3 scene and checkpoint test](../tools/mud3_scene_check.py)

On a host, the stand-in observer checks that each guest gets a stable, grounded spot at the edge of the shot and becomes visible and mobile again within two seconds. The two-client observer samples both running games. It records native guest playback with the host in the cast and time spent on the waiting screen separately. After retry it checks guest control, proximity to Arthur and the wagon waypoint. Both clients must also recover the localized objective text they displayed at that waypoint before the retry. [Host stand-in observer](../tools/observe_mud3_standins.py) · [Two-client observer](../tools/observe_mud3_guest.py)

The original stand-in anchor in H was 0.78 m from the wagon's authored spawn. The host now reserves the wagon footprint before it streams, checks the vehicle and its horses during the scene and verifies a clear landing before restoring the guest's collision. A regression rejects the recorded anchor. [Wagon clearance](../src/Mod/Mud3WagonClearance.cs) · [Regression](../tests/CutsceneEdgeTests.cs)

Red Dead Online's cutscene script selects a cast for the particular scene. Some scenes have four numbered player roles, while others supply only one. The script also collects skip votes from the participating players. In Story, `MUD3_INT` assigns Arthur an authored role. The retry test checks that a party returns to the wagon checkpoint without reopening that scene. Guest framing needs separate visual evidence. [Online cast selection](https://github.com/JayKoZa/RDR2-Decompiled-Scripts/blob/a111493215b9db0b11c8f477816280f412c8b2de/script_mp_rel/net_cutscene.c#L3228-L3316) · [Online skip votes](https://github.com/JayKoZa/RDR2-Decompiled-Scripts/blob/a111493215b9db0b11c8f477816280f412c8b2de/script_mp_rel/net_cutscene.c#L2562-L2665) · [Story intro](https://github.com/pyouneetm/RDR2-Decompiled-Scripts/blob/4838d6db59a28afb38c09542d19dae33f86d7a74/script_rel/mudtown3_intro.c#L1150)

Online's mission controller can offer Retry Checkpoint, Cancel Mission and Replay Mission. It configures a 30-second vote and a 0.51 threshold for retry and replay, then tallies eligible participants' choices. Each eligible participant records the team's checkpoint and team number in their own broadcast state. [Failure choices](https://github.com/JayKoZa/RDR2-Decompiled-Scripts/blob/a111493215b9db0b11c8f477816280f412c8b2de/script_mp_rel/fm_mission_controller.c#L137798-L137822) · [Vote settings](https://github.com/JayKoZa/RDR2-Decompiled-Scripts/blob/a111493215b9db0b11c8f477816280f412c8b2de/script_mp_rel/fm_mission_controller.c#L137771-L137789) · [Vote tally](https://github.com/JayKoZa/RDR2-Decompiled-Scripts/blob/a111493215b9db0b11c8f477816280f412c8b2de/script_mp_rel/fm_mission_controller.c#L73075-L73107) · [Checkpoint recording](https://github.com/JayKoZa/RDR2-Decompiled-Scripts/blob/a111493215b9db0b11c8f477816280f412c8b2de/script_mp_rel/fm_mission_controller.c#L75775-L75800)

In these Story runs a guest requested the start at Uncle's marker and Arthur's player accepted. After a failure Arthur's player separately chose the native checkpoint retry. The guests' changed serial and matching waypoint verify delivery of the host's restored state. Verifying a guest's checkpoint requires observing that guest's game after the retry.

Local report IDs for A and B are `20261204-192219-playtest` and `20261204-194424-playtest`, under the playtest output directory. C uses the `203623`, `203726` and `203842` guest-stow result files from the same date. The F rows use the final December 3 reports ending in `175323`, `175759`, `181353` and `182103`. The original captures stay local. Public readers can run the corresponding test tools on their own installation. [Replay report generator](../tools/playtest.py) · [UDP mission test](../tools/test_mission_relay.py)

## How to read the matrix

**U** means no mission-specific verdict. **Pending** identifies a defined test still missing the required observation. **Partial** identifies an observed subset with a reference to the evidence above. **Fail** applies when an exercised acceptance criterion fails. **Pass** requires the full pillar criteria. A replay-loader failure belongs in the evidence column unless that run also measured a pillar failure.

The entity and goal columns record the presence of script-specific entries on this branch. The main records have 78 entity entries and 73 goal entries, including the `winter2` return marker added since beta.26. The additional scripts have 40 and 21, respectively. All 119 have dialogue entries. A dash means no entry in that table. A goal entry identifies places to display, while accepting a guest action requires the host mission's objective to advance. [Entity mappings](../src/Net/MissionMapData.cs) · [Goal markers](../src/Net/ObjectiveData.cs) · [Dialogue mappings](../src/Net/ConversationData.cs)

### Main mission records

| Script | Entity map | Goal slots | Shoot together | Finish together | Cutscenes | Either starts | Evidence or replay constraint |
|---|---|---|---|---|---|---|---|
| `winter1` | yes | yes | U | U | U | U | Replay stalled before any named scene. 1 black-screen alert. F. |
| `winter2` | yes | yes | Fail F (historical drift) | Pending | Partial F | U | The host broadcast `WNT2_INT` and recorded its end. After checkpoint 1 Javier gave the trail warning five times. The recording ended on that ride. The later catch-up fix, the guest's view of the regroup marker, and the final wolf advancing the return ride still need game evidence. [Pursuit check](../tools/winter2_pursuit_check.py) |
| `winter4` | yes | yes | U | Pending | U | U | The two freight-car guards are mapped as mission enemies. The last-guard test requires a guest kill receipt and the host's guards-cleared flag. Live attribution is pending. [Freight-car check](../tools/winter4_freight_check.py) |
| `mudtown1` | yes | yes | Fail F (drift gate) | U | Partial F | U | Replay reached time limit. 738 scene notices. 1 stand-in drift alert. F. |
| `mudtown2` | yes | — | Partial N | Partial A/N | Partial A/X | Partial X | Three guest punches advanced Tommy's first outdoor exchange on the host with Arthur idle. The guest-first saloon entry still required a separate walk command in X. The second exchange, Charles's rescue and the guest's rendered combat remain open. [Guest brawl check](../tools/mud2_brawl_check.py) |
| `mudtown3` | yes | yes | U | Partial G/K/P/Q/R, earlier failures H/I | Partial D/E/G/H/K/P/Q/R, quad visibility failed in R | Partial K, earlier failures H/I | Natural guest-first parties reached the wagon and restored it on retry. In P all seats also recovered the opening text. The duo appeared in two host camera shots. The revised trio and duo passed their host visual checks. The third partner in the quad appeared too briefly in R. Guest-rendered scenes and mission completion remain open. |
| `mudtown3b` | yes | yes | U | U | U | U | Scheduled in playtest rounds. |
| `mudtown4` | yes | yes | U | U | U | U | Scheduled in playtest rounds. |
| `mudtown5` | yes | yes | U | U | U | U | Scheduled in playtest rounds. |
| `mary1` | yes | yes | U | U | U | U | Scheduled in playtest rounds. |
| `mary3` | yes | yes | U | U | U | U | — |
| `saloon1` | yes | yes | U | U | Partial F | U | Replay reached time limit. 563 scene notices. 1 black-screen alert. F. |
| `utopia1` | yes | yes | U | U | U | U | Scheduled in playtest rounds. |
| `utopia2` | yes | yes | U | U | U | U | Scheduled in playtest rounds. |
| `sean1` | yes | yes | U | U | U | U | Scheduled in playtest rounds. |
| `bounty1` | yes | yes | U | U | U | U | One test save had no replayable record for this script. |
| `reverend1` | yes | yes | U | U | U | U | Scheduled in playtest rounds. |
| `hunting1` | yes | yes | U | Partial B/J/L/S, pending C/M/O | Partial A/B | U | Arthur's bow kill and carry completed the objective in B. W verifies the guest's saddle text and shared waypoints against recorded data. Existing regressions also cover the Stow prompt with another carcass already displayed, tracking with carry visuals disabled, and retrying a stow after picking up the same rabbit. A guest's fatal hit, delivery of that body to the tracked horse and the native stage advancing from 3 to 5 remain open. [Guest stow check](../tools/guest_stow_check.py) · [Cargo regressions](../tests/HuntingHorseStowTests.cs) |
| `feud1` | yes | yes | U | U | U | U | Scheduled in playtest rounds. |
| `grays1` | yes | yes | U | U | U | U | — |
| `grays2` | yes | yes | U | U | U | U | — |
| `grays3` | yes | yes | U | U | U | U | — |
| `braithwaites1` | yes | yes | U | U | Partial F | U | Replay stalled. 137 scene notices. F. |
| `braithwaites2` | yes | yes | U | U | U | U | — |
| `braithwaites3` | yes | yes | U | U | Partial F | U | Replay stalled. 255 scene notices. F. |
| `trelawny1` | yes | yes | U | U | U | U | — |
| `mob1` | yes | yes | U | U | U | U | — |
| `mob2` | yes | yes | U | U | U | U | — |
| `mob3` | yes | yes | U | U | U | U | — |
| `mob4` | yes | yes | U | U | U | U | — |
| `mob5` | yes | yes | U | U | U | U | — |
| `odriscolls1` | yes | yes | U | U | U | U | — |
| `odriscolls3` | yes | yes | U | U | U | U | — |
| `odriscolls4` | yes | yes | U | U | U | U | — |
| `odriscolls5` | yes | yes | U | U | U | U | — |
| `industry1` | yes | yes | U | U | U | U | — |
| `industry3` | yes | yes | U | U | U | U | — |
| `saint_denis1` | yes | yes | U | U | U | U | — |
| `susan1` | yes | yes | U | U | Partial F | U | Replay reached time limit. 499 scene notices. 1 black-screen alert. F. |
| `guama1` | yes | — | U | U | U | U | — |
| `guama2` | yes | yes | U | U | Partial F | U | Replay stalled. 44 scene notices. F. |
| `guama3` | yes | yes | U | U | Partial F | U | Replay stalled. 323 scene notices. F. |
| `fussar1` | yes | yes | U | U | U | U | — |
| `fussar2` | yes | yes | U | U | U | U | — |
| `smuggler2` | yes | yes | U | U | U | U | — |
| `gang1` | yes | yes | U | U | U | U | — |
| `gang2` | yes | yes | U | U | U | U | — |
| `gang3` | yes | yes | U | U | U | U | — |
| `cornwall1` | yes | yes | U | U | U | U | Scheduled in playtest rounds. |
| `train_robbery1` | yes | yes | U | U | U | U | — |
| `train_robbery2` | yes | yes | U | U | U | U | — |
| `train_robbery3` | yes | yes | U | U | U | U | — |
| `train_robbery4` | yes | yes | U | U | U | U | — |
| `native1` | yes | yes | U | U | U | U | — |
| `native2` | yes | yes | U | U | U | U | — |
| `native3` | yes | yes | U | U | U | U | — |
| `native_son1` | yes | yes | U | U | U | U | — |
| `native_son2` | yes | yes | U | U | U | U | — |
| `native_son3` | yes | yes | U | U | Partial F | U | Replay stalled. 519 scene notices. F. |
| `finale1` | yes | yes | U | U | U | U | — |
| `finale2` | yes | yes | U | U | U | U | — |
| `finale3` | yes | — | Fail F (drift gate) | U | Partial F | U | Credits replay stalled. 73 scene notices. 3 black-screen alerts, 1 stand-in drift alert. F. |
| `marston1` | yes | yes | Fail F (drift gate) | U | Partial F | U | Replay reached time limit. 423 scene notices. 1 stand-in drift alert. F. |
| `marston2` | yes | yes | U | U | U | U | — |
| `marston4` | yes | yes | U | U | U | U | — |
| `marston5_1` | yes | yes | U | U | U | U | — |
| `marston5_2` | yes | yes | U | U | U | U | — |
| `marston5_3` | yes | yes | U | U | U | U | — |
| `laramie1` | yes | — | U | U | U | U | — |
| `marston6` | yes | yes | U | U | U | U | — |
| `marston7` | yes | yes | U | U | U | U | — |
| `marston8` | yes | yes | U | U | U | U | — |
| `beechers2_2` | yes | — | U | U | U | U | — |
| `abigail2_1` | yes | yes | U | U | U | U | — |
| `sadie2` | yes | yes | U | U | U | U | Bridge lost during replay loading. F. |
| `sadie3` | yes | yes | U | U | U | U | — |
| `sadie4` | yes | yes | U | U | U | U | — |
| `sadie5` | yes | yes | U | U | U | U | — |
| `dreamanim` | — | — | U | U | U | U | One test save had no replayable record for this script. |

### Additional story and honor scripts

| Script | Entity map | Goal slots | Shoot together | Finish together | Cutscenes | Either starts | Evidence or replay constraint |
|---|---|---|---|---|---|---|---|
| `rcm_abigail11` | yes | yes | U | U | U | U | — |
| `rcm_abigail31` | yes | yes | U | U | U | U | — |
| `rcm_beau_and_penelope10` | yes | — | U | U | U | U | — |
| `rcm_beau_and_penelope11` | yes | yes | U | U | U | U | — |
| `rcm_beau_and_penelope12` | yes | yes | U | U | U | U | — |
| `rcm_beau_and_penelope21` | yes | yes | U | U | U | U | — |
| `rcm_beechers11` | yes | — | U | U | U | U | — |
| `rcm_beechers12` | yes | yes | U | U | U | U | — |
| `rcm_braithwaites01` | yes | — | U | U | U | U | — |
| `rcm_calderon1` | yes | yes | U | U | U | U | — |
| `rcm_calderon2` | yes | yes | U | U | U | U | — |
| `rcm_calderon21` | yes | — | U | U | U | U | — |
| `rcm_calderon22` | yes | — | U | U | U | U | — |
| `rcm_doctors_opinion1` | yes | yes | U | U | U | U | — |
| `rcm_down1` | yes | — | U | U | U | U | — |
| `rcm_down3` | yes | yes | U | U | U | U | — |
| `rcm_dutch11` | yes | yes | U | U | U | U | — |
| `rcm_dutch21` | yes | yes | U | U | U | U | — |
| `rcm_dutch31` | yes | yes | U | U | U | U | — |
| `rcm_edith_down21` | yes | yes | U | U | U | U | — |
| `rcm_edith_down22` | yes | yes | U | U | U | U | — |
| `rcm_gang02` | yes | yes | U | U | U | U | — |
| `rcm_jack2` | yes | yes | U | U | U | U | — |
| `rcm_mary01` | yes | — | U | U | U | U | — |
| `rcm_marybeth1` | yes | — | U | U | U | U | — |
| `rcm_mob01` | yes | — | U | U | U | U | — |
| `rcm_mob02` | yes | — | U | U | U | U | — |
| `rcm_monroe11` | yes | — | U | U | U | U | — |
| `rcm_mudtown3_1` | yes | — | U | U | U | U | — |
| `rcm_mudtown3_2` | yes | yes | U | U | U | U | — |
| `rcm_mudtown3_3` | yes | — | U | U | U | U | — |
| `rcm_native1` | yes | — | U | U | U | U | — |
| `rcm_native2` | yes | yes | U | U | U | U | — |
| `rcm_pearson1` | yes | yes | U | U | U | U | — |
| `rcm_rains_fall1` | yes | — | U | U | U | U | — |
| `rcm_sadie11` | yes | yes | U | U | U | U | — |
| `rcm_strauss11` | yes | — | U | U | U | U | — |
| `rcm_strauss21` | yes | — | U | U | U | U | — |
| `rcm_strauss31` | yes | — | U | U | U | U | — |
| `rcm_strauss33` | yes | — | U | U | U | U | — |

### Early campaign and scheduled replay actions

Each row pairs a concrete test action with a label present in the corresponding mission script. Labels identify where to investigate. For a result, capture the host objective and entity before and after the guest acts while the host remains idle. For the start pillar, also record the actual offered marker, host confirmation, mission thread and both positions. For cutscenes, use independent guest images and control checks after the scene and after retry. [Scheduled rounds](../tools/playtest.py) · [Historical replay exceptions](../tools/story_sweeper.py)

| Script | Guest action to exercise | Script evidence |
|---|---|---|
| `winter1` | Ride to the hitch point, stop and hitch the horse. | `WNT1_HITCH`. [Script](https://github.com/pyouneetm/RDR2-Decompiled-Scripts/blob/4838d6db59a28afb38c09542d19dae33f86d7a74/script_rel/winter1.c) |
| `winter2` | Fall behind Javier until the host gets a return marker. Verify the guest gets the same target and it clears on regroup. On the return ride, protect the riders from wolves. | The script stores the active catch-up blip in mission context field 5303 and clears it after release. [Marker handling](https://github.com/Halen84/RDR3-Decompiled-Scripts/blob/f7cb7ef3fbd30b09da85c12bfe74cf6c64de1ca2/1491.50/winter2.c#L88085-L88192) · [Return condition](https://github.com/Halen84/RDR3-Decompiled-Scripts/blob/f7cb7ef3fbd30b09da85c12bfe74cf6c64de1ca2/1491.50/winter2.c#L72331-L72345) |
| `winter4` | When only one freight-car guard is alive, let the guest kill that guard and verify that the host clears the encounter. Search and loot remain separate steps. | Guard02 and Guard07 occupy slots 19 and 24. When both die, the script sets bit 12 in local 398. [Native completion condition](https://github.com/Halen84/RDR3-Decompiled-Scripts/blob/f7cb7ef3fbd30b09da85c12bfe74cf6c64de1ca2/1491.50/winter4.c#L38028-L38033) · [Guard setup](https://github.com/Halen84/RDR3-Decompiled-Scripts/blob/f7cb7ef3fbd30b09da85c12bfe74cf6c64de1ca2/1491.50/winter4.c#L60850-L60903) |
| `odriscolls1` | Hogtie the target, then carry them. | `DST1_HOGTIE`, `DST1_CARRY`. [Script](https://github.com/pyouneetm/RDR2-Decompiled-Scripts/blob/4838d6db59a28afb38c09542d19dae33f86d7a74/script_rel/odriscolls1.c) |
| `train_robbery1` | Mount and deal with the chase targets. | `TRN1_GET_MOUNT`, `TRN1_KILL_CHASE`. [Script](https://github.com/pyouneetm/RDR2-Decompiled-Scripts/blob/4838d6db59a28afb38c09542d19dae33f86d7a74/script_rel/train_robbery1.c) |
| `mudtown1` | Pick up Javier with the wagon. | `MUD1_PICKUPJAVIER`. [Script](https://github.com/pyouneetm/RDR2-Decompiled-Scripts/blob/4838d6db59a28afb38c09542d19dae33f86d7a74/script_rel/mudtown1.c) |
| `mudtown2` | Punch Tommy from above 50 health to the threshold during stages 1 and 6. Keep Arthur idle and observe the script advance to stage 2 or 7. Later grapples use Arthur's authored animation. | [First threshold](https://github.com/Halen84/RDR3-Decompiled-Scripts/blob/f7cb7ef3fbd30b09da85c12bfe74cf6c64de1ca2/1491.50/mudtown2.c#L53042-L53048) · [Second threshold](https://github.com/Halen84/RDR3-Decompiled-Scripts/blob/f7cb7ef3fbd30b09da85c12bfe74cf6c64de1ca2/1491.50/mudtown2.c#L53150-L53156) |
| `mudtown3` | Park the wagon and start the Jimmy chase. | `MUD3_PARKWAGON`, `MUD3_JIMMYCHASE`. [Script](https://github.com/pyouneetm/RDR2-Decompiled-Scripts/blob/4838d6db59a28afb38c09542d19dae33f86d7a74/script_rel/mudtown3.c) |
| `mudtown3b` | Interact with the wagon and loot the target. | `MUD3B_OBJ_WAGON`, `MUD3B_LOOTC`. [Script](https://github.com/pyouneetm/RDR2-Decompiled-Scripts/blob/4838d6db59a28afb38c09542d19dae33f86d7a74/script_rel/mudtown3b.c) |
| `mudtown4` | Stow the target and hitch the horse. | `MUD4_OBJ_STOW`, `MUD4_OBJ_HITCH`. [Script](https://github.com/pyouneetm/RDR2-Decompiled-Scripts/blob/4838d6db59a28afb38c09542d19dae33f86d7a74/script_rel/mudtown4.c) |
| `mudtown5` | Interact with the safe and loot its contents. | `MUD5_LOOTSAFE`. [Script](https://github.com/pyouneetm/RDR2-Decompiled-Scripts/blob/4838d6db59a28afb38c09542d19dae33f86d7a74/script_rel/mudtown5.c) |
| `mary1` | Reach the chase target. | `MRY1_OBJ_CHASE`. [Script](https://github.com/pyouneetm/RDR2-Decompiled-Scripts/blob/4838d6db59a28afb38c09542d19dae33f86d7a74/script_rel/mary1.c) |
| `saloon1` | Mount up for the chase. | `SAL1_MOUNTUP`, `SAL1_IG17_CHASE`. [Script](https://github.com/pyouneetm/RDR2-Decompiled-Scripts/blob/4838d6db59a28afb38c09542d19dae33f86d7a74/script_rel/saloon1.c) |
| `utopia1` | Engage a mounted pursuer. | `UTP1_KILLMOUTEDPURSUERS`. [Script](https://github.com/pyouneetm/RDR2-Decompiled-Scripts/blob/4838d6db59a28afb38c09542d19dae33f86d7a74/script_rel/utopia1.c) |
| `utopia2` | Loot after the ambush. | `UT2P_IG5_LOOT1`. [Script](https://github.com/pyouneetm/RDR2-Decompiled-Scripts/blob/4838d6db59a28afb38c09542d19dae33f86d7a74/script_rel/utopia2.c) |
| `sean1` | Make the stealth kill and shoot the rope. | `SEN1_STEALTHKILL`, `SEN1_SHOOTROPE`. [Script](https://github.com/pyouneetm/RDR2-Decompiled-Scripts/blob/4838d6db59a28afb38c09542d19dae33f86d7a74/script_rel/sean1.c) |
| `bounty1` | Search the area and hogtie the target. | `BOU1_SEARCH_AREA`, `BOU1_HELP_HOGTIE1`. [Script](https://github.com/pyouneetm/RDR2-Decompiled-Scripts/blob/4838d6db59a28afb38c09542d19dae33f86d7a74/script_rel/bounty1.c) |
| `reverend1` | Rescue and pick up the Reverend. | `REV1_RESCUE_REV`, `REV1_PICKUP`. [Script](https://github.com/pyouneetm/RDR2-Decompiled-Scripts/blob/4838d6db59a28afb38c09542d19dae33f86d7a74/script_rel/reverend1.c) |
| `hunting1` | Kill, pick up and stow the required rabbit. | `RH1_RABB_KILL`, `RH1_RABB_PICK`, `RH1_RABB_STOW`. [Script](https://github.com/pyouneetm/RDR2-Decompiled-Scripts/blob/4838d6db59a28afb38c09542d19dae33f86d7a74/script_rel/hunting1.c) |
| `feud1` | Follow the pursuit and reach the train. | `feud1_pathChaseStart`, `feud1_wagonPathTotrain`. [Script](https://github.com/pyouneetm/RDR2-Decompiled-Scripts/blob/4838d6db59a28afb38c09542d19dae33f86d7a74/script_rel/feud1.c) |
| `cornwall1` | Reach the wagon with the companions. | `cornwall1_UncleToWagon`, `cornwall1_CharlesToWagon`. [Script](https://github.com/pyouneetm/RDR2-Decompiled-Scripts/blob/4838d6db59a28afb38c09542d19dae33f86d7a74/script_rel/cornwall1.c) |
