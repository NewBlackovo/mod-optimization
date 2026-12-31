import copy
import json
from pathlib import Path
import runpy
import unittest

api = runpy.run_path(str(Path(__file__).with_name('report.py')))


class LimbArchive(unittest.TestCase):
    def test_windows(self):
        for order in api['ORDERS']:
            data = json.loads((api['DATA']/('dev21-limb-'+order+'.json')).read_text())
            result = api['summarize'](data, order)
            self.assertEqual(result['A']['bytes_per_window'], [20604928])
            self.assertEqual(result['B']['bytes_per_window'], [0])
            self.assertEqual(result['A']['collections'], [19,0,0])
            self.assertEqual(result['B']['collections'], [0,0,0])

    def test_mismatches(self):
        order = api['ORDERS'][0]
        data = json.loads((api['DATA']/('dev21-limb-'+order+'.json')).read_text())
        for corrupt in (lambda x: x.update(order='BAABABBA'), lambda x: x.update(methods=13),
                        lambda x: x['windows'].pop(), lambda x: x['windows'][2].update(ns=0),
                        lambda x: x['windows'][0].update(arm='B'), lambda x: x['windows'][1].update(bytes=-1),
                        lambda x: x['windows'][0].update(gc2=1)):
            modified = copy.deepcopy(data)
            corrupt(modified)
            with self.assertRaises(ValueError):
                api['summarize'](modified, order)


if __name__ == '__main__':
    unittest.main()
