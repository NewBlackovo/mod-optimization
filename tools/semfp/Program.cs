// Offline semantic fingerprints with the mod's own SemanticFingerprint code.
// args: <assembly.dll> <probeDir;probeDir...> <spec>...
//   spec: Namespace.Type::Method          every overload, printed with its parameter types
//         closure:Namespace.Type::Method  callee-closure fingerprint within Farseer + XNATypes
using System.Reflection;
using System.Runtime.Loader;
using ReboundGuard;

var dirs = args[1].Split(';');
var ctx = new AssemblyLoadContext("semfp", false);
ctx.Resolving += (c, n) =>
{
    // Framework assemblies come from this runtime (a newer reference version still has the
    // same types for decoding purposes); game/library assemblies from the probe directories.
    if (n.Name.StartsWith("System.") || n.Name.StartsWith("Microsoft.") || n.Name is "mscorlib" or "netstandard")
        return AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName(n.Name));
    foreach (var d in dirs) { var p = Path.Combine(d, n.Name + ".dll"); if (File.Exists(p)) return c.LoadFromAssemblyPath(p); }
    return null;
};
var asm = ctx.LoadFromAssemblyPath(Path.GetFullPath(args[0]));
const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
foreach (string raw in args.Skip(2))
{
    bool closure = raw.StartsWith("closure:");
    string spec = closure ? raw["closure:".Length..] : raw;
    int split = spec.LastIndexOf("::", StringComparison.Ordinal);
    Type type = asm.GetType(spec[..split], false) ?? ctx.LoadFromAssemblyName(new AssemblyName("Farseer.NetStandard")).GetType(spec[..split], true);
    string name = spec[(split + 2)..];
    var methods = name == ".ctor" ? type.GetConstructors(All).Cast<MethodBase>() : type.GetMethods(All).Where(m => m.Name == name);
    foreach (MethodBase m in methods)
    {
        string parameters = string.Join(",", m.GetParameters().Select(p => SemanticFingerprint.Name(p.ParameterType)));
        string value = closure
            ? SemanticFingerprint.OfClosure(m, ctx.Assemblies.Where(a => a.GetName().Name is "Farseer.NetStandard" or "XNATypes").ToList())
            : SemanticFingerprint.Of(m);
        Console.WriteLine($"{(closure ? "closure:" : "")}{spec}({parameters})\t{value}");
        if (Environment.GetEnvironmentVariable("SEMFP_DUMP") == "1" && !closure) Console.Error.WriteLine(SemanticFingerprint.Text(m));
    }
}
