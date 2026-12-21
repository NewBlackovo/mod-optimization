using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Barotrauma;

internal static class PackageCheck
{
    // Dependency-only LuaCs package. There are no registered content files.
    internal static void Run(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        var xml=XElement.Load(path);
        if (xml.Elements().Any(e=>e.Name.LocalName!="Dependency"))
            throw new InvalidOperationException("ContentFile list must be loaded for this manifest");
        const BindingFlags all=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
        var type=typeof(ContentPackage);
        var instance=RuntimeHelpers.GetUninitializedObject(typeof(RegularPackage));
        type.GetField("<Name>k__BackingField",all).SetValue(instance,xml.Attribute("name").Value);
        type.GetField("ModVersion",all).SetValue(instance,xml.Attribute("modversion").Value);
        foreach(string name in new[]{"<Files>k__BackingField","FileGroups"})
        {
            var field=type.GetField(name,all);
            var empty=field.FieldType.GetField("Empty",BindingFlags.Static|BindingFlags.Public);
            field.SetValue(instance,empty.GetValue(null));
        }
        var result=type.GetMethod("CalculateHash",all).Invoke(instance,new object[]{false,null,null});
        string hash=(string)result.GetType().GetField("StringRepresentation",all).GetValue(result);
        if(hash!=xml.Attribute("expectedhash").Value) throw new InvalidOperationException("expectedhash mismatch "+hash);
        Console.WriteLine("Game ContentPackage.CalculateHash PASS expectedhash="+hash);
    }
}
