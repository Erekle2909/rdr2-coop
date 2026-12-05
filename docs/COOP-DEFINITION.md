# What "co-op" means in this mod

RDR2's story was written for one player. This mod does not try to turn it into GTA Online. It aims at one thing:
**two friends play Arthur's story together, from the first mission to the last, and both feel they are playing,
not watching.**

We split that into four pillars, in priority order. A pillar is "done" only when its automated test passes on every
release and a real two-player session confirms it. Percentages are honest estimates as of 0.9.0-beta.26, with the
evidence next to them.

| # | Pillar | Now | Next milestone |
|---|--------|-----|----------------|
| 1 | Shoot together | ~75% | Bow fix + animal kill credit |
| 2 | Finish missions together | ~20% | Guest pickups count (hunting1 rabbit) |
| 3 | Together in cutscenes | ~40% | Partner stands at the frame edge, never floats or vanishes |
| 4 | Both can start missions | ~50% | Host starts the mission from the guest's request, no walking over |

Everything else (games, poker, posse jobs, money sharing, mod compatibility) is welcome but comes after these four.
A bug report is triaged by asking: *which pillar does it break?* If none, it waits.

---

## Pillar 1: Shoot together

**What players experience when it's done:** Every shot, hit and kill one player makes is seen and heard on the
other's screen. An enemy killed by the guest drops on both screens at once. Nobody shoots at ghosts.

**Acceptance criteria**
- Shots: `partner shots: N arrived, N shown, 0 dropped` in both logs over a 10-minute fight (0 dropped).
- Hits: every guest hit on a mission enemy is logged on the host as `applied, credited to us (the host)`; no ally is ever hurt.
- Kills: an enemy killed by the guest is dead on the host within 1 s, and its copy drops on the guest within 1 s.
- Animals: a guest kill on an animal counts as the guest's kill (scoreboard, hunting contest) and the animal is dead on both screens.
- Bow: aiming a bow without releasing shows **0** arrows on the partner's screen.
- Visibility: the guest sees at least 90% of the host's nearby mirrored NPCs (today: ~140 of 192).

**Automated proof**
- `tools/playtest.py` with the active bot (default since PR #24): the bot fights the host's enemies; the run fails on
  any dropped shot, any `puppet_drift` / `stand-in hidden` watchdog alert, or any hit on an ally.
- `tools/bots_live.py` aim mode: counter check (last run: 23 arrived, 23 shown, 0 dropped).
- To add: bow-aim case (bot aims for 5 s without firing, expect 0 shots shown) and animal-kill case (bot kills a
  spawned deer, expect one `kill animal` Score notice).

**Now: ~75%.** Evidence: guest hits are applied to the host's real NPCs and credited to the host in missions
(`src/Mod/OwnedWorld.cs`, the "killed by the player" rule); hit and kill markers on the guest's screen
(`src/Mod/HitMarker.cs`, beta.20); the active bot killed 3 hostiles in 36 s in a live game; the shot counter test
passed with 0 dropped. Gaps: bow aim shows as continuous shooting (player report), animal kills are not always
credited, guest sees ~140 of 192 mirrored NPCs, one "partners never see gunfire" report is not reproduced (no logs).

**Blockers and engine limits:** Only one game can own an NPC; the partner always sees a copy, so a few hundred ms of
delay is the floor. Very large fights hit the 192-NPC mirror cap.

**Next tasks**
1. Bow: send a shot only on arrow release, not on aim (`AimShots.cs` edge detection), plus the bow-aim bot case.
2. Animal kill credit: credit the guest when its stand-in is the source of death of an animal; bot deer case.
3. Find why only ~140 of 192 NPCs appear on the guest (spawn pacing vs. cap) and log the reason per missing NPC.

**What we tell players:** "Shooting together works: your partner's hits and kills land in your game. If you see a
shot that didn't count, send both players' logs and we'll find it."

---

## Pillar 2: Finish missions together

**What players experience when it's done:** In the host's story mission, whatever the guest does for the mission
counts: kills on targets, picking up and stowing the required item, carrying someone, reaching a marker, pressing the
one-button action. The mission moves forward no matter which of the two did it.

**Acceptance criteria**
- Kill objectives: a target killed by the guest advances the objective (already true for hostile mission enemies).
- Pickup/stow: hunting1's "Pick up the rabbit / stow it" advances when the guest does it.
- Carry: a mission body or hostage carried by the guest counts when delivered.
- Reach: "Go to X" advances when the guest arrives first, if the mission allows it.
- One-button actions (open, cut, loot): the guest's prompt triggers the host's script step.
- Each action type is listed per mission in a coverage table; chapters 1 and 2 first.

**Automated proof**
- `tools/guest_stow_check.py` (in progress on `feat/guest-mission-actions`): the bot guest kills and stows a
  hunting1 rabbit on the host's horse; passes when the host's objective moves past the rabbit step.
- To add: one checker per action type (carry, reach, one-button) driven by the bot guest during a pause-menu replay
  (`/mission/replay`), each asserting the host's objective text changes.

**Now: ~20%.** Evidence: guest hits on hostile mission enemies count for the host (`OwnedWorld.cs`); the guest's
copy of a stowed carcass now names the host's real one, so the host puts the real rabbit on its horse (commit
470890d, not yet tested in game). Nothing else (carry, reach, buttons) counts yet.

