"""Test MUD3_INT and Retry Checkpoint on a running Story host with loopback guests.

Replay mode uses the completed mission's menu entry. Marker mode requires a
save currently offering Uncle and starts with the guest's rendezvous request.
Guests report network events. Only the host renders the scene in this test.
"""
import argparse
from contextlib import ExitStack
import ipaddress
import json
import math
from pathlib import Path
import time

import rdr2_mcp as bridge
from bots_live import server_args
from test_bot_control import Bot

UNCLE = (-99.075, -26.204, 96.044)


def call(method, path, params=None):
    value = bridge.call(method, path, params, timeout=5)
    if not value.get("ok"):
        raise RuntimeError(f"{path}: {value.get('error', 'no response')}")
    return value


def wait(check, seconds, detail):
    limit = time.monotonic() + seconds
    while time.monotonic() < limit:
        value = check()
        if value:
            return value
        time.sleep(.25)
    raise RuntimeError(detail)


def stop_replay(finished, mission="mudtown3"):
    def exit_if_needed():
        story = call("GET", "/mission/story")
        if story["failScreen"]:
            call("POST", "/mission/cancel")
        elif story["running"] == mission:
            state = call("GET", "/state")
            if not state["screen"]["cutscene"] and not state["player"]["dead"] and not state["player"]["down"]:
                call("POST", "/mission/fail")
        elif story["running"] is None:
            state = call("GET", "/state")
            return (not (story.get("replay") or {}).get("launcherRunning")
                    and story["finished"] == finished and state["session"]["players"] == 1
                    and not state["screen"]["fadedOut"] and not state["screen"]["loading"])
        return False

    wait(exit_if_needed, 180, "Original free roam and finished mission count did not return")


