import unittest
from unittest.mock import Mock, patch

import winter4_freight_check as check


class FreightGuardEvidence(unittest.TestCase):
    def setUp(self):
        self.first = dict(slot=19, actor=300, worldId=10, model=20, dead=True)
        self.last = dict(slot=24, actor=301, worldId=11, model=20, dead=False)
        self.before = dict(thread=4, cleared=False, guards=[self.first, self.last])
        self.after = dict(self.before, cleared=True, guards=[self.first, dict(self.last, dead=True)])

    def drive(self, after, receipts):
        bot = Mock(id=3, host=1)
        shots = []
        def ask(cmd, **args):
            if cmd == "shoot":
                self.assertEqual(args, dict(owner=1, ped=11, damage=40))
                shots.append(args)
            if cmd == "ped":
                return dict(ok=True, position=[0, 0, 0], dead=bool(shots), confirmedKills=receipts if shots else 0)
            return dict(ok=True, position=[1, 1, 1])
        bot.ask.side_effect = ask
        with (patch.object(check.bridge, "call", return_value=dict(myId=1, hostId=1)),
              patch.object(check, "read_guards", side_effect=lambda: after if shots else self.before),
              patch.object(check.time, "monotonic", side_effect=range(100)), patch.object(check.time, "sleep")):
            evidence = {}
            check.run(bot, 20, evidence)
            self.assertEqual(len(evidence["shots"]), 1)

    def test_guest_receipt_and_native_transition(self):
        self.drive(self.after, 1)

    def test_requires_guest_credit_and_native_progress(self):
        for after, receipts in [(self.after, 0), (dict(self.after, cleared=False), 1),
                                (dict(self.after, thread=5), 1), (dict(self.after, guards=[self.first]), 1)]:
            with self.subTest(after=after, receipts=receipts), self.assertRaises(RuntimeError):
                self.drive(after, receipts)

    def test_requires_both_authored_handles_and_pending_gate(self):
        for state in [dict(self.before, cleared=True), dict(self.before, guards=[self.last]),
                      dict(self.before, guards=[dict(self.first, dead=False), self.last]),
                      dict(self.before, guards=[self.first, dict(self.last, dead=True)]),
                      dict(self.before, guards=[self.first, dict(self.last, worldId=0)])]:
            self.assertIsNone(check.last_guard(state))
        for field in ("slot", "actor", "worldId", "model"):
            replaced = dict(self.last, **{field: 99})
            self.assertIsNone(check.native_target(self.before, dict(self.after, guards=[self.first, replaced])))


if __name__ == "__main__":
    unittest.main()
