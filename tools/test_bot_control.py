"""Exercise FakePlayer's stdin API against three local UDP peers. Build tools/FakePlayer.csproj
with -c Release -o tools/bin/Release first (autotest.py --tier offline does both).
"""
from contextlib import ExitStack
import json
import math
from pathlib import Path
import queue
import secrets
import socket
import subprocess
import sys
import tempfile
import threading
import time

ROOT = Path(__file__).resolve().parents[1]
DLL = ROOT / "tools/bin/Release/FakePlayer.dll"


def stop(proc):
    if proc.poll() is None:
        proc.terminate()
    try:
        proc.wait(timeout=3)
    except subprocess.TimeoutExpired:
        proc.kill()
        proc.wait()


class Bot:
    def __init__(self, stack, port, password, role, name, seconds=60):
        self.p = subprocess.Popen(["dotnet", str(DLL), "127.0.0.1", port, password, role, "walk", "--name", name,
                                   "--control-stdin", "--seconds", str(seconds)], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                                  stderr=subprocess.DEVNULL, text=True)
        self.responses = queue.Queue()
        self.serial = 0

        def read():
            for line in self.p.stdout:
                self.responses.put(json.loads(line))
            self.responses.put(None)
        self.reader = threading.Thread(target=read, daemon=True)
        self.reader.start()
        stack.callback(self.close)
        self.join()

    def close(self):
        stop(self.p)
        self.p.stdin.close()
        self.reader.join(timeout=2)
        self.p.stdout.close()

    def next(self):
        value = self.responses.get(timeout=8)
        if value is None:
            raise RuntimeError("bot exited")
        return value

    def join(self):
        event = self.next()
        assert event["event"] == "joined", event
        self.id = event["player"]
        self.host = event["host"]

    def ask(self, cmd, **args):
        self.serial += 1
        self.p.stdin.write(json.dumps(dict(cmd=cmd, id=self.serial, **args)) + "\n")
        self.p.stdin.flush()
        reply = self.next()
        assert reply["id"] == self.serial and reply["event"] == "reply", reply
        return reply

    def until(self, cmd, fields, **args):
        until = time.monotonic() + 5
        while time.monotonic() < until:
            reply = self.ask(cmd, **args)
            if all(reply.get(k) == v for k, v in fields.items()):
                return
        raise RuntimeError(f"{cmd} did not reach {fields}; last reply {reply}")


