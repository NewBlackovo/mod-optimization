using System.Diagnostics;
using System.Reflection;
using Barotrauma.Networking;
using HarmonyLib;

// Exercise the real FileTransferOut constructor, including its exception handler.
internal static class TransferCheck
{
    private static int calls, fail;
    private static void Tap()
    {
        if (++calls<=fail) throw new IOException("synthetic temporary read failure");
    }
    private static void Other() { }
    internal static void Run(Assembly mod,string file,Harmony h,Harmony other)
    {
        const BindingFlags all=BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public|BindingFlags.Instance;
        Type t=mod.GetType("ReboundGuard.TransferRead",true);
        var option=mod.GetType("ReboundGuard.Settings",true).GetField("SingleTransferRead",all);
        var transfer=typeof(GameServer).Assembly.GetType("Barotrauma.Networking.FileSender+FileTransferOut",true);
        var ctor=transfer.GetConstructors(all).Single(c=>c.GetParameters().Length==3);
        var read=AccessTools.Method(typeof(Barotrauma.IO.File),"ReadAllBytes",new[]{typeof(string),typeof(bool)});
        var data=transfer.GetField("<Data>k__BackingField",all);
        var contents=new byte[4*1024*1024];
        new Random(1170).NextBytes(contents);
        File.WriteAllBytes(file,contents);
        void Require(bool ok,string label)
        {
            if(!ok) throw new InvalidOperationException("transfer check "+label);
        }
        byte[] Load() => (byte[])data.GetValue(ctor.Invoke(new object[]{null,(FileTransferType)0,file}));
        void Check(int expected,string label)
        {
            calls=0;
            Require(Load().AsSpan().SequenceEqual(contents) && calls==expected,label+" reads="+calls);
        }
        h.Patch(read,prefix:new HarmonyMethod(typeof(TransferCheck),nameof(Tap)));
        Check(5,"original");
        t.GetMethod("Install",all).Invoke(null,new object[]{h});
        Require((bool)t.GetField("installed",all).GetValue(null),"install");
        Check(1,"single");
        foreach(bool enabled in new[]{false,true})
        {
            option.SetValue(null,enabled);
            calls=0;
            long start=GC.GetAllocatedBytesForCurrentThread();
            var sw=Stopwatch.StartNew();
            for(int i=0;i<8;i++) Require(Load().AsSpan().SequenceEqual(contents),"payload");
            long bytes=GC.GetAllocatedBytesForCurrentThread()-start;
            Require(calls==(enabled?8:40),"call count");
            Console.WriteLine($"transfer 8x4MiB single={enabled} reads={calls} ms={sw.Elapsed.TotalMilliseconds:F3} threadBytes={bytes}");
        }
        var first=Load();
        contents[0]^=0xff;
        File.WriteAllBytes(file,contents);
        Check(1,"fresh transfer");
        Require(contents[0]!=first[0],"independent snapshot");
        fail=1;
        Check(2,"retry");
        fail=5; calls=0;
        try { Load(); throw new Exception("final read exception lost"); }
        catch(TargetInvocationException e) when(e.InnerException is IOException) { Require(calls==5,"final attempt"); }
        fail=0;
        other.Patch(read,postfix:new HarmonyMethod(typeof(TransferCheck),nameof(Other)));
        Check(5,"late foreign patch");
        other.UnpatchSelf();
        Check(1,"reactivation");
        contents=Array.Empty<byte>();
        File.WriteAllBytes(file,contents);
        Check(1,"empty");
        Console.WriteLine("transfer PASS native=5 optimized=1 retry=2 exhausted=5 foreign=5 resumed=1 fresh=1 empty=1");
    }
}
