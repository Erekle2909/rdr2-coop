"""Verify a partner's final wolf kill on Winter 2's return ride.

The relay guest shoots revealed pursuit wolves in range. Pass requires the final
wolf, a matching host kill receipt, one native player kill and pack step 3 -> 4.
Use --active when the host is already riding with Javier. From idle Story use
--replay to take the game's offered checkpoints, then ride with Javier.
"""
import argparse
import json
import math
from pathlib import Path
import subprocess
import time

from bots_live import Bot
import rdr2_mcp as bridge
from mud3_scene_check import call, wait
from replay_checkpoint import skip_offered_checkpoint


def required(pursuit):
    return range(4 if pursuit["fourthRequired"] else 3)


def identity(wolf):
    return tuple(wolf[k] for k in ("index", "actor", "worldId", "model"))


def choose(pursuit):
    """A finishing shot requires proof that every other required wolf is resolved."""
    if pursuit["checkpoint"] != 5 or pursuit["rideStep"] != 1 or pursuit["packStep"] not in (1, 2, 3):
        return None, False
    wolves = {w["index"]: w for w in pursuit["wolves"]}
    actors = [w["actor"] for w in pursuit["wolves"]]
    ids = [w["worldId"] for w in pursuit["wolves"] if w["worldId"]]
    if len(wolves) != len(actors) or len(set(ids)) != len(ids) or len(set(actors)) != len(actors) or any(a <= 0 for a in actors):
        raise RuntimeError("The native pack contains duplicate or missing wolf identities")
    remaining = [i for i in required(pursuit) if i not in wolves or not wolves[i]["resolved"]]
    for i in remaining:
        wolf = wolves.get(i)
        if (not wolf or not wolf["shootable"] or not wolf["worldId"] or wolf["dead"] or wolf["credited"] or wolf["trampled"]
                or not 0 < wolf["health"] <= 1000):
            continue
        if i < 2:
            return wolf, False
        if pursuit["packStep"] == 3 and all(j in wolves and wolves[j]["resolved"] for j in (0, 1)):
            if len(remaining) == 1:
                return wolf, True
            return wolf, False
    return None, False


def observed(before, current, target, shot, receipts, host):
    if (current["thread"] != before["thread"] or current["checkpointSerial"] != before["checkpointSerial"] or current["checkpoint"] != 5
            or current["fourthRequired"] != before["fourthRequired"]):
        raise RuntimeError("The native return ride or required pack changed after the shot")
    wolf = next((w for w in current["wolves"] if w["index"] == target["index"]), None)
    if not wolf or identity(wolf) != identity(target):
        raise RuntimeError("The final wolf was removed or replaced before verification")
    if current["playerKills"] > before["playerKills"] + 1:
        raise RuntimeError("More than one native player kill occurred after the shot")
    if before["packStep"] != 3 or before["rideStep"] != 1 or choose(before) != (target, True):
        raise RuntimeError("The recorded baseline does not contain exactly one remaining required wolf")
    if (shot.get("owner") != host or shot.get("entity") != target["worldId"] or shot.get("sequence", 0) <= 0
            or shot.get("damage") != target["health"] or not 0 <= shot.get("dist", -1) <= 35):
        raise RuntimeError("The outgoing guest hit differs from the measured final wolf")
    receipt = next((r for r in receipts if r.get("ev") == "notice" and r.get("kind") == "ConfirmedKill"
                    and r.get("from") == host and r.get("text") == f'{shot["sequence"]} {shot["entity"]}'), None)
    if (receipt and wolf["resolved"] and wolf["dead"] and wolf["credited"] and wolf["killedByArthur"] and not wolf["trampled"]
            and current["playerKills"] == before["playerKills"] + 1 and current["packStep"] == 4
            and current["rideStep"] == 2):
        return receipt


def same_pair(session, host, guest, party):
    if (session["role"] != "host" or session["myId"] != host or session["hostId"] != host
            or session["players"] != 2 or not session["partyHost"] or not party
            or session["partyId"] != party or session["partyMembers"] != [guest]):
        raise RuntimeError("The original host and invited guest must still be in the same party")


def same_replay(story, replay_key):
    replay = story.get("replay") or {}
    if (replay.get("name") != "winter2" or (replay.get("record"), replay.get("requestId")) != replay_key
            or (story["failScreen"] and story.get("failRecord") != replay_key[0])):
        raise RuntimeError("The original winter2 replay was replaced")
    return replay


