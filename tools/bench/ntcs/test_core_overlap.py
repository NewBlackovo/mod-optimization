import runpy
import unittest
from pathlib import Path

api = runpy.run_path(str(Path(__file__).with_name('core_overlap.py')))


class CoreOverlap(unittest.TestCase):
    def test_bounds(self):
        bounds = api['bounds']
        self.assertEqual(bounds(0,0,0),[0,0])
        self.assertEqual(bounds(8,0,7),[0,0])
        self.assertEqual(bounds(8,8,8),[8,8])
        self.assertEqual(bounds(8,7,5),[4,5])
        for bad in ((8,9,2),(8,-1,6),(8,1.5,1)):
            with self.assertRaises(ValueError):
                bounds(*bad)

    def test_archive(self):
        result = api['analyze'](*api['load']())
        self.assertEqual(result['managed_sets']['item_signal_luacs_bounds'],[627,947])
        self.assertEqual(result['managed_sets']['item_and_world'],0)
        self.assertEqual(result['window']['outer_calls'],31)
        self.assertEqual(result['window']['bridge_ms'],10.889458)
        self.assertEqual(result['slowest5_with_calls'],[126])
        self.assertEqual(result['slowest21']['bridge_ms'],0.200804)

    def test_mismatch(self):
        report,cpu,sample,calls = api['load']()
        analyze = api['analyze']
        for r in (dict(report,arm='medical-R'),dict(report,ra_build='other'),dict(report,core_only=False)):
            with self.assertRaises(ValueError):
                analyze(r,cpu,sample,calls)
        for bad in (dict(cpu,first=100),dict(cpu,last=501),dict(cpu,ms=123),dict(cpu,trace_events_lost=1),
                    dict(cpu,jittered=21),dict(cpu,inclusive_managed_samples=dict(cpu['inclusive_managed_samples'],
                        SignalsWithLuaCs=1001))):
            with self.assertRaises(ValueError):
                analyze(report,bad,sample,calls)
        for ticks,bridge in ((sample.replace('\n1,','\n2,',1),calls),
                             (sample,calls.replace('\n1,','\n2,',1)),
                             (sample.replace(',1000000000,',',1000,',1),calls),
                             ((api['ROOT']/'loose8C.csv').read_text(),calls)):
            with self.assertRaises(ValueError):
                analyze(report,cpu,ticks,bridge)


if __name__ == '__main__':
    unittest.main()
