// Offline verification only. Runs the original search on a synthetic ID table,
// never initializes the game, never touches a saved world or a live server.
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Barotrauma;
using HarmonyLib;
using Path = System.IO.Path;
#if CLIENT
[assembly:IgnoresAccessChecksTo("Barotrauma")]
#else
[assembly:IgnoresAccessChecksTo("DedicatedServer")]
#endif
static partial class Program
{
    static Assembly mod;
    static Harmony owner;
    static Type Module(string name) => mod.GetType("ReboundGuard."+name,true);
    static void Ensure(bool ok,string message) { if (!ok) throw new Exception(message); }
    static object Read(string module,string field) => AccessTools.Field(Module(module),field).GetValue(null);
    static T Stub<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
    static void Main(string[] args)
    {
        AssemblyLoadContext.Default.Resolving+=(ctx,name)=>{
            foreach(var dir in args.Skip(1))
            {
                var path=Path.GetFullPath(Path.Combine(dir,name.Name+".dll"));
                if (File.Exists(path)) return ctx.LoadFromAssemblyPath(path);
            }
            return null;
        };
        mod=AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(args[0]));
        Test();
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Test()
    {
        owner=new Harmony((string)Read("Plugin","HarmonyId"));
        AccessTools.PropertySetter(typeof(GameMain),"MainThread").Invoke(null,new object[]{Thread.CurrentThread});
        if(Environment.GetEnvironmentVariable("RA_REMOVAL_ONLY")!="1") XmlTests();
        RemovalTests();
        if (Environment.GetEnvironmentVariable("RA_REMOVAL_ONLY")=="1")
        {
            owner.UnpatchSelf();
            return;
        }
        var registry=(Dictionary<ushort,Entity>)AccessTools.Field(typeof(Entity),"dictionary").GetValue(null);
        Ensure(registry.Count==0,"isolated table required");
        var target=AccessTools.DeclaredMethod(typeof(Entity),"FindFreeId");
        var find=target.CreateDelegate<Func<ushort,ushort>>();
        var setting=AccessTools.Field(Module("Settings"),"IndexEntityIds");
        setting.SetValue(null,true);
        AccessTools.Method(Module("EntityIdPrefix"),"Install").Invoke(null,new object[]{owner});
        Ensure((bool)Read("EntityIdPrefix","Installed"),"prefix gate");
        var example=Stub<Item>();
        int checks=0;
        ushort Compare(ushort offset)
        {
            setting.SetValue(null,false);
            ushort expected=find(offset);
            setting.SetValue(null,true);
            ushort actual=find(offset);
            Ensure(expected==actual,$"ID mismatch at {offset}, wanted {expected}, got {actual}");
            checks++;
            return actual;
        }
        for(int i=1;i<1301;i++) registry.Add((ushort)i,example);
        Ensure(Compare(1)==1301 && Compare(1)==1301,"initial");
        registry.Remove(40);
        registry.Add(1301,example);
        Ensure(Compare(1)==40,"first hole at equal count");
        registry[40]=example;
        Ensure(Compare(2)==1302 && Compare(1)==1302,"alternate offset");
        registry.Clear();
        for(int i=1;i<=2000;i++) if (i!=999) registry.Add((ushort)i,example);
        Ensure(Compare(1)==999,"clear then larger count");
        var rng=new Random(83117);
        for(int i=0;i<20000;i++)
        {
            if (i%1287==0) registry.Clear();
            if (i%709==0) registry.TrimExcess();
            if (i%237==0) registry.EnsureCapacity(16000);
            if (i%11==0) registry.Remove((ushort)rng.Next(1,256));
            if (i%19==0 && registry.Count!=0) registry[registry.Keys.First()]=example;
            ushort start=(ushort)(i%6==0 ? rng.Next(0,60) : 1);
            if(i%193==0) start=(ushort)rng.Next(65529,65536);
            ushort id=Compare(start);
            if(id<65532) registry[id]=example;
        }
        registry.Clear();
        for (int i=1;i<=65530;i++) registry.Add((ushort)i,example);
        Ensure(Compare(1)==65531,"upper free id");
        registry.Add(65531,example);
        foreach(bool mode in new[]{false,true})
        {
            setting.SetValue(null,mode);
            bool raised=false;
            try { find(1); } catch(Exception e) { raised=e.Message.Contains("Maximum amount of entities"); }
            Ensure(raised,"full-table exception missing");
        }
        registry.Clear();
        Console.WriteLine($"EntityIdPrefix: {checks} native comparisons, holes, reinsert, clear, trim, growth, offsets, limit OK");
        if (Environment.GetEnvironmentVariable("RA_ENTITY_TIMING")=="1")
        {
            for(int run=0;run<16;run++)
            {
                bool on="ABBA"[run%4]=='B';
                setting.SetValue(null,on);
                registry.Clear();
                for(int i=1;i<=1300;i++) registry.Add((ushort)i,example);
                var start=Stopwatch.GetTimestamp();
                for(int i=0;i<8000;i++)
                {
                    ushort id=find(1);
                    Ensure(id==i+1301,"nonconsecutive id");
                    registry.Add(id,example);
                }
                var elapsed=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if(run>=4) Console.WriteLine(FormattableString.Invariant($"idBurst,{run-4},{on},{elapsed:F4}"));
            }
        }
        Console.WriteLine($"attempts={Read("EntityIdPrefix","Attempts")} hits={Read("EntityIdPrefix","Hits")} skipped={Read("EntityIdPrefix","Skipped")} fallback={Read("EntityIdPrefix","Fallbacks")}");
        Ensure((long)Read("EntityIdPrefix","Hits")>0,"no accelerated case");
        registry.Clear();
        var competitor=new Harmony("ra.entity3.foreign");
        competitor.Patch(target,transpiler:new HarmonyMethod(typeof(Program),nameof(EditReturn)) { priority=Priority.First });
        Ensure(find(1)==1,"changed IL fallback");
        AccessTools.Method(Module("FeatureGate"),"Refresh").Invoke(null,null);
        Ensure(!(bool)Read("EntityIdPrefix","Installed"),"late foreign owner");
        competitor.UnpatchSelf();
        Console.WriteLine("late foreign owner and teardown OK");
        QueueTests();
        owner.UnpatchSelf();
    }
    static partial void QueueTests();
    public static IEnumerable<CodeInstruction> EditReturn(IEnumerable<CodeInstruction> source)
    {
        var code=source.ToList();
        code.Insert(code.Count-1,new CodeInstruction(System.Reflection.Emit.OpCodes.Nop));
        return code;
    }
}

namespace System.Runtime.CompilerServices
{
    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple=true)]
    internal sealed class IgnoresAccessChecksToAttribute(string name):Attribute { public string AssemblyName {get;}=name; }
}
