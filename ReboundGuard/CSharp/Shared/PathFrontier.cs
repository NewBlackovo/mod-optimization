using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading;
using Barotrauma;
using HarmonyLib;

namespace ReboundGuard
{
    // Optimize only the inner A* enumeration. Never cache paths, costs,
    // visibility, water, fire, door permissions, gap width or AI decisions.
    // Native considers the LAST equal-cost candidate in the source list.
    // A priority queue or insertion-order frontier need not agree.
    internal static class PathFrontier
    {
        internal static bool Installed;
        private static bool rewritten;
        internal static long Calls => requests;
        internal static long Hits => indexed - changes;
        internal static long Fallbacks => Calls - Hits;
        internal static void ReleaseRound() => RoundRetention.Detach(graphs);
        private static FeatureGate gate;
        private static MethodInfo nativePenalty;
        private static MethodInfo owner;
        private static AccessTools.FieldRef<List<PathNode>,int> Revision;
        private static AccessTools.FieldRef<PathFinder,List<PathNode>> Nodes;
        private static readonly ConditionalWeakTable<List<PathNode>,Index> graphs = new();
        private static long requests, indexed, rebuilt, scans, candidates, skipped, filters, changes, nativeFilters, adjacent;
        private static string reason="not installed";

        private sealed class Index
        {
            internal readonly Dictionary<PathNode,int> Rank = new(ReferenceEqualityComparer.Instance);
            internal readonly List<PathNode> Open = new(16);
            internal readonly List<int> Order = new(16);
            internal List<PathNode> Source;
            internal int Version, Generation;
            internal bool Valid;

            internal bool Initialize(List<PathNode> source, PathNode first)
            {
                if (!Valid || Version!=Revision(source) || Rank.Count!=source.Count)
                {
                    Valid=false;
                    Rank.Clear();
                    Version=Revision(source);
                    for (int i=0;i<source.Count;i++)
                        if (source[i]==null || !Rank.TryAdd(source[i],i)) return false;
                    rebuilt++;
                    Valid=true;
                }
                Source=source;
                Open.Clear();
                Order.Clear();
                return Change(first);
            }

            internal bool Change(PathNode node)
            {
                if (!Rank.TryGetValue(node,out int rank) || rank>=Source.Count || !ReferenceEquals(Source[rank],node))
                {
                    Valid=false;
                    return false;
                }
                int left=0, right=Open.Count;
                while (left<right)
                {
                    int middle=(left+right)>>1;
                    if (Order[middle]<rank) left=middle+1;
                    else right=middle;
                }
                bool present=left<Open.Count && Order[left]==rank;
                if (node.state==1)
                {
                    if (present) return ReferenceEquals(Open[left],node);
                    if (Open.Count>=128) return false;
                    Open.Insert(left,node);
                    Order.Insert(left,rank);
                }
                else if (present)
                {
                    Open.RemoveAt(left);
                    Order.RemoveAt(left);
                }
                return true;
            }
        }

        // Local to each invocation, including recursive searches on one graph.
        private struct Search
        {
            internal Index Graph;
            internal int Generation;
            internal PathFinder.GetNodePenaltyHandler Penalty;
            internal void Stop()
            {
                if (Graph!=null) changes++;
                Graph=null;
            }
        }

