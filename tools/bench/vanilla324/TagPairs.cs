using System;
using System.IO;
using System.Linq.Expressions;
using System.Reflection;

// Private lab only. One full run retains the same dev12 patches and changes
// only the optional tag screen. Counters share the interval timer's boundaries.
internal static class TagPairs
{
    private struct Mark
    {
        internal long Queries, Rejected, Checked, Lists, Scans;
    }
    private static Mark[] marks;
    private static Func<long> queries, rejected, checkedRules, lists, scans;
    private static Action<bool> set;
    private static bool reverse;
    private static string order;
    private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
    internal static bool Enabled => marks != null;
    internal static void Configure(int ticks, int warmup, bool ablate)
    {
        var mode = Environment.GetEnvironmentVariable("RA_TAG_PAIRS");
        if (string.IsNullOrEmpty(mode) || mode == "0") return;
        if ((mode != "ABBA" && mode != "BAAB") || ablate || warmup < 32 || ticks < 32 ||
            ticks % 32 != 0 || !File.Exists(".ra-isolated-lab"))
            throw new ArgumentException("tag pairs require a private, warmed, balanced run");
        reverse = mode == "BAAB";
        order = reverse ? "BAABABBA" : "ABBABAAB";
        marks = new Mark[ticks+1];
    }
    internal static void Bind()
    {
        if (!Enabled) return;
        var mod = AppDomain.CurrentDomain.GetData("ReboundGuard.ActiveInstance").GetType().Assembly;
        Type Find(string name) => mod.GetType("ReboundGuard."+name,true);
        Func<long> Read(string name, string key)
        {
            var type = Find(name);
            if (!(bool)type.GetField("Installed", Flags).GetValue(null))
                throw new InvalidOperationException("missing feature "+name);
            return Expression.Lambda<Func<long>>(Expression.Field(null,type.GetField(key,Flags))).Compile();
        }
        var settings = Find("Settings");
        foreach (var name in new[]{"LabCandidateLocals","LabItemTargetRules","LabItemTagScreen"})
            if (!(bool)settings.GetField(name,Flags).GetValue(null))
                throw new InvalidOperationException("required setting "+name);
        var argument = Expression.Parameter(typeof(bool));
        var target = Expression.Field(null, settings.GetField("LabItemTagScreen",Flags));
        set = Expression.Lambda<Action<bool>>(Expression.Assign(target,argument),argument).Compile();
        queries = Read("ItemTagScreen","Queries");
        rejected = Read("ItemTagScreen","Rejected");
        checkedRules = Read("ItemTagScreen","Checked");
        lists = Read("ItemTargetRules","Scans");
        scans = Read("CandidateLocals","Scans");
        Console.WriteLine("RA_TAG_PAIRS order="+order);
    }
    internal static void Sample(int index, int remaining)
    {
        if (!Enabled) return;
        marks[index] = new Mark { Queries=queries(), Rejected=rejected(), Checked=checkedRules(),
            Lists=lists(), Scans=scans() };
        if (index == marks.Length-1) return;
        int block = remaining > 0 && index==0 ? remaining/4 : index/4;
        set(order[block%8]=='B');
    }
    internal static void Save(string file)
    {
        if (!Enabled) return;
        set(true);
        using var output = new StreamWriter(file);
        output.WriteLine("tick,arm,queries,rejected,checked,lists,scans");
        for (int i=1;i<marks.Length;i++)
        {
            var a = marks[i-1];
            var b = marks[i];
            char arm = order[(i-1)/4%8];
            output.WriteLine(FormattableString.Invariant($"{i},{arm},{b.Queries-a.Queries},{b.Rejected-a.Rejected},{b.Checked-a.Checked},{b.Lists-a.Lists},{b.Scans-a.Scans}"));
        }
    }
}
