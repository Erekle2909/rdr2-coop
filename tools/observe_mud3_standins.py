"""Observe a host's MUD3_INT and its guest stand-ins through GET /net. Requires an already connected party."""
import argparse
import json
import math
from pathlib import Path
import time

import rdr2_mcp as bridge


def visible(row):
    return row.get("puppet", 0) > 0 and row.get("puppetVisible") is True and row.get("puppetAlpha") == 255 and row.get("puppetDead") is False


def sample(row, anchors):
    if not row.get("sceneStaged") or not row.get("puppet"):
        raise ValueError("Missing staged stand-in")
    if row.get("stageHidden"):
        if row.get("puppetVisible") is not False:
            raise ValueError("Hidden stand-in remains visible")
        return False
    if not visible(row) or row.get("puppetFrozen") is not True:
        raise ValueError("Visible stand-in is missing or unfrozen")
    if row.get("puppetRigClear") is False:
        raise ValueError("Visible stand-in overlaps the wagon, harness or cast")
    for foot in ("ankleHeight", "rightAnkleHeight"):
        if not -.081 <= row.get(foot, 99) <= .221:
            raise ValueError(f"Visible stand-in has no verified footing at {foot}")
    x, y = row.get("screenX", -1), row.get("screenY", -1)
    if not (.039 <= x <= .231 or .769 <= x <= .961) or not .079 <= y <= .921:
        raise ValueError("Visible stand-in is outside the frame edge")
    position = row["puppetPos"]
    anchor = anchors.setdefault(row["id"], position)
    if math.dist(position, anchor) > .15:
        raise ValueError("Visible stand-in moved more than 15 cm from its first visible position")
    return True


def observe(players, seconds, evidence):
    baseline = None
    anchors, shown = {}, {}
    first_seen, last_during, scene = None, None, None
    deadline = time.monotonic() + seconds
    while time.monotonic() < deadline:
        net = bridge.call("GET", "/net", timeout=2)
        if not net.get("ok") or not net.get("myId") or net["myId"] != net.get("hostId") or "hostScene" not in net:
            raise ValueError(net.get("error") or "An updated host bridge is required")
        now = time.monotonic()
        peers = {p["id"]: p for p in net["roster"] if p["id"] != net["myId"]}
        during = (net.get("hostScene") or "").upper() == "MUD3_INT"
        if first_seen is None and not during:
            baseline = {i: p["puppet"] for i, p in peers.items()} if len(peers) == players - 1 and all(visible(p) for p in peers.values()) else None
        elif during:
            if not baseline or set(peers) != set(baseline):
                raise ValueError("Missing pre-scene baseline for the requested party size")
            if first_seen is None:
                first_seen, scene = now, net["sceneHandle"]
                evidence["baseline"] = baseline
            if scene != net["sceneHandle"]:
                raise ValueError("Native scene handle changed during observation")
            evidence["samples"].append(dict(t=round(now - first_seen, 3), scene=scene, peers=list(peers.values()), wagon=net.get("mud3Wagon")))
            for i, row in peers.items():
                if row["puppet"] != baseline[i]:
                    raise ValueError("Guest or stand-in identity changed")
                # /net is serviced before the same frame's puppet tick.
                if now - first_seen < .3 and not row.get("sceneStaged"):
                    continue
                if sample(row, anchors):
                    shown[i] = shown.get(i, 0) + 1
            last_during = now
        elif first_seen is not None:
            elapsed = now - last_during
            if elapsed > 2:
                raise ValueError("Could not verify visible, unfrozen partners within two seconds")
            if all(i in peers and peers[i].get("puppet") == h and visible(peers[i]) and peers[i].get("puppetFrozen") is False
                   and peers[i].get("sceneStaged") is False and peers[i].get("puppetRigClear") is not False for i, h in baseline.items()):
                evidence.update(restoredAfterSeconds=round(elapsed, 3), visibleEdgeSamples=shown)
                if any(shown.get(i, 0) < 3 for i in baseline):
                    raise ValueError("Safe hiding or too few visible samples to prove every partner stood at the edge")
                return
        time.sleep(.15)
    raise ValueError("MUD3_INT and its return to gameplay were not observed before the deadline")


def main():
    args = argparse.ArgumentParser(description=__doc__)
    args.add_argument("--players", type=int, choices=(2, 3, 4), default=2)
    args.add_argument("--wait", type=float, default=600)
    options = args.parse_args()
    evidence = dict(players=options.players, passed=False, samples=[])
    folder = Path(bridge.REPO, ".ingame", time.strftime("%Y%m%d-%H%M%S") + "-standins")
    folder.mkdir(parents=True, exist_ok=False)
    try:
        observe(options.players, options.wait, evidence)
        evidence["passed"] = True
    except (ValueError, OSError) as error:
        evidence["error"] = str(error)
    (folder / "result.json").write_text(json.dumps(evidence, indent=2), encoding="utf-8")
    print("PASS" if evidence["passed"] else "FAIL", evidence.get("error", "all partners grounded, steady and restored"), folder)
    return 0 if evidence["passed"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
