"""Observe a human guest picking up a rabbit from a loopback scripted host.

With --serve, start the private relay and scripted host. An integrated local launcher can obtain the
ephemeral connection settings from serve(). Stand on level ground, on foot with empty hands and no mission. Once the
rabbit dies, use the native pickup prompt and hold it until the observer finishes.
By default only GET requests and an existing fixture event file are read (--host-events).
The fixture publishes a test animal. It does not test a hunting1 checkpoint, host cargo or stow.
"""
import argparse
from contextlib import ExitStack, contextmanager
import json
import math
from pathlib import Path
import secrets
import socket
import subprocess
import sys
import tempfile
import time

import rdr2_mcp


ROOT = Path(__file__).resolve().parents[1]
RABBIT = 0xDFB55C81


class PickupEvidence:
    def __init__(self):
        self.run = self.host_id = self.party = self.rabbit = self.guest = self.handle = None
        self.dead = self.ground = self.native = self.complete = False
        self.award = None
        self.request = self.input_reply = None
        self.pressed = False

    def host(self, event):
        kind = event["event"]
        if kind == "ready":
            if self.run or not all(event.get(k) for k in ("run", "party", "host", "rabbit")):
                raise ValueError("Missing or replaced host fixture")
            self.run, self.party, self.host_id, self.rabbit = (event[k] for k in ("run", "party", "host", "rabbit"))
            return
        if not self.run or event.get("run") != self.run:
            raise ValueError("Host receipt belongs to a different run")
        if kind == "live":
            if self.guest or event["guest"] in (0, self.host_id, 255):
                raise ValueError("Invalid guest identity")
            self.guest = event["guest"]
        elif kind in ("dead", "award"):
            if not self.guest or event.get("guest") != self.guest:
                raise ValueError("Guest changed during the fixture")
            if kind == "dead":
                self.dead = True
            elif (self.dead and event.get("winner") == self.guest and event.get("carryOwner") == self.host_id
                  and event.get("carriedEntityId") == self.rabbit and event.get("guestSequence", 0) > 0
                  and event.get("worldSequence", 0) > 0):
                self.award = event
            else:
                raise ValueError("Host award did not match the guest transmission and rabbit")
        elif kind == "ended" and not self.complete:
            raise ValueError("Host ended before rendered pickup verification: " + str(event.get("reason")))

    def sample(self, state, nearby):
        self.request = None
        if not self.guest or not state.get("ok") or not nearby.get("ok"):
            return
        session = state.get("session") or {}
        valid_party = (session.get("role") == "guest" and session.get("myId") == self.guest
                       and session.get("hostId") == self.host_id and session.get("partyId") == self.party
                       and session.get("partyMember") is True and session.get("players") == 2)
        if not valid_party:
            if self.handle:
                raise ValueError("Rendered guest left the original party")
            return
        player, screen = state.get("player") or {}, state.get("screen") or {}
        if not (player.get("control") is True and player.get("visible") is True and player.get("dead") is False
                and player.get("down") is False and player.get("handle") and "carriedHandle" in player
                and all(screen.get(k) is False for k in ("cutscene", "loading", "fadingIn", "fadingOut", "fadedOut"))):
            return
        mirrors = [e for e in nearby.get("entities", ()) if e.get("kind") == "mirror" and e.get("owner") == self.host_id
                   and e.get("netId") == self.rabbit and int(str(e.get("model", "0")), 16) == RABBIT]
        if len(mirrors) != 1:
            return
        body = mirrors[0]
        if not body.get("handle") or not math.isfinite(body.get("dist", math.inf)) or body["dist"] > 2.5:
            return
        if self.handle is not None and self.handle != body["handle"]:
            raise ValueError("A replacement rabbit cannot verify pickup of the original mirror")
        held = player["carriedHandle"]
        if not self.dead and body.get("dead") is False and held == 0:
            self.handle = body["handle"]
        if self.handle is None or not self.dead or body.get("dead") is not True:
            return
        if held == 0 and body.get("missionCarrier") == 0 and body.get("nativeCarrier") == 0 and body.get("carryState") in (0, 2, 3):
            self.ground = True
            if (not self.native and not self.award and player.get("pickupReady") is True and body.get("pickupReachable") is True
                    and not any(e.get("dead") is True and e.get("handle") != self.handle and e.get("dist", 0) <= 1.8
                                for e in nearby["entities"])):
                self.request = dict(fixture="rabbit", group=0, control="0xEB2AC491", ms=1200, guest=self.guest,
                                    owner=self.host_id, party=self.party, player=player["handle"], entity=self.rabbit, handle=self.handle)
        # CARRIABLE_STATE_CARRIED_BY_HUMAN is 5. The game can identify a body before its pickup animation finishes.
        if self.ground and held == self.handle and body.get("nativeCarrier") == player["handle"] and body.get("carryState") == 5:
            self.native = True
            if self.award and body.get("missionCarrier") == self.guest:
                self.complete = True

    def press_once(self, call):
        if not self.request or self.pressed:
            return
        self.pressed = True
        self.input_reply = call("POST", "/act/prompt", self.request)
        if not self.input_reply.get("ok"):
            raise ValueError("The game rejected the scoped pickup input")

    def result(self):
        return dict(verified=self.complete, run=self.run, party=self.party, guest=self.guest,
                    host=self.host_id, rabbit=self.rabbit, nativeMirror=self.handle, unclaimedCorpse=self.ground,
                    nativePickup=self.native, hostAward=self.award, guestObservedAward=self.complete,
                    inputRequested=self.pressed, inputAccepted=self.input_reply and self.input_reply.get("ok"),
                    horseStow="outside this pickup fixture")


