"""Check hunting1's rabbit step with one guest bot on the local game host.

Run with the development bridge and matching FakePlayer build. Use --replay on an
idle Story host to drive the two rides and the stable tutorial. Without --replay,
join a mission already in progress and wait for the native rabbit objective.
Replay cleanup uses the English Story Log and Cancel Mission. An unrecognized
menu or key binding ends the check and records the cleanup failure.
The relay guest transmits bow aim, a synthetic hit and a simulated pickup.
The host observes its shot counter, native rabbit death and horse cargo.
"""
import argparse
import json
import math
from pathlib import Path
import time

import rdr2_mcp as bridge
from bots_live import Bot
from hunting_replay import call, drive_to_rabbits
from rendered_bow_check import BOW, run_rendered_bow

RABBIT_MODEL = 0xDFB55C81


def wait(read, condition, seconds, description):
    deadline = time.monotonic() + seconds
    while time.monotonic() < deadline:
        value = read()
        if condition(value):
            return value
        time.sleep(0.35)
    raise RuntimeError("Timed out waiting for " + description)


def rabbit_state():
    reply = bridge.call("GET", "/mission/story", timeout=5)
    if not reply.get("ok"):
        raise RuntimeError(reply.get("error", "Story reader unavailable"))
    return reply.get("huntingRabbit") or {}


def slot_state(state, slot):
    return next((r for r in state.get("rabbits", []) if r["slot"] == slot), {})


def confirmed_shot(notice, owner, sequence, entity):
    return (bool(sequence) and notice.get("from") == owner and notice.get("kind") == "ConfirmedKill"
            and notice.get("text") == f"{sequence} {entity}")


def rabbit_scores(events, owner, sequence, entity):
    """Every rabbit credit delivered to this guest since its single shot, including duplicates and untagged kills."""
    credits = []
    for notice in events:
        if notice.get("ev") != "notice" or notice.get("from") != owner or notice.get("kind") != "Score":
            continue
        lines = notice.get("text", "").splitlines()
        for i, line in enumerate(lines):
            if line == f"kill animal {RABBIT_MODEL}":
                tag = lines[i + 1] if i + 1 < len(lines) else ""
                credits.append(dict(matched=tag == f"shot {sequence} {entity}", notice=notice))
    return credits


def score_result(before, after, credits):
    def off(settings):
        return isinstance(settings, dict) and all(settings.get(key) is False for key in ("scoreboard", "huntingContest"))

    if off(before) and off(after):
        status, reason = ("failed", "A Score arrived while both host tracking settings were off") if credits else (
            "disabled", "Scoreboard and hunting contest tracking were both disabled on the host")
    elif not credits:
        status, reason = "unverified", "No guest Score for the rabbit was observed"
    elif len(credits) != 1 or not credits[0]["matched"]:
        status, reason = "failed", "Expected one guest Score matching the rabbit model, world ID and shot sequence"
    else:
        status, reason = "verified", "The guest received one matching Score from the owner"
    return dict(status=status, reason=reason, beforeShot=before, afterShot=after)


def pending_results():
    return dict(guestStow=dict(status="unverified"), animalScore=dict(status="unverified", reason="Rabbit shot not yet observed"))


def stow_route(state, guest_world):
    # A guest who joined on foot never saw the mounted snapshot that creates the waiting stand-in.
    if (state.get("horseIsStandIn") and guest_world.get("hostMountModel") == state["horseModel"]
            and 0 <= guest_world.get("hostMountAgeMs", -1) <= 600_000):
        if math.dist(guest_world["hostMountPos"], state["horse"]) > 2:
            raise RuntimeError("The observed waiting stand-in and the mission horse are in different positions")
        return "stand-in horse", {}
    if state.get("horseWorldId") and state.get("horseModel"):
        return "mirrored world horse", dict(horse=state["horseWorldId"], horseModel=state["horseModel"])
    raise RuntimeError("The guest has no represented mission horse for the stow")


