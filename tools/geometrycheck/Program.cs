using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Barotrauma;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Path = System.IO.Path;

AssemblyLoadContext.Default.Resolving += (ctx, name) => {
    foreach (string dir in args.Skip(1)) {
        var path=Path.GetFullPath(Path.Combine(dir,name.Name+".dll"));
        if (File.Exists(path)) return ctx.LoadFromAssemblyPath(path);
    }
    return null;
};
var mod=AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(args[0]));
if(args.Length==4&&args[3]=="bench") Check.Benchmark(mod); else Check.Run(mod);

static partial class Check {
    static T Empty<T>() where T:class {
        var x=(T)RuntimeHelpers.GetUninitializedObject(typeof(T));
        GC.SuppressFinalize(x);
        return x;
    }
    static FieldInfo Field(object x,string name) =>
        AccessTools.Field(x.GetType(),name)??AccessTools.Field(x.GetType(),"<"+name+">k__BackingField")??throw new Exception("Missing field: "+x.GetType().Name+"."+name);
    static void Set(object x,string name,object value) => Field(x,name).SetValue(x,value);
    static object Get(object x,string name) => Field(x,name).GetValue(x);
    static Texture2D Tex(int w,int h) {
        var texture=Empty<Texture2D>();
        Set(texture,"width",w); Set(texture,"height",h);
        Set(texture,"TexelWidth",1f/w); Set(texture,"TexelHeight",1f/h);
        return texture;
    }
    static SpriteBatch Batch() {
        var batch=Empty<SpriteBatch>();
        Set(batch,"_beginCalled",true);
        var batcher=Activator.CreateInstance(Field(batch,"_batcher").FieldType, new object[] {null});
        Set(batch,"_batcher",batcher);
        return batch;
    }
    static Sprite MakeSprite(Texture2D tex) {
        var s=Empty<Sprite>();Set(s,"texture",tex);
        s.SourceRect=new Rectangle(3,7,112,94);
        s.Depth=.45f;
        return s;
    }
    static Structure Wall(Sprite s,int id,bool platform=false) {
        var structure=Empty<Structure>();
        var p=Empty<StructurePrefab>();
        Set(p,"Sprite",s);Set(p,"Body",true); Set(p,"Platform",platform);
        Set(structure,"Prefab",p);Set(structure,"ID",(ushort)id);return structure;
    }
    static int hits, depthHits; static void DepthHit(){depthHits++;}
    static bool active;
    static bool Use(ref bool __result) {__result=active;return false;}
    static void Hit() {hits++;}
    static List<Structure> trace=new();
    static bool Capture(Structure __instance) {trace.Add(__instance);return false;}
    internal static void Run(Assembly mod) {
        var type=mod.GetType("ReboundGuard.MapGeometry",true);
        var plugin=mod.GetType("ReboundGuard.Plugin",true);
        var setting=AccessTools.Field(mod.GetType("ReboundGuard.Settings",true),"CacheMapGeometry");
        var installed=AccessTools.Field(type,"Installed");
        var h=new Harmony((string)AccessTools.Field(plugin,"HarmonyId").GetRawConstantValue());
        setting.SetValue(null,true);
        AccessTools.Method(type,"Install").Invoke(null,new object[]{h});
        Console.WriteLine($"installed={installed.GetValue(null)}");
        if (!(bool)installed.GetValue(null)) throw new Exception("gate disabled");
        var method=AccessTools.Method(type,"DrawTiles"); h.Patch(AccessTools.Method(type.GetNestedType("DepthOrder",BindingFlags.NonPublic),"Prepare"), prefix:new HarmonyMethod(typeof(Check),nameof(DepthHit)));
        var meter=new Harmony("isolated-geometry-harness");
        meter.Patch(AccessTools.PropertyGetter(type,"Active"),prefix:new HarmonyMethod(typeof(Check),nameof(Use)));
        meter.Patch(AccessTools.Method(type.GetNestedType("Mesh",BindingFlags.NonPublic),"Render"),prefix:new HarmonyMethod(typeof(Check),nameof(Hit)));
        h.Patch(AccessTools.DeclaredMethod(typeof(Structure),"Draw",new[]{typeof(SpriteBatch),typeof(bool),typeof(bool),typeof(Effect)}),prefix:new HarmonyMethod(typeof(Check),nameof(Capture)));
        active=true;
        var tex=Tex(701,1023);var sprite=MakeSprite(tex);var wall=Wall(sprite,1);
        var reference=Batch();var actual=Batch();
        Console.WriteLine($"depth={wall.GetDrawDepth()} drawn={wall.DrawDamageEffect}");
        var rb=Get(reference,"_batcher");var ab=Get(actual,"_batcher");
        var count=Field(rb,"_batchItemCount");var list=Field(rb,"_batchItemList");
        var itemType=list.FieldType.GetElementType();
        var vertices=new[]{"vertexTL","vertexTR","vertexBL","vertexBR"}.Select(n=>AccessTools.Field(itemType,n)).ToArray();
        var itemTexture=AccessTools.Field(itemType,"Texture");var sortKey=AccessTools.Field(itemType,"SortKey");
        int frames=0,quads=0,verts=0,fails=0,layouts=0;
        var rng=new Random(301208);
        float R(float from,float to)=>from+(to-from)*rng.NextSingle();
        foreach (var mode in new[]{SpriteSortMode.Deferred,SpriteSortMode.Texture,SpriteSortMode.BackToFront,SpriteSortMode.FrontToBack}) {
            Set(reference,"_sortMode",mode);Set(actual,"_sortMode",mode);
            foreach(var fx in new[]{SpriteEffects.None,SpriteEffects.FlipHorizontally,SpriteEffects.FlipVertically,SpriteEffects.FlipHorizontally|SpriteEffects.FlipVertically})
            for(int i=0;i<80;i++) {
                layouts++;
                if(i%19==0){tex=Tex(641+i,761+i);Set(sprite,"texture",tex);}
                int w=17+rng.Next(70),hgt=19+rng.Next(62);
                var rect=new Rectangle(rng.Next(40),rng.Next(80),w,hgt);
                sprite.SourceRect=rect;
                Vector2 origin=i%2==0?new Vector2(w/2,hgt/2):new Vector2(R(-3,90),R(-3,90));
                Vector2 scale=i%3==0?Vector2.One:new Vector2(R(.15f,2.3f),R(.25f,3.45f));
                Vector2 size=new Vector2((int)(w*scale.X*R(1.5f,9)),(int)(hgt*scale.Y*R(.2f,7)));
                Vector2 offset=i%4==0?Vector2.Zero:new Vector2(R(-3,w*2),R(-8,hgt*2));
                Vector2 pos=new Vector2(R(-195000,195000),R(-72000,72000));
                float depth=R(.0001f,.99999f);
                Color tint=new Color(120,130,230,240);
                int slot=i%3;
                for(int run=0;run<5;run++) {
                    if(run==2) {pos.X+=R(-30000,12000);pos.Y-=R(-800,25000);}
                    if(run==3) {tint=new Color(240,80,120,40);depth=R(.0001f,.99999f);}
                    if(run==4) {size+=new Vector2(5,3); offset.X+=0.25f;}
                    count.SetValue(rb,0);count.SetValue(ab,0);
                    sprite.DrawTiled(reference,pos,size,fx,0f,origin,tint,offset,scale,depth);
                    method.Invoke(null,new object[]{sprite,actual,pos,size,fx,0f,origin,tint,offset,scale,depth,wall,slot});
                    frames++;
                    int n=(int)count.GetValue(rb);
                    if(n!=(int)count.GetValue(ab))throw new Exception("quad count mismatch");
                    var ra=(Array)list.GetValue(rb); var aa=(Array)list.GetValue(ab);
                    for(int j=0;j<n;j++){
                        var a=ra.GetValue(j);var b=aa.GetValue(j);
                        if(!ReferenceEquals(itemTexture.GetValue(a),itemTexture.GetValue(b)))throw new Exception("texture mismatch");
                        if(mode!=SpriteSortMode.Deferred&&!sortKey.GetValue(a).Equals(sortKey.GetValue(b)))throw new Exception("sort mismatch");
                        foreach(var vf in vertices) {
                            var v1=(VertexPositionColorTexture)vf.GetValue(a);var v2=(VertexPositionColorTexture)vf.GetValue(b);
                            if(!MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref v1,1)).SequenceEqual(MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref v2,1)))) {
                                if(fails++<5)Console.WriteLine($"FAIL mode={mode} fx={fx} i={i} n={run} quad={j} field={vf.Name} native={v1.Position} {v1.TextureCoordinate} {v1.Color} ra={v2.Position} {v2.TextureCoordinate} {v2.Color}");
                            }
                            verts++;
                        }
                        quads++;
                    }
                }
            }
        }
        Console.WriteLine($"layouts={layouts} calls={frames} hits={hits} quads={quads} vertices={verts} bitwise mismatches={fails}");
        if(hits!=frames||fails>0)throw new Exception("mesh mismatch");
        var visible=new List<MapEntity>();
        AccessTools.Field(typeof(Submarine),"visibleEntities").SetValue(null,visible);
        for(int i=0;i<120;i++){var m=Wall(sprite,i%20,i%9==0);m.SpriteDepth=(i%7)*.01f+.16f;visible.Add(m);}
        int passes=0,checkedWalls=0;
        for(int p=0;p<240;p++) {
            if(p%5==0)visible.Reverse();
            if(p%4==0){var index=rng.Next(visible.Count);visible[index].SpriteDepth=R(.005f,.988f);}
            if(p%8==0) visible.RemoveAt(rng.Next(visible.Count));
            if(p%9==0) visible.Insert(rng.Next(visible.Count),Wall(sprite,p,p%18==0));
            active=false; trace.Clear();
            Submarine.DrawDamageable(reference,null);
            var orig=trace.ToArray();
            active=true; trace.Clear();
            Submarine.DrawDamageable(actual,null);
            if(!orig.SequenceEqual(trace))throw new Exception($"depth ordering mismatch pass={p}");
            passes++;checkedWalls+=orig.Length;
        }
        Console.WriteLine($"damage passes={passes} depth hits={depthHits} wall draws={checkedWalls} ordering mismatches=0");
        if(depthHits!=passes)throw new Exception("sorting skipped");
        active=true;
        int filters=0;
        Predicate<MapEntity> predicate=m=>{filters++;return m.ID%2==0;};
        trace.Clear();
        Submarine.DrawDamageable(actual,null,false,predicate);
        if(filters<=0||trace.Any(m=>m.ID%2!=0)||depthHits!=passes)throw new Exception("custom filter bypassed");
        var before=hits;
        var cases=0;
        foreach(var reason in new[]{"angle","rotation","damage","tiny","oversize","disabled","null-depth"}) {
            var angle=reason=="angle"?.75f:0f;
            sprite.rotation=reason=="rotation"?1.1f:0f;
            Set(wall,"HasDamage",reason=="damage");
            active=reason!="disabled";
            var size=new Vector2(268,174);
            if(reason=="tiny")size=new Vector2(2,2);
            if(reason=="oversize")size=new Vector2(1200,1200);
            var fx=SpriteEffects.FlipHorizontally;
            var shift=new Vector2(13.25f,427.75f);
            var origin=Vector2.Zero;
            var tint=new Color(143,171,62,173);
            float? depth=reason=="null-depth"?null:.66f;
            count.SetValue(rb,0);count.SetValue(ab,0);
            sprite.DrawTiled(reference,shift,size,fx,angle,origin,tint,Vector2.Zero,Vector2.One,depth);
            method.Invoke(null,new object[]{sprite,actual,shift,size,fx,angle,origin,tint,Vector2.Zero,Vector2.One,depth,wall,1});
            if(!count.GetValue(rb).Equals(count.GetValue(ab))||hits!=before)throw new Exception("fallback missing: "+reason);
            var ra=(Array)list.GetValue(rb); var aa=(Array)list.GetValue(ab);
            for(int j=0;j<(int)count.GetValue(rb);j++)foreach(var vf in vertices) {
                var v1=(VertexPositionColorTexture)vf.GetValue(ra.GetValue(j));var v2=(VertexPositionColorTexture)vf.GetValue(aa.GetValue(j));
                if(!MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref v1,1)).SequenceEqual(MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref v2,1)))) throw new Exception("fallback vertex mismatch: "+reason);
            }
            cases++;
        }
        var gate=AccessTools.Field(type,"gate").GetValue(null);
        var allow=AccessTools.Method(gate.GetType(),"Allow");
        if(!(bool)allow.Invoke(gate,new object[]{true})) throw new Exception("gate should permit internal patches");
        var foreign=new Harmony("mock-other-mod");
        foreign.Patch(AccessTools.PropertyGetter(typeof(Structure),"DrawDamageEffect"),prefix:new HarmonyMethod(typeof(Check),nameof(DepthHit)));
        if((bool)allow.Invoke(gate,new object[]{true}) || (bool)installed.GetValue(null)) throw new Exception("foreign mod not respected");
        Console.WriteLine($"fallback cases={cases} predicate calls={filters} late foreign patch: gate retired");
    }
}
