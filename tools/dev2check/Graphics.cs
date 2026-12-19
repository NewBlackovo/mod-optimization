#if CLIENT
using System.Reflection;
using System.Reflection.Emit;
using Barotrauma;
using Barotrauma.Lights;
using HarmonyLib;
using Microsoft.Xna.Framework.Graphics;

static partial class Program
{
    static void Graphics()
    {
        Install("BatchOrder");
        Install("ShadowLights");
        var gfx = typeof(SpriteBatch).Assembly;
        var item = gfx.GetType("Microsoft.Xna.Framework.Graphics.SpriteBatchItem",true);
        var draw = AccessTools.DeclaredMethod(gfx.GetType("Microsoft.Xna.Framework.Graphics.SpriteBatcher",true),"DrawBatch");
        var render = AccessTools.DeclaredMethod(typeof(LightManager),"RenderLightMap");
        Patched(draw, "Sort");
        Patched(render, "Filter");
        // Keep the game's real sort call site and stop before touching the
        // graphics device. This also checks the closed internal generic at JIT time.
        owner.Patch(draw,transpiler:new HarmonyMethod(typeof(Program),nameof(StopAtSort)) { priority=Priority.First });
        Patched(draw,"Sort");
        AccessTools.Method(typeof(Program), nameof(Batches)).MakeGenericMethod(item).Invoke(null, null);
        Lights();
        Layers();
        var other = new Harmony("dev2.check.graphics");
        other.Patch(AccessTools.Method(item,"CompareTo"),postfix:new HarmonyMethod(typeof(Program),nameof(Observer)));
        AccessTools.Method(Module("FeatureGate"),"Refresh").Invoke(null,null);
        Expect(!Ready("BatchOrder") && Ready("ShadowLights"),"graphics conflict");
        other.Patch(AccessTools.DeclaredMethod(typeof(Submarine),"DrawBack"),postfix:new HarmonyMethod(typeof(Program),nameof(Observer)));
        AccessTools.Method(Module("FeatureGate"),"Refresh").Invoke(null,null);
        Expect(!(bool)AccessTools.Field(Module("MapGeometry"),"layersInstalled").GetValue(null) &&
            Ready("MapGeometry") && Ready("ShadowLights"),"separate layer retirement");
        other.Patch(render,postfix:new HarmonyMethod(typeof(Program),nameof(Observer)));
        AccessTools.Method(Module("FeatureGate"),"Refresh").Invoke(null,null);
        Expect(!Ready("ShadowLights") && Ready("MapGeometry"),"lighting conflict");
        other.UnpatchSelf();
        Console.WriteLine("independent fallback for structure layers and shadow filtering passed");
        Console.WriteLine("client order/lighting IL and late conflict passed");
    }

    static IEnumerable<CodeInstruction> StopAtSort(IEnumerable<CodeInstruction> instructions)
    {
        var code=instructions.ToList();
        int i=code.FindIndex(op=>op.operand is MethodInfo m && m.Name=="Sort" && m.DeclaringType==typeof(Array));
        if (i<0) throw new InvalidOperationException("native sort was not intercepted");
        code.Insert(i+1,new CodeInstruction(OpCodes.Ret));
        return code;
    }

    static readonly List<Structure> drawn = new();
    static bool Capture(Structure __instance) { drawn.Add(__instance); return false; }

    static void Layers()
    {
        Install("MapGeometry");
        var geometry = Module("MapGeometry");
        Expect((bool)AccessTools.Field(geometry,"layersInstalled").GetValue(null),"layers bypassed");
        GameMain.GameScreen = Stub<GameScreen>();
        Screen.Selected = GameMain.GameScreen;
        var visible = Submarine.visibleEntities = new List<MapEntity>();
        var sprite = Stub<Sprite>();
        GC.SuppressFinalize(sprite);
        var prefab = Stub<StructurePrefab>();
        Set(prefab,"Sprite",sprite);
        for (int i=0; i<4096; ++i)
        {
            if (i%32==0)
            {
                var wall = Stub<Structure>();
                Set(wall,"Prefab",prefab);
                wall.SpriteDepth = i%96==0 ? 0.95f : 0.74f;
                visible.Add(wall);
            }
            else
            {
                var item = Stub<Item>();
                Set(item,"activeSprite",sprite);
                item.SpriteDepth = 0.75f;
                visible.Add(item);
            }
        }
        owner.Patch(AccessTools.DeclaredMethod(typeof(Structure),"Draw",
            new[]{typeof(SpriteBatch),typeof(bool),typeof(bool),typeof(Effect)}),
            prefix:new HarmonyMethod(typeof(Program),nameof(Capture)));
        var flag=AccessTools.Field(Module("Settings"),"CacheMapGeometry");
        foreach (string field in new[]{"ahead","behind"})
        {
            var method=(MethodInfo)AccessTools.Field(geometry,field).GetValue(null);
            var target=AccessTools.Field(method.DeclaringType,"<>9").GetValue(null);
            var predicate=method.CreateDelegate<Predicate<MapEntity>>(target);
            void Draw(bool on)
            {
                flag.SetValue(null,on);
                drawn.Clear();
                Submarine.DrawBack(null,false,predicate);
            }
            for(int pass=0;pass<50;pass++)
            {
                if (pass%5==0) visible.Reverse();
                int index = pass*7;
                (visible[index], visible[0]) = (visible[0],visible[index]);
                Draw(false);
                var expected=drawn.ToArray();
                Draw(true);
                Expect(drawn.SequenceEqual(expected),"background order");
            }
            if (field=="ahead")
            {
                Expect(drawn.Count>0,"empty draw trace");
                Time("background4096",80,Draw);
            }
        }
        int unknown = 0;
        Submarine.DrawBack(null,false,e => { unknown++; return false; });
        Expect(unknown>128,"custom predicate suppressed");
        Console.WriteLine("background order passed 100 changing views, external predicate preserved");
        flag.SetValue(null,true);
        Screen.Selected = null;
        GameMain.GameScreen = null;
    }

