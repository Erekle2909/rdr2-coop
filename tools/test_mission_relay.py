"""Exercise mission guest controls on a private UDP relay with a scripted host.

Build tools/FakePlayer.csproj -c Release -o tools/bin/Release first.
The host sends authored fixtures. This checks delivery, not game rendering.
"""
from contextlib import ExitStack
from pathlib import Path
import secrets
import socket
import struct
import subprocess
import sys
import tempfile
import time

from test_bot_control import Bot, ROOT, stop

sys.path.insert(0, str(ROOT / "server"))
import relay
from test_relay import auth, hello


def receive(sock, predicate):
    deadline = time.monotonic() + 5
    while time.monotonic() < deadline:
        try:
            packet = sock.recv(1500)
        except socket.timeout:
            continue
        if predicate(packet):
            return packet
    raise AssertionError("Timed out waiting for the expected host packet")


def party(kind, party_id, members=()):
    return (relay.header(relay.PARTY, 0, relay.BROADCAST) + struct.pack("<BIB", kind, party_id, len(members))
            + bytes(members) + struct.pack("<i", 0))


def notice(kind, text, to=relay.BROADCAST):
    data = text.encode()
    return relay.header(relay.NOTICE, 0, to) + struct.pack("<BH", kind, len(data)) + data


def host_state(body, sequence, position, checkpoint=0):
    # Use the connected build's idle pose as a template for an independent host
    # snapshot. PlayerState starts with sequence, time, flags, model and XYZ.
    state = bytearray(body)
    struct.pack_into("<Ii", state, 0, sequence, sequence * 100)
    struct.pack_into("<fff", state, 13, *position)
    if checkpoint:
        state.extend(struct.pack("<I", checkpoint))
    return relay.header(relay.STATE, 0, relay.BROADCAST) + state


def check(seats):
    with tempfile.TemporaryDirectory() as tmp, ExitStack() as stack:
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as reservation:
            reservation.bind(("localhost", 0))
            address = reservation.getsockname()
        password = secrets.token_hex(16)
        password_file = Path(tmp) / "password"
        password_file.write_text(password, encoding="ascii")
        process = subprocess.Popen([sys.executable, str(ROOT / "server/relay.py"), "--bind", address[0], "--port",
                                    str(address[1]), "--password-file", str(password_file)], stdout=subprocess.DEVNULL)
        stack.callback(stop, process)
        sock = stack.enter_context(socket.socket(socket.AF_INET, socket.SOCK_DGRAM))
        sock.connect(address)
        sock.settimeout(0.2)
        deadline = time.monotonic() + 5
        while time.monotonic() < deadline:
            sock.send(hello("FixtureHost", prefer_host=True))
            try:
                challenge = sock.recv(1500)
            except (ConnectionResetError, ConnectionRefusedError, socket.timeout):
                continue
            if challenge[4] == relay.CHALLENGE:
                break
        else:
            raise AssertionError("The loopback relay did not start")
        sock.send(auth(challenge[7:], password))
        welcome = receive(sock, lambda p: p[4] == relay.WELCOME)
        _, host_id, _ = struct.unpack_from("<iBB", welcome, 7)
        guests = [Bot(stack, str(address[1]), password, "partner", f"Guest{i}") for i in range(1, seats)]
        ids = [guest.id for guest in guests]
        first = guests[0]
        idle = receive(sock, lambda p: p[4] == relay.STATE and p[5] == first.id)[7:]
        marker = [180, 190, 30]
        sock.send(host_state(idle, 1, [30, 40, 30]))
        assert not first.ask("arrive")["ok"]
        party_id = 1234
        sock.send(party(1, party_id))
        accepted = set()
        while accepted != set(ids):
            message = receive(sock, lambda p: p[4] == relay.PARTY and p[7] == 2)
            assert struct.unpack_from("<I", message, 8)[0] == party_id
            accepted.add(message[5])
        assert not first.ask("arrive")["ok"]
        sock.send(party(4, party_id, ids))
        sock.send(notice(10, "180 190 30"))
        for guest in guests:
            guest.until("mission", {"partyConfirmed": True, "missionMarkers": [[180, 190, 30]]})
            guest.until("state", {"position": [30, 40, 30]}, player=host_id)
        assert first.ask("move", x=180, y=190, z=30)["ok"]
        receive(sock, lambda p: p[4] == relay.STATE and p[5] == first.id and list(struct.unpack_from("<fff", p, 20)) == marker)
        assert first.ask("arrive")["ok"]
        arrived = receive(sock, lambda p: p[4] == relay.PARTY and p[7] == 8)
        assert arrived[5] == first.id and struct.unpack_from("<I", arrived, 8)[0] == party_id
        for guest in guests:
            assert guest.ask("mission")["sceneStarts"] == 0

        sock.send(host_state(idle, 2, marker))
        for guest in guests:
            guest.until("state", {"position": marker, "checkpointSerial": 0}, player=host_id)
        begin = "scene MUD3_INT NormalStart 0 0 0 0 0 0 0"
        sock.send(notice(23, begin + "\nsync 1 1", first.id))
        first.until("mission", {"scene": "MUD3_INT", "run": 1, "sequence": 1, "sceneStarts": 1})
        for guest in guests[1:]:
            assert guest.ask("mission")["sceneStarts"] == 0
        sock.send(notice(23, begin + "\nsync 1 2"))
        sock.send(notice(30, "goal 300 400 35"))
        sock.send(notice(34, "1 mudtown3\nMeet the wagon."))
        for guest in guests:
            guest.until("mission", {"sequence": 2, "sceneEnded": False, "sceneStarts": 1,
                                    "objectives": [[300, 400, 35]], "objectiveText": "Meet the wagon."})
        sock.send(notice(23, "end MUD3_INT\nsync 1 3"))
        sock.send(notice(23, begin + "\nsync 1 2"))
        for guest in guests:
            guest.until("mission", {"sequence": 3, "sceneEnded": True, "sceneEnds": 1, "sceneStarts": 1})
        sock.send(notice(23, begin + "\nsync 2 1"))
        sock.send(host_state(idle, 3, marker, checkpoint=1))
        sock.send(notice(30, ""))
        sock.send(notice(34, "2 -\n"))
        for guest in guests:
            guest.until("state", {"checkpointSerial": 1}, player=host_id)
            guest.until("mission", {"run": 2, "sceneStarts": 2, "sceneEnds": 1, "sceneEnded": False,
                                    "objectives": [], "objectiveUpdates": 2, "objectiveText": ""})
        sock.send(party(1, party_id + 1))
        for guest in guests:
            guest.until("mission", {"partyId": party_id + 1, "partyConfirmed": False, "sceneStarts": 0,
                                    "sceneEnds": 0, "objectives": [], "objectiveUpdates": 0})
            assert not guest.ask("arrive")["ok"]
        print(f"PASS {seats} relay seats: guest-first request, addressed and broadcast scene, end, replay, objectives, party reset")


if __name__ == "__main__":
    for count in (2, 3, 4):
        check(count)
