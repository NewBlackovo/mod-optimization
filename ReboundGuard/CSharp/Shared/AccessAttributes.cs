// LuaCs adds assembly attributes to every script and enables IgnoreAccessibility.
// A prior mod can therefore conflict with MonoMod.Utils even for internal types.
// Embedded keeps these source-local definitions out of later Roslyn imports.
// Do not remove the marker or add any assembly targets here.
namespace Microsoft.CodeAnalysis
{
    [System.Runtime.CompilerServices.CompilerGenerated]
    [Microsoft.CodeAnalysis.Embedded]
    internal sealed class EmbeddedAttribute : System.Attribute { }
}

namespace System.Runtime.CompilerServices
{
    [Microsoft.CodeAnalysis.Embedded]
    [System.AttributeUsage(System.AttributeTargets.Assembly, AllowMultiple = true)]
    internal sealed class IgnoresAccessChecksToAttribute : System.Attribute
    {
        public IgnoresAccessChecksToAttribute(string assemblyName) { AssemblyName = assemblyName; }
        public string AssemblyName { get; }
    }
}
