"""Observe MUD3_INT on two game clients through their local development bridges (or loopback forwards).

Start with both players already in the same party, before the intro. The host plays the intro,
waits for the guest to join the opening wagon objective, then retries that checkpoint once.
Only GET /state is used. Each bridge must terminate at a different running game.
"""
import argparse
from concurrent.futures import ThreadPoolExecutor
import json
import math
from pathlib import Path
import time
import urllib.request

import rdr2_mcp as bridge


def opening_wagon_goal(mission):
    # mudtown3 marks func_1286(1, 7), the parking spot in Valentine. At checkpoint 0
    # the mission wagon is still leaving camp and can be far from this destination.
    destination = (-354.75, 795.64, 116.22)
    return mission.get("wagonPos") is not None and any(
        math.dist(point, destination) <= 2 for point in mission.get("objectives", []))


def read(port):
    request = urllib.request.Request(f"http://localhost:{port}/state", headers=bridge.HEADERS)
    with urllib.request.urlopen(request, timeout=3) as response:
        return json.load(response)


def clear(state):
    screen, player = state["screen"], state.get("player") or {}
    return (player.get("visible") is True and player.get("control") is True and player.get("dead") is False
            and player.get("down") is False and not any(screen.get(k, True) for k in ("cutscene", "fadedOut", "fadingOut", "fadingIn", "loading"))
            and not (screen.get("guestScene") or {}).get("waitingScreen"))


def same_goals(expected, actual):
    if not expected or len(expected) != len(actual) or len(expected) > 16:
        return False
    assigned = {}

    def match(i, used):
        for j, point in enumerate(actual):
            if j in used or math.dist(expected[i], point) > 2:
                continue
            used.add(j)
            if j not in assigned or match(assigned[j], used):
                assigned[j] = i
                return True
        return False

    return all(match(i, set()) for i in range(len(expected)))