@contextmanager
def serve(events, seconds, announce=True, join_wait=300):
    if not (20 <= seconds <= 300 and 5 <= join_wait <= 600):
        raise ValueError("Invalid fixture or join deadline")
    dll = ROOT / "tools/bin/Release/FakePlayer.dll"
    if not dll.exists():
        raise ValueError("Build tools/FakePlayer.csproj -c Release -o tools/bin/Release before serving")
    with tempfile.TemporaryDirectory() as directory, ExitStack() as stack:
        password_file = Path(directory) / "password"
        password = secrets.token_hex(8)
        password_file.write_text(password, encoding="ascii")
        loopback = socket.gethostbyname("localhost")
        if not loopback.startswith("127."):
            raise ValueError("Localhost must resolve to an IPv4 loopback interface")
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as probe:
            probe.bind((loopback, 0))
            port = probe.getsockname()[1]
        relay = subprocess.Popen([sys.executable, str(ROOT / "server/relay.py"), "--bind", loopback,
                                  "--port", str(port), "--password-file", str(password_file)], stdout=subprocess.DEVNULL)
        def stop_relay():
            if relay.poll() is None:
                relay.terminate()
            relay.wait(timeout=5)
        stack.callback(stop_relay)
        stream = stack.enter_context(events.open("x", encoding="utf-8"))
        host = subprocess.Popen(["dotnet", str(dll), "--rendered-rabbit-host", str(port), str(password_file), str(seconds), str(join_wait)],
                                stdin=subprocess.PIPE, stdout=stream, text=True)
        def stop_host():
            try:
                if host.poll() is None:
                    host.stdin.write("end\n")
                    host.stdin.flush()
                    host.wait(timeout=4)
            except (OSError, subprocess.TimeoutExpired):
                if host.poll() is None:
                    host.kill()
            finally:
                host.stdin.close()
                host.wait(timeout=5)
        stack.callback(stop_host)
        wait_until = time.monotonic() + 8
        while time.monotonic() < wait_until:
            if host.poll() is not None or relay.poll() is not None:
                raise ValueError("Loopback host or relay exited before accepting guests")
            lines = events.read_text(encoding="utf-8").splitlines(keepends=True)
            if lines and lines[0].endswith("\n") and json.loads(lines[0]).get("event") == "ready":
                break
            time.sleep(.1)
        else:
            raise ValueError("Timed out waiting for the fixture to receive its host seat")
        if announce:
            print("Private local rabbit fixture ready.", flush=True)
        yield host, (loopback, port, password)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--serve", action="store_true", help="explicitly start a temporary loopback host and relay")
    parser.add_argument("--press-pickup", action="store_true", help="press the native pickup control once for the verified fixture guest")
    parser.add_argument("--host-events", type=Path, help="host event file to observe, or a new file to retain when serving")
    parser.add_argument("--seconds", type=int, default=150, help="observation deadline after the rabbit appears")
    parser.add_argument("--join-wait", type=int, default=300, help="separate deadline for the guest to join the fixture")
    args = parser.parse_args()
    if not (20 <= args.seconds <= 300 and 5 <= args.join_wait <= 600) or (not args.serve and not args.host_events):
        parser.error("Use 20..300 seconds, a 5..600 second join wait, and --host-events for observation or --serve for a new fixture")
    proof = PickupEvidence()
    try:
        with ExitStack() as stack:
            events = args.host_events or Path(stack.enter_context(tempfile.TemporaryDirectory())) / "host.jsonl"
            host = stack.enter_context(serve(events, args.seconds, join_wait=args.join_wait))[0] if args.serve else None
            stream = stack.enter_context(events.open(encoding="utf-8"))
            deadline = time.monotonic() + args.join_wait
            observing = False
            pending = ""
            while time.monotonic() < deadline and not proof.complete:
                pending += stream.read(65536)
                lines = pending.split("\n")
                pending = lines.pop()
                for line in lines:
                    if line.strip():
                        proof.host(json.loads(line))
                if host is not None and host.poll() is not None:
                    raise ValueError("The scripted host exited before rendered verification")
                if proof.guest:
                    if not observing:
                        deadline = time.monotonic() + args.seconds
                        observing = True
                    state = rdr2_mcp.call("GET", "/state", timeout=1)
                    nearby = rdr2_mcp.call("GET", "/nearby", {"radius": 4, "limit": 64}, timeout=1)
                    proof.sample(state, nearby)
                    if args.press_pickup:
                        proof.press_once(rdr2_mcp.call)
                time.sleep(.1)
    except (ValueError, OSError, subprocess.SubprocessError) as exc:
        print(str(exc), file=sys.stderr)
    print(json.dumps(proof.result(), indent=2))
    return 0 if proof.complete else 1


if __name__ == "__main__":
    raise SystemExit(main())
