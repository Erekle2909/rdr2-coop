"""Race real FakePlayer guests for two authored rabbits on an isolated loopback relay.

The offline tier builds tests/NetTests.csproj and tools/FakePlayer.csproj in Release before this step.
"""
from contextlib import ExitStack
from pathlib import Path
import queue
import secrets
import socket
import subprocess
import sys
import tempfile
import threading
import time

from bots_live import Bot
from test_bot_control import ROOT, stop


def check_carry(guests, host_dll=ROOT / "tests/bin/Release/net9.0/NetTests.dll"):
    with ExitStack() as stack:
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as reservation:
            reservation.bind(("localhost", 0))
            address, port = reservation.getsockname()
        password = secrets.token_hex(16)
        password_file = Path(stack.enter_context(tempfile.TemporaryDirectory())) / "password"
        password_file.write_text(password, encoding="ascii")
        relay = subprocess.Popen([sys.executable, str(ROOT / "server/relay.py"), "--bind", address, "--port",
                                  str(port), "--password-file", str(password_file)], stdout=subprocess.DEVNULL)
        stack.callback(stop, relay)
        host = subprocess.Popen(["dotnet", str(host_dll), "--rabbit-relay-host",
                                 str(port), str(password_file), str(guests)], stdout=subprocess.PIPE, text=True)
        stack.callback(host.stdout.close)
        stack.callback(stop, host)
        lines = queue.Queue()
        def collect():
            for line in host.stdout:
                lines.put(line.strip())
        threading.Thread(target=collect, daemon=True).start()

        pending = []
        def host_saw(prefix):
            deadline = time.monotonic() + 6
            for index, line in enumerate(pending):
                if line.startswith(prefix):
                    return pending.pop(index).split()
            while time.monotonic() < deadline:
                try:
                    line = lines.get(timeout=max(.01, deadline - time.monotonic()))
                except queue.Empty:
                    break
                if line.startswith(prefix):
                    return line.split()
                pending.append(line)
            raise AssertionError(f"Host did not report {prefix!r}; host={host.poll()}, relay={relay.poll()}, last={pending[-5:]}")

        owner = int(host_saw("joined ")[1])
        bots = {}
        for i in range(guests):
            bot = Bot(f"Carrier{i}", server=(address, port, password))
            stack.callback(bot.quit)
            joined = bot.wait_for("joined", 5)
            assert joined and joined["host"] == owner
            bots[joined["id"]] = bot
            bot.send(dict(cmd="move", x=0, y=0, z=0, speed=12))
        for peer, bot in bots.items():
            assert bot.wait_for("party", 5, lambda e: e["kind"] == "Members" and peer in e["members"])
            assert bot.wait_for("arrived", 5), f"Guest {peer} did not reach the carcass"

        def send(bot, cmd, entity):
            bot.send(dict(cmd=cmd, owner=owner, target=entity))

        def reservation(bot, entity, since=0):
            e = bot.wait_for("custody", 5, lambda v: v["owner"] == owner and v["entity"] == entity, since=since)
            assert e, f"Missing host reservation observation for entity {entity}"
            return e["carrier"]

        def current_world(bot):
            mark = len(bot.events)
            bot.send(dict(cmd="world"))
            world = bot.wait_for("world", 3, since=mark)
            assert world and len(world["npcs"]) == 2
            return world["seq"], {e["id"]: e["missionCarrier"] for e in world["npcs"]}

        for bot in bots.values():
            assert current_world(bot)[1] == {41: 0, 42: 0}
        for bot in bots.values():
            send(bot, "pickup", 41)
        host_saw("stage 3")
        winners = {reservation(bot, 41) for bot in bots.values()}
        assert len(winners) == 1 and winners <= bots.keys(), winners
        winner = winners.pop()
        other = next(peer for peer in bots if peer != winner)
        loser = bots[other]
        send(loser, "stow", 41)
        assert loser.wait_for("error", 3, lambda e: "host reservation" in e["error"])
        def delayed_stow():
            loser.send(dict(cmd="notice", kind="HorseStow", to=owner, text="stow 71 DFB55C81 2 41"))
            assert host_saw(f"stow {other} 41 71 ")[-1] == "deny"
        delayed_stow()

        send(loser, "pickup", 42)
        assert reservation(loser, 42) == other
        assert current_world(loser)[1] == {41: winner, 42: other}
        bots[winner].send(dict(cmd="disconnect"))
        host_saw(f"left {winner}")
        _, old, fresh = host_saw("reordered ")
        assert int(old) < int(fresh)
        assert loser.wait_for("notice", 3, lambda e: e["from"] == owner and e["text"] == f"reordered {fresh}")
        assert current_world(loser) == (int(fresh), {41: 0, 42: other})
        loser.send(dict(cmd="notice", kind="Text", to=owner, text="world checked"))
        delayed_stow()
        send(loser, "stow", 42)
        assert loser.wait_for("stow", 3, lambda e: e["entity"] == 42)
        first = host_saw(f"stow {other} 42 ")
        assert first[-1] == "allow" and host_saw(f"stow {other} 42 ") == first
        host_saw(f"empty {other} 42")
        # Redeliver the same receipt after the host saw the guest unload. This checks permission to
        # process the receipt during the handoff; native duplicate suppression and cargo need Story.
        loser.send(dict(cmd="notice", kind="HorseStow", to=owner, text=f"stow {first[3]} DFB55C81 2 42"))
        assert host_saw(f"stow {other} 42 ") == first
        mark = len(loser.events)
        send(loser, "pickup", 41)
        assert reservation(loser, 41, since=mark) == other
        send(loser, "stow", 41)
        assert host_saw(f"stow {other} 41 ")[-1] == "allow"
        print(f"PASS {guests + 1} seats: {guests} contested pickups across stage 2 to 3, independent body, stale stow and world, winner disconnect and reacquisition")


if __name__ == "__main__":
    for count in (2, 3):
        check_carry(count)
