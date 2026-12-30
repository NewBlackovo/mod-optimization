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

    def test_callback_alignment(self):
        join = runpy.run_path(str(Path(__file__).with_name("report.py")))["join_callbacks"]
        sample = (data/"sup3R.csv").read_text()
        rows = ["tick,calls,bytes,duration,largest,largest_duration,package,entry"]
        rows.extend(f"{i},0,0,0,0,0,0,-1" for i in range(1,601))
        with self.assertRaises(ValueError):
            join(sample, "\n".join(rows))
        rows[370] = "370,2,600,200,500,100,3744761298,7"
        table = "\n".join(rows)
        self.assertEqual(join(sample, table)["at_allocation_peak"]["largest_bytes"], 500)
        run = runpy.run_path(str(Path(__file__).with_name("report.py")))["callback_run"]
        markers = "RA_NT_HOOK assemblies=2 targets=2\nRA_NT_HOOK observed=True\n"
        result = run(markers, sample, table)
        self.assertEqual(result["largest_call_per_step"]["3744761298"]["bytes"], 500)
        for bad in (markers.replace("True","False"), markers+markers,
                    markers + "+ NT First Responder V 2.0.2\n"):
            with self.assertRaises(ValueError):
                run(bad, sample, table)
        with self.assertRaises(ValueError):
            run(markers, sample, table.replace("3744761298", "3843288059"))
        for bad in (table.replace("3744761298", "1234567890"), table.replace("370,2", "371,2"),
                    table.replace(",500,", ",700,"), table + "\nextra"):
            with self.assertRaises(ValueError):
                join(sample, bad)

    def test_bridge(self):
        run = runpy.run_path(str(Path(__file__).with_name("report.py")))["bridge_run"]
        calls = (data/"cb4R.callbacks.csv").read_text()
        marker = "RA_NT_BRIDGE targets=8"
        rows = ["tick,convert,convert_bytes,descriptor,descriptor_bytes,resolve,resolve_bytes,"
                "index,index_bytes,item,character,repeat,missing"]
        rows.extend(f"{i},0,0,0,0,0,0,0,0,0,0,0,0" for i in range(1,601))
        with self.assertRaises(ValueError):
            run(marker, calls, "\n".join(rows), 370)
        rows[370] = "370,3,800,2,600,0,0,1,900,2,0,1,0"
        table = "\n".join(rows)
        result = run(marker, calls, table, 370)
        self.assertEqual(result["observed"], ["convert","descriptor","index"])
        self.assertEqual(result["at_allocation_peak"]["item"], 2)
        for bad in ("371,3", "370,0", "370,text"):
            with self.assertRaises(ValueError):
                run(marker, calls, table.replace("370,3", bad), 370)
        for bad in (table.replace(",900,", ",999999999,"), table.replace(",2,600", ",1,600")):
            with self.assertRaises(ValueError):
                run(marker, calls, bad, 370)

    def test_member_census(self):
        run = runpy.run_path(str(Path(__file__).with_name("report.py")))["member_run"]
        calls = (data/"cb4R.callbacks.csv").read_text()
        marker = "RA_NT_MEMBERS targets=2"
        header = "tick,largest,member,calls,same_receiver,adjacent\n"
        item = "370,502699536,Prefab,8,5,2\n"
        table = header + item
        self.assertEqual(run(marker, calls, table)["adjacent"], 2)
        inventory = table.replace("Prefab","OwnInventory")
        full = marker+"\nRA_NT_OWN calls=8 unique=2 empty=5 missing=1 singleton=3 nonsingleton=1 other=0 bytes=80"
        self.assertEqual(run(full,calls,inventory)["inventory"]["singleton"], 3)
        for bad in (full.replace("unique=2","unique=9"), full.replace("empty=5","empty=2"), full+"\n"+full):
            with self.assertRaises(ValueError):
                run(bad, calls, inventory)
        for bad in (table+item, table.replace("370,", "371,"), table.replace("Prefab","other"),
                    table.replace("Prefab","private"), table.replace("8,5,2","8,8,2"),
                    table.replace("8,5,2","8,1,2"), table.replace("502699536","10")):
            with self.assertRaises(ValueError):
                run(marker, calls, bad)

    def test_core_isolation(self):
        csv = (data/"stock.csv").read_text()
        flags = """[SV] [Lua] - Run LocalMods/LuaCsForBarotraumaPlugin/Lua/LuaSetup.lua
- Not running any C# Addons
- Not running any Lua Addons
RA_NT_FILL settled=120 before=3791 added=4401 after=8192
RA_NT_SUPPLIES min=8192 max=8192
"""
        core = log.replace("items=3884", "items=8192").replace(
            "profile=optimized","profile=optimized (defaults); gc pacing threshold_mib=0") + flags
        self.assertTrue(summarize(core,csv,"core-R")["core_only"])
        base = "".join(line for line in core.splitlines(True) if not line.startswith("[ReboundGuard]"))
        self.assertTrue(summarize(base,csv,"core-A")["fixed_inventory"])
        for bad in (base, core.replace("threshold_mib=0","threshold_mib=64"), core+"+ Optional V 1.0\n", core+"[SV] [Lua] - Run LocalMods/Test/init.lua\n",
                    core.replace("Not running any C#", "Running C#"), core.replace("settled=120 ","")):
            with self.assertRaises(ValueError):
                summarize(bad,csv,"core-R")
        keys = runpy.run_path(str(Path(__file__).with_name("report.py")))["CONDITIONS"]
        med = core+"RA_NT_MEDICAL attempted=128 strength=10\n"
        for step in (0,600):
            for key in keys:
                med += f"RA_NT_STATE step={step} key={key} positive=16 sum=160\n"
        self.assertEqual(len(summarize(med,csv,"medical-R")["medical"]["endpoints"][0]), 8)
        for mode in ("stored", "loose"):
            markers = [f"RA_NT_LAYOUT step={step} mode={mode} verified=4096 crates=256\n" for step in (0,600)]
            valid = med+"".join(markers)
            self.assertEqual(summarize(valid,csv,"medical-R",mode)["layout"]["loose_padding"],49)
            for bad in (valid+markers[0], med+markers[1], valid.replace("4096","4095"),
                        med+"".join(reversed(markers)), valid.replace("min=8192","min=8191"),
                        valid.replace("3791 added=4401","3900 added=4292")):
                with self.assertRaises(ValueError):
                    summarize(bad,csv,"medical-R",mode)
            for wrong in (None, "loose" if mode=="stored" else "stored"):
                with self.assertRaises(ValueError):
                    summarize(valid,csv,"medical-R",wrong)
        for bad in (core,med.replace("positive=16","positive=17"),med.replace("sum=160","sum=NaN"),
                    med.replace("lungdamage","bonedamage"),med.replace("step=600 key","step=0 key")):
            with self.assertRaises(ValueError):
                summarize(bad,csv,"medical-R")
        with self.assertRaises(ValueError):
            summarize(med,csv,"core-R")

    def test_physics_summary(self):
        analyze = runpy.run_path(str(Path(__file__).with_name("report.py")))["physics_summary"]
        sample = (data/"stock.csv").read_text()
        rows = ["tick,contacts_before,contacts_after,bodies,step_ns,step_cpu_ns,thread_ns"]
        rows += [f"{i},{47 if i<=50 else 48},49,9653,100,70,200" for i in range(1,601)]
        table = "\n".join(rows)
        result = analyze(sample,table)
        self.assertEqual(result["bands"]["48"]["n"],550)
        self.assertIsNone(result["bands"]["32"]["p99_ms"])
        self.assertEqual(result["total"]["n"],600)
        for bad in (table.replace("1,47","0,47",1),table.replace(",100,70",",100,201"),
                    table.replace(",9653,",",0,"), table.replace(",100,",",100000000000,"),
                    table.replace("contacts_after","estimated"),"\n".join(rows[:-1])):
            with self.assertRaises(ValueError):
                analyze(sample,bad)

    def test_archived_tails(self):
        module = runpy.run_path(str(Path(__file__).with_name('physics_tail.py')))
        runs = dict(module['archive']())
        self.assertEqual(len(runs), 9)
        self.assertEqual(runs['loose8C']['p99_ticks'], [26,356,59,22,240,99,128])
        self.assertEqual(runs['loose8C']['slowest7']['physics_under_half'], 6)
        self.assertEqual(runs['loose8W']['slowest7']['gc_ms'], 652.643)
        import json
        with self.assertRaises(ValueError):
            module['analyze']((data/'loose8C.csv').read_text(), (data/'loose8W.physics.csv').read_text(),
                              json.loads((data/'loose8C.json').read_text()), 'rc-1000-3')

    def test_guard_markers(self):
        check = runpy.run_path(str(Path(__file__).with_name('report.py')))['guard_evidence']
        prefix = 'item spawn event order: '
        fallback = prefix+'original path, unverified method or patch conflict at 3 reason='
        installed = prefix+'installed after six method checks'
        self.assertEqual(check('')['spawn']['state'],'unobserved')
        self.assertEqual(check(installed)['spawn']['state'],'installed')
        for marker in ('missing','unreadable','foreign_patch','fingerprint actual=S'+'B'*64):
            result = check('private '+fallback+marker+'\nlive item dispatch: native (competing map update)')
            self.assertEqual(result['spawn'],dict(state='fallback',index=3,reason=marker.split()[0]))
            self.assertEqual(result['dispatch_map_conflicts'],1)
            self.assertNotIn('private',str(result))
        for bad in ('foreign_patch owner=private','unknown','fingerprint actual=S12','missing\n'+installed):
            with self.assertRaises(ValueError):
                check(fallback+bad)

    def test_phase_summary(self):
        analyze = runpy.run_path(str(Path(__file__).with_name('report.py')))['phase_summary']
        sample = (data/'stock.csv').read_text()
        rows = ['tick,characters_calls,characters_ns,map_calls,map_ns,health_calls,health_ns,effects_calls,effects_ns']
        rows += [f'{i},1,50000,1,12000,16,21000,1,1500' for i in range(1,601)]
        table = '\n'.join(rows)
        result = analyze(sample,table)
        self.assertEqual(result['health']['calls'],9600)
        crew = table.replace('map_calls,map_ns,','').replace(',1,12000,',',')
        self.assertNotIn('map',analyze(sample,crew,'crew-v1'))
        for data_text, mode in ((crew,'inclusive-v1'),(table,'crew-v1'),(table,'unknown')):
            with self.assertRaises(ValueError):
                analyze(sample,data_text,mode)
        self.assertEqual(result['map']['slowest_seven_mean_ms'],0.012)
        for bad in (table.replace('1,1,50000','2,1,50000',1), table.replace(',16,21000',',0,0'),
                    table.replace('12000','99999999999',1),table.replace(',16,21000',',0,21000',1),
                    table.replace('1500','bad',1),table.replace('1500','1500,1',1),'\n'.join(rows[:-1])):
            with self.assertRaises(ValueError):
                analyze(sample,bad)

    def test_build_isolation(self):
        sample = (data/"stock.csv").read_text()
        for label in ("v11541-dev-1000-18","v11541-rc-1000-2","v11541-rc-1000-3","v11541-dev-1000-21"):
            actual = log.replace("v11541-dev-1000-20",label)
            self.assertEqual(summarize(actual,sample,build=label)["ra_build"],label)
            with self.assertRaises(ValueError):
                summarize(actual,sample)
        with self.assertRaises(ValueError):
            summarize(log,sample,build=".*")

    def test_constraint_gate(self):
        check = runpy.run_path(str(Path(__file__).with_name("report.py")))["constraint_evidence"]
        link = "metrics_csv=case_metrics.csv;"
        diag = link+"\nenvironment: role=server; processors=2;"
        gate = diag+"\nlab: native serial constraints; parallel hooks omitted; processors=2"
        installed = diag+"\nnative constraint preparation parallel path installed\nordered parallel velocity solver installed"
        self.assertFalse(check(link,gate)["parallel_hooks_installed"])
        self.assertTrue(check(link,installed)["parallel_hooks_installed"])
        for bad in (diag, gate.replace("=2","=4"), gate.replace("case","other"),
                    gate+"\nordered parallel velocity solver installed", installed+installed):
            with self.assertRaises(ValueError):
                check(link,bad)

    def test_split_hooks(self):
        check = runpy.run_path(str(Path(__file__).with_name("report.py")))["constraint_evidence"]
        link = "metrics_csv=case_metrics.csv;"
        diag = link+"\nenvironment: role=server; processors=2;\n"
        for mode, other in (("preparation", "ordered parallel velocity solver installed"),
                            ("solver", "native constraint preparation parallel path installed")):
            gate = "native serial constraints; omitted="+mode+"; processors=2"
            valid = diag+gate+"\n"+other
            self.assertEqual(check(link,valid)["omitted"], mode)
            for bad in (diag+gate, valid+gate, valid.replace("=2","=4"), valid.replace("=2;","=3;"),
                        valid.replace(mode+";", "unknown;"), valid+other):
                with self.assertRaises(ValueError):
                    check(link,bad)

    def test_cgroup_delta(self):
        delta = runpy.run_path(str(Path(__file__).with_name("report.py")))["cgroup_delta"]
        start = "usage_usec 2\nnr_periods 5\nnr_throttled 0\nthrottled_usec 0"
        end = start.replace("usec 2","usec 9")
        self.assertEqual(delta(start,end)["usage_usec"],7)
        for bad in (start+"\nnr_periods 4", "", start.replace("usec 2","usec 0")):
            with self.assertRaises(ValueError):
                delta(start,bad)

    def test_stack_windows(self):
        stacks = runpy.run_path(str(Path(__file__).with_name("stacks.py")))["summarize"]
        frames = [{"name": n} for n in ("Game.GameMain.Run()", "Game.Item.Update()", "private")]
        events = [dict(type=t, frame=i, at=a) for t,i,a in (
            ("O",0,0), ("O",1,400), ("O",1,900), ("C",1,1200), ("C",1,1500),
            ("O",2,1600), ("C",2,1700), ("C",0,3000))]
        profile = dict(type="evented", unit="milliseconds", startValue=0, endValue=3000, events=events)
        trace = dict(shared=dict(frames=frames), profiles=[profile])
        result = stacks(trace)
        self.assertEqual(result["window"]["inclusive_ms"]["Item.Update"], 1100)
        self.assertEqual(result["last_2s"]["inclusive_ms"]["Item.Update"], 500)
        self.assertNotIn("private", str(result))
        events.pop()
        with self.assertRaises(ValueError):
            stacks(trace)

    def test_arms(self):
        csv = (data/"stock.csv").read_text()
        markers = "[SV] [Lua] - Run LocalMods/3849182288/Lua/Autorun/init.lua\n"
        for point in ("init", "round", "delayed"):
            markers += f"[SV] [Lua] RA_NT_API point={point} legacy=false current=true\n"
        base = "".join(line for line in log.splitlines(True) if not line.startswith("[ReboundGuard]"))
        self.assertTrue(summarize(base+markers, csv, "minimal")["api"]["round"]["current"])
        markers += "RA_NT_FILL before=3884 added=4308 after=8192\nRA_NT_SUPPLIES min=8192 max=8192\n"
        control = base.replace("items=3884", "items=8192") + markers
        candidate = log.replace("items=3884", "items=8192") + markers
        self.assertTrue(summarize(control, csv, "A")["fixed_inventory"])
        self.assertTrue(summarize(candidate, csv, "R")["fixed_inventory"])
        settled = candidate.replace("RA_NT_FILL ", "RA_NT_FILL settled=120 ")
        rows = csv.splitlines()
        rows[12] = "12,3000000000,1000000000,1,1000000"
        rows[37] = "37,10000000,1000000000,999999999,0"
        result = summarize(settled, "\n".join(rows), "R")
        self.assertEqual(result["settle_steps"], 120)
        self.assertEqual(result["slowest"]["tick"], 12)
        self.assertEqual(result["most_allocated"]["tick"], 37)
        self.assertEqual(result["slowest"]["gc_ms"], 100)
        drift = candidate.replace("min=8192", "min=8188")
        self.assertFalse(summarize(drift, csv, "R")["fixed_inventory"])
        for text, arm in ((candidate, "A"), (control, "R"), (control, "minimal"),
                          (candidate, None), (candidate.replace("delayed","init"), "R"),
                          (candidate.replace("4308","4307"), "R"), (candidate + markers, "R")):
            with self.assertRaises(ValueError):
                summarize(text, csv, arm)


if __name__ == "__main__":
    unittest.main()
