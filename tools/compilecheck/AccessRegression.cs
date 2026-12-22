using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

internal static class AccessRegression
{
    // Exercise the same image boundary as LuaCs, not a Roslyn project reference.
    internal static void Check(CSharpCompilation ra, byte[] clean)
    {
        var imports = ra.SyntaxTrees.Single(t => t.FilePath == "<imports>");
        var next = ra.RemoveAllSyntaxTrees().AddSyntaxTrees(imports).WithAssemblyName("NextMod");
        var consumer = next.AddReferences(MetadataReference.CreateFromImage(clean));
        RequireSuccess(consumer, "downstream");
        var attribute = consumer.Assembly.GetAttributes().First(a =>
            a.AttributeClass?.Name == "IgnoresAccessChecksToAttribute");
        if (attribute.AttributeClass.ContainingAssembly.Identity.Name != "MonoMod.Utils")
            throw new Exception("Downstream attribute binding changed");

        foreach (string visibility in new[] { "public", "internal" })
        {
            var prior = next.RemoveAllSyntaxTrees().WithAssemblyName("EarlierMod").AddSyntaxTrees(
                CSharpSyntaxTree.ParseText(@"
namespace System.Runtime.CompilerServices {
    [System.AttributeUsage(System.AttributeTargets.Assembly, AllowMultiple=true)]
    " + visibility + @" sealed class IgnoresAccessChecksToAttribute : System.Attribute {
        public IgnoresAccessChecksToAttribute(string name) { }
    }
}", (CSharpParseOptions)imports.Options));
            var reference = MetadataReference.CreateFromImage(RequireSuccess(prior, "fixture"));
            if (!next.AddReferences(reference).GetDiagnostics().Any(d => d.Id == "CS0433"))
                throw new Exception("Missing CS0433 negative control");
            var mixed = ra.AddReferences(reference);
            var image = RequireSuccess(mixed, "RA after " + visibility + " duplicate");
            if (mixed.Assembly.GetAttributes().Count(a => a.AttributeClass?.Name ==
                "IgnoresAccessChecksToAttribute" && SymbolEqualityComparer.Default.Equals(
                    a.AttributeClass.ContainingAssembly, mixed.Assembly)) < 5)
                throw new Exception("RA grants did not bind locally");
            RequireSuccess(next.AddReferences(MetadataReference.CreateFromImage(image)), "isolated downstream");
            Console.WriteLine($"PASS {visibility} duplicate: control CS0433, RA compiled, downstream without earlier mod OK");
        }
        Console.WriteLine("PASS clean downstream binds MonoMod.Utils");
    }

    private static byte[] RequireSuccess(CSharpCompilation compilation, string label)
    {
        using var bytes = new MemoryStream();
        var result = compilation.Emit(bytes);
        if (!result.Success)
            throw new Exception(label + ": " + string.Join("\n", result.Diagnostics.Where(d =>
                d.Severity == DiagnosticSeverity.Error).Take(5)));
        return bytes.ToArray();
    }
}