        internal static void Install(Harmony harmony)
        {
            if (!Settings.Wanted(Settings.IndexPathFrontier)) return;
            var find=AccessTools.DeclaredMethod(typeof(PathFinder),"FindPath",new[]{
                typeof(PathNode),typeof(PathNode),typeof(Func<PathNode,bool>),typeof(string),typeof(float),typeof(float)});
            var cost=AccessTools.DeclaredMethod(typeof(PathFinder),"<FindPath>g__CalculateNodeCost|20_0");
            nativePenalty=AccessTools.DeclaredMethod(typeof(IndoorsSteeringManager),"GetNodePenalty");
            var single=AccessTools.DeclaredMethod(typeof(IndoorsSteeringManager),"GetSingleNodePenalty");
            var gap=AccessTools.PropertyGetter(typeof(WayPoint),"ConnectedGap");
            var hull=AccessTools.PropertyGetter(typeof(WayPoint),"CurrentHull");
            var fits=AccessTools.Method(typeof(Gap),"CanFitThrough");
            var size=AccessTools.PropertyGetter(typeof(Gap),"Size");
            bool audited=(FeatureGate.Audited(find,"S2A41DE35EC6B376482E2C850303C90150EFA96D98C21CBF9DF5BB64CBF8FEA83")
                || Linux11540.Match(find,"S773BE4083A3BA099EDC00E166845711F4E4DA7B5F09BFBB5A611FF6CD1068F5E"))
                && FeatureGate.Audited(cost,"S00627E21C138B3D8E69719E20BD8D65F2EA66DFAE09C64AB7296699E10231B0F")
                && (FeatureGate.Audited(nativePenalty,"S5FD76AEA803D3426AD60D14174C63DEEFD52A4250A1D9B90D80A7DB11FE9579D")
                    || Linux11540.Match(nativePenalty,"SAD07B6D886C9A9DDC99A715BAE64BD1DA71AF688BC23A7E1C41667EACA7A2382"))
                && FeatureGate.Audited(single,"SCF36AC5196CF9E0974510B6BB38C6C17A4FF1A01B0394604E6C4C1FB0633D05A")
                && FeatureGate.Audited(gap,"SB81419BDD6734DA4371D2359DF6F859CF11707D35DE7A211BF8C2FBD1F42ADE6")
                && FeatureGate.Audited(hull,"SCAB3B2A6CF530E70AA94FB2DB969DD7B7DCBF9D1DA41A3A1586640539DB5A350")
                && FeatureGate.Audited(fits,"S24CE69B16A248CCCC4C20B1463B3D6FD06043E573294E07ED3CA6A29206F96E5")
                && FeatureGate.Audited(size,"SAEB7E37D96DAEFB42BFF684F666930D64C86615BDD93B390C34EE6DC0E1D3BF5");
            gate=FeatureGate.Prepare("path frontier",audited,find,cost,nativePenalty,single,gap,hull,fits,size);
            if (gate==null) { reason=audited?"foreign dependency":"version / IL"; return; }
            Revision=AccessTools.FieldRefAccess<List<PathNode>,int>("_version");
            Nodes=AccessTools.FieldRefAccess<PathFinder,List<PathNode>>("nodes");
            owner=AccessTools.PropertyGetter(typeof(Entity),"Submarine");
            rewritten=false;
            harmony.Patch(find,transpiler:new HarmonyMethod(typeof(PathFrontier),nameof(Rewrite)));
            if (!rewritten) { reason="IL shape"; return; }
            gate.Activate(active => {Installed=active; reason=active?"ready":"retired";});
        }

        private static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
        {
            // Harmony can rebuild this method when another mod adds a transpiler.
            // A changed stack shape must leave that mod's IL intact.
            var original=new List<CodeInstruction>(instructions);
            var code=new List<CodeInstruction>(original);
            IEnumerable<CodeInstruction> Incompatible()
            {
                rewritten=false;
                gate?.Retire("path search IL changed");
                return original;
            }
            var state=AccessTools.Field(typeof(PathNode),nameof(PathNode.state));
            var field=AccessTools.Field(typeof(PathFinder),"nodes");
            var begin=AccessTools.Method(typeof(PathFrontier),nameof(Begin));
            var mark=AccessTools.Method(typeof(PathFrontier),nameof(Mark));
            var select=AccessTools.Method(typeof(PathFrontier),nameof(Select));
            var search=generator.DeclareLocal(typeof(Search));
            int writes=0, lists=0;
            for (int i=0;i<code.Count;i++)
            {
                var op=code[i];
                if (op.opcode==OpCodes.Stfld && Equals(op.operand,state))
                {
                    writes++;
                    if (writes==2)
                    {
                        if (code[i-1].opcode!=OpCodes.Ldc_I4_1) return Incompatible();
                        code.InsertRange(i+1,new[]{
                            new CodeInstruction(OpCodes.Ldarg_0),new CodeInstruction(OpCodes.Ldarg_1),
                            new CodeInstruction(OpCodes.Ldarg_2),new CodeInstruction(OpCodes.Ldarg_3),new CodeInstruction(OpCodes.Call,begin),
                            new CodeInstruction(OpCodes.Stloc,search)});
                        i+=6;
                    }
                    else if (writes>2)
                    {
                        // Keep every original store, then observe its exact node.
                        if (op.labels.Count!=0 || code[i-1].labels.Count!=0 ||
                            code[i-1].opcode!=(writes==3?OpCodes.Ldc_I4_2:writes==5?OpCodes.Ldc_I4_M1:OpCodes.Ldc_I4_1))
                            return Incompatible();
                        code.Insert(i-1,new CodeInstruction(OpCodes.Dup));
                        code.InsertRange(i+2,new[]{new CodeInstruction(OpCodes.Ldloca,search),new CodeInstruction(OpCodes.Call,mark)});
                        i+=3;
                    }
                }
                else if (op.opcode==OpCodes.Ldfld && Equals(op.operand,field) && ++lists==2)
                {
                    if (writes!=2) return Incompatible();
                    code.InsertRange(i+1,new[]{new CodeInstruction(OpCodes.Ldarg_0),
                        new CodeInstruction(OpCodes.Ldloca,search),new CodeInstruction(OpCodes.Call,select)});
                    i+=3;
                }
            }
            if (writes!=6 || lists!=3) return Incompatible();
            rewritten=true;
            return code;
        }

