#if !CLIENT
using System.Collections.Immutable;
using System.Diagnostics;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using Rule = Barotrauma.CharacterParams.TargetParams;

static partial class Program
{
    private static int tagCallbacks;
    private static void CountTag() { tagCallbacks++; }
    private sealed class OtherEquality : IEqualityComparer<Identifier>
    {
        public bool Equals(Identifier x, Identifier y) => x.Equals(y);
        public int GetHashCode(Identifier x) => x.GetHashCode();
    }

    private static Rule NewTagRule(Identifier tag)
    {
        var rule = Stub<Rule>();
        Set(rule,"Tag",tag);
        return rule;
    }

    private static AITarget TagTarget(ItemPrefab prefab, HashSet<Identifier> live)
    {
        var target = Stub<AITarget>();
        var item = Stub<Item>();
        Set(item,"Prefab",prefab);
        Set(item,"tags",live);
        Set(item,"componentsByType",new Dictionary<Type,List<ItemComponent>>());
        Set(target,"entity",item);
        return target;
    }

    private static long TagMetric(string name) =>
        (long)AccessTools.Field(Module("ItemTagScreen"),name).GetValue(null);

    private static void TagScreenChecks()
    {
        Switch("LabItemTagScreen",true);
        var screen = "ItemTagScreen";
        Call(screen,"Install");
        Expect(!Ready(screen), "screen needs audited rule hook");
        Switch("LabItemTargetRules",true);
        Install("ItemTargetRules");
        Call(screen,"Install");
        Expect(Ready(screen),"screen was not admitted");
        var query = AccessTools.Method(typeof(EnemyAIController),"GetTargetingTags").CreateDelegate<SelectTags>();
        var ai = Stub<EnemyAIController>();
        var config = Stub<CharacterParams.AIParams>();
        Set(ai,"_aiParams",config);
        var output = new List<Identifier>();
        Set(ai,"_targetingTags",output);
        var rules = new List<Rule>();
        Set(config,"targets",rules);
        var random = new Random(200313);
        var ids = Enumerable.Range(0,128).Select(i=>("key"+i).ToIdentifier()).ToArray();
        for (int i=0;i<22;i++) rules.Add(NewTagRule(ids[i]));
        var live = new HashSet<Identifier>();
        var prefab = Stub<ItemPrefab>();
        Set(prefab,"tags",ImmutableHashSet<Identifier>.Empty);
        var target = TagTarget(prefab,live);
        var item = (Item)target.Entity;
        int total = 0;
        void Match(bool fast=true)
        {
            long queries = TagMetric("Queries");
            var expected = rules.Where(r=>item.HasTag(r.Tag)).Select(r=>r.Tag.Value).ToArray();
            var actual = query(ai,target);
            Expect(ReferenceEquals(output,actual) && actual.Select(id=>id.Value).SequenceEqual(expected),
                "tag filter changed match, duplicate, spelling or order at "+total);
            Expect(TagMetric("Queries")==queries+(fast?1:0), "wrong admission at "+total);
            total++;
        }
        var foreign = new Harmony("ra.tests.foreign.tags");
        try
        {
            Match();
            Expect(TagMetric("Rejected")==22 && TagMetric("Checked")==0,"empty screen");
            // Force a collision independent of the process-randomized hash seed.
            int Key(Identifier id) => id.GetHashCode() & 0x3f3f;
            var clash = Enumerable.Range(0,4097).Select(i=>("collision"+i).ToIdentifier())
                .GroupBy(Key).First(g=>g.Count()>=2).Take(2).ToArray();
            live.Add(clash[0]);
            Set(rules[0],"Tag",clash[1]);
            Match();
            Expect(TagMetric("Checked")>0 && !output.Any(),"hash collision accepted or not tested");
            live.Remove(clash[0]); live.Add(clash[1]); Match();
            Set(rules[1],"Tag",clash[1]); Match();
            Expect(output.Count==2,"duplicate rules");
            live.Clear(); Match();
            live.Add(default); Set(rules[2],"Tag",default(Identifier)); Match();
            live.Add("KEY4".ToIdentifier()); Match();
            for(int i=0;i<4096;i++)
            {
                if ((i%7)==0) live.Clear();
                if (i%5==0) rules.Reverse();
                if (i%9==0)
                {
                    live = new HashSet<Identifier>{ids[random.Next(ids.Length)]};
                    Set(item,"tags",live);
                }
                if (i%3==0) Set(prefab,"tags", ImmutableHashSet.Create(ids[random.Next(ids.Length)],ids[i%16]));
                live.Add(ids[random.Next(ids.Length)]);
                if(i%2==0 && live.Count>0) live.Remove(live.First());
                Set(rules[random.Next(22)],"Tag",ids[random.Next(ids.Length)]);
                Match();
            }
            var custom = new OtherEquality();
            Set(item,"tags",new HashSet<Identifier>(custom){ids[0]}); Match(false);
            Set(item,"tags",new HashSet<Identifier>(ids.Take(20))); Match(false);
            Set(item,"tags",live);
            Set(prefab,"tags",ImmutableHashSet.Create(custom,ids[2])); Match(false);
            Set(prefab,"tags",ids.Take(19).ToImmutableHashSet()); Match(false);
            Set(prefab,"tags",ImmutableHashSet<Identifier>.Empty);
            rules.RemoveRange(7,15); Match(false);
            for (int i=7;i<22;i++) rules.Add(NewTagRule(ids[i]));
            Call(screen,"Clear");
            Expect(AccessTools.Field(Module(screen),"recent").GetValue(null)==null, "round retained tags");
            Match();
            Console.WriteLine($"tag screen cases={total} queries={TagMetric("Queries")} rejected={TagMetric("Rejected")} checked={TagMetric("Checked")}");
            if(Environment.GetEnvironmentVariable("RA_TAG_STUDY")=="1") StudyTags(ai,query,rules,ids);
            Switch("LabItemTagScreen",true);
            rules.Clear();
            for(int i=0;i<22;i++) rules.Add(NewTagRule(ids[i]));
            Match();
            long before=TagMetric("Queries");
            var existing = AccessTools.Method(typeof(Item),"HasTag",new[] {typeof(Identifier)})
                .CreateDelegate<Func<Item,Identifier,bool>>();
            existing(item,ids[0]);
            foreign.Patch(AccessTools.Method(typeof(Item),"HasTag",new[] {typeof(Identifier)}),
                prefix:new HarmonyMethod(typeof(Program),nameof(CountTag)));
            tagCallbacks=0;
            existing(item,ids[0]);
            Console.WriteLine("tag existing delegate sees patch="+tagCallbacks);
            tagCallbacks=0;
            query(ai,target);
            Expect(!Ready(screen) && Ready("ItemTargetRules") && TagMetric("Queries")==before,
                "late HasTag patch did not retire filter independently");
            var calls = tagCallbacks;
            var direct = AccessTools.Method(typeof(Item),"HasTag",new[] {typeof(Identifier)})
                .CreateDelegate<Func<Item,Identifier,bool>>();
            direct(item, ids[0]);
            Console.WriteLine($"tag callback audit: current={calls} direct={tagCallbacks-calls}");
            Expect(calls==rules.Count && tagCallbacks==calls+1,"late callback bypass");
            foreign.UnpatchSelf();
            var wanted=rules.Where(r=>item.HasTag(r.Tag)).Select(r=>r.Tag).ToArray();
            Expect(query(ai,target).SequenceEqual(wanted) && tagCallbacks==calls+1,"unloaded callback retained");
            Console.WriteLine("tag screen foreign callbacks="+calls+" removal=ok");
        }
        finally
        {
            foreign.UnpatchSelf();
            owner.UnpatchSelf();
            Call(screen,"Reset");
            Call("ItemTargetRules","Reset");
            Switch("LabItemTagScreen",false);
            Switch("LabItemTargetRules",false);
        }
        Expect(!Ready(screen) && TagMetric("Queries")==0,"screen reset");
        Console.WriteLine("tag screen checks passed");
    }

