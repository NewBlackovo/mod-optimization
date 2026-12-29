#if !CLIENT
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using System.Collections.Immutable;
using Rule = Barotrauma.CharacterParams.TargetParams;

static partial class Program
{
    private delegate IEnumerable<Identifier> SelectTags(EnemyAIController ai, AITarget target);
    private delegate bool ChooseRule(CharacterParams.AIParams config, IEnumerable<Identifier> tags, out Rule rule);
    private static void NoChange() { }
    private static List<AITarget> visits;
    private static Action reenter;
    private static void Visit(AITarget __instance)
    {
        visits.Add(__instance);
        var action = reenter;
        reenter = null;
        action?.Invoke();
    }
    private static void EnemyChecks(string micro = null)
    {
        var ai = Stub<EnemyAIController>();
        var actor = Stub<AICharacter>();
        Set(ai, "Character", actor);
        var anim = Stub<FishAnimController>();
        Set(anim, "_ragdollParams", Stub<FishRagdollParams>());
        Set(actor, "AnimController", anim);
        var config = Stub<CharacterParams.AIParams>();
        Set(ai, "_aiParams", config);
        var list = new List<Rule>();
        Set(config, "targets", list);
        var output = new List<Identifier>();
        Set(ai, "_targetingTags", output);
        var item = Stub<Item>();
        var prefab = Stub<ItemPrefab>();
        Set(item, "Prefab", prefab);
        var tags = new HashSet<Identifier>();
        Set(item, "tags", tags);
        var components = new Dictionary<Type,List<ItemComponent>>();
        Set(item, "componentsByType", components);
        var target = Stub<AITarget>();
        Set(target, "entity", item);
        var ids = Enumerable.Range(0, 12).Select(i => ("tag" + i).ToIdentifier()).ToArray();
        for (int i=0; i<24; i++)
        {
            var rule = Stub<Rule>();
            Set(rule, "Tag", ids[i%ids.Length]);
            list.Add(rule);
        }
        var read = AccessTools.Method(typeof(EnemyAIController), "GetTargetingTags");
        var update = AccessTools.Method(typeof(EnemyAIController), "UpdateTargets");
        if (micro != null)
        {
            tags.Add(ids[0]);
            Set(prefab, "tags", ImmutableHashSet.Create(ids[1]));
            ScanMicro(micro, ai, target, read, update);
            return;
        }
        void Run(bool fast)
        {
            var query = read.CreateDelegate<SelectTags>();
            var random = new Random(421);
            for (int i=0; i<1024; i++)
            {
                tags.Clear();
                tags.Add(ids[i%ids.Length]);
                var fixedTag = ids[random.Next(ids.Length)];
                Set(prefab, "tags", ImmutableHashSet.Create(fixedTag));
                if (i%3==0) list.Reverse();
                Set(list[0], "Tag", ids[random.Next(ids.Length)]);
                var result = query(ai, target);
                Expect(ReferenceEquals(result,output) &&
                       result.SequenceEqual(list.Where(x=>item.HasTag(x.Tag)).Select(x=>x.Tag)), "item tag order");
            }
            long start = GC.GetAllocatedBytesForCurrentThread();
            for (int i=0; i<8192; ++i) query(ai, target);
            Console.WriteLine($"enemy item fast={fast} bytes={GC.GetAllocatedBytesForCurrentThread()-start}");
            tags.Clear();
            Set(prefab, "tags", ImmutableHashSet<Identifier>.Empty);
            components.Clear();
            Expect(!query(ai, target).Any(), "no rule or component");
            components[typeof(Door)] = new List<ItemComponent>{Stub<Door>()};
            components[typeof(Sonar)] = new List<ItemComponent>{Stub<Sonar>()};
            Expect(query(ai, target).SequenceEqual(new[]{Tags.Sonar, Tags.Door}), "sonar then door");
            tags.Add(list[0].Tag);
            Expect(query(ai, target).SequenceEqual(list.Where(x=>item.HasTag(x.Tag)).Select(x=>x.Tag)),
                "explicit tag suppresses component fallback");
            Expect(!query(ai, null).Any(), "clear output for null target");
        }
        Run(false);
        Switch("LabItemTargetRules", true);
        Switch("LabCandidateLocals", true);
        Install("ItemTargetRules");
        Install("CandidateLocals");
        Run(true);
        long Calls(string name) => (long)AccessTools.Field(Module(name), "Scans").GetValue(null);
        Expect(Calls("ItemTargetRules")==9219, "item fast path not reached");
        var scanRules = AccessTools.Method(Module("ItemTargetRules"), "Scan")
            .CreateDelegate<Func<IEnumerable<Rule>, Item, List<Identifier>, bool>>();
        var begin = AccessTools.Method(Module("CandidateLocals"), "Begin").CreateDelegate<Func<bool>>();
        var previousTags = output.ToArray();
        Expect(!scanRules(list.ToArray(), item, output) && !scanRules(null, item, output) &&
               !scanRules(new AlternateRules(list), item, output), "foreign or missing rule source");
        // Exercise admission only. Never update a live game object from a test worker.
        bool rejected = false;
        var worker = new System.Threading.Thread(() => rejected = !begin() && !scanRules(list, item, output));
        worker.Start();
        worker.Join();
        Expect(rejected && output.SequenceEqual(previousTags) && Calls("CandidateLocals")==0 &&
               Calls("ItemTargetRules")==9219, "non-main or unsupported query changed state");
        var saved = AITarget.List;
        try
        {
            AITarget.List = Enumerable.Range(0, 512).Select(_=>Stub<AITarget>()).ToList();
            var scan = update.CreateDelegate<Action<EnemyAIController>>();
            long Measure(bool fast)
            {
                Switch("LabCandidateLocals",fast);
                for (int i=0; i<20; i++) scan(ai);
                long start = GC.GetAllocatedBytesForCurrentThread();
                for (int i=0; i<128; i++) scan(ai);
                Expect(ai.SelectedAiTarget==null, "ignored target selected");
                return GC.GetAllocatedBytesForCurrentThread()-start;
            }
            long off=Measure(false), on=Measure(true);
            Console.WriteLine($"enemy captures off={off} on={on}");
            Expect(on<off && Calls("CandidateLocals")==148, "candidate allocation");
            var other = new Harmony("ra.tests.foreign.enemy");
            try
            {
                other.Patch(AccessTools.Method(typeof(AITarget), "ShouldBeIgnored"),
                            prefix:new HarmonyMethod(typeof(Program), nameof(Visit)));
                visits = new List<AITarget>();
                reenter = () => scan(ai);
                scan(ai);
                var order = AITarget.List.Take(1).Concat(AITarget.List).Concat(AITarget.List.Skip(1));
                Expect(visits.SequenceEqual(order) && Calls("CandidateLocals")==150, "nested visit order");
                Switch("LabCandidateLocals",false);
                visits.Clear();
                scan(ai);
                Expect(visits.SequenceEqual(AITarget.List) && Calls("CandidateLocals")==150, "switch off");
                // Replay identical inputs through all four arms, including duplicate
                // references and a nested scan in the middle of enumeration.
                // Compare actual rule identity, not just an equal-looking tag.
                // The selected rule is an input to AI decisions, not a world entity.
                Switch("FastAiTargetPriority", true);
                Install("AiTargetPriorityFastPath");
                var priority = AccessTools.Method(typeof(CharacterParams.AIParams),
                    "TryGetHighestPriorityTarget", new[]{ typeof(IEnumerable<Identifier>), typeof(Rule).MakeByRefType() })
                    .CreateDelegate<ChooseRule>();
                var priorityCounter = AccessTools.Field(Module("AiTargetPriorityFastPath"), "byTags");
                int nonempty = 0, ties = 0;
                var pool = AITarget.List.ToArray();
                var rng = new Random(12917);
                var select = read.CreateDelegate<SelectTags>();
                long fastItems = Calls("ItemTargetRules");
                long fastScans = Calls("CandidateLocals");
                for (int trial = 0; trial < 256; trial++)
                {
                    int size = 1 + rng.Next(127);
                    AITarget.List = Enumerable.Range(0, size).Select(_ => pool[rng.Next(16)]).ToList();
                    if (trial % 8 == 0) AITarget.List.Reverse();
                    tags.Clear();
                    tags.Add(ids[rng.Next(ids.Length)]);
                    Set(prefab, "tags", ImmutableHashSet.Create(ids[rng.Next(ids.Length)]));
                    if (trial % 3 == 0) list.Reverse();
                    Set(list[0], "Tag", ids[rng.Next(ids.Length)]);
                    for (int j = 0; j < list.Count; j++)
                        Set(list[j], "Priority", trial % 2 == 0 ? 1f : (float)rng.Next(5));
                    Identifier[] baseline = null;
                    Rule winner = null;
                    int nestedAt = rng.Next(size);
                    var expected = AITarget.List.ToList();
                    expected.InsertRange(nestedAt + 1, AITarget.List);
                    foreach (char arm in "ABCD")
                    {
                        bool local = arm == 'B' || arm == 'D';
                        bool rules = arm == 'C' || arm == 'D';
                        Switch("LabCandidateLocals", local);
                        Switch("LabItemTargetRules", rules);
                        var result = select(ai, target);
                        baseline ??= result.ToArray();
                        Expect(ReferenceEquals(result, output) && result.SequenceEqual(baseline),
                               "tag output or order changed in " + arm);
                        Switch("FastAiTargetPriority", false);
                        bool found = priority(config, result, out var native);
                        Switch("FastAiTargetPriority", true);
                        bool fastFound = priority(config, result, out var chosen);
                        Expect(found == fastFound && ReferenceEquals(chosen, native), "priority result changed");
                        if (arm == 'A')
                        {
                            winner = native;
                            if (found) nonempty++;
                            var matches = list.Where(r => baseline.Contains(r.Tag)).OrderByDescending(r => r.Priority).ToArray();
                            Expect(ReferenceEquals(winner, matches.FirstOrDefault()), "priority or first match");
                            if (matches.Length > 1 && matches[0].Priority == matches[1].Priority) ties++;
                        }
                        Expect(ReferenceEquals(chosen, winner), "arm changed selected rule");
                        visits.Clear();
                        void OnVisit()
                        {
                            if (visits.Count == nestedAt + 1) scan(ai);
                            else reenter = OnVisit;
                        }
                        reenter = OnVisit;
                        scan(ai);
                        Expect(reenter == null && visits.SequenceEqual(expected) && ai.SelectedAiTarget == null,
                               "ignored target trace changed in " + arm);
                        if (local) fastScans += 2;
                        if (rules) fastItems++;
                        Expect(Calls("CandidateLocals") == fastScans && Calls("ItemTargetRules") == fastItems,
                               "unexpected path in " + arm);
                    }
                }
                Expect(nonempty > 0 && ties > 0 && Convert.ToInt64(priorityCounter.GetValue(null)) == 1024,
                       "priority checks did not run");
                Console.WriteLine($"priority inputs=256 positive={nonempty} ties={ties} comparisons=1024");
                Console.WriteLine("enemy four-arm replay inputs=256 traces=1024 nested=1024");
                Switch("LabCandidateLocals",true);
                other.Patch(update, postfix:new HarmonyMethod(typeof(Program), nameof(NoChange)));
                var watched = update.CreateDelegate<Action<EnemyAIController>>();
                watched(ai);
                Expect(!Ready("CandidateLocals") && Ready("ItemTargetRules"), "independent retirement");
                other.Patch(read, postfix:new HarmonyMethod(typeof(Program), nameof(NoChange)));
                Call("FeatureGate","Refresh");
                Expect(!Ready("ItemTargetRules"), "item retirement");
                Run(false);
                Expect(Calls("ItemTargetRules")==fastItems, "late patch fallback");
            }
            finally { other.UnpatchSelf(); visits=null; reenter=null; }
        }
        finally { AITarget.List = saved; }
        owner.UnpatchSelf();
        Call("AiTargetPriorityFastPath", "Reset");
        foreach (var name in new[]{"CandidateLocals","ItemTargetRules"}) Call(name, "Reset");
        Switch("LabItemTargetRules",false);
        Switch("LabCandidateLocals",false);
        Expect(!Ready("ItemTargetRules") && Calls("ItemTargetRules")==0 && Calls("CandidateLocals")==0, "enemy reset");
        Console.WriteLine("enemy checks passed");
    }

    private sealed class AlternateRules : List<Rule>
    {
        public AlternateRules(IEnumerable<Rule> rules) : base(rules) { }
    }
}
#endif
