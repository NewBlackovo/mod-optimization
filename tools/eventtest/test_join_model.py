"""Offline dev21 join model tests. Run with python -I -B; no game or network."""
import inspect
import runpy
import textwrap
import unittest
from dataclasses import replace
from pathlib import Path

api = runpy.run_path(str(Path(__file__).with_name('join_model.py')))
Baseline, Candidate, Frame = api['Baseline'], api['Candidate'], api['Frame']
JOIN, LIVE, LAST = api['JOIN'], api['LIVE'], api['LAST']


class Archive(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.text = api['ARCHIVE'].read_text(encoding='ascii')
        cls.expected = api['predictions']()

    def test_original(self):
        checks, observations = self.expected
        self.assertEqual([sum(k.startswith(p + '.') for k in checks)
                          for p in ('stall', 'moving', 'pinned', 'blocker')], [39, 14, 16, 11])
        self.assertEqual(len(checks), 80)
        self.assertEqual(observations, dict(shortOwner=True, shortNoLink=True, newLink=True,
                                            sameConnection=True, absent=True))
        api['verify_archive'](self.text, self.expected)

    def reject(self, lines):
        with self.assertRaises(ValueError):
            api['verify_archive']('\n'.join(lines), self.expected)

    def test_all_261_record_mutations(self):
        lines = self.text.splitlines()
        attempts = 0
        for i in range(3, len(lines)):
            with self.subTest(line=i + 1):
                prefix, value = lines[i].rsplit('=', 1)
                flipped = prefix + ('=False' if value == 'True' else '=True')
                for replacement in ([], [lines[i], lines[i]], [flipped]):
                    self.reject(lines[:i] + replacement + lines[i + 1:])
                    attempts += 1
        self.assertEqual(attempts, 261)

    def test_metadata_and_names(self):
        lines = self.text.splitlines()
        for i in range(3):
            self.reject(lines[:i] + lines[i + 1:])
            self.reject(lines[:i] + [lines[i]] + lines[i:])
        for old, new in [('1.15.41.0', '1.15.40.0'), ('mod=1.0.0', 'mod=1.0.1'),
                         ('dev-1000-21', 'dev-1000-20'), ('S27E1', 'S27E2'), ('SDE3', 'SDE4'),
                         ('dev21UpdateMatch=False', 'dev21UpdateMatch=True'),
                         ('stall.before10', 'stall.unknown'), ('shortOwner', 'unknown'),
                         ('selected=', 'decision='), ('static_only.uninstalled ', 'unknown ')]:
            with self.subTest(field=old):
                self.assertIn(old, self.text)
                self.reject(self.text.replace(old, new, 1).splitlines())
        self.reject(lines[:4] + [lines[5], lines[4]] + lines[6:])
        self.reject(lines[:4] + [lines[5]] + lines[5:])  # Duplicate in place, same length.
        self.reject(lines + ['check=extra decision=True'])


class Transitions(unittest.TestCase):
    def test_integer_history_and_timing(self):
        for final, expected in [(9.999, False), (10, True), (10.001, False), (7, False)]:
            model = Baseline()
            for t in range(0, 9, 2):
                self.assertFalse(model.stalled(JOIN, t))
            self.assertEqual(model.stalled(JOIN, final), expected)
        model = Baseline()
        self.assertFalse(model.stalled(replace(JOIN, ack=65535, end=1), 0))
        self.assertNotIn('j', model.rows)
        self.assertFalse(model.stalled(replace(JOIN, ack=0, end=65535), 0))
        self.assertIn('j', model.rows)

    def test_live_history_live_same_row(self):
        model = Baseline()
        live = replace(JOIN, syncing=False)
        self.assertFalse(model.moving(live, 0))
        self.assertTrue(model.moving(replace(live, ack=1), 1))
        row = model.rows['j']
        self.assertFalse(model.stalled(JOIN, 2))
        self.assertIs(model.rows['j'], row)
        self.assertFalse(row.tracking_live)
        self.assertFalse(model.moving(replace(live, ack=2), 3))
        self.assertEqual(row.deadline, 0)
        self.assertFalse(model.stalled(JOIN, 4))
        self.assertEqual(row.since, 4)

    def test_wrap_and_bounds(self):
        self.assertEqual(api['deltas'](), 65536)
        model = Baseline()
        for t, ack, expected in [(0, 65534, False), (1, 1, True), (2, 0, True),
                                 (3.001, 65535, False), (4, 0, True)]:
            self.assertEqual(model.moving(replace(LIVE, ack=ack), t), expected)
        pinned, events = api['pinned'], api['EVENTS']
        for count, expected in [(24575, False), (24576, True), (32767, True),
                                (32768, False), (65535, False), (65536, False)]:
            last = events[count - 1]
            self.assertEqual(pinned(events[:count], 60000, 59999, last, last), expected)
        for lag in (256, 257):
            self.assertEqual(pinned(events[:30112], 0, 65535, 24575, 24575 - lag), lag == 256)
        self.assertTrue(pinned(events[:65535], events[40959], events[40958], events[65534], events[65534]))
        self.assertFalse(pinned(events, events[40960], events[40959], events[-1], events[-1]))

    def test_filtered_live_row_and_fresh_progress(self):
        # At t=9 the old policy skips filtered peers or accepts a changed link.
        # New generations need an advance on that generation, not just a recent old ACK.
        for change in (dict(link=None), dict(playing=False), dict(link='new')):
            with self.subTest(change=change):
                old, new = Baseline(), Candidate()
                for t in range(12):
                    h = replace(LIVE, ack=LAST - 2 + int(t >= 8) + int(t == 11))
                    if t == 9:
                        h = replace(h, **change)
                    frame = Frame(t, (JOIN, h))
                    self.assertEqual(old.blocker(frame), 'j' if t >= 10 else None)
                    self.assertEqual(new.select(frame), {'j'} if t == 11 else set())

    def test_eligibility_and_rearm(self):
        for change in (dict(syncing=False), dict(playing=False), dict(link=None), dict(ack=1),
                       dict(deadline=9), dict(end=0), dict(first=0)):
            model = Candidate()
            for t in range(21):
                j = replace(JOIN, **change) if t == 9 else JOIN
                h = replace(LIVE, ack=LAST - 20 + t)
                self.assertEqual(model.select(Frame(t, (j, h))), {'j'} if t == 20 else set(), (change, t))

    def test_gate_gap_vs_seen_absence(self):
        # The two 8->10 histories are identical at the decision boundary.
        original = list(api['fixture']('absent'))
        self.assertEqual(original, [f for f in api['fixture']('lag256') if f.time != 9])
        for gap, expected in [(2, {'j'}), (2.001, set())]:
            model = Candidate()
            for frame in original[:-1]:
                model.select(frame)
            self.assertEqual(model.select(replace(original[-1], time=8 + gap)), expected)
        baseline, candidate = Baseline(), Candidate()
        for frame in api['trajectory']('missing_from_clients', 9, False, False):
            self.assertGreaterEqual(len(frame.clients), 2)
            old, new = baseline.blocker(frame), candidate.select(frame)
            if frame.time == 10:
                self.assertEqual(old, 'j')
                self.assertEqual(new, set())

    def test_short_circuit(self):
        old, new = Baseline(), Candidate()
        for t in range(11):
            frame = Frame(t, (JOIN, replace(JOIN, key='k', link='c'), replace(LIVE, ack=LAST - 10 + t)))
            old.blocker(frame)
            new.select(frame)
        self.assertEqual(old.rows['k'].last, 9)
        self.assertEqual(new.rows['k'].last, 10)

    def test_matrix_and_witness_variants(self):
        self.assertEqual(api['matrix'](), (288, 288 * 22 - 36))
        self.assertEqual(api['permutations_check'](), 12)
        self.assertEqual(api['variants']()[0], dict(shortOwner=False, shortNoLink=False,
                                                     newLink=False, sameConnection=False, absent=True))


class Mutations(unittest.TestCase):
    def test_kill_transition_mutants(self):
        # Only mutate trusted, local Python method source in memory. Never execute archive text.
        def reverse(model):
            for t in (0, 2, 4, 6, 8, 7.5, 9, 10):
                result = model.stalled(JOIN, t)
            return result

        def boundary(model):
            return any(model.stalled(JOIN, t) for t in range(0, 11, 2))

        def wrap(model):
            model.moving(replace(LIVE, ack=65535), 0)
            return model.moving(replace(LIVE, ack=0), 1)

        def crossover(model):
            model.moving(replace(JOIN, syncing=False), 0)
            model.stalled(JOIN, 1)
            return model.moving(replace(JOIN, syncing=False, ack=1), 2)

        cases = [('stalled', 'now < row.last or ', '', reverse, False),
                 ('stalled', 'row.since >= 10', 'row.since > 10', boundary, True),
                 ('stalled', 'row.last > 2', 'row.last >= 2', boundary, True),
                 ('moving', '(c.ack - row.ack) & 0xffff', 'c.ack - row.ack', wrap, True),
                 ('stalled', 'row.tracking_live = False', 'pass', crossover, False)]
        for method, old, new, probe, expected in cases:
            with self.subTest(change=old):
                original = getattr(Baseline, method)
                source = textwrap.dedent(inspect.getsource(original))
                self.assertEqual(source.count(old), 1)
                namespace = dict(original.__globals__)
                exec(source.replace(old, new), namespace)
                mutant = type('Mutant', (Baseline,), {method: namespace[method]})
                self.assertEqual(probe(Baseline()), expected)
                self.assertNotEqual(probe(mutant()), expected)


if __name__ == '__main__':
    unittest.main()