    // CPU-only, real GetTargetingTags, including the native component fallback.
    // A is the dev12 List path, B additionally filters negative queries.
    private static void StudyTags(EnemyAIController ai, SelectTags query, List<Rule> rules, Identifier[] ids)
    {
        const int size = 128, repeats = 64;
        foreach (string scenario in new[]{"repeat","mixed","dynamic","dense","short"})
        {
            int count = scenario=="short"?6:22;
            rules.Clear();
            for(int i=0;i<count;i++) rules.Add(NewTagRule(ids[i]));
            var targets = new AITarget[size];
            var shared = Stub<ItemPrefab>();
            for (int i=0;i<size;i++)
            {
                var prefab=scenario=="mixed"?Stub<ItemPrefab>():shared;
                var tags = ids.Skip(scenario=="dense"?0:24+(scenario=="mixed"?i%80:0)).Take(7).ToArray();
                Set(prefab,"tags",tags.ToImmutableHashSet());
                var current = new HashSet<Identifier>(tags);
                if (scenario=="mixed" && i%3==0) current.Add(ids[i%22]);
                if (scenario=="dynamic" && i%4==0) current.Add(ids[i%22]);
                if (scenario=="dense") current.UnionWith(ids.Skip(7).Take(5));
                targets[i]=TagTarget(prefab,current);
            }
            var result = new (long elapsed, long bytes, int matches, long calls, long rejected)[40];
            for (int trial=-8;trial<result.Length;trial++)
            {
                bool screen = ((trial+8)%4) is 1 or 2;
                Switch("LabItemTagScreen",screen);
                long calls = TagMetric("Queries"), rejected=TagMetric("Rejected");
                int matches=0;
                long alloc = GC.GetAllocatedBytesForCurrentThread(), start=Stopwatch.GetTimestamp();
                for (int k=0;k<repeats;k++)
                for (int i=0;i<size;i++)
                {
                    var current=targets[i];
                    if (scenario=="dynamic")
                    {
                        var set=((Item)current.Entity).tags;
                        if ((k&1)==0) set.Add(ids[1]); else set.Remove(ids[1]);
                    }
                    matches+=((List<Identifier>)query(ai,current)).Count;
                }
                long elapsed = Stopwatch.GetTimestamp()-start;
                long bytes = GC.GetAllocatedBytesForCurrentThread()-alloc;
                if(trial>=0) result[trial]=(elapsed,bytes,matches,TagMetric("Queries")-calls,TagMetric("Rejected")-rejected);
            }
            for(int i=0;i<result.Length;i++)
            {
                var r=result[i];
                bool screen = i%4 is 1 or 2;
                Expect(r.matches==result[0].matches && r.calls==(screen && count>=12 && scenario!="dense" ? size*repeats : 0),
                    "unmatched tag trial "+scenario);
                Console.WriteLine($"tag_trial,{scenario},{i},{(screen?"B":"A")},{size*repeats},{r.elapsed},{Stopwatch.Frequency},{r.bytes},{r.matches},{r.calls},{r.rejected}");
            }
        }
    }
}
#endif