def playable(game):
    player, screen = game["player"], game["screen"]
    return (player and player["control"] and not player["dead"] and not player["down"]
            and not any(screen[k] for k in ("cutscene", "loading", "fadingOut", "fadedOut")))


def idle_replay(game, story):
    session = game["session"]
    if not story.get("supportsReplayRequestId"):
        raise RuntimeError("The Story bridge must support replay request identity before this trial can start")
    if (session["role"] != "host" or not session["myId"] or session["myId"] != session["hostId"]
            or game["mission"]["running"] or story["running"] or story["failScreen"] or not playable(game)
            or (story.get("replay") or {}).get("launcherRunning")):
        raise RuntimeError("An idle, playable Story host is required to start a replay")
    rows = [m["record"] for m in story["missions"] if m["name"] == "winter2" and m["replayable"]]
    if len(rows) != 1 or rows[0] <= 0:
        raise RuntimeError("This save has no unique completed winter2 replay")
    return rows[0]


def stage_replay(bot, host, guest, party, replay_key, out, deadline, log):
    # 1491.50 winter2.c func_393 registers the five successive checkpoints. The
    # fail menu still has to offer each actual destination. Never skip checkpoint 5.
    expected = 0
    started = False
    while time.monotonic() < deadline:
        game, story = call("GET", "/state"), call("GET", "/mission/story")
        same_pair(game["session"], host, guest, party)
        replay = same_replay(story, replay_key)
        running = (game["mission"]["running"], story["running"])
        if (replay["state"] == "failed" or story["failScreen"] or any(name not in (None, "winter2") for name in running)
                or (started and None in running)):
            raise RuntimeError(f"Winter 2 ended or changed during setup: {running}, {replay['state']}")
        if running == ("winter2", "winter2") and replay["state"] == "running":
            started = True
            cp = game["mission"]["checkpoint"]
            if cp != expected and not (expected == 0 and cp == -1):
                raise RuntimeError(f"Expected winter2 checkpoint {expected}, observed {cp}")
            if playable(game) and cp == expected:
                if cp == 5:
                    pursuit = story.get("winter2Pursuit")
                    if pursuit:
                        if (not pursuit["thread"] or pursuit["checkpoint"] != 5 or not game["mission"]["checkpointSerial"]
                                or pursuit["rideStep"] not in (0, 1) or pursuit["packStep"] not in range(4)):
                            raise RuntimeError("The replay did not arrive before the guest's wolf pursuit")
                        return pursuit["thread"], game["mission"]["checkpointSerial"]
                else:
                    skip_offered_checkpoint(bot, "winter2", cp, cp + 1, out, log, deadline=deadline,
                                            expected_party=party, replay_key=replay_key)
                    expected += 1
                    continue
        time.sleep(.25)
    raise RuntimeError(f"Timed out staging winter2 at expected checkpoint {expected}")


def close_replay(host, guest, party, replay_key, finished):
    def close_owned():
        game, story = call("GET", "/state"), call("GET", "/mission/story")
        session = game["session"]
        if session["role"] != "host" or session["myId"] != host or session["hostId"] != host:
            raise RuntimeError("Another host took over before replay cleanup")
        if session["players"] != 1:
            same_pair(session, host, guest, party)
            return False  # the original guest is disconnecting
        replay = same_replay(story, replay_key)
        running = (game["mission"]["running"], story["running"])
        if any(name not in ("winter2", None) for name in running):
            raise RuntimeError("Another Story mission took over before replay cleanup")
        if story["failScreen"]:
            call("POST", "/mission/cancel")
        elif running == ("winter2", "winter2") and playable(game):
            call("POST", "/mission/fail")
        elif (running == (None, None) and replay["state"] in ("running", "failed")
              and not replay["launcherRunning"] and story["finished"] == finished and playable(game)):
            return True
        return False

    wait(close_owned, 180, "Original playable free roam and finished mission count did not return")


