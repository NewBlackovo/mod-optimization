using System.Reflection;
using System.Xml.Linq;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;

static partial class Program
{
    static Action insideConstructor;
    public static bool OnlyTestContent()
    {
        insideConstructor();
        return false;
    }
    static void XmlTests()
    {
        const string module="ItemXmlLookup";
        var setting=AccessTools.Field(Module("Settings"),"AccelerateItemCreation");
        setting.SetValue(null,true);
        AccessTools.Method(Module(module),"Install").Invoke(null,new object[]{owner});
        Ensure((bool)Read(module,"Installed"),"XML lookup gate");
        var method=AccessTools.DeclaredMethod(typeof(XMLExtensions),"GetAttribute",
            new[]{typeof(XElement),typeof(string),typeof(StringComparison)});
        var find=method.CreateDelegate<Func<XElement,string,StringComparison,XAttribute>>();
        var xml=XElement.Parse("<item xmlns:t='test' t:flag='namespace' FLAG='first' flag='second' Îtem='unicode'/>");
        var empty=new XElement("none");
        int checks=0;
        (XAttribute value,Type error,string param) Outcome(XElement source,string key,StringComparison comparison)
        {
            try { return (find(source,key,comparison),null,null); }
            catch (Exception e) { return (null,e.GetType(),(e as ArgumentException)?.ParamName); }
        }
        void Compare(XElement source,string key,StringComparison comparison)
        {
            setting.SetValue(null,false);
            var native=Outcome(source,key,comparison);
            setting.SetValue(null,true);
            var active=Outcome(source,key,comparison);
            Ensure(native==active,$"XML mismatch {key}/{comparison}");
            checks++;
        }
        const StringComparison fold=StringComparison.OrdinalIgnoreCase;
        Ensure(find(xml,"flag",fold).Value=="first" && (long)Read(module,"Attempts")==0,"XML escaped construction scope");

        // Exercise the real constructor entry and finalizer. Suppress all
        // gameplay work by replacing only the test body with synthetic XML.
        var test=new Harmony("ra.entity3.synthetic.component");
        var scope=AccessTools.Constructor(typeof(Item),new[]{typeof(Rectangle),typeof(ItemPrefab),
            typeof(Submarine),typeof(bool),typeof(ushort)});
        test.Patch(scope,prefix:new HarmonyMethod(typeof(Program),nameof(OnlyTestContent)) {priority=Priority.Last});
        void Create() => _=new Item(default(Rectangle),null,null,false,0);
        insideConstructor=()=>{
            Ensure((int)Read(module,"depth")==1,"missing item scope");
            foreach (var source in new[]{xml,empty,null})
                foreach (var key in new[]{"flag","FLAG","{test}flag","{test}FLAG","îtem","unknown","",null})
                    foreach (var comparison in new[]{0,1,2,3,4,5,-1,6})
                        Compare(source,key,(StringComparison)comparison);
            // A simulated mod changes order, content and identity at runtime.
            xml.Attribute("FLAG").Remove();
            Ensure(find(xml,"FLAG",fold).Value=="second","stale attribute");
            xml.Attribute("flag").Value="new value";
            Compare(xml,"flag",fold);
            xml.ReplaceAttributes(new XAttribute("fLaG",13));
            Compare(xml,"flag",fold);
            Ensure(XMLExtensions.GetAttributeInt(xml,"flag",-1)==13,"int conversion");
            xml.RemoveAttributes();
            Ensure(XMLExtensions.GetAttributeInt(xml,"flag",-1)==-1,"missing fallback");
            int depth=(int)Read(module,"depth");
            insideConstructor=()=>Ensure((int)Read(module,"depth")==depth+1,"nested item scope");
            Create();
            Ensure((int)Read(module,"depth")==depth,"lost item scope");

            // Allocation count, no elapsed-time benchmark.
            xml.SetAttributeValue("item","1");
            long Allocations(bool active)
            {
                setting.SetValue(null,active);
                long start=GC.GetAllocatedBytesForCurrentThread();
                for(int i=0;i<4096;i++)
                {
                    var found=find(xml,(i&1)==0 ? "item" : "missing",fold);
                    Ensure((found!=null)==((i&1)==0),"allocation fixture");
                }
                return GC.GetAllocatedBytesForCurrentThread()-start;
            }
            _=Allocations(false); _=Allocations(true);
            long baseline=Allocations(false), changed=Allocations(true);
            Console.WriteLine($"XML lookups=4096 threadBytes disabled={baseline} enabled={changed}");
            Ensure(changed<baseline,"no XML allocation improvement");
        };
        Create();
        Ensure((int)Read(module,"depth")==0,"scope remained after success");
        var failure=new InvalidOperationException("synthetic content fault");
        insideConstructor=()=>throw failure;
        try { Create(); throw new Exception("missing constructor fault"); }
        catch(Exception ex) when(ReferenceEquals(ex,failure)) {}
        Ensure((int)Read(module,"depth")==0,"scope remained after failure");
        insideConstructor=null;
        var attempts=(long)Read(module,"Attempts");
        var hits=(long)Read(module,"Hits");
        var fallbacks=(long)Read(module,"Fallbacks");
        Ensure(attempts==hits+fallbacks && hits>0 && fallbacks>0,"XML counters");
        Console.WriteLine($"ItemXmlLookup: {checks} native comparisons; attempts={attempts} hits={hits} fallback={fallbacks} matches={Read(module,"Matches")}");
        var filter=AccessTools.DeclaredMethod(typeof(XMLExtensions),"GetAttribute",
            new[]{typeof(XElement),typeof(Func<XAttribute,bool>)});
        test.Patch(filter,postfix:new HarmonyMethod(typeof(Program),nameof(XmlPostfix)));
        AccessTools.Method(Module("FeatureGate"),"Refresh").Invoke(null,null);
        Ensure(!(bool)Read(module,"Installed"),"patched XML predicate overload");
        test.UnpatchSelf();
        Console.WriteLine("XML order, live mutation, namespace, invalid input, nested entry, failure and foreign patch passed");
    }
    public static void XmlPostfix() {}
}