class GuestRun:
    def __init__(self):
        self.ids = self.starts = self.run = self.begin = None
        self.last = self.last_good = self.clock = self.clock_changed = None
        self.mode = None
        self.seconds = {"playback": 0., "waitingScreen": 0.}
        self.seq = self.old_serial = 0
        self.goals = None
        self.objective_text = None
        self.settled = None
        self.ended = False
        self.release_distance = None

    def sample(self, host, guest, now):
        h, g = host["session"], guest["session"]
        ids = (h["myId"], g["myId"], h.get("partyId"))
        if not (host.get("ok") and guest.get("ok") and h["role"] == "host" and g["role"] == "guest"
                and h.get("partyHost") and g.get("partyMember") and ids[0] and ids[1] and ids[0] != ids[1]
                and h["hostId"] == g["hostId"] == ids[0] and ids[2] and g.get("partyId") == ids[2]
                and ids[1] in h.get("partyMembers", []) and host.get("player") and guest.get("player")):
            raise ValueError("Two native game clients in the same host's mission party are required")
        hs, gs = host["screen"], guest["screen"]
        intro = hs["cutscene"] and hs["cutsceneName"] == "MUD3_INT"
        notice = gs.get("guestScene") or {}
        starts = gs["mud3Starts"]
        if self.ids is None:
            if intro or (notice.get("label") == "MUD3_INT" and not notice.get("ended")):
                raise ValueError("A pre-intro baseline is required")
            self.ids, self.starts = ids, starts
        if self.ids != ids or starts < self.starts or starts > self.starts + 1:
            raise ValueError("Party identity changed, or the guest received another intro")
        if intro:
            if self.ended:
                raise ValueError("The host restarted the intro after it ended")
            if self.begin is None:
                self.begin = self.last_good = now
            matching = notice.get("label") == "MUD3_INT" and notice.get("run", 0) > 0 and notice.get("run") == hs.get("hostSceneRun")
            if matching and not notice.get("ended") and starts == self.starts + 1:
                if self.run is not None and self.run != notice["run"]:
                    raise ValueError("Host changed cutscene run")
                self.run = notice["run"]
                seq = notice["sequence"]
                if seq < self.seq:
                    raise ValueError("Cutscene sequence moved backwards")
                self.seq = seq
                mode = None
                unobscured = not any(gs.get(k, True) for k in ("fadedOut", "fadingOut", "loading"))
                if unobscured and notice.get("playing") and notice.get("hostInCast"):
                    native_time = notice["sceneTime"]
                    if self.clock is None or native_time > self.clock + .01:
                        self.clock_changed = now
                    self.clock = native_time
                    if now - self.clock_changed <= 1.5:
                        mode = "playback"
                elif unobscured and notice.get("waitingScreen") and not notice.get("playing"):
                    mode = "waitingScreen"
            else:
                mode = None
            if self.last is not None and now - self.last > 2:
                raise ValueError("Guest sampling gap exceeds two seconds during the intro")
            if mode:
                if self.mode == mode:
                    self.seconds[mode] += now - self.last
                self.last_good = now
            if now - self.last_good > (2.5 if self.mode is None and self.run is None else 1.5):
                raise ValueError("Guest has neither advancing native playback with the host in cast nor a drawn waiting screen")
            self.mode, self.last = mode, now
            return False
        if self.begin is None:
            return False
        if not self.ended:
            duration = now - self.begin
            if not self.run or duration < 4 or sum(self.seconds.values()) < duration * .8 or now - self.last_good > 2:
                raise ValueError("Insufficient sustained guest coverage of the host's intro")
            self.ended = True
        if (notice.get("run") != self.run or notice.get("label") != "MUD3_INT" or not notice.get("ended")
                or notice.get("sequence", 0) <= self.seq):
            return False
        mission = host["mission"]
        if mission["running"] != "mudtown3" or mission["checkpoint"] != 0 or not clear(host) or not clear(guest):
            self.settled = None
            return False
        distance = math.dist(host["player"]["pos"], guest["player"]["pos"])
        goals = mission["objectives"]
        text = mission.get("objectiveText")
        serial = mission.get("checkpointSerial", 0)
        if (not serial or gs.get("hostCheckpointSerial") != serial or distance > 15
                or not opening_wagon_goal(mission) or not same_goals(goals, guest["mission"]["objectives"])
                or not text or text != guest["mission"].get("objectiveText")):
            self.settled = None
            return False
        if self.goals is None:
            self.old_serial, self.goals, self.release_distance = serial, goals, distance
            self.objective_text = text
            return False
        if serial == self.old_serial or not same_goals(self.goals, goals) or text != self.objective_text:
            self.settled = None
            return False
        if serial != ((self.old_serial + 1) % (1 << 32) or 1):
            raise ValueError("Host did not resume exactly one native checkpoint retry")
        if self.settled is None:
            self.settled = now
        return now - self.settled >= 2


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--host-port", type=int, default=bridge.PORT)
    parser.add_argument("--guest-port", type=int, required=True, help="local port connected to the second game's bridge")
    parser.add_argument("--wait", type=float, default=600)
    args = parser.parse_args()
    if args.host_port == args.guest_port:
        parser.error("two distinct development bridge ports are required")
    out = Path(bridge.REPO, ".ingame", time.strftime("%Y%m%d-%H%M%S") + "-rendered-guest")
    out.mkdir(parents=True, exist_ok=False)
    tracker = GuestRun()
    result = {"passed": False}
    try:
        deadline = time.monotonic() + args.wait
        with (out / "samples.jsonl").open("w", encoding="utf-8") as trace, ThreadPoolExecutor(max_workers=2) as workers:
            while time.monotonic() < deadline:
                host, guest = workers.map(read, (args.host_port, args.guest_port))
                now = time.monotonic()
                trace.write(json.dumps({"t": now, "hostScreen": host["screen"], "guestScreen": guest["screen"],
                                        "hostMission": host["mission"], "guestMission": guest["mission"], "hostPlayer": host["player"],
                                        "guestPlayer": guest["player"], "hostSession": host["session"], "guestSession": guest["session"]}) + "\n")
                if tracker.sample(host, guest, now):
                    modes = [k for k, duration in tracker.seconds.items() if duration >= .25]
                    result.update(passed=True, presentation=modes, seconds=tracker.seconds, run=tracker.run,
                                  releaseDistance=tracker.release_distance, beforeSerial=tracker.old_serial,
                                  afterSerial=host["mission"]["checkpointSerial"], wagonGoals=tracker.goals,
                                  objectiveText=tracker.objective_text)
                    break
                time.sleep(.25)
            else:
                raise ValueError("Native intro, return to the wagon and a matching checkpoint retry did not finish before the deadline")
    except (KeyError, OSError, ValueError) as error:
        result["error"] = str(error)
    (out / "result.json").write_text(json.dumps(result, indent=2), encoding="utf-8")
    print("PASS" if result["passed"] else "FAIL", result.get("error", result.get("presentation")), out)
    return 0 if result["passed"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
