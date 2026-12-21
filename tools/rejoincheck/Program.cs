// Offline only. Redirect all save directories to a fresh fixture before querying.
using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using System.Text;
using System.Xml.Linq;
using Barotrauma;
using HarmonyLib;

static class Program
{
    private const BindingFlags All = BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static|BindingFlags.Instance;
    private static string directory;
    private static int foreignCalls;
    private static void Main(string[] args)
    {
        var dirs=args.Skip(1).Select(Path.GetFullPath).ToArray();
        AssemblyLoadContext.Default.Resolving+=(ctx,name)=>{
            foreach (var dir in dirs)
            {
                var p=Path.Combine(dir,name.Name+".dll");
                if (File.Exists(p)) return ctx.LoadFromAssemblyPath(p);
            }
            return null;
        };
        Run(AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(args[0])));
    }
    static void Check(bool ok,string title)
    {
        if (!ok) throw new Exception("rejoincheck failed: "+title);
    }
    static string Custom(SaveUtil.SaveType _) => null;
    static void Foreign() => foreignCalls++;
    static IEnumerable<CodeInstruction> Fixture(IEnumerable<CodeInstruction> source)
    {
        int replaced=0;
        foreach (var c in source)
        {
            if (c.opcode==OpCodes.Ldsfld && c.operand is FieldInfo f &&
                (f.Name=="DefaultMultiplayerSaveFolder" || f.Name=="LegacyMultiplayerSaveFolder"))
            {
                c.opcode=OpCodes.Ldstr;
                c.operand=f.Name.StartsWith("Default") ? directory : Path.Combine(directory,"missing");
                replaced++;
            }
            else if (c.opcode==OpCodes.Call && c.operand is MethodInfo m && m.Name=="GetSaveFolder")
            {
                c.operand=typeof(Program).GetMethod(nameof(Custom),All);
                replaced++;
            }
            yield return c;
        }
        Check(replaced==3,"isolate fixture paths");
    }
    static void Save(string path,string sub,int payload=100,bool compressed=false)
    {
        using var stream=new GZipStream(File.Create(path),compressed ? CompressionLevel.Fastest : CompressionLevel.NoCompression);
        using var writer=new BinaryWriter(stream);
        void Entry(string name,byte[] data)
        {
            writer.Write(name.Length);
            writer.Write(Encoding.Unicode.GetBytes(name));
            writer.Write(data.Length);
            writer.Write(data);
        }
        Entry("gamesession.xml",Encoding.UTF8.GetBytes($"<GameSession version=\"1.15.40.0\" submarine=\"{sub}\"><Items/></GameSession>"));
        Entry("vessel.sub",new byte[payload]);
    }
    static void Run(Assembly mod)
    {
        Type T(string name) => mod.GetType("ReboundGuard."+name,true);
        var t=T("CampaignMetadataReuse");
        object Field(string name) => t.GetField(name,All).GetValue(null);
        long Count(string name) => (long)Field(name);
        object Call(string name,params object[] args) => t.GetMethod(name,All).Invoke(null,args);
        var option=T("Settings").GetField("ReuseCampaignMetadata",All);
        var h=new Harmony((string)T("Plugin").GetField("HarmonyId",All).GetValue(null));
        var other=new Harmony("test.rejoin.other");
        directory=Directory.CreateTempSubdirectory("ra-rejoin-").FullName;
        var file=Path.Combine(directory,"test.save");
        var extra=Path.Combine(directory,"extra.save");
        try
        {
            PackageCheck.Run(Environment.GetEnvironmentVariable("RA_PACKAGE_FILELIST"));
            TransferCheck.Run(mod,extra,h,other);
            File.Delete(extra);
            Call("Install",h);
            Check((bool)Field("installed"),"install");
            var list=AccessTools.Method(typeof(SaveUtil),"GetSaveFiles");
            var native=AccessTools.Method(typeof(SaveUtil),"ExtractGameSessionRootElementFromSaveFile");
            h.Patch(list,transpiler:new HarmonyMethod(typeof(Program),nameof(Fixture)));
            var query=t.GetMethod("Catalog",All).CreateDelegate<Func<SaveUtil.SaveType,bool,bool,IReadOnlyList<CampaignMode.SaveInfo>>>();
            IReadOnlyList<CampaignMode.SaveInfo> Catalog() => query(SaveUtil.SaveType.Multiplayer,false,true);
            XElement Root()
            {
                t.GetField("listing",All).SetValue(null,true);
                try { return (XElement)Call("ReadRoot",file,false); }
                finally { t.GetField("listing",All).SetValue(null,false); }
            }
            Save(file,"alpha");
            Check(Catalog().Count==1 && Count("reads")==1 && Count("hits")==0,"cold");
            Check(Catalog().Count==1 && Count("hits")==1,"warm");
            Root().SetAttributeValue("submarine","edited");
            Check((string)Root().Attribute("submarine")=="alpha","isolated clone");
            var time=File.GetLastWriteTimeUtc(file);
            var size=new FileInfo(file).Length;
            Save(extra,"bravo");
            File.Move(extra,file,true);
            File.SetLastWriteTimeUtc(file,time);
            Check(size==new FileInfo(file).Length && File.GetLastWriteTimeUtc(file)==time,"same size and timestamp");
            Check((string)Root().Attribute("submarine")=="bravo" && Count("changed")==1,"replacement");
            Save(extra,"again");
            Check(Catalog().Count==2,"addition");
            File.Delete(extra);
            Check(Catalog().Count==1 && ((System.Collections.IDictionary)Field("entries")).Count==1,"deletion");
            var reads=Count("reads");
            option.SetValue(null,false);
            Check(Catalog().Count==1 && Count("reads")==reads,"disabled");
            option.SetValue(null,true);
            Check(SaveUtil.GetSaveFiles(SaveUtil.SaveType.Multiplayer,false,true).Count==1 && Count("reads")==reads,"ordinary listing");
            Check(Task.Run(()=>Catalog().Count).Result==1 && Count("reads")==reads,"worker bypass");
            other.Patch(native,prefix:new HarmonyMethod(typeof(Program),nameof(Foreign)));
            Check(Catalog().Count==1 && Count("reads")==reads && foreignCalls==1,"late observer");
            other.UnpatchSelf();
            using (var locked=File.Open(file,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
            {
                Type Outcome(Func<object> action)
                {
                    try { return action()?.GetType(); }
                    catch (TargetInvocationException ex) { return ex.InnerException.GetType(); }
                }
                var expected=Outcome(()=>native.Invoke(null,new object[] {file,false}));
                Check(expected!=typeof(XElement) && Outcome(Root)==expected && Count("changed")==2,"exclusive lock");
            }
            Save(file,"heavy",4*1024*1024,true);
            Check(Catalog().Count==1,"after lock");
            void Bench(bool reuse)
            {
                option.SetValue(null,reuse);
                Catalog();
                var before=GC.GetAllocatedBytesForCurrentThread();
                var watch=Stopwatch.StartNew();
                for (int i=0;i<8;i++) Check(Catalog().Count==1,"repeat query");
                var bytes=GC.GetAllocatedBytesForCurrentThread()-before;
                Console.WriteLine($"setup listing synthetic 8x4MiB archiveBytes={new FileInfo(file).Length} reuse={reuse} ms={watch.Elapsed.TotalMilliseconds:F3} threadBytes={bytes}");
            }
            Bench(false);
            Bench(true);
            Save(file,"dense",4*1024*1024,false);
            Bench(true);
            Bench(false);
            option.SetValue(null,true);
            var hits=Count("hits");
            Check(hits==22 && Count("changed")==3,"both payload shapes actually hit");
            Call("Clear");
            Check(Catalog().Count==1 && Count("hits")==hits,"round clear");
            Console.WriteLine($"rejoincheck PASS reads={Count("reads")} hits={hits} changes={Count("changed")}");
        }
        finally
        {
            other.UnpatchSelf();
            h.UnpatchSelf();
            File.Delete(file);
            File.Delete(extra);
            Directory.Delete(directory);
        }
    }
}