    static void Batches<T>() where T:class
    {
        var sort = AccessTools.Method(Module("BatchOrder"),"Sort").MakeGenericMethod(typeof(T)).CreateDelegate<Action<T[],int,int>>();
        var key = AccessTools.FieldRefAccess<T,float>("SortKey");
        var random = new Random(10002);
        T[] pool = Enumerable.Range(0,6500).Select(_ => Stub<T>()).ToArray();
        var batcherType=typeof(T).Assembly.GetType("Microsoft.Xna.Framework.Graphics.SpriteBatcher",true);
        var batcher=Activator.CreateInstance(batcherType,new object[]{null});
        var call=AccessTools.Method(batcherType,"DrawBatch");
        Set(batcher,"_batchItemList",pool);
        Set(batcher,"_batchItemCount",1024);
        for (int frame=0;frame<8;frame++)
        {
            random.Shuffle(pool);
            for(int i=0;i<1024;i++) key(pool[i])=i%7;
            var expected=(T[])pool.Clone();
            Array.Sort(expected,0,1024);
            call.Invoke(batcher,new object[]{SpriteSortMode.BackToFront,null});
            Expect(pool.SequenceEqual(expected),"native DrawBatch integration");
        }
        Console.WriteLine("native DrawBatch call site passed 8 x 1024 sprites");
        int comparisons=0;
        foreach (int n in new[] { 22,127,128,129,256,512,1024,2048,5461,6101 })
        {
            for (int frame=0;frame<60;frame++)
            {
                random.Shuffle(pool);
                for(int i=0;i<n;i++)
                {
                    float k = (i * 19) % 13;
                    if (frame>=8 && frame<15) k=0;
                    if (i==n-1 && frame>=21 && frame<38) k = frame;
                    if (i==n/2 && frame==48) k = float.NaN;
                    if (i==1 && frame==49) k = float.PositiveInfinity;
                    key(pool[i])=k;
                }
                var expected=(T[])pool.Clone();
                Array.Sort(expected,0,n);
                sort(pool,0,n);
                for(int i=0;i<pool.Length;i++) Expect(expected[i] == pool[i],"different reference or tail");
                comparisons+=n;
            }
        }
        var cache = Module("BatchOrder").GetNestedType("Cache`1",BindingFlags.NonPublic).MakeGenericType(typeof(T));
        Array plans = (Array)AccessTools.Field(cache,"plans").GetValue(null);
        Expect(plans.Cast<object>().Any(p=>p!=null && (bool)AccessTools.Field(p.GetType(),"Learned").GetValue(p)),"batch cache bypass");
        Expect(((T[])AccessTools.Field(cache,"scratch").GetValue(null)).All(x=>x==null),"retained sprite");
        Console.WriteLine($"native sprite sort {comparisons} references, ties/changed keys/nonfinite/tail passed");
        foreach (int n in new[]{256,2048})
        {
            var input=pool.Take(n).ToArray();
            var output=new T[n];
            for(int i=0;i<n;i++) key(input[i])=random.Next(80);
            foreach (bool moving in new[]{false,true})
            {
                int k=0;
                Time((moving?"change":"reuse")+n,100,on=>{
                    if (moving) key(input[n-1])=++k;
                    Array.Copy(input,output,n);
                    if (on) sort(output,0,n); else Array.Sort(output,0,n);
                });
            }
        }
    }

    static void Lights()
    {
        var filter=AccessTools.Method(Module("ShadowLights"),"Filter").CreateDelegate<Func<int,LightManager,int>>();
        var manager=Stub<LightManager>();
        var lights=Enumerable.Range(0,1200).Select(_ => Stub<LightSource>()).ToList();
        var active=new List<LightSource>();
        var shadow=new List<LightSource>();
        Set(manager,"activeLights",active);
        Set(manager,"activeShadowCastingLights",shadow);
        void Fill(int n)
        {
            active.Clear();
            shadow.Clear();
            for (int i=0; i<n; i++)
            {
                active.Add(lights[i]);
                if (i%3!=0) shadow.Add(lights[i]);
            }
        }
        void Run(int limit, bool on)
        {
            int j=on ? filter(limit,manager) : limit;
            for (; j<shadow.Count; j++) active.Remove(shadow[j]);
        }
        for(int i=0;i<256;i++)
        {
            Fill(30+4*i);
            if (i%4==0) active.Insert(0,active[^1]);
            if (i%9==0) shadow.Add(shadow[^1]);
            int limit=i%79;
            var expected=new List<LightSource>(active);
            for(int j=limit; j<shadow.Count; j++) expected.Remove(shadow[j]);
            Run(limit,true);
            Expect(expected.SequenceEqual(active),"different lights or priority");
        }
        Fill(768);
        Expect(filter(32,manager)==shadow.Count && active.Count==288,"lighting bypass");
        Switch("CompactShadowLights",false);
        Fill(768);
        Expect(filter(32,manager)==32 && active.Count==768,"lighting toggle");
        Switch("CompactShadowLights",true);
        Console.WriteLine("256 shadow selection cases with duplicates and variable limits passed");
        foreach(int n in new[]{96,384,768})
        {
            Fill(n);
            Time("shadow"+n,50,on=>{
                active.Clear();
                for (int i=0;i<n;i++) active.Add(lights[i]);
                Run(32,on);
            });
        }
    }
}
#endif
