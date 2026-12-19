using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using HarmonyLib;
using Barotrauma;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using System.Collections;

static partial class Check {
    delegate void Tile(Sprite sprite,ISpriteBatch batch, Vector2 pos, Vector2 size, SpriteEffects effects,
        float angle,Vector2? origin,Color? tint,Vector2? offset,Vector2? scale,float? z,Structure wall,int slot);
    static void OriginalTile(Sprite sprite,ISpriteBatch batch, Vector2 pos, Vector2 size, SpriteEffects effects,
        float angle,Vector2? origin,Color? tint,Vector2? offset,Vector2? scale,float? z,Structure wall,int slot)
        =>sprite.DrawTiled(batch,pos,size,effects,angle,origin,tint,offset,scale,z);
    [MethodImpl(MethodImplOptions.NoInlining)] static void OriginalDamage(SpriteBatch spriteBatch,Effect damageEffect,bool editing,Predicate<MapEntity> predicate) => throw new Exception("bad reverse patch");
    static List<string> report=new(){"test,pair,first,reps,vanilla_us,mod_us,vanilla_alloc_bytes,mod_alloc_bytes"};
    static double Median(List<double> values) {
        var arr=values.Order().ToArray();
        return(arr[(arr.Length-1)/2]+arr[arr.Length/2])/2;
    }
    static void Bench(string name,int n,Action<int> orig, Action<int> opt) {
        (double us,long bytes) Run(Action<int> action) {
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            for(int i=0;i<n;i++)action(i);
            long end = Stopwatch.GetTimestamp();
            return((end-start)*1000000.0/n/Stopwatch.Frequency,GC.GetAllocatedBytesForCurrentThread()-allocated);
        }
        for(int i=0;i<2;i++) {Run(orig);Run(opt);}
        var a=new List<double>();var b=new List<double>();int wins=0;
        for(int i=0;i<12;i++) {
            bool vanillaFirst=i%2==0;
            var first=Run(vanillaFirst?orig:opt);
            var second=Run(vanillaFirst?opt:orig);
            var x=vanillaFirst?first:second;var y=vanillaFirst?second:first;
            a.Add(x.us);b.Add(y.us);if(x.us>y.us)wins++;
            report.Add($"{name},{i+1},{(vanillaFirst?"vanilla":"mod")},{n},{x.us:F6},{y.us:F6},{x.bytes},{y.bytes}");
            Thread.Sleep(2);
        }
        Console.WriteLine($"{name,-18} {Median(a),9:F3} -> {Median(b),9:F3} us  {(Median(b)/Median(a)-1)*100,6:F1}%  wins={wins}/12");
    }
    static void CheckSame(object rb,object ab) {
        int n=(int)Get(rb,"_batchItemCount");
        if(n!=(int)Get(ab,"_batchItemCount"))throw new Exception("quad count mismatch");
        var ra=(Array)Get(rb,"_batchItemList"); var aa=(Array)Get(ab,"_batchItemList");
        var itemType=ra.GetType().GetElementType();
        var vertices=new[]{"vertexTL","vertexTR","vertexBL","vertexBR"}.Select(s=>AccessTools.Field(itemType,s)).ToArray();
        var key=AccessTools.Field(itemType,"SortKey");
        for(int j=0;j<n;j++){
            var a=ra.GetValue(j);var b=aa.GetValue(j);
            if(!key.GetValue(a).Equals(key.GetValue(b)))throw new Exception("sort mismatch");
            foreach(var vf in vertices) {
                var v1=(VertexPositionColorTexture)vf.GetValue(a);var v2=(VertexPositionColorTexture)vf.GetValue(b);
                if(!MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref v1,1)).SequenceEqual(MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref v2,1)))) throw new Exception("vertex mismatch");
            }
        }
    }
    internal static void Benchmark(Assembly mod) {
        Process.GetCurrentProcess().PriorityClass=ProcessPriorityClass.Idle;
        Thread.CurrentThread.Priority=ThreadPriority.Lowest;
        var type=mod.GetType("ReboundGuard.MapGeometry",true);
        var plugin=mod.GetType("ReboundGuard.Plugin",true);
        var setting=AccessTools.Field(mod.GetType("ReboundGuard.Settings",true),"CacheMapGeometry");
        var h=new Harmony((string)AccessTools.Field(plugin,"HarmonyId").GetRawConstantValue());
        setting.SetValue(null,true);
        var real=AccessTools.Method(typeof(Submarine),"DrawDamageable");
        h.CreateReversePatcher(real,new HarmonyMethod(typeof(Check),nameof(OriginalDamage))).Patch(HarmonyReversePatchType.Original);
        AccessTools.Method(type,"Install").Invoke(null,new object[]{h});
        AccessTools.Field(typeof(GameMain),"<MainThread>k__BackingField").SetValue(null,Thread.CurrentThread);
        var activeGet=AccessTools.PropertyGetter(type,"Active");
        if(!(bool)activeGet.Invoke(null,null)) throw new Exception("feature inactive");
        Tile tiles=AccessTools.Method(type,"DrawTiles").CreateDelegate<Tile>();
        h.Patch(AccessTools.DeclaredMethod(typeof(Structure),"Draw",new[]{typeof(SpriteBatch),typeof(bool),typeof(bool),typeof(Effect)}),prefix:new HarmonyMethod(typeof(Check),nameof(Capture)));
        Console.WriteLine("Priority=Idle. TieredCompilation=0. Native reverse patch for damage, original Sprite.DrawTiled for mesh. No device/flush.");
        var tex=Tex(701,1023);var sprite=MakeSprite(tex);
        var reference=Batch();var actual=Batch();
        Set(reference,"_sortMode",SpriteSortMode.BackToFront);Set(actual,"_sortMode",SpriteSortMode.BackToFront);
        var rb=Get(reference,"_batcher");var ab=Get(actual,"_batcher");
        var count=AccessTools.FieldRefAccess<int>(rb.GetType(),"_batchItemCount");
        var walls=Enumerable.Range(0,192).Select(i=>Wall(sprite,i)).ToArray();
        for(int i=0;i<walls.Length;i++)walls[i].SpriteDepth=.1f+(i%17)*.03f;
        foreach(int copies in new[]{2,8,32})foreach(bool moving in new[]{false,true}) {
            var size=new Vector2(copies==2?224:copies==8?448:896,copies==2?94:copies==8?188:376);
            void Submit(Tile submit,SpriteBatch batch,object batcher,int n) {
                count(batcher)=0;
                Vector2 pos=moving?new Vector2(10234.5f+n*.35f,1987.25f-n*.42f):new Vector2(10234.5f,1987.25f);
                for(int i=0;i<128;i++) {
                    submit(sprite,batch,pos+new Vector2(i*32,i*17),size,(SpriteEffects)(i%4),0f,size*.5f,
                      new Color(121,173,52,203),Vector2.Zero,Vector2.One,.3125f+i*.00001f,walls[i],2);
                }
                if(count(batcher)!=128*copies)throw new Exception("wrong submissions");
            }
            Tile native=OriginalTile;
            void A(int i)=>Submit(native,reference,rb,i);
            void B(int i)=>Submit(tiles,actual,ab,i);
            A(0);B(0);CheckSame(rb,ab);
            A(9);B(9);CheckSame(rb,ab);
            var surfaces=(IEnumerable)AccessTools.Field(type,"surfaces").GetValue(null);
            if(surfaces.Cast<object>().Count()!=128)throw new Exception("mesh bypass");
            Bench((moving?"moving":"stable")+copies,64,A,B);
            CheckSame(rb,ab);
        }
        var visible=new List<MapEntity>();
        foreach(var w in walls) {
            visible.Add(w);
            for(int i=0;i<4;i++)visible.Add(Empty<Item>());
        }
        AccessTools.Field(typeof(Submarine),"visibleEntities").SetValue(null,visible);
        foreach(bool reorder in new[]{false,true}) {
            void Sort(Action<SpriteBatch,Effect,bool,Predicate<MapEntity>> sort,SpriteBatch batch,int frame) {
                trace.Clear();
                if(reorder)for(int i=0;i<walls.Length;i+=4)walls[i].SpriteDepth=.01f+(i*7+frame*37)%97*.01f;
                sort(batch,null,false,null);
                if(trace.Count!=walls.Length)throw new Exception("missing damage");
            }
            Action<SpriteBatch,Effect,bool,Predicate<MapEntity>> orig=OriginalDamage, patched=Submarine.DrawDamageable;
            void A(int i)=>Sort(orig,reference,i);
            void B(int i)=>Sort(patched,actual,i);
            for(int j=0;j<32;j++){
                A(j);var snapshot=trace.ToArray();B(j);
                if(!snapshot.SequenceEqual(trace))throw new Exception("order mismatch");
            }
            Bench(reorder?"depth-reorder":"depth-stable",32,A,B);
        }
        if(!(bool)activeGet.Invoke(null,null)) throw new Exception("gate retired");
        File.WriteAllLines("cpu.csv",report);
    }
}