def exact_rabbit(state, target, stage):
    if (state.get("stage") != stage or state.get("thread") != target["thread"]
            or state.get("horseHandle") != target["horseHandle"]):
        return None
    rabbit = slot_state(state, target["slot"])
    stowed = stage == 5
    if (rabbit.get("handle") != target["handle"] or not rabbit.get("dead") or rabbit.get("stowed") is not stowed
            or rabbit.get("worldId") not in ((target["worldId"], 0) if stowed else (target["worldId"],))):
        return None
    return rabbit


def guest_state(net, owner, guest, carrying):
    if net.get("myId") != owner or net.get("hostId") != owner:
        return None
    for peer in net["roster"]:
        if (peer["id"] == guest and peer.get("hasState") and peer.get("stateSeq") and peer.get("pos")
                and not peer.get("downed") and 0 <= peer.get("heardAgeMs", -1) <= 1000
                and peer.get("carrying") == (RABBIT_MODEL if carrying else 0) and peer.get("carryKind") == int(carrying)):
            return peer
    return None


def bow_peer(owner, guest):
    peer = guest_state(call("GET", "/net"), owner, guest, False)
    if peer and not all(k in peer for k in ("shots", "weapon", "aiming", "aimAt", "stateTimeMs")):
        raise RuntimeError("The host bridge must expose the transmitted aim and shot counter")
    return peer


def hold_bow(bot, target, owner, guest):
    def live_target():
        state = rabbit_state()
        rabbit = slot_state(state, target["slot"])
        if (state.get("thread") != target["thread"] or state.get("horseHandle") != target["horseHandle"]
                or state.get("stage") not in (1, 2) or rabbit.get("handle") != target["handle"]
                or rabbit.get("worldId") != target["worldId"] or rabbit.get("dead") is not False):
            raise RuntimeError("Mission rabbit changed or died while the guest held aim")
        return rabbit["position"], state.get("scoreTracking")

    before = wait(lambda: bow_peer(owner, guest), bool, 5, "the guest's initial shot counter")
    point, _ = live_target()
    bot.send(dict(cmd="weapon", name="weapon_bow"))
    bot.send(dict(cmd="aim", x=point[0], y=point[1], z=point[2]))
    first = None

    def held():
        nonlocal first
        _, tracking = live_target()
        peer = bow_peer(owner, guest)
        if not peer:
            first = None
            return None
        if peer["shots"] != before["shots"]:
            raise RuntimeError("Guest fired during aim before the synthetic release")
        if (peer["stateSeq"] == before["stateSeq"] or peer["weapon"] != BOW or not peer["aiming"]
                or math.dist(peer["aimAt"], point) > .35):
            first = None
            return None
        if first is None:
            first = peer
        elapsed = (peer["stateTimeMs"] - first["stateTimeMs"]) & 0xffffffff
        if peer["stateSeq"] != first["stateSeq"] and 5000 <= elapsed <= 10000:
            return dict(before=before, first=first, last=peer, elapsedMs=elapsed, point=point, scoreTracking=tracking)
        return None

    return wait(held, bool, 10, "five seconds of transmitted bow aim with the selected rabbit alive")


def bow_released(peer, held):
    if not peer or peer["stateSeq"] == held["stateSeq"]:
        return None
    delta = (peer["shots"] - held["shots"]) & 255
    if peer["weapon"] != BOW or delta > 1:
        raise RuntimeError("Host observed another weapon or multiple releases during the bow shot")
    return peer if delta == 1 else None