def trial(seats, trace, entry):
    def record(**values):
        trace.write(json.dumps({"time": round(time.monotonic(), 3), **values}) + "\n")
        trace.flush()

    initial = call("GET", "/state")
    story = call("GET", "/mission/story")
    session = initial["session"]
    if (session["role"] != "host" or session["players"] != 1 or story["running"] or story["failScreen"]
            or initial["screen"]["cutscene"] or initial["player"]["down"] or initial["player"]["dead"]):
        raise RuntimeError("An idle solo Story host is required")
    mission = next((m for m in story["missions"] if m["name"] == "mudtown3"), {})
    if entry == "replay" and not mission.get("replayable"):
        raise RuntimeError("This save has no completed MUD3 replay")
    site = UNCLE
    if entry == "marker":
        offered = call("GET", "/mission/list")["offered"]
        site = next((m["at"] for m in offered if m["name"].lower() == "mudtown3"), None)
        if site is None:
            raise RuntimeError("Uncle is not offering MUD3 in this save")
    if math.dist(initial["player"]["pos"], site) < 30:
        raise RuntimeError("Host is already at the rendezvous")
    host, port, secret = server_args()
    if not ipaddress.ip_address(host).is_loopback:
        raise RuntimeError("Only the local test host is supported")
    queued = False
    try:
        with ExitStack() as stack:
            guests = []
            for index, name in enumerate(("Pine", "River", "Trail")[:seats - 1]):
                guest = Bot(stack, str(port), secret, "partner", name, seconds=600)
                guests.append(guest)
                guest.until("mission", {"partyConfirmed": True})
                guest.ask("move", owner=session["hostId"], x=site[0]+index, y=site[1], z=site[2])

            def roster():
                ids = {guest.id for guest in guests}
                return [p for p in call("GET", "/net")["roster"] if p["id"] in ids]

            def arrived():
                others = roster()
                return len(others) == len(guests) and all("pos" in p and math.dist(p["pos"], site) < 5 for p in others)

            wait(arrived, 12, "Host did not see all guests at Uncle's camp")
            distance = math.dist(call("GET", "/state")["player"]["pos"], site)
            if distance < 30:
                raise RuntimeError("Host reached the camp before the guests")
            arrival = guests[0].ask("arrive")
            if not arrival["ok"]:
                raise RuntimeError("Guest failed to submit the rendezvous")
            record(seats=seats, firstGuest=guests[0].id, hostDistance=distance, entry=entry)
            if entry == "marker":
                if not any(math.dist(mark, site) < 2 for mark in arrival.get("missionMarkers", [])):
                    raise RuntimeError("Guest did not receive Uncle's actual start marker")
                def accept():
                    result = bridge.call("POST", "/mission/marker", {"choice": "accept"})
                    if result.get("ok"):
                        return True
                    if result.get("error") != "no guest mission marker offer":
                        raise RuntimeError(result.get("error", "Marker service unavailable"))
                    return False
                wait(accept, 3, "Host never offered to join the guest at Uncle")
            else:
                call("POST", "/mission/replay", {"name": "mudtown3"})
            queued = True
            seen = False
            consent_time = time.monotonic()

            def opening():
                nonlocal seen
                state = call("GET", "/state")
                screen, current = state["screen"], state["mission"]
                peers = [g.ask("mission") for g in guests]
                first_frame = not seen and screen["cutscene"] and screen["cutsceneName"] == "MUD3_INT"
                if first_frame:
                    seen = True
                    if entry == "marker" and math.dist(state["player"]["pos"], site) > 15:
                        raise RuntimeError("Host did not join the guests within 15 metres of Uncle")
                if entry == "marker" and not seen and time.monotonic() - consent_time > 10:
                    raise RuntimeError("Confirmed marker did not start MUD3_INT within ten seconds")
                record(scene=screen["cutsceneName"], checkpoint=current["checkpoint"], objectives=current["objectives"],
                       visibility=[p.get("puppetVisible") for p in roster()],
                       peers=[{k:p.get(k) for k in ("scene","run","sequence","sceneStarts","sceneEnds","sceneEnded")} for p in peers])
                return (seen and current["running"] == "mudtown3" and current["checkpoint"] >= 0
                        and not screen["cutscene"] and not screen["fadedOut"] and current["objectives"]
                        and all(p.get("scene") == "MUD3_INT" and p.get("sceneStarts") == 1
                                and p.get("sceneEnds") == 1 and p.get("sceneEnded") for p in peers) and state)

            after = wait(opening, 200, "Native MUD3_INT, peer start/end, or wagon objective was missing")
            wagon_goals = after["mission"]["objectives"]
            x,y,z = after["player"]["pos"]
            for index,g in enumerate(guests):
                g.ask("move", owner=session["hostId"], x=x+2+index, y=y+3, z=z)

            def beside_host():
                other = roster()
                return len(other) == len(guests) and all(p.get("puppetVisible") and p.get("puppetDist", 100) < 15 for p in other)

            wait(beside_host, 12, "A guest failed to reappear beside the host after the intro")
            # All party members go down so the game can present its own fail menu.
            for g in guests:
                g.ask("down")
            def party_downed():
                other = roster()
                return len(other) == len(guests) and all(p.get("downed") for p in other)

            wait(party_downed, 10, "Host missed a downed guest")
            old = [g.ask("state", player=session["hostId"]).get("checkpointSerial", 0) for g in guests]
            call("POST", "/mission/fail")
            wait(lambda: call("GET", "/mission/story")["failScreen"], 35, "Rockstar fail menu did not appear")
            call("POST", "/mission/retry-checkpoint")

            def resumed():
                state = call("GET", "/state")
                me, current = state["player"], state["mission"]
                if not (current["running"] == "mudtown3" and current["checkpoint"] == after["mission"]["checkpoint"]
                        and me["control"] and me["visible"] and not me["dead"] and not me["down"] and current["objectives"]):
                    return False
                peers = [g.ask("state", player=session["hostId"]).get("checkpointSerial", 0) for g in guests]
                if len(set(peers)) != 1 or any(not serial or not before or serial == before for serial, before in zip(peers, old)):
                    return False
                def same_goals(goals):
                    return len(goals) == len(wagon_goals) and all(
                        any(math.dist(expected, received) <= 2 for received in goals) for expected in wagon_goals)
                if not same_goals(current["objectives"]):
                    return False
                for g in guests:
                    notice = g.ask("mission")
                    if notice.get("sceneStarts") != 1 or not same_goals(notice.get("objectives") or []):
                        return False
                record(resumed=current, hostControl=me["control"], hostVisible=me["visible"], peerRetrySerials=peers)
                return True

            wait(resumed, 100, "Wagon checkpoint, host control, peer objectives or native retry serial did not return")
    finally:
        if queued:
            stop_replay(story["finished"])


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--seats", type=int, choices=(2,3,4), nargs="+", default=[2,3,4])
    parser.add_argument("--entry", choices=("replay", "marker"), default="replay")
    args = parser.parse_args()
    folder = Path(bridge.REPO) / ".ingame" / time.strftime("%Y%m%d-%H%M%S-mud3")
    folder.mkdir(parents=True)
    for seat_count in args.seats:
        with (folder / f"{seat_count}-seats.jsonl").open("w", encoding="utf-8") as f:
            trial(seat_count, f, args.entry)
        print(f"PASS MUD3_INT and checkpoint retry, {seat_count} seats")