        // GoTo, FindBestHull, Idle and FindSuitableContainer pass game-owned
        // predicates. Only accept the three exact pure bodies we inspected.
        // Leave every native predicate invocation and its order intact.
        private static bool PureFilter(Func<PathNode,bool> filter)
        {
            var method=filter.Method;
            if (method.Module!=typeof(PathFinder).Module || filter.Target?.GetType()!=method.DeclaringType ||
                filter.GetInvocationList().Length!=1 || PatchSafety.HasForeignPatch(method)) return false;
            switch (SemanticFingerprint.Of(method))
            {
                case "SC1AE378324310FDAB9A1DF2D4339F849B41528222E14D311C7D9DB3AE597E5AA": // CurrentHull != null
                    return true;
                case "SC4ADB6F8420539575CA7A27FD321DD495F5824B6358E1A4BFDD38C9B7D45E4FD": // Submarine == null
                case "S361CB13E27874FDEA9D3086C5C5E86FBCF846BA52A13D2AD7F9E77F755CFEBB2": // on a sub or in a ruin
                    return FeatureGate.Audited(owner,"S230B77B2513588669F103B29F025B53D325098B39F52F70E6BE5289167759219")
                        && !PatchSafety.HasForeignPatch(owner);
                default:
                    return false;
            }
        }

        private static Search Begin(PathFinder finder, PathNode first, PathNode last, Func<PathNode,bool> filter)
        {
            if (!Installed || Thread.CurrentThread!=GameMain.MainThread) return default;
            var list=Nodes(finder);
            graphs.TryGetValue(list,out var g);
            if (g!=null) g.Generation++;
            if (!Settings.IndexPathFrontier) return default;
            requests++;
            if (list.Count<96 || list.Count>16384) return default;
            // A direct neighbour rarely amortizes even the Harmony owner check.
            // Let vanilla decide whether the edge actually works.
            var links=first.connections;
            if (links!=null && links.Count<=16)
                for (int i=0;i<links.Count;i++)
                    if (ReferenceEquals(links[i],last)) { adjacent++; return default; }
            if (!gate.Allow(true)) return default;
            var penalty=finder.GetNodePenalty;
            if ((filter!=null && !PureFilter(filter)) || (penalty!=null && (penalty.Method!=nativePenalty ||
                penalty.Target?.GetType()!=typeof(IndoorsSteeringManager) || penalty.GetInvocationList().Length!=1)))
            {
                filters++;
                return default;
            }
            if (g==null) g=graphs.GetValue(list,_=>new Index());
            if (!g.Initialize(list,first)) return default;
            if (filter!=null) nativeFilters++;
            indexed++;
            return new Search { Graph=g, Generation=g.Generation, Penalty=penalty };
        }

        private static void Mark(PathNode node, ref Search search)
        {
            var g=search.Graph;
            if (g!=null && (g.Generation!=search.Generation || !g.Change(node))) search.Stop();
        }

        private static List<PathNode> Select(List<PathNode> source, PathFinder finder, ref Search search)
        {
            var g=search.Graph;
            if (g==null) return source;
            if (g.Generation!=search.Generation || !ReferenceEquals(source,g.Source) || Revision(source)!=g.Version ||
                !ReferenceEquals(search.Penalty,finder.GetNodePenalty) || !Installed || !Settings.IndexPathFrontier)
            {
                search.Stop();
                return source;
            }
            scans++;
            candidates+=g.Open.Count;
            skipped+=source.Count-g.Open.Count;
            return g.Open;
        }

        internal static string Report() =>
            $"PathFrontier enabled={Settings.IndexPathFrontier} installed={Installed} reason={reason} indexed={Hits}/{Calls} fallback={Fallbacks} rebuilt={rebuilt} adjacent={adjacent} nativeFilters={nativeFilters} custom={filters} abandoned={changes} scans={scans} candidates={candidates} eliminated={skipped}";

        internal static void Reset()
        {
            ReleaseRound();
            Installed=false;
            gate=null;
            reason="not installed";
            requests=indexed=rebuilt=scans=candidates=skipped=filters=changes=nativeFilters=adjacent=0;
        }
    }
}
