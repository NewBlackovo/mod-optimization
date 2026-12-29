"""Negative controls for opt-in numeric sidecars. No game files."""
import csv
import runpy
import tempfile
import unittest
from pathlib import Path

fixed = runpy.run_path(str(Path(__file__).with_name("fixed.py")))


class CaptureTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.file = Path(folder.name)/"data.csv"

    def check(self, rows, read):
        with self.file.open("w",newline="",encoding="ascii") as f:
            csv.writer(f).writerows(rows)
        return read(self.file)

    def test_process_counts(self):
        validate = fixed["process_counts"]
        validate("A", [0, 0], [0, 0])
        validate("D", [7, 8], [8, 9])
        for arm, start, end in [("A", [1, 0], [0, 0]), ("A", [0, 0], [0, 1]),
                                ("D", [2, 3], [2, 4]), ("D", [2, 3], [3, 2]),
                                ("B", [0, 0], [1, 1])]:
            with self.assertRaises(ValueError):
                validate(arm, start, end)

    def test_parked(self):
        validate = fixed["process_counts"]
        validate("I", [3, 5], [3, 5], [3, 5])
        for case in (("A", [0, 0], [0, 0], [0, 0]), ("I", [0, 0], [0, 0], None),
                     ("I", [3, 5], [3, 5], [2, 5]), ("I", [3, 5], [3, 6], [3, 5]),
                     ("I", [3, 5], [0, 0], [3, 5])):
            with self.assertRaises(ValueError):
                validate(*case)

    def test_scan_counts(self):
        frames = [{"arm": k} for k in "ABCD"]
        meta = dict(scans=15, rules=27, initial_scans=10, initial_rules=20)
        def read(path):
            return fixed["scan_counts"](path, frames, meta)
        rows = [fixed["SIDECARS"]["scans"], [1,0,0], [2,2,0], [3,0,3], [4,3,4]]
        self.assertEqual(len(self.check(rows, read)), 4)
        for index, column, value in [(1,1,1), (2,2,1), (3,2,-1), (4,2,3)]:
            broken = [row.copy() for row in rows]
            broken[index][column] = value
            with self.assertRaises(ValueError):
                self.check(broken, read)
        for destination in (1, 4):
            broken = [row.copy() for row in rows]
            broken[2][1] = 0
            broken[destination][1] += 2
            with self.assertRaises(ValueError):
                self.check(broken, read)

    def test_allocations(self):
        verify = fixed["allocations"]
        frames = [{"main_bytes": 60}]
        def read(path):
            verify(path, frames, True)
        with self.assertRaises(ValueError):
            read(self.file)
        rows = [fixed["SIDECARS"]["alloc"], [1] + [10]*6 + [1]*6]
        self.check(rows, read)
        with self.assertRaises(ValueError):
            verify(self.file, frames, False)
        for i, value in [(0, 2), (1, 11), (2, -1), (7, 0)]:
            broken = [row.copy() for row in rows]
            broken[1][i] = value
            with self.assertRaises(ValueError):
                self.check(broken, read)
        rows[1][1] = rows[1][7] = 0
        with self.assertRaises(ValueError):
            self.check(rows, read)

    def test_crew(self):
        def read(path):
            fixed["allocations"](path, [{"main_bytes": 16}]*2, True, "crew")
        rows = [fixed["SIDECARS"]["crew"], [1] + [0]*12, [2] + [2]*6 + [1]*6]
        self.check(rows, read)
        with self.assertRaises(ValueError):
            self.check(rows[:2], read)
        with self.assertRaises(ValueError):
            self.check([fixed["SIDECARS"]["alloc"], *rows[1:]], read)

    def test_linux_arm(self):
        verify = fixed["verify_linux_arm"]
        build = "v11541-rc-1000-1"
        ra = dict(projectep=False, lua=True, revision="c2f136acb6", build=build)
        pep = dict(projectep=True, lua=False, revision="efac4e6e", build=None)
        verify(ra, build)
        verify(pep, "pep-efac4e6e")
        for run, expected in [(dict(ra, lua=False, build=None), build),
                              (dict(ra, lua=False), build), (ra, build + "0"),
                              (pep, "pep-2d3e9ea"), (pep, build),
                              (dict(pep, lua=True), "pep-efac4e6e")]:
            with self.assertRaises(ValueError):
                verify(run, expected)

    def test_reader_pairs(self):
        for order in ("ABBABAAB", "BAABABBA"):
            rows = [["tick", "arm", "hits", "fallback"]]
            for i in range(64):
                arm = order[i // 8]
                rows.append([i + 1, arm, 400 if arm == "B" else 0, 0])
            def read(path):
                return fixed["read_reader"](path, 64, order)
            self.assertEqual(len(self.check(rows, read)), 64)
            inactive = 1 + order.index("A") * 8
            active = 1 + order.index("B") * 8
            for index, field, value in [(1, 0, 2), (inactive, 1, "B"), (inactive, 2, 1),
                                        (inactive, 3, 1), (active, 2, 0), (active, 3, -1)]:
                broken = [row.copy() for row in rows]
                broken[index][field] = value
                with self.assertRaises(ValueError):
                    self.check(broken, read)
            with self.assertRaises(ValueError):
                self.check(rows[:-1], read)

    def test_design(self):
        for order in ("ABBABAAB","BAABABBA"):
            rows = [["tick","arm","queries","rejected","checked","lists","scans"]]
            for i in range(32):
                arm = order[i//4]
                queries = int(arm=="B")
                rows.append([i+1,arm,queries,21*queries,queries,2,1])
            read = lambda p: fixed["read_tags"](p,32,order)
            self.assertEqual(len(self.check(rows,read)),32)
            inactive = [[i,arm,0,0,0,2,1] for i,arm,*rest in rows[1:17]]
            bad = [rows[:-1], rows+[rows[-1]], rows[:1]+inactive+rows[17:]]
            a = 1 if order[0]=="A" else 5
            b = 6-a
            for line, col, value in ((1,0,2),(1,1,order[1]),(a,2,1),(b,2,3),(b,3,0),
                                     (b,3,"-1"),(b,4,"+1"),(a,3,1),(b,5,"1.1")):
                wrong = [r[:] for r in rows]
                wrong[line][col] = value
                bad.append(wrong)
            for broken in bad:
                with self.assertRaises(ValueError):
                    self.check(broken,read)

    def test_activity(self):
        header = fixed["SIDECARS"]["activity"]
        row = [1,4000,9620,850,93,14000,8200,510000]
        read = lambda p: fixed["read_extra"](p,"activity",1)
        self.assertEqual(len(self.check([header,row],read)),1)
        for col,value in ((0,2),(1,0),(2,-1),(4,851),(6,14001),(7,0),(7,"nan")):
            wrong = row[:]
            wrong[col] = value
            with self.assertRaises(ValueError):
                self.check([header,wrong],read)


if __name__ == "__main__":
    unittest.main()
