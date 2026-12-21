using System;
using System.Reflection;
using Barotrauma;

namespace ReboundGuard
{
    // The Linux target is identified from the managed game assembly, not the
    // OS hosting the offline verifier. Posix64 alone is never a method permit.
    internal static class Linux11540
    {
        internal static readonly bool Server = IsServerBuild();

        private static bool IsServerBuild()
        {
            if (!GameVersions.IsServer || GameVersions.Current != new Version(1, 15, 40, 0)) return false;
            try
            {
                foreach (var reference in typeof(Item).Assembly.GetReferencedAssemblies())
                    if (reference.Name == "Facepunch.Steamworks.Posix64") return true;
            }
            catch (Exception) { }
            return false;
        }

        internal static bool Match(MethodBase method, string fingerprint) =>
            Server && method != null && fingerprint?.Length == 65 && fingerprint[0] == 'S' &&
            SemanticFingerprint.Of(method) == fingerprint;
    }
}
