using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using System.Xml.Linq;

static partial class Program
{
    static readonly List<(string name, object value, bool xml)> written = new();
    static bool RecordDefault(SerializableProperty __instance, object __1)
    {
        written.Add((__instance.Name, __1, false));
        return false;
    }
    static bool RecordXml(SerializableProperty __instance, string __1)
    {
        written.Add((__instance.Name, __1, true));
        return false;
    }
    static void Creation()
    {
        var module = Module("ItemCreation");
        foreach (var key in new[]{"typesActive","defaultsActive"})
            Expect((bool)AccessTools.Field(module,key).GetValue(null),key);
        var load = AccessTools.Method(typeof(ItemComponent),"Load",new[]{typeof(ContentXElement),typeof(Item),typeof(bool)});
        Patched(load,"Builtin");
        var find = AccessTools.Method(module,"Builtin").CreateDelegate<Func<IEnumerable<Type>,Identifier,Type>>();
        var source = ReflectionUtils.GetDerivedNonAbstract<ItemComponent>();
        var all = source.ToArray();
        foreach (var component in all)
        {
            var key = component.Name.ToLowerInvariant().ToIdentifier();
            Expect(find(source,key)==all.First(t=>t.Name==key), "component order");
        }
        Expect(find(source,"NotARealPluginComponent".ToIdentifier())==null, "unknown plugin component");
        var name = all[0].Name.ToIdentifier();
        Expect(find(all,name)==null, "nonimmutable provider");
        Expect(find(System.Collections.Immutable.ImmutableArray.Create(all[0], typeof(Program)), name)==null,"plugin types");
        Switch("AccelerateItemCreation",false);
        Expect(find(source,name)==null, "component switch");
        var x = Stub<Item>();
        var setter = new Harmony("dev2.check.setters");
        setter.Patch(AccessTools.DeclaredMethod(typeof(SerializableProperty),"TrySetValue",new[]{typeof(object),typeof(object)}),
            prefix:new HarmonyMethod(typeof(Program),nameof(RecordDefault)));
        setter.Patch(AccessTools.DeclaredMethod(typeof(SerializableProperty),"TrySetValue",new[]{typeof(object),typeof(string)}),
            prefix:new HarmonyMethod(typeof(Program),nameof(RecordXml)));
        var props = SerializableProperty.GetProperties(x);
        var xml = new XElement("item",new XAttribute("ignored","unknown"));
        foreach (var p in props.Values.Where(p=>p.GetAttribute<Serialize>()!=null).Take(10))
            xml.Add(new XAttribute(p.Name,"text!"));
        var mutable = props.Values.First(p=>p.GetAttribute<Serialize>()!=null && p.GetAttribute<CustomDefaultValueAttribute>()==null);
        int i = Array.FindIndex(mutable.Attributes, a=>a is Serialize);
        var original = mutable.Attributes[i];
        for (int pass=0; pass<4; pass++)
        {
            mutable.Attributes[i] = pass==1 ? new ObsoleteAttribute() : original;
            var element = pass==3 ? null : xml;
            Switch("AccelerateItemCreation",false);
            written.Clear();
            var expected=SerializableProperty.DeserializeProperties(x,element);
            var calls=written.ToArray();
            written.Clear();
            Switch("AccelerateItemCreation",true);
            var actual=SerializableProperty.DeserializeProperties(x,element);
            Expect(ReferenceEquals(actual,expected) && written.SequenceEqual(calls) && written.Count>0, "default/XML setter mismatch");
            if (pass==0) Console.WriteLine($"component index {all.Length} types, {written.Count} writes including {written.Count(p=>p.xml)} XML overrides");
        }
        var setting=AccessTools.Field(Module("Settings"),"AccelerateItemCreation");
        Time("itemDefaults",300,on=>{
            setting.SetValue(null,on);
            written.Clear();
            SerializableProperty.DeserializeProperties(x,xml);
        });
        setting.SetValue(null,true);
        setter.UnpatchSelf();
    }
}
