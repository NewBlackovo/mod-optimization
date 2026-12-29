import runpy
import unittest
from pathlib import Path

summarize = runpy.run_path(str(Path(__file__).with_name("report.py")))["summarize"]
data = Path(__file__).resolve().parents[3]/"docs/bench-data/ra-100-ntcs"
# Sanitized marker fixture only. Never distribute raw server logs.
log = """Barotrauma Dedicated Server 1.15.41.0 (ReleaseLinux, branch release/ninja-fix, revision c2f136acb6)
[ReboundGuard] loaded; version=1.0.0; build=v11541-dev-1000-20; game=1.15.41.0; role=server; profile=optimized
  Round started.
/// Running Neurotrauma V 2.1.1 ///
RA_NT step=0 humans=16 actors=16 items=3884 afflictions=112 nt=1.0.0.0
RA_NT step=600 humans=16 actors=16 items=3884 afflictions=256 nt=1.0.0.0
RA_NT complete
"""


class NtTests(unittest.TestCase):
    def test_report(self):
        csv = (data/"stock.csv").read_text()
        self.assertEqual(summarize(log, csv)["intervals"], 600)
        for bad in (csv.splitlines()[0], csv.replace("1,", "9,", 1), csv + "invalid"):
            with self.assertRaises(ValueError):
                summarize(log, bad)
        for bad in (log.replace("humans=16","humans=15"), log.replace("1000-20","1000-21"),
                    log.replace("RA_NT complete",""), log + "RA_NT complete\n"):
            with self.assertRaises(ValueError):
                summarize(bad, csv)


if __name__ == "__main__":
    unittest.main()
