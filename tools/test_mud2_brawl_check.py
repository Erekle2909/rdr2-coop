import unittest

from mud2_brawl_check import crossed


class GuestPunchEvidence(unittest.TestCase):
    def setUp(self):
        self.start = dict(thread=21, actor=25631, worldId=15, stage=1, crossings=2)
        self.hit = dict(guest=4, sequence=45, stage=1, before=60, after=50)
        self.state = dict(self.start, stage=3, crossings=3, lastPunch=self.hit, dead=False)

    def test_native_progression_after_own_hit(self):
        self.assertTrue(crossed(self.start, self.state, 4, {45}))
        self.start["stage"] = self.hit["stage"] = 6
        self.assertFalse(crossed(self.start, self.state, 4, {45}))
        self.assertTrue(crossed(self.start, dict(self.state, stage=7), 4, {45}))

    def test_no_credit_for_host_punch_replay_or_dead_actor(self):
        for changes in [dict(stage=1), dict(crossings=2), dict(thread=22), dict(actor=25632),
                        dict(worldId=16), dict(dead=True), dict(lastPunch=None)]:
            with self.subTest(changes=changes):
                self.assertFalse(crossed(self.start, dict(self.state, **changes), 4, {45}))
        for changes in [dict(guest=3), dict(sequence=44), dict(stage=6), dict(before=50), dict(after=0), dict(after=70)]:
            with self.subTest(changes=changes):
                state = dict(self.state, lastPunch=dict(self.hit, **changes))
                self.assertFalse(crossed(self.start, state, 4, {45}))


if __name__ == "__main__":
    unittest.main()