def walk_to_cargo(bot, target, owner, guest, pickup=None):
    carrying = pickup is not None
    last_point = moving = None

    def observe():
        nonlocal last_point, moving
        state = rabbit_state()
        rabbit = exact_rabbit(state, target, 3)
        if not rabbit or not state.get("horse"):
            raise RuntimeError("Mission rabbit, horse, or stage changed during the guest's walk")
        point = state["horse"] if carrying else rabbit["position"]
        if last_point is None or math.dist(last_point, point) > .75:
            bot.send(dict(cmd="move", x=point[0], y=point[1], z=point[2], speed=2 if carrying else 3))
            last_point = point
        peer = guest_state(call("GET", "/net"), owner, guest, carrying)
        if not peer:
            return None
        distance = math.dist(point, peer["pos"])
        if carrying and distance > 2 and math.dist(peer["pos"], pickup["pos"]) > 1 and peer["stateSeq"] != pickup["stateSeq"]:
            if moving is None:
                moving = peer
        if distance <= 2 and (not carrying or (moving and moving["stateSeq"] != peer["stateSeq"])):
            return dict(guest=peer, inTransit=moving, destination=point, distance=distance, mission=state)
        return None

    return wait(observe, bool, 120, "a host-observed shoulder carry to the tracked horse" if carrying else "the guest beside the dead rabbit")


