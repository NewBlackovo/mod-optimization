"""Parser regression. Creates only synthetic memory windows and numeric markers."""
import sys
import unittest
from pathlib import Path
from tempfile import TemporaryDirectory

sys.path.insert(0, str(Path(__file__).resolve().parent))
from rounds import read_rounds, paired, trends


class Rounds(unittest.TestCase):
    def test_alignment(self):
        with TemporaryDirectory() as tmp:
            root = Path(tmp)
            (root / "rounds.csv").write_text(
                "round,start,end,bots\n" +
                "".join(f"{i},2026-01-01T00:0{i}:10+00:00,2026-01-01T00:0{i}:50+00:00,16\n"
                        for i in range(1, 4)), encoding="ascii")
            header = "utc,role,updates_per_s,wall_s,gc_gen2,working_set_mb,alloc_mb_per_s,ret_managed_mb\n"
            rows = []
            for i in range(1, 4):
                rows.extend([header,
                             f"2026-01-01T00:0{i}:15.0020011Z,server,60,10,1,8,100,1\n",
                             f"2026-01-01T00:0{i}:30.0020011Z,server,60,10,{int(i!=2)},5,6,{100+i}\n",
                             f"2026-01-01T00:0{i}:45.0020011Z,server,60,10,0,17,4,99\n"])
            (root / "sample_metrics.csv").write_text("".join(rows), encoding="ascii")
            (root / "sample.log").write_text(
                "2026-01-01T00:01:30.0020000Z memory: managed_live_mb=80.5; fragmented_mb=1.2;\n",
                encoding="ascii")
            run = read_rounds(root, "fixture")
            self.assertEqual([r["managed_gen2_low_mib"] for r in run], [80.5, None, 103])
            self.assertEqual(run[0]["alloc_mib_per_s"], 5)
            self.assertEqual(run[0]["managed_last_mib"], 99)
            self.assertAlmostEqual(run[0]["process_alloc_mib_per_update"], 5/60)
            self.assertEqual(run[0]["endpoints"], 3)
            self.assertEqual(run[0]["complete_windows"], 2)
            self.assertEqual(list(trends(run))[0]["slope_per_round"], 11.25)
            delta = list(paired(run, run))
            self.assertEqual([r["managed_gen2_low_mib"] for r in delta], [0, None, 0])
            mismatch = [dict(r, bots=32) for r in run]
            with self.assertRaises(ValueError):
                list(paired(run, mismatch))


if __name__ == "__main__":
    unittest.main()
