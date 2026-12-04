"""Join an active winter2 return ride at checkpoint 5. The host rides with Javier.

The relay guest shoots revealed pursuit wolves in range. Pass requires the final
wolf, a matching host kill receipt, one native player kill and pack step 3 -> 4.
This checker neither starts a replay nor steers the host.
"""
import argparse
import json
from pathlib import Path
import time

from bots_live import Bot
import rdr2_mcp as bridge
from mud3_scene_check import call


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


def snapshot(host, guest=None, party=None):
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
    elif (s["players"] != 2 or not s["partyHost"] or s["partyMembers"] != [guest] or not s["partyId"]
          or (party is not None and s["partyId"] != party)):
        raise RuntimeError("The joined relay guest and the same native host party are required")
    pursuit["checkpointSerial"] = game["mission"].get("checkpointSerial", 0)
    if not pursuit["thread"] or not pursuit["checkpointSerial"]:
        raise RuntimeError("The return ride has no active native checkpoint serial")
    return pursuit, s["partyId"]


def run(bot, host, guest, party, seconds, evidence):
    deadline = time.monotonic() + seconds
    attempted = set()
    instance = None
    while time.monotonic() < deadline:
        before, _ = snapshot(host, guest, party)
        if instance is None:
            instance = (before["thread"], before["checkpointSerial"])
        if (before["thread"], before["checkpointSerial"]) != instance or before["packStep"] >= 4:
            raise RuntimeError("The native pack cleared or restarted before a final guest hit")
        wolf, final = choose(before)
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
        verified, _ = snapshot(host, guest, party)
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
            after, _ = snapshot(host, guest, party)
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
    parser.add_argument("--wait", type=int, default=150, help="seconds to follow the active return ride")
    args = parser.parse_args()
    if args.wait <= 0:
        parser.error("--wait must be positive")
    out = Path(bridge.REPO, ".ingame", time.strftime("%Y%m%d-%H%M%S-winter2-pursuit"))
    out.mkdir(parents=True, exist_ok=False)
    evidence, bot = dict(passed=False, setupShots=[]), None
    try:
        host = call("GET", "/state")["session"]["myId"]
        snapshot(host)
        bot = Bot("PursuitGuest", log_dir=str(out))
        joined = bot.wait_for("joined", 12)
        if not joined or joined["host"] != host or joined["id"] == host:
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
        run(bot, host, guest, party, args.wait, evidence)
        evidence["passed"] = True
    except (OSError, RuntimeError) as exc:
        evidence["error"] = str(exc)
    finally:
        if bot:
            bot.quit()
        (out / "result.json").write_text(json.dumps(evidence, indent=2), encoding="utf-8")
    print(json.dumps(evidence))
    return 0 if evidence["passed"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