def run(bot, seconds, evidence, *, require_score=False):
    evidence.update(pending_results())
    joined = bot.wait_for("joined", 3)
    if not joined:
        raise RuntimeError("Guest join identity unavailable")
    owner, guest = joined["host"], joined["id"]
    evidence["pickupMode"] = "Simulated pickup from a replicated carcass. The host observes the guest's transmitted carry state."
    bot.send({"cmd": "follow", "dist": 3})
    start = wait(rabbit_state, lambda s: s.get("stage") in (1, 2) and s.get("horse")
                 and any(r["worldId"] and not r["dead"] for r in s["rabbits"]),
                 seconds, "hunting1 to offer a live mission rabbit")
    evidence["before"] = start
    # Work only with targets the guest actually received from the host.
    def nearest_received():
        mark = len(bot.events)
        bot.send({"cmd": "world", "max": 192})
        world = bot.wait_for("world", 3, since=mark) or {}
        sent = {e["id"]: e["dist"] for e in world.get("npcs", []) if e.get("model", "").upper() == f"0X{RABBIT_MODEL:X}"}
        state = rabbit_state()
        if state.get("stage") not in (1, 2) or not state.get("thread") or not state.get("horseHandle"):
            return None
        targets = [r for r in state.get("rabbits", []) if not r["dead"] and r.get("handle") and r["worldId"] in sent]
        rabbit = min(targets, key=lambda r: sent[r["worldId"]], default=None)
        if rabbit:
            return dict(slot=rabbit["slot"], handle=rabbit["handle"], worldId=rabbit["worldId"],
                        thread=state["thread"], horseHandle=state["horseHandle"])

    target = wait(nearest_received, bool, 15, "the guest to receive a live mission rabbit's world ID")
    entity = target["worldId"]
    evidence.update(target)
    evidence["shotMode"] = "Relay guest bow aim and synthetic 1000-damage hit. Native guest draw, release and arrow collision require a rendered guest."
    evidence["bowHold"] = hold_bow(bot, target, owner, guest)
    tracking = evidence["bowHold"]["scoreTracking"]
    mark = len(bot.events)
    score_mark = mark
    bot.send({"cmd": "shoot", "target": str(entity), "damage": 1000})
    def selected(event):
        return event.get("entity") == entity and event.get("owner") == owner

    shot = bot.wait_for("shot", 5, pred=selected, since=mark)
    if not shot or not shot.get("sequence") or shot.get("weapon") != BOW:
        raise RuntimeError("Guest did not send a tracked bow hit on the selected mission entity")
    evidence["shot"] = shot
    evidence["bowRelease"] = wait(lambda: bow_peer(owner, guest), lambda peer: bow_released(peer, evidence["bowHold"]["last"]),
                                  5, "one transmitted bow release")
    confirmation = bot.wait_for("notice", 8, pred=lambda n: confirmed_shot(n, owner, shot["sequence"], entity), since=mark)
    if not confirmation:
        raise RuntimeError("Owner did not confirm the guest's hit as the fatal shot on this rabbit")
    evidence["confirmedKill"] = confirmation
    killed = wait(rabbit_state, lambda s: exact_rabbit(s, target, 3),
                  20, "the host to show this rabbit dead and request pickup")
    evidence["afterShot"] = killed
    evidence["rabbitScores"] = rabbit_scores(bot.events[score_mark:], owner, shot["sequence"], entity)
    evidence["animalScore"] = score_result(tracking, killed.get("scoreTracking"), evidence["rabbitScores"])
    bot.send(dict(cmd="aim", off=True))
    bot.send(dict(cmd="weapon", name=""))
    at_rabbit = walk_to_cargo(bot, target, owner, guest)
    evidence["atRabbit"] = at_rabbit
    mark = len(bot.events)
    bot.send(dict(cmd="pickup", owner=owner, target=entity))
    pickup = bot.wait_for("pickup", 5, pred=selected, since=mark)
    if not pickup or not 0 <= pickup.get("dist", -1) <= 2:
        raise RuntimeError("Guest could not pick up its nearby copy of the selected dead rabbit")
    evidence["pickup"] = pickup
    reservation = bot.wait_for("custody", 5, pred=lambda e: selected(e) and e.get("carrier") == guest, since=mark)
    if not reservation:
        raise RuntimeError("Host did not reserve this mission rabbit for the guest")
    evidence["pickupReservation"] = reservation

    def holding_at_rabbit():
        current = exact_rabbit(rabbit_state(), target, 3)
        peer = guest_state(call("GET", "/net"), owner, guest, True)
        return peer if current and peer and math.dist(peer["pos"], current["position"]) <= 2 else None

    holding = wait(holding_at_rabbit, bool, 5, "host observation of the guest holding a rabbit at the pickup site")
    evidence["holdingAtRabbit"] = holding
    at_horse = walk_to_cargo(bot, target, owner, guest, pickup=holding)
    evidence["carryToHorse"] = at_horse
    evidence["beforeStow"] = at_horse["mission"]
    mark = len(bot.events)
    bot.send(dict(cmd="world", max=1))
    world = bot.wait_for("world", 3, since=mark)
    if not world:
        raise RuntimeError("Guest world observation unavailable at the mission horse")
    evidence["guestMount"] = {k: world.get(k) for k in ("hostMountModel", "hostMountPos", "hostMountAgeMs")}
    evidence["stowRoute"], destination = stow_route(at_horse["mission"], world)
    mark = len(bot.events)
    bot.send(dict(cmd="stow", owner=owner, target=entity, **destination))
    receipt = bot.wait_for("stow", 5, pred=lambda e: selected(e) and e.get("horse") == destination.get("horse", 0), since=mark)
    if not receipt:
        raise RuntimeError("Guest did not issue the stow notice for its carried mission rabbit")
    evidence["stow"] = receipt
    evidence["afterStow"] = wait(rabbit_state, lambda s: exact_rabbit(s, target, 5),
                                 16, "the exact rabbit in the horse's native cargo and stage 3 to advance to 5")
    evidence["guestStow"] = dict(status="verified", thread=target["thread"], rabbit=target["handle"],
                                 horse=target["horseHandle"], stage=5)
    credits = rabbit_scores(bot.events[score_mark:], owner, shot["sequence"], entity)
    evidence["rabbitScores"] = credits
    score = evidence["animalScore"] = score_result(tracking, killed.get("scoreTracking"), credits)
    if score["status"] in ("unverified", "failed") or (require_score and score["status"] == "disabled"):
        raise RuntimeError(score["reason"])