def main():
    with tempfile.TemporaryDirectory() as temp, ExitStack() as stack:
        pw = secrets.token_hex(16)
        pwfile = Path(temp) / "password"
        pwfile.write_text(pw, encoding="ascii")
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as reserve:
            reserve.bind(("127.0.0.1", 0))
            port = str(reserve.getsockname()[1])
        relay = subprocess.Popen([sys.executable, str(ROOT / "server/relay.py"), "--bind", "127.0.0.1", "--port", port,
                                  "--password-file", str(pwfile)], stdout=subprocess.DEVNULL)
        stack.callback(stop, relay)
        host = Bot(stack, port, pw, "owner", "FirstWorld")
        owner = Bot(stack, port, pw, "owner", "SecondWorld")
        guest = Bot(stack, port, pw, "partner", "Guest")
        assert host.ask("job")["jobStage"] == "Idle"
        assert not guest.ask("job", start="finish")["ok"]
        assert guest.ask("job", start="hideout")["ok"]
        host.until("job", {"jobRequested": "Hideout", "jobRequester": guest.id, "jobCredits": 0, "jobCents": 0})
        assert host.ask("move", x=12, y=13, z=14)["ok"]
        assert owner.ask("move", x=1000, y=1000, z=80)["ok"]

        def check_orbit(toward, position):
            host.until("state", {"following": toward.id}, player=guest.id)
            deadline = time.monotonic() + 4
            while time.monotonic() < deadline:
                state = host.ask("state", player=guest.id)
                if abs(math.dist(state["position"], position) - 6) < .2:
                    break
            else:
                raise AssertionError(f"guest did not anchor to player {toward.id}: {state}")
            for _ in range(8):
                state = host.ask("state", player=guest.id)
                assert state["following"] == toward.id and abs(math.dist(state["position"], position) - 6) < .2, state

        check_orbit(host, [12, 13, 14])
        assert guest.ask("follow", owner=owner.id)["ok"]
        check_orbit(owner, [1000, 1000, 80])
        assert not guest.ask("follow", owner=guest.id)["ok"]
        assert guest.ask("move", owner=host.id, x=12, y=13, z=14)["ok"]
        host.until("state", {"position": [12, 13, 14], "following": host.id}, player=guest.id)
        assert guest.ask("down")["ok"]
        host.until("state", {"down": True}, player=guest.id)
        assert host.ask("revive", player=guest.id)["ok"]
        host.until("state", {"down": False}, player=guest.id)

        for bot in (host, owner):
            guest.until("ped", {"health": 100}, owner=bot.id, ped=1)
        assert not guest.ask("shoot", owner=owner.id, ped=1, damage=28000)["ok"]
        assert guest.ask("shoot", owner=owner.id, ped=1, damage=37)["ok"]
        guest.until("ped", {"health": 63}, owner=owner.id, ped=1)
        assert guest.ask("ped", owner=host.id, ped=1)["health"] == 100, "hit reached the wrong world"
        assert owner.ask("shoot", owner=owner.id, ped=1, damage=4)["ok"]
        guest.until("ped", {"health": 59}, owner=owner.id, ped=1)
        assert guest.ask("crime", owner=host.id, ped=1)["ok"]
        guest.until("ped", {"dead": True, "confirmedKills": 1}, owner=host.id, ped=1)
        assert guest.ask("ped", owner=owner.id, ped=1)["confirmedKills"] == 0
        assert guest.ask("shoot", owner=owner.id, ped=1, damage=32767)["ok"]
        guest.until("ped", {"dead": True, "confirmedKills": 1}, owner=owner.id, ped=1)
        assert not guest.ask("shoot", owner=guest.id, ped=1)["ok"]
        assert not guest.ask("move", x=5, y=4)["ok"]
        assert guest.ask("reconnect")["ok"]
        guest.join()
        assert guest.ask("move", x=3, y=4, z=5)["ok"]
        host.until("state", {"position": [3, 4, 5], "down": False}, player=guest.id)
        legacy = subprocess.run(["dotnet", str(DLL), "127.0.0.1", port, pw, "partner", "walk", "--name", "Legacy",
                                 "--seconds", "3", "--json"], capture_output=True, text=True, check=True, timeout=12)
        summary = next(json.loads(s[len("JSON_SUMMARY "):]) for s in legacy.stdout.splitlines() if s.startswith("JSON_SUMMARY "))
        assert summary["joined"] and summary["snapshots"] > 0 and summary["maxRoster"] == 4, summary
        assert guest.ask("move", owner=host.id, x=13, y=13, z=14)["ok"]
        host.until("state", {"position": [13, 13, 14]}, player=guest.id)
        for peer in (host, guest):
            assert peer.ask("support", enabled=True)["supportActive"]
        assert guest.ask("down")["ok"]
        host.until("state", {"down": True}, player=guest.id)
        assert host.ask("revive", player=guest.id)["ok"]
        guest.until("support", {"partner": host.id})
        assert host.ask("move", x=6, y=13, z=14)["ok"]
        guest.until("support", {"partner": 0})
        assert host.ask("state", player=guest.id)["down"]
        assert host.ask("move", x=12, y=13, z=14)["ok"]
        guest.until("state", {"position": [12, 13, 14]}, player=host.id)
        host.until("support", {"partner": 0})
        assert host.ask("revive", player=guest.id)["ok"]
        host.until("state", {"down": False}, player=guest.id)
        assert guest.ask("support")["reviveMs"] >= 2800
        assert host.ask("supply", player=guest.id, type="tonic")["ok"]
        guest.until("support", {"tonics": 2})
        host.until("support", {"tonics": 0})
        print("PASS bot control: stable host anchor with three peers, follow/move(owner), down/revive, owner-scoped hits and kill receipts, crime, reconnect, legacy walk/JSON, four peers.")


if __name__ == "__main__":
    main()
