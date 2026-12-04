import unittest

from observe_mud3_standins import sample


class StandInObservations(unittest.TestCase):
    def test_camera_cut_and_return(self):
        for count in (1, 2, 3):
            anchors = {}
            for i in range(count):
                peer = dict(id=i + 2, sceneStaged=True, puppet=870 + i, stageHidden=False, puppetVisible=True,
                            puppetAlpha=255, puppetDead=False, puppetFrozen=True, ankleHeight=.1, rightAnkleHeight=.1,
                            screenX=.82, screenY=.6, puppetPos=[i, 1, 0])
                self.assertTrue(sample(peer, anchors))
                self.assertFalse(sample(dict(peer, stageHidden=True, puppetVisible=False), anchors))
                self.assertTrue(sample(peer, anchors))
                for change in (dict(ankleHeight=1.4), dict(rightAnkleHeight=.287), dict(puppetFrozen=False), dict(screenX=.5),
                               dict(puppetVisible=False), dict(puppetPos=[i, 2, 0]), dict(stageHidden=True), dict(puppetRigClear=False)):
                    with self.subTest(change=change), self.assertRaises(ValueError):
                        sample(dict(peer, **change), anchors)


if __name__ == "__main__":
    unittest.main()
