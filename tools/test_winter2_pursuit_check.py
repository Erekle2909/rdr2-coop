import unittest
from unittest.mock import Mock, patch

import winter2_pursuit_check as check


def wolf(index, resolved=False):
    return dict(index=index, actor=81 + index, worldId=20 + index, model=123, shootable=not resolved,
                resolved=resolved, health=0 if resolved else 80, dead=resolved, credited=False, killedByArthur=False, trampled=False)


class Winter2Evidence(unittest.TestCase):
    def setUp(self):
        self.target = wolf(2)
        self.before = dict(thread=311, checkpointSerial=7, checkpoint=5, packStep=3, rideStep=1,
                           playerKills=1, fourthRequired=False, wolves=[wolf(0, True), wolf(1, True), self.target])
        self.last = dict(self.target, shootable=False, resolved=True, health=0, dead=True, credited=True, killedByArthur=True)
        self.after = dict(self.before, rideStep=2, packStep=4, playerKills=2, wolves=self.before["wolves"][:2] + [self.last])
        self.shot = dict(sequence=9, owner=1, entity=22, damage=80, dist=13)
        self.receipt = dict(ev="notice", kind="ConfirmedKill", **{"from": 1}, text="9 22")

    def observed(self, current=None, shot=None, receipt=None):
        return check.observed(self.before, current or self.after, self.target, shot or self.shot,
                              [self.receipt if receipt is None else receipt], 1)

    def test_final_wolf_for_both_authored_pack_sizes(self):
        self.assertEqual(check.choose(self.before), (self.target, True))
        self.assertEqual(self.observed(), self.receipt)
        four = dict(self.before, fourthRequired=True)
        self.assertEqual(check.choose(four), (self.target, False))
        four["wolves"] = four["wolves"][:2] + [wolf(2, True), wolf(3)]
        self.assertEqual(check.choose(four), (four["wolves"][3], True))
        after = dict(four, rideStep=2, packStep=4, playerKills=2,
                     wolves=four["wolves"][:3] + [dict(four["wolves"][3], **{k: self.last[k] for k in ("dead","credited","resolved","killedByArthur")})])
        receipt = dict(self.receipt, text="9 23")
        self.assertEqual(check.observed(four, after, four["wolves"][3], dict(self.shot, entity=23), [receipt], 1), receipt)

    def test_credit_source_counter_stages_and_exact_receipt_are_independent(self):
        for update in (dict(rideStep=1), dict(packStep=3), dict(playerKills=1)):
            self.assertIsNone(self.observed(dict(self.after, **update)))
        for field in ("resolved", "credited", "killedByArthur", "dead"):
            self.assertIsNone(self.observed(dict(self.after, wolves=self.before["wolves"][:2] + [dict(self.last, **{field: False})])))
        self.assertIsNone(self.observed(dict(self.after, wolves=self.before["wolves"][:2] + [dict(self.last, trampled=True)])))
        for receipt in (dict(self.receipt, text="8 22"), dict(self.receipt, text="9 21"),
                        dict(self.receipt, **{"from": 2}), dict(self.receipt, kind="Score"), {}):
            self.assertIsNone(self.observed(receipt=receipt))
        for field in ("sequence", "owner", "entity", "damage", "dist"):
            with self.subTest(field=field), self.assertRaises(RuntimeError):
                self.observed(shot=dict(self.shot, **{field: -1}))

    def test_restarts_replacements_and_multiple_kills_rejected(self):
        for changed in (dict(thread=312), dict(checkpointSerial=8), dict(checkpoint=6), dict(fourthRequired=True), dict(playerKills=3),
                        dict(wolves=self.before["wolves"][:2] + [dict(self.last, actor=419)]),
                        dict(wolves=self.before["wolves"][:2] + [dict(self.last, worldId=49)])):
            with self.subTest(changed=changed), self.assertRaises(RuntimeError):
                self.observed(dict(self.after, **changed))
        with self.assertRaises(RuntimeError):
            check.choose(dict(self.before, wolves=[wolf(0), dict(wolf(1), worldId=20)]))
        self.assertEqual(check.choose(dict(self.before, wolves=self.before["wolves"][1:])), (None, False))

    def test_one_body_shot_links_final_native_observation_to_this_guest(self):
        bot = Mock()
        bot.events = []
        def send(action):
            if action["cmd"] == "shoot":
                self.assertEqual(action, dict(cmd="shoot", target=22, damage=80))
                bot.events.append(self.receipt)
        bot.send.side_effect = send
        bot.wait_for.side_effect = [dict(npcs=[dict(id=22, model="0x7B", hp=100, flags="Animal", dist=10)]), self.shot]
        evidence = dict(setupShots=[])
        with patch.object(check, "snapshot", side_effect=[(self.before, 4), (self.before, 4), (self.after, 4)]) as read:
            check.run(bot, 1, 3, 4, 5, evidence)
        self.assertTrue(all(c.args == (1, 3, 4) for c in read.call_args_list))
        self.assertEqual(evidence["receipt"], self.receipt)
        self.assertEqual(evidence["setupShots"], [])

    def test_foreign_party_checkpoint_or_fail_screen_cannot_supply_observations(self):
        session = dict(role="host", myId=1, hostId=1, players=2, partyHost=True, partyId=4, partyMembers=[3])
        mission = dict(running="winter2", checkpoint=5, checkpointSerial=7)
        story = dict(running="winter2", failScreen=False, winter2Pursuit=self.before)
        for changed_session, changed_mission, changed_story in [
                (dict(partyMembers=[2]), {}, {}), (dict(partyId=5), {}, {}), (dict(players=3), {}, {}),
                ({}, dict(checkpoint=4), {}), ({}, dict(checkpointSerial=0), {}), ({}, {}, dict(failScreen=True))]:
            state = dict(session=dict(session, **changed_session), mission=dict(mission, **changed_mission))
            with patch.object(check, "call", side_effect=[state, dict(story, **changed_story)]), self.assertRaises(RuntimeError):
                check.snapshot(1, 3, 4)


if __name__ == "__main__":
    unittest.main()
