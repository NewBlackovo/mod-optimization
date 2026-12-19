using System.Reflection;
using System.Runtime.Loader;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using Barotrauma;
using Barotrauma.Lights;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

[assembly:IgnoresAccessChecksTo("Barotrauma")]

partial class Program
{
  static void Main(string[] args)
  {
    AssemblyLoadContext.Default.Resolving += (ctx,name) => {
      foreach (var dir in args.Skip(1)) {
        var p=Path.GetFullPath(Path.Combine(dir,name.Name+".dll"));
        if (File.Exists(p)) return ctx.LoadFromAssemblyPath(p);
      }
      return null;
    };
    Run(AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(args[0])));
  }
  static T Blank<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
  static void Set(object instance,string field,object data) => AccessTools.Field(instance.GetType(),field).SetValue(instance,data);
  static void Verify(bool condition,string why) { if (!condition) throw new InvalidOperationException(why); }
  public static int intercepted;
  public static void Intercept() { intercepted++; }
  static ConvexHull Hull(Submarine sub, Vector2 pos)
  {
    var h=Blank<ConvexHull>();
    var wall=Blank<Structure>(); wall.Submarine=sub;
    Set(h,"<ParentEntity>k__BackingField",wall);
    Set(h,"<ShadowVertices>k__BackingField",new VertexPositionColor[24]);
    Set(h,"<PenumbraVertices>k__BackingField",new VertexPositionTexture[24]);
    Set(h,"losOffsets",new Vector2[2]);
    var v=new[] { pos,pos+new Vector2(12,0),pos+new Vector2(12,-10),pos+new Vector2(0,-10) }.Select(p=>new SegmentPoint(p,h)).ToArray();
    Set(h,"losVertices",new[] {v[0],v[1]});
    Set(h,"vertices",v);
    Set(h,"segments",Enumerable.Range(0,4).Select(i=> new Segment(v[i],v[(i+1)%4],h)).ToArray());
    Set(h,"enabled",true);
    return h;
  }
  static LightSource Rays(int n,int seed)
  {
    var source=Blank<LightSource>();
    var param=Blank<LightSourceParams>();
    param.Range=500;param.Color=Color.White;
    Set(source,"castShadows",true);
    Set(source,"lightSourceParams",param);
    Set(source,"position",new Vector2(27+seed,-37-seed));
    Set(source,"visibleSegments",new List<Segment>());
    var groups=new List<ConvexHullList>();
    Set(source,"convexHullsInRange",groups);
    for(int group=0;group<3;group++) {
      var sub=group==0 ? null:Blank<Submarine>();
      if(sub!=null) Set(sub,"<DrawPosition>k__BackingField",new Vector2(seed*3+group,group*7-seed));
      var row=new ConvexHullList(sub);
      groups.Add(row);
      for(int i=0;i<n;i++) {
        var hull=Hull(sub,new Vector2(i*3.1f,i%3*14.7f-seed));
        if(i%7==6) Set(hull,"enabled",false);
        if(i%11==10) Set(hull,"<IsInvalid>k__BackingField",true);
        if(i%9==8) row.IsHidden.Add(hull);
        if(i%18==17) row.HasBeenVisible.Add(hull);
        row.List.Add(hull);
      }
    }
    return source;
  }
  static bool Same<T>(T[] a,T[] b,int count) where T:struct => MemoryMarshal.AsBytes(a.AsSpan(0,count)).SequenceEqual(MemoryMarshal.AsBytes(b.AsSpan(0,count)));
  static void Run(Assembly mod)
  {
    Type T(string n)=>mod.GetType("ReboundGuard."+n,true);
    object Call(string n,string method,params object[] values)=> AccessTools.Method(T(n),method).Invoke(null,values);
    object Read(string n,string field)=>AccessTools.Field(T(n),field).GetValue(null);
    var harmony=new Harmony((string)AccessTools.Field(T("Plugin"),"HarmonyId").GetRawConstantValue());
    AccessTools.Field(typeof(GameMain),"<MainThread>k__BackingField").SetValue(null,Thread.CurrentThread);
    GameMain.LightManager=Blank<LightManager>();
    Set(GameMain.LightManager,"pendingRayCasts",Activator.CreateInstance(AccessTools.Field(typeof(LightManager),"pendingRayCasts").FieldType));
    var find=AccessTools.Method(typeof(LightSource),"FindRaycastHits");
    var los=AccessTools.Method(typeof(LightManager),"UpdateObstructVision");
    foreach (var name in new[]{"ReduceRenderAllocations","LabShadowBatches","CacheLightGeometry"}) AccessTools.Field(T("Settings"),name).SetValue(null,true);
    if(Environment.GetEnvironmentVariable("RA_LIGHT_MICRO")=="1"){Bench(mod,harmony,find);return;}
    var nativeRows=new Dictionary<(int,int),LightSource>();
    var sizes=new[]{0,1,3,7,30,101,333};
    foreach(int n in sizes)
        for(int seed=0;seed<15;seed++) {
            var plain=Rays(n,seed);
            find.Invoke(plain,null);
            nativeRows.Add((n,seed),plain);
        }
    int skipped=0;
    harmony.Patch(AccessTools.Method(typeof(ConvexHull),"CalculateLosVertices"),prefix:new HarmonyMethod(typeof(Program),nameof(Intercept)));
    Call("RenderAllocationFixes","Install",harmony);
    Call("LightGeometry","Install",harmony);
    foreach(var tuple in new[] { ("ShadowBatch","Installed"),("LightGeometry","raysActive"),("LightGeometry","sightActive") }) {
      Console.WriteLine($"{tuple}={Read(tuple.Item1,tuple.Item2)}");
      Verify((bool)Read(tuple.Item1,tuple.Item2),"disabled feature");
    }
    foreach(var method in new[]{find,los}) {
        var patched=PatchProcessor.GetCurrentInstructions(method);
        var calls=patched.Where(c=> c.operand is MethodInfo m&&m.DeclaringType.Assembly==mod).Select(c=> ((MethodInfo)c.operand).Name).ToArray();
        Console.WriteLine($"{method.Name}={string.Join(",",calls)}");
        foreach (var name in method==find ? new[]{"Append"}: new[]{"StableView","Calculate","ShouldBatch","TryAppend","VertexArray"}) Verify(calls.Contains(name),"missing "+name);
    }
    // Draw output from the actual CPU methods, with no window, no game startup and no graphics device.
    var calculate=AccessTools.Method(T("LightGeometry"),"Calculate").CreateDelegate<Action<ConvexHull,Vector2>>();
    var stable=AccessTools.Method(T("LightGeometry"),"StableView").CreateDelegate<Func<Vector2,bool>>();
    for (int i=1;i<=32;i++) Verify(!stable(new Vector2(i,-i)), "moving view did not bypass cache");
    var batch=AccessTools.Method(T("ShadowBatch"),"TryAppend").CreateDelegate<Func<List<VertexPositionColor>,List<VertexPositionTexture>,ConvexHull,bool>>();
    var sub=Blank<Submarine>();
    var a=Hull(sub,new Vector2(12.5f,23.7f));
    var b=Hull(sub,new Vector2(12.5f,23.7f));
    int cases=0,slots=0;
    var rng=new Random(334441);
    var pos=new Vector2(51,11);
    for (int i=0;i<600;i++) {
        switch (i%6) {
            case 0: pos=new Vector2(23.5f*rng.NextSingle(),47*rng.NextSingle()); break;
            case 1: Set(sub,"<DrawPosition>k__BackingField",new Vector2(rng.Next(1000),rng.Next(1000))); break;
            case 2: a.losOffsets[0]=b.losOffsets[0]=new Vector2(rng.NextSingle(),-rng.NextSingle()); break;
            case 3: a.losVertices[0].Pos=b.losVertices[0].Pos=new Vector2(rng.NextSingle()*17,rng.NextSingle()*4); break;
            case 4: a.losVertices[1].Pos=b.losVertices[1].Pos=a.losVertices[0].Pos+a.losOffsets[0];break;
            case 5: a.losVertices[1].Pos=b.losVertices[1].Pos=new Vector2(rng.NextSingle()*60,rng.NextSingle()*48);break;
        }
        for (int frame=0;frame<6;frame++) {
          Array.Clear(b.ShadowVertices);Array.Clear(b.PenumbraVertices);
          a.CalculateLosVertices(pos);int old=intercepted;
          if (stable(pos)) calculate(b,pos); else b.CalculateLosVertices(pos);
          if(intercepted==old) skipped++;
          Verify(a.ShadowVertexCount==b.ShadowVertexCount && a.PenumbraVertexCount==b.PenumbraVertexCount,"count "+i);
          Verify(Same(a.ShadowVertices,b.ShadowVertices,a.ShadowVertexCount)&&Same(a.PenumbraVertices,b.PenumbraVertices,a.PenumbraVertexCount),"bytes "+i);
          var shadows=new List<VertexPositionColor>();var edges=new List<VertexPositionTexture>();
          Verify(batch(shadows,edges,b),"batch");
          Verify(shadows.Count==a.ShadowVertexCount&&edges.Count==a.PenumbraVertexCount&&Same(a.ShadowVertices,shadows.ToArray(),a.ShadowVertexCount)&&Same(a.PenumbraVertices,edges.ToArray(),a.PenumbraVertexCount),"batch output "+i);
          cases++; slots+=shadows.Count+edges.Count;
        }
    }
    Verify(skipped>0,"no cache hits"); Console.WriteLine($"LOS and batch: avoided={skipped} cases={cases} vertices={slots} mismatches=0");
    var setting=AccessTools.Field(T("Settings"),"CacheLightGeometry");
    int groups=0,total=0;
    foreach (var n in sizes) {
        for(int seed=0;seed<15;seed++) {
          var native=nativeRows[(n,seed)];var fast=Rays(n,seed);

          setting.SetValue(null,true);find.Invoke(fast,null);
          var left=native.visibleSegments;var right=fast.visibleSegments;
          Verify(left.Count==right.Count,"ray count");
          for(int ix=0;ix<left.Count;ix++) {
            var u=left[ix];var v=right[ix];
            Verify(u.SubmarineDrawPos==v.SubmarineDrawPos&&u.Start.WorldPos==v.Start.WorldPos&&u.End.WorldPos==v.End.WorldPos&&u.IsHorizontal==v.IsHorizontal,"segment "+ix);
          }
          for (int j=0;j<3;j++) {
            var x=native.convexHullsInRange[j];var y=fast.convexHullsInRange[j];
            for (int k=0;k<n;k++)
              Verify(x.IsHidden.Contains(x.List[k])==y.IsHidden.Contains(y.List[k])&&x.HasBeenVisible.Contains(x.List[k])==y.HasBeenVisible.Contains(y.List[k]),"hidden");
          }
          groups++;total+=left.Count;
        }
    }
    Console.WriteLine($"Segments: cases={groups} segments={total} mismatches=0");
    var foreign=new Harmony("ra.offline.foreign");
    harmony.Unpatch(AccessTools.Method(typeof(ConvexHull),"CalculateLosVertices"),HarmonyPatchType.Prefix,harmony.Id);
    foreign.Patch(AccessTools.Method(typeof(ConvexHull),"CalculateLosVertices"),prefix:new HarmonyMethod(typeof(Program),nameof(Intercept)));
    Call("FeatureGate","Refresh");
    Verify(!(bool)Read("LightGeometry","sightActive")&&(bool)Read("LightGeometry","raysActive"),"LOS did not selectively retire");
    Verify(!stable(pos), "foreign LOS still cached");
    intercepted=0;calculate(b,pos);Verify(intercepted==1,"foreign LOS not preserved");
    foreign.Patch(AccessTools.Method(typeof(ConvexHull),"GetVisibleSegments"),prefix:new HarmonyMethod(typeof(Program),nameof(Intercept)));
    Call("FeatureGate","Refresh");
    Verify(!(bool)Read("LightGeometry","raysActive"),"segments not retired");
    intercepted=0; find.Invoke(Rays(7,54),null);Verify(intercepted>0,"foreign append not preserved");
    Console.WriteLine("Foreign owner: LOS retired independently, segments retired independently, original and foreign calls preserved");
    foreign.UnpatchSelf();
    harmony.UnpatchSelf();
  }
}
namespace System.Runtime.CompilerServices
{
 [AttributeUsage(AttributeTargets.Assembly,AllowMultiple=true)]
 internal sealed class IgnoresAccessChecksToAttribute(string name):Attribute { public string AssemblyName {get;}=name; }
}