def snapshot(host, guest=None, party=None, replay_key=None):
    game, story = call("GET", "/state"), call("GET", "/mission/story")
    s = game["session"]
    pursuit = story.get("winter2Pursuit")
    if (s["role"] != "host" or s["myId"] != host or s["hostId"] != host or story["failScreen"]
            or game["mission"]["running"] != "winter2" or story["running"] != "winter2"
            or game["mission"]["checkpoint"] != 5 or not pursuit or pursuit["checkpoint"] != 5):
        raise RuntimeError("An active native winter2 return ride at checkpoint 5 on the local host is required")
    if guest is None:
        if s["players"] != 1:
            raise RuntimeError("Start the check on a solo Story host")
    else:
        same_pair(s, host, guest, party)
    if replay_key is not None:
        if same_replay(story, replay_key)["state"] != "running":
            raise RuntimeError("The replay is no longer running")
        if not playable(game):
            raise RuntimeError("Arthur lost control during the staged return ride")
    pursuit["checkpointSerial"] = game["mission"].get("checkpointSerial", 0)
    if not pursuit["thread"] or not pursuit["checkpointSerial"]:
        raise RuntimeError("The return ride has no active native checkpoint serial")
    return pursuit, s["partyId"]


def ride_target(pursuit):
    route = pursuit.get("rideRoute")
    if not route or pursuit["rideStep"] not in (0, 1) or pursuit["packStep"] not in range(4):
        return None
    if (pursuit["checkpoint"] != 5 or route["name"] != "wnt2_ride_return" or min(route["mount"], route["javier"]) <= 0
            or route["closest"] < 0 or route["leader"] < 0 or not route["closest"] < route["next"] <= route["closest"] + 6
            or route["next"] > route["leader"] + 4 or len(route["target"]) != 3
            or not all(math.isfinite(n) for n in route["target"])):
        raise RuntimeError("Invalid native return-ride waypoint")
    return route


