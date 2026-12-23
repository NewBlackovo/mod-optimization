using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Linq.Expressions;
using System.Reflection;

// Isolated diagnostic runs only. Read existing game counters and traverse
// the same world lists on both installations. Do not hook either solver.
internal static class ActivitySamples
{
    private struct Snapshot
    {
        internal int Targets, Joints, Contacts, Touching, Awake, Movable;
        internal long Elapsed;
    }

    private static Snapshot[] samples;
    private static Func<int> targets, joints;
    private static Func<IList> bodies;
    private static Func<object> manager;
    private static Func<object,object> head, next;
    private static Func<object,int> contacts;
    private static Func<object,bool> touching, awake, enabled, movable;

    internal static void Configure(int count, Func<int> targetCount, Func<int> jointCount, Type game)
    {
        if (!File.Exists(".ra-isolated-lab") || count <= 0)
            throw new InvalidOperationException("Activity capture requires a private fixed-length run");
        samples = new Snapshot[count];
        targets = targetCount;
        joints = jointCount;
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        var world = Expression.MakeMemberAccess(null, (MemberInfo)game.GetProperty("World",flags) ?? game.GetField("World",flags));
        var list = Expression.PropertyOrField(world, "BodyList");
        bodies = Expression.Lambda<Func<IList>>(Expression.Convert(list,typeof(IList))).Compile();
        var body = list.Type.GetGenericArguments()[0];
        awake = Reader<bool>(body,"Awake");
        enabled = Reader<bool>(body,"Enabled");
        var obj = Expression.Parameter(typeof(object));
        var kind = Expression.PropertyOrField(Expression.Convert(obj,body),"BodyType");
        movable = Expression.Lambda<Func<object,bool>>(
            Expression.NotEqual(kind,Expression.Constant(Enum.Parse(kind.Type,"Static"))),obj).Compile();
        var cm = Expression.PropertyOrField(world,"ContactManager");
        manager = Expression.Lambda<Func<object>>(cm).Compile();
        contacts = Reader<int>(cm.Type,"ContactCount");
        head = Reader<object>(cm.Type,"ContactList");
        // The sentinel is a ContactListHead. Next yields a base Contact.
        var contact = Expression.PropertyOrField(Expression.PropertyOrField(cm,"ContactList"),"Next").Type;
        next = Reader<object>(contact,"Next");
        touching = Reader<bool>(contact,"IsTouching");
        Console.WriteLine("RA_ACTIVITY enabled");
    }

    private static Func<object,T> Reader<T>(Type type, string name)
    {
        var obj = Expression.Parameter(typeof(object));
        var member = Expression.PropertyOrField(Expression.Convert(obj,type),name);
        return Expression.Lambda<Func<object,T>>(member,obj).Compile();
    }

    internal static void Capture(int index)
    {
        if (samples == null) return;
        long start = Stopwatch.GetTimestamp();
        ref var row = ref samples[index];
        row = default; // The end of the warm-up also uses slot zero.
        row.Targets = targets();
        row.Joints = joints();
        var list = bodies();
        for (int i=0; i<list.Count; ++i)
        {
            object b = list[i];
            if (!awake(b) || !enabled(b)) continue;
            ++row.Awake;
            if (movable(b)) ++row.Movable;
        }
        var cm = manager();
        row.Contacts = contacts(cm);
        var sentinel = head(cm);
        int visited = 0;
        for (var c = next(sentinel); c != sentinel; c = next(c))
        {
            if (++visited > row.Contacts) throw new InvalidOperationException("Invalid contact list");
            if (touching(c)) ++row.Touching;
        }
        if (visited != row.Contacts) throw new InvalidOperationException("Contact count changed");
        row.Elapsed = Stopwatch.GetTimestamp() - start;
    }

    internal static void Save(string path)
    {
        if (samples == null) return;
        using var file = new StreamWriter(path);
        file.WriteLine("tick,targets,joints,contacts,touching,awake,movable,probe_ns");
        for (int i=0;i<samples.Length;i++)
        {
            var r = samples[i];
            long ns = (long)(1e9*r.Elapsed/Stopwatch.Frequency);
            file.WriteLine(FormattableString.Invariant($"{i+1},{r.Targets},{r.Joints},{r.Contacts},{r.Touching},{r.Awake},{r.Movable},{ns}"));
        }
    }
}