def parse_args(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--wait", type=int, default=1800, help="seconds to wait for the rabbit stage")
    parser.add_argument("--require-animal-score", action="store_true",
                        help="require one verified guest Score even when both host tracking settings are disabled")
    parser.add_argument("--replay", action="store_true", help="start and drive a completed hunting1 Story replay, then restore free roam")
    parser.add_argument("--check-rendered-bow", action="store_true",
                        help="draw Arthur's already equipped bow for five seconds, then shoot one regular arrow at clear ground")
    rides = parser.add_mutually_exclusive_group()
    rides.add_argument("--skip-valentine-ride", dest="skip_checkpoints", action="store_const", const=(1,),
                       help="use the offered checkpoint skip to reach Valentine, then ride with Hosea to camp (English UI and FFmpeg gfxcapture or foreground dxcam)")
    rides.add_argument("--skip-rides", dest="skip_checkpoints", action="store_const", const=(1, 3),
                       help="use the offered checkpoint skips for both the Valentine and camp rides (English UI and FFmpeg gfxcapture or foreground dxcam)")
    parser.set_defaults(skip_checkpoints=())
    args = parser.parse_args(argv)
    if args.skip_checkpoints and not args.replay:
        parser.error("ride skip options require --replay")
    if args.check_rendered_bow and not args.replay:
        parser.error("--check-rendered-bow requires a reserved --replay")
    return args


def main():
    args = parse_args()
    out = Path(bridge.REPO, ".ingame", time.strftime("%Y%m%d-%H%M%S") + "-guest-stow")
    out.mkdir(parents=True, exist_ok=False)
    evidence = dict(passed=False, requireAnimalScore=args.require_animal_score, **pending_results())
    bot = None
    replay = None
    try:
        call("GET", "/ping")
        if args.replay:
            from story_sweeper import backup_saves
            state, story = call("GET", "/state"), call("GET", "/mission/story")
            if (state["session"]["role"] != "host" or state["session"]["players"] != 1 or story["running"]
                    or story["failScreen"] or state["screen"]["cutscene"] or state["screen"]["loading"]
                    or not state["player"]["control"] or state["player"]["down"] or state["player"]["dead"]):
                raise RuntimeError("An idle solo Story host is required")
            if not any(m["name"] == "hunting1" and m["replayable"] for m in story["missions"]):
                raise RuntimeError("This save has no completed hunting1 replay")
            process_id = call("GET", "/mission/mud3-handoff").get("processId")
            if not isinstance(process_id, int) or process_id <= 0:
                raise RuntimeError("The Story host must identify its game process before starting a protected replay")
            evidence["saveBackups"] = len(backup_saves(out))
        bot = Bot("RabbitGuest", log_dir=str(out))
        if not bot.wait_for("joined", 18):
            raise RuntimeError("RabbitGuest did not join the host")
        if args.replay:
            bot.send({"cmd": "follow", "dist": 3})
            replay = call("POST", "/mission/replay", {"name": "hunting1"})
            drive_to_rabbits(out, args.wait, skip_with=bot, skip_checkpoints=args.skip_checkpoints)
            if args.check_rendered_bow:
                evidence["renderedHostBow"] = run_rendered_bow(bot, out)
        run(bot, 30 if args.replay else args.wait, evidence, require_score=args.require_animal_score)
        evidence["passed"] = True
    except (OSError, RuntimeError) as exc:
        evidence["error"] = str(exc)
    finally:
        if bot is not None:
            bot.quit()
        if replay is not None:
            from replay_abandon import abandon_replay
            try:
                wait(lambda: call("GET", "/state")["session"], lambda s: s["players"] == 1, 10, "the test guest to leave")
                evidence["replayExit"] = abandon_replay(replay, process_id, state["session"]["hostId"], story["finished"],
                                                       out, time.monotonic() + 120)
                evidence["returnedToStory"] = True
            except (KeyError, OSError, RuntimeError, ValueError) as exc:
                evidence.update(passed=False, returnedToStory=False, cleanupError=str(exc))
        (out / "result.json").write_text(json.dumps(evidence, indent=2), encoding="utf-8")
    print("PASS" if evidence["passed"] else "FAIL", "guest stow", evidence["guestStow"]["status"],
          "| animal score", evidence["animalScore"]["status"], evidence.get("error") or evidence.get("cleanupError") or "", out)
    return 0 if evidence["passed"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