def run(bot, host, guest, party, seconds, evidence, replay_key=None, expected_instance=None):
    deadline = time.monotonic() + seconds
    attempted = set()
    instance = expected_instance
    last_ride, last_pack = 0, 0
    last_move = 0
    last_route = None

    def read():
        return snapshot(host, guest, party) if replay_key is None else snapshot(host, guest, party, replay_key)

    while time.monotonic() < deadline:
        before, _ = read()
        if instance is None:
            instance = (before["thread"], before["checkpointSerial"])
        if ((before["thread"], before["checkpointSerial"]) != instance
                or not last_ride <= before["rideStep"] <= 1 or not last_pack <= before["packStep"] < 4):
            raise RuntimeError("The native pack cleared or restarted before a final guest hit")
        last_ride, last_pack = before["rideStep"], before["packStep"]
        wolf, final = choose(before)
        if replay_key is not None and time.monotonic() - last_move >= 1.5:
            route = ride_target(before)
            if route:
                if last_route and (route["mount"], route["javier"]) != (last_route["mount"], last_route["javier"]):
                    raise RuntimeError("The original mission mount or Javier was replaced")
                x, y, z = route["target"]
                call("POST", "/act/move", dict(x=x, y=y, z=z, speed=3))
                evidence.setdefault("ride", []).append(route)
                last_route, last_move = route, time.monotonic()
        if not wolf or identity(wolf) in attempted:
            time.sleep(.2)
            continue
        mark = len(bot.events)
        bot.send(dict(cmd="world", max=192))
        world = bot.wait_for("world", 2, since=mark)
        copy = next((e for e in (world or {}).get("npcs", []) if e["id"] == wolf["worldId"]
                     and int(e["model"], 16) == wolf["model"] and e["hp"] > 0 and 0 <= e["dist"] <= 35
                     and not any(flag in e["flags"] for flag in ("Dead", "Protected", "PlayerHorse"))), None)
        if not copy:
            time.sleep(.2)
            continue
        verified, _ = read()
        target, finishing = choose(verified)
        if (verified["thread"], verified["checkpointSerial"]) != instance or not target or identity(target) != identity(wolf) or finishing != final:
            continue
        mark = len(bot.events)
        bot.send(dict(cmd="shoot", target=target["worldId"], damage=target["health"]))
        shot = bot.wait_for("shot", 2, since=mark)
        if (not shot or shot["owner"] != host or shot["entity"] != target["worldId"] or shot["sequence"] <= 0
                or shot["damage"] != target["health"] or not 0 <= shot["dist"] <= 35):
            raise RuntimeError("No matching outgoing guest shot on the host-owned wolf")
        attempted.add(identity(target))
        if not final:
            evidence["setupShots"].append(dict(target=target, shot=shot))
            continue
        evidence.update(before=verified, target=target, guestCopy=copy, shot=shot)
        while time.monotonic() < deadline:
            after, _ = read()
            evidence["after"] = after
            receipt = observed(verified, after, target, shot, bot.events[mark:], host)
            if receipt:
                evidence["receipt"] = receipt
                return
            time.sleep(.12)
        break
    raise RuntimeError("Timed out before a final guest kill, exact receipt and native pack advance were all verified")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--active", action="store_true", help="join a host already riding at checkpoint 5 (default)")
    mode.add_argument("--replay", action="store_true", help="replay the completed mission and ride with Javier")
    parser.add_argument("--wait", type=int, help="trial budget in seconds (150 active, 1800 replay)")
    args = parser.parse_args()
    if args.wait is None:
        args.wait = 1800 if args.replay else 150
    if args.wait <= 0:
        parser.error("--wait must be positive")
    out = Path(bridge.REPO, ".ingame", time.strftime("%Y%m%d-%H%M%S-winter2-pursuit"))
    out.mkdir(parents=True, exist_ok=False)
    evidence, bot = dict(passed=False, setupShots=[]), None
    replay_key = None
    try:
        game = call("GET", "/state")
        host = game["session"]["myId"]
        if args.replay:
            from story_sweeper import backup_saves
            story = call("GET", "/mission/story")
            if game["session"]["players"] != 1:
                raise RuntimeError("Start the replay on a solo host")
            record, finished = idle_replay(game, story), story["finished"]
            evidence["saveBackups"] = len(backup_saves(out))
            if not evidence["saveBackups"]:
                raise RuntimeError("No Story save backup was created")
        else:
            snapshot(host)
        deadline = time.monotonic() + args.wait
        bot = Bot("PursuitGuest", log_dir=str(out))
        joined = bot.wait_for("joined", 12)
        if not joined or joined["host"] != host or not joined["id"] or joined["id"] == host:
            raise RuntimeError("The relay guest did not join the local Story host")
        guest = joined["id"]
        invite = bot.wait_for("party", 12, pred=lambda e: e["kind"] == "Invite" and e["from"] == host)
        if not invite or not invite["partyId"]:
            raise RuntimeError("No mission-party invitation from the Story host")
        party = invite["partyId"]
        bot.send(dict(cmd="follow", dist=3))
        until = time.monotonic() + 8
        while time.monotonic() < until:
            session = call("GET", "/state")["session"]
            if session["myId"] != host or session["hostId"] != host or session["partyId"] != party or session["players"] != 2:
                raise RuntimeError("The relay session changed after the guest's invitation")
            if session["partyMembers"] == [guest]:
                break
            time.sleep(.15)
        else:
            raise RuntimeError("The native host did not confirm the invited guest")
        evidence.update(host=host, guest=guest, party=party)
        if args.replay:
            game, story = call("GET", "/state"), call("GET", "/mission/story")
            same_pair(game["session"], host, guest, party)
            if idle_replay(game, story) != record or story["finished"] != finished:
                raise RuntimeError("The selected Story save changed before launch")
            queued = call("POST", "/mission/replay", dict(name="winter2"))
            if queued.get("replaying") != "winter2" or queued.get("record") != record or not queued.get("requestId"):
                raise RuntimeError("The game did not queue the selected winter2 replay")
            replay_key = (record, queued["requestId"])
            with (out / "host-route.jsonl").open("w", encoding="utf-8", buffering=1) as route:
                def log(**fields):
                    route.write(json.dumps(dict(time=time.time(), **fields)) + "\n")
                instance = stage_replay(bot, host, guest, party, replay_key, out, deadline, log)
            run(bot, host, guest, party, deadline - time.monotonic(), evidence, replay_key, instance)
        else:
            run(bot, host, guest, party, args.wait, evidence)
        evidence["passed"] = True
    except (OSError, RuntimeError, subprocess.SubprocessError) as exc:
        evidence["error"] = str(exc)
    finally:
        if bot:
            bot.quit()
        if replay_key is not None:
            try:
                close_replay(host, guest, party, replay_key, finished)
                evidence["returnedToStory"] = True
            except (OSError, RuntimeError) as exc:
                evidence.update(passed=False, returnedToStory=False, cleanupError=str(exc))
        (out / "result.json").write_text(json.dumps(evidence, indent=2), encoding="utf-8")
    print(json.dumps(evidence))
    return 0 if evidence["passed"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