**Blockers and engine limits:** Mission scripts only check what Arthur (the host's player) does. A guest action has
to be "translated" into the host's game as if Arthur did it, one translator per action type. Some steps may never
translate cleanly (steps that move the host's character into a scripted scene). We will measure each one, not promise.

**Next tasks**
1. Finish and test the hunting1 rabbit translator in game with the bot (this is the proof the approach works).
2. One-button translator: the guest's prompt sends the step to the host, which performs it on the real entity.
3. Build the per-mission action coverage table for chapters 1 and 2 from the decompiled scripts.

**What we tell players:** "Right now the host has to do the mission's pickups and button steps; the guest's kills on
enemies already count. Making the guest's actions count is the main thing we're working on."

---

## Pillar 3: Together in cutscenes

**What players experience when it's done:** During a story cutscene the partner is there: visible, standing nearby
(at the edge of the shot is fine), never floating, never walking around, and still there when the cutscene ends.

**Acceptance criteria**
- Host screen: during a cutscene the guest's stand-in is either hidden on purpose or standing still at the frame
  edge; never floating, never walking. After the cutscene it is visible within 2 s, every time.
- Guest screen: the cutscene plays with the host's character in it, or a clean black "in a cutscene" screen; the
  guest is next to the host when it ends.
- 0 `stand-in hidden` watchdog alerts after any cutscene in a full mission run.
- Realtime scenes (camp talk, cooking, crafting): the partner sees the host's animation, not an idle pose.

**Automated proof**
- `tools/scene_check.py` (7/7 at beta.25): forced fades and hidden stand-ins, checks they come back.
- `tools/playtest.py`: checks the guest stand-in is visible (`/net` `puppetVisible`, alpha 255) after each cutscene;
  rounds so far: mudtown2 and hunting1 clean, 0 stand-in problems.
- To add: during a host cutscene, assert the guest stand-in is frozen at a frame-edge spot (position stable, not
  inside the camera's centre) instead of free.

**Now: ~40%.** Evidence: story anim-scene cutscenes replay on the guest's screen with the host's stand-in in Arthur's
part (`src/Mod/Cutscenes.cs`), with a black waiting screen as fallback (`MissionParty.cs`); the vanished-after-cutscene
guest was fixed in beta.25 (stand-in re-shown every 1 s, rebuilt after 3). Gaps: on the host's screen the guest's
stand-in floats or wanders during cutscenes (player video); realtime and in-game scenes are not detected; some
characters (e.g. Hosea) are missing on the guest's side; camp activities show an idle host.

**Blockers and engine limits:** Cutscenes have a fixed cast written for Arthur; the guest can't be given a speaking
part. Scripted dialogue is Arthur-only. The best honest goal is "partner present at the edge of the shot".

**Next tasks**
1. Host side: while a cutscene plays, freeze the guest's stand-in at a spot beside the scene's edge (or hide it), and
   put it back next to the host when the scene ends. Add the bot check above.
2. Detect realtime/in-game scenes (not only anim-scene cutscenes) so the same rule applies to them.
3. Mirror the host's scenario animations (cooking, crafting, sleeping) on the guest's stand-in.

**What we tell players:** "In cutscenes your partner stays with you; the story's lines are Arthur's, so the partner
can't speak in them. If your partner vanishes or floats after a cutscene, send both logs."

---

## Pillar 4: Both can start missions

**What players experience when it's done:** Either player can walk to a story mission marker and start it. The host's
game runs the mission; the guest doesn't have to wait for the host to walk over.

**Acceptance criteria**
- The guest sees the host's mission markers on their map (done).
- The guest presses the start prompt at a marker; the host gets one confirm prompt, and on Y the mission starts with
  both players placed at the marker within 10 s.
- The guest's own story never starts on top of the host's (0 "own mission" log lines on guests).
- Declining or ignoring the prompt leaves both games unchanged.

**Automated proof**
- To add: the bot guest walks to a marker and sends the start request; the dev bridge accepts on the host; the test
  passes when `/mission/story` reports the mission running and both players are within 15 m.
- Existing: guest-side mission block check in `tools/beta21_check.py` (`--fake-mission`).

**Now: ~50%.** Evidence: markers are shared and drawn on guests' maps, a guest at a marker can ask the host over
and the host answers with Y (`src/Mod/MissionAssist.cs`); the guest's own missions are blocked so two copies never
run (`src/Mod/MissionBlock.cs`). Gap: the host still has to travel to the marker and trigger it themselves.

**Blockers and engine limits:** Only the host's game can run the story. Starting it from the guest means the host
must be moved to the marker and the mission launched on the host, which is the same path the pause-menu replay uses.

**Next tasks**
1. On Y, move the host (and party) to the marker and start the mission there, instead of only "come over".
2. Bot test for the request → accept → mission running path.
3. Clear text on both screens: who asked, which mission, what happens on Y/N.

**What we tell players:** "The host's game runs the story. A guest can stand at a marker and call the host; we're
making that one button so either of you can start the mission."

---

## Where the project owner is needed

Everything else is automated (bots, dev bridge, log scans). The owner is called in only for:

1. **In-game sessions of about 30 minutes**: play one or two missions as host with the bot guest beside you
   (`tools/playtest.py`); tap F8 when something looks wrong. One session per pillar milestone.
2. **Release approvals**: every release is published only after the owner's explicit OK.
3. **Real second-player tests**: about once a week, one session with a real partner from Discord, because a bot
   can't see the guest's screen (cutscenes, NPCs seen by the guest, objective text). Both logs upload on their own.

## How a pillar moves forward

1. Write or extend the automated check first, and see it fail.
2. Fix until it passes in the bot run on the game PC.
3. Confirm in one owner session or one real two-player session.
4. Ship in the next combined release; update the percentage here with the evidence.
