import json
from contextlib import ExitStack
from pathlib import Path
import tempfile
import time
import unittest

from rendered_rabbit_check import PickupEvidence, RABBIT, serve


class RenderedPickupTest(unittest.TestCase):
    def setUp(self):
        self.proof = PickupEvidence()
        self.proof.host(dict(event="ready", run="alpha", host=1, party=123, rabbit=73))
        self.proof.host(dict(event="live", run="alpha", guest=2))

    def sample(self, dead=False, carrying=0, handle=4500, winner=None, party=123, native_carrier=None, carry_state=None,
               ready=True, reachable=True, other_corpse=False):
        state = dict(ok=True, session=dict(role="guest", players=2, myId=2, hostId=1, partyId=party, partyMember=True),
                     player=dict(handle=21, carriedHandle=carrying, visible=True, control=True, dead=False, down=False, pickupReady=ready),
                     screen=dict(fadedOut=False, fadingOut=False, fadingIn=False, cutscene=False, loading=False))
        entity = dict(kind="mirror", owner=1, netId=73, handle=handle, model=hex(RABBIT), dead=dead, dist=1.1)
        if winner is not None:
            entity["missionCarrier"] = winner
        entity["nativeCarrier"] = (21 if carrying else 0) if native_carrier is None else native_carrier
        entity["carryState"] = (5 if carrying else 3) if carry_state is None else carry_state
        entity["pickupReachable"] = reachable
        others = [dict(dead=True, handle=8800, dist=.5)] if other_corpse else []
        self.proof.sample(state, dict(ok=True, entities=[entity] + others))

    def award(self):
        self.proof.host(dict(event="award", run="alpha", guest=2, carryOwner=1, carriedEntityId=73, guestSequence=91, worldSequence=42, winner=2))

    def test_native_same_body_and_owner_echo(self):
        self.sample()
        self.proof.host(dict(event="dead", run="alpha", guest=2))
        self.sample(True, winner=0)
        self.sample(True, carrying=4500, winner=0)
        self.award()
        self.assertFalse(self.proof.complete)
        self.sample(True, carrying=4500, winner=2)
        self.assertTrue(self.proof.complete)

    def test_wrong_or_unavailable_native_evidence(self):
        self.sample()
        self.proof.host(dict(event="dead", run="alpha", guest=2))
        self.sample(True, winner=0)
        self.award()
        self.sample(True, carrying=4501, winner=2)
        self.sample(True, carrying=4500)
        self.sample(True, carrying=4500, winner=2, native_carrier=32)
        self.sample(True, carrying=4500, winner=2, carry_state=4)
        self.assertFalse(self.proof.complete)
        with self.assertRaises(ValueError):
            self.sample(True, carrying=4500, handle=4501, winner=2)

    def test_requires_live_then_unheld_ground_corpse(self):
        self.proof.host(dict(event="dead", run="alpha", guest=2))
        self.sample(True, carrying=4500, winner=2)
        self.award()
        self.assertFalse(self.proof.complete)

    def test_optional_native_press_once_only_after_grounded_unique_target(self):
        calls = []
        def record(method, path, arguments):
            calls.append((method, path, arguments))
            return {"ok": True}
        self.sample()
        self.proof.host(dict(event="dead", run="alpha", guest=2))
        for options in (dict(ready=False), dict(reachable=False), dict(other_corpse=True), dict(winner=3)):
            self.sample(True, **dict({"winner": 0}, **options))
            self.proof.press_once(record)
        self.assertFalse(calls)
        self.sample(True, winner=0)
        self.assertFalse(calls)
        self.proof.press_once(record)
        self.sample(True, winner=0)
        self.proof.press_once(record)
        self.assertEqual(calls, [("POST", "/act/prompt", dict(fixture="rabbit", group=0, control="0xEB2AC491",
                         ms=1200, guest=2, owner=1, party=123, player=21, entity=73, handle=4500))])
        self.assertFalse(self.proof.complete)

    def test_wrong_sender_party_or_receipt(self):
        self.sample(); self.proof.host(dict(event="dead", run="alpha", guest=2))
        self.sample(True, winner=0)
        with self.assertRaises(ValueError):
            self.sample(True, carrying=4500, winner=2, party=124)
        with self.assertRaises(ValueError):
            self.proof.host(dict(event="award", run="alpha", guest=2, winner=2, carryOwner=9, carriedEntityId=73, guestSequence=1, worldSequence=1))


class IdleRelayTest(unittest.TestCase):
    def test_fixture_delivers_one_rabbit_and_never_awards_idle_peer(self):
        from test_bot_control import Bot
        with tempfile.TemporaryDirectory() as directory:
            events = Path(directory) / "host.jsonl"
            with serve(events, 30, announce=False) as (_, address), ExitStack() as stack:
                observer = Bot(stack, str(address[1]), address[2], "partner", "IdleObserver")
                ready = json.loads(events.read_text().splitlines()[0])
                phases = set()
                deadline = time.monotonic() + 20
                while time.monotonic() < deadline and "dead" not in phases:
                    body = observer.ask("ped", owner=ready["host"], ped=ready["rabbit"])
                    if body["ok"]:
                        if body["dead"]:
                            self.assertEqual(body["action"], "MissionCarcass")
                            self.assertEqual(body["lassoer"], 255)  # authoritative, unclaimed
                            phases.add("dead")
                        else:
                            self.assertEqual(body["action"], "None")
                            phases.add("live")
                    time.sleep(.15)
                self.assertEqual(phases, {"live", "dead"})
                self.assertNotIn("award", [json.loads(line)["event"] for line in events.read_text().splitlines()])

if __name__ == "__main__":
    unittest.main()
