// Reproduces LuaCsForBarotrauma (plugin build) script compilation for a mod's CSharp folder.
// args: <role: SERVER|CLIENT> <modCSharpDir> <referenceDir>...
// Every *.dll under the reference directories is added as a metadata reference
// (game assemblies should be the publicized ones shipped by LuaCs).
using System.Collections.Immutable;
using System.Reflection;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

string role = args[0];
string modDir = args[1];
var parse = CSharpParseOptions.Default.WithPreprocessorSymbols(role);
string folder = role == "SERVER" ? "Server" : "Client";

var trees = new List<SyntaxTree>();
string imports = new StringBuilder()
    .AppendLine("global using LuaCsHook = Barotrauma.LuaCs.Compatibility.ILuaCsHook;")
    .AppendLine("global using System.Reflection;")
    .AppendLine("global using Barotrauma;")
    .AppendLine("global using Barotrauma.LuaCs;")
    .AppendLine("global using Barotrauma.LuaCs.Compatibility;")
    .AppendLine("using System.Runtime.CompilerServices;")
    .AppendLine("[assembly: IgnoresAccessChecksTo(\"BarotraumaCore\")]")
    .AppendLine(role == "SERVER" ? "[assembly: IgnoresAccessChecksTo(\"DedicatedServer\")]" : "[assembly: IgnoresAccessChecksTo(\"Barotrauma\")]")
    .ToString();
trees.Add(CSharpSyntaxTree.ParseText(imports, parse, "<imports>"));
foreach (string sub in new[] { "Shared", folder })
{
    string dir = Path.Combine(modDir, sub);
    if (!Directory.Exists(dir)) continue;
    foreach (string file in Directory.GetFiles(dir, "*.cs", SearchOption.AllDirectories))
    {
        string text = File.ReadAllText(file)
            .Replace("GameMain.LuaCs", "LuaCsSetup.Instance")
            .Replace(" Client.ClientList", " ModUtils.Client.ClientList")
            .Replace(" Barotrauma.Networking.Client.ClientList", " ModUtils.Client.ClientList")
            .Replace("ItemPrefab.GetItemPrefab", "ModUtils.ItemPrefab.GetItemPrefab");
        trees.Add(CSharpSyntaxTree.ParseText(text, parse, file));
    }
}

var excluded = new[] { "System.Collections.Immutable", "System.Reflection.Metadata" };
var refs = Basic.Reference.Assemblies.Net80.References.All
    .Where(r => !excluded.Contains(Path.GetFileNameWithoutExtension(r.FilePath)))
    .Cast<MetadataReference>().ToList();
var seen = new HashSet<string>(refs.Select(r => Path.GetFileNameWithoutExtension(((PortableExecutableReference)r).FilePath)), StringComparer.OrdinalIgnoreCase);
foreach (string dir in args.Skip(2))
{
    foreach (string dll in Directory.GetFiles(dir, "*.dll"))
    {
        string name = Path.GetFileNameWithoutExtension(dll);
        // Steam ships both roles in one folder. Adding both makes shared types ambiguous.
        if (name == (role == "SERVER" ? "Barotrauma" : "DedicatedServer") || name == "ICSharpCode.Decompiler") continue;
        if ((name.StartsWith("System.") && name is not "System.Collections.Immutable" and not "System.Reflection.Metadata") || name.StartsWith("Microsoft.") || name is "mscorlib" or "netstandard" or "WindowsBase" || name.StartsWith("api-ms")) continue;
        if (!seen.Add(name)) continue;
        try { System.Reflection.Metadata.MetadataReader _ = null; using var s = File.OpenRead(dll); using var pe = new System.Reflection.PortableExecutable.PEReader(s); if (!pe.HasMetadata) continue; }
        catch { continue; }
        refs.Add(MetadataReference.CreateFromFile(dll));
    }
}

var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
    .WithMetadataImportOptions(MetadataImportOptions.All)
    .WithOptimizationLevel(OptimizationLevel.Release)
    .WithAllowUnsafe(true);
typeof(CSharpCompilationOptions).GetProperty("TopLevelBinderFlags", BindingFlags.Instance | BindingFlags.NonPublic)!
    .SetValue(options, (uint)1 << 25 | (uint)1 << 22 | (uint)1 << 1);

var compilation = CSharpCompilation.Create("ReboundGuardCheck", trees, refs, options);
using var output = new MemoryStream();
var result = compilation.Emit(output);
int errors = 0;
foreach (var d in result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error || d.IsWarningAsError))
{
    errors++;
    Console.WriteLine(d.ToString().Replace(modDir, ""));
}
Console.WriteLine($"{role}: success={result.Success}; errors={errors}; trees={trees.Count}; refs={refs.Count}");
if (result.Success && args.Length > 0)
{
    if (Environment.GetEnvironmentVariable("RA_CHECK_ACCESS") == "1")
        AccessRegression.Check(compilation, output.ToArray());
    string outPath = Path.Combine(Path.GetTempPath(), "ReboundGuardCheck_" + role + ".dll");
    File.WriteAllBytes(outPath, output.ToArray());
    Console.WriteLine("emitted " + outPath);
}
return result.Success ? 0 : 1;
