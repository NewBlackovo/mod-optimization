using System.Reflection;
using System.Runtime.InteropServices;
using System.Diagnostics;
using Barotrauma;
using Barotrauma.Lights;
using HarmonyLib;
using Microsoft.Xna.Framework;
partial class Program
{
  [DllImport("kernel32.dll")] static extern bool QueryThreadCycleTime(IntPtr handle,out ulong cycles);
  static ulong Cycles() { if (!QueryThreadCycleTime(new IntPtr(-2),out ulong n)) throw new Exception(); return n; }
  static void Bench(Assembly mod,Harmony harmony,MethodInfo find)
  {
    Process.GetCurrentProcess().PriorityClass=ProcessPriorityClass.Idle;
    var type=mod.GetType("ReboundGuard.LightGeometry",true);
    var source=Rays(128,18);
    foreach(var g in source.convexHullsInRange) g.HasBeenVisible.UnionWith(g.List);
    var hulls=source.convexHullsInRange.SelectMany(g=>g.List).ToArray();
    const int reps=220;
    var times=new Dictionary<(string,string),List<double>>();
    var cycles=new Dictionary<(string,string),List<double>>();
    void Measure(string label,string variant,Action<int> body)
    {
      for(int i=0;i<24;i++)body(i);
      ulong c=Cycles();long t=Stopwatch.GetTimestamp();
      for(int i=0;i<reps;i++)body(i);
      long dt=Stopwatch.GetTimestamp()-t;ulong dc=Cycles()-c;
      var k=(label,variant);
      if(!times.ContainsKey(k)){times[k]=new();cycles[k]=new();}
      double us=dt*1e6/(Stopwatch.Frequency*reps);double cpr=(double)dc/reps;
      times[k].Add(us);cycles[k].Add(cpr);
      Console.WriteLine($"{label},{variant},{times[k].Count},{us:F3},{cpr:F0}");
    }
    bool installed=false,patched=false;
    foreach(char mode in "ABBAABBAABBA") {
      var variant=mode=='A'?"vanilla":"RA";
      if(mode=='B'&&!installed) {
        AccessTools.Method(type,"Install").Invoke(null,new object[]{harmony});
        Verify((bool)AccessTools.Field(type,"raysActive").GetValue(null)&&(bool)AccessTools.Field(type,"sightActive").GetValue(null),"not installed");
        installed=patched=true;
      } else if(mode=='A'&&patched) {
        harmony.Unpatch(find,HarmonyPatchType.Transpiler,harmony.Id);patched=false;
      } else if(mode=='B'&&!patched) {
        harmony.Patch(find,transpiler:new HarmonyMethod(type,"Rewrite"));patched=true;
      }
      Verify((Harmony.GetPatchInfo(find)?.Transpilers.Count??0)==(mode=='A'?0:1),"wrong patch count");
      var calc=AccessTools.Method(typeof(ConvexHull),"CalculateLosVertices");
      Verify((Harmony.GetPatchInfo(calc)?.Prefixes.Count??0)==0,"unexpected probes");
      var ray=find.CreateDelegate<Action<LightSource>>();
      var native=calc.CreateDelegate<Action<ConvexHull,Vector2>>();
      var cached=AccessTools.Method(type,"Calculate").CreateDelegate<Action<ConvexHull,Vector2>>();
      var stable=AccessTools.Method(type,"StableView").CreateDelegate<Func<Vector2,bool>>();
      var fixedView=new Vector2(32,11);
      void Draw(Vector2 pos) {
        bool reuse=mode=='B' && stable(pos);
        foreach(var h in hulls) (reuse?cached:native)(h,pos);
      }
      Measure("dense",variant,_=>ray(source));
      Console.WriteLine($"hulls={hulls.Length} visible={source.visibleSegments.Count}");
      Measure("static",variant,_=>Draw(fixedView));
      Measure("moving",variant,i=>Draw(new Vector2(32f+i*.27f,11f-i*.19f)));
    }
    double Median(List<double> a){a.Sort();return(a[2]+a[3])*.5;}
    foreach(var label in new[]{"dense","static","moving"}) {
        double a=Median(times[(label,"vanilla")]),b=Median(times[(label,"RA")]);
        double ca=Median(cycles[(label,"vanilla")]),cb=Median(cycles[(label,"RA")]);
        Console.WriteLine($"median {label}: {a:F3} -> {b:F3} us per batch ({(b/a-1)*100:F1}%), {ca:F0} -> {cb:F0} cycles ({(cb/ca-1)*100:F1}%)");
    }
    harmony.UnpatchSelf();
  }
}
