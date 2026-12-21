using System;
using Barotrauma;

namespace ReboundGuard
{
    // Version policy. Patches whose transpilers validate the exact IL shape themselves
    // may run on every listed game build; hash-audited features still need a matching
    // fingerprint (see Fingerprints.cs) and fall back to vanilla code otherwise.
    internal static class GameVersions
    {
        internal static readonly Version Legacy = new Version(1, 13, 4, 0);
        // 1.15.30.0 DLC Companion Update: vanilla plugin system, LuaCs as a plugin.
        private static readonly Version PluginEraFirst = new Version(1, 15, 30, 0);

        internal static Version Current { get; } = typeof(Item).Assembly.GetName().Version;
        internal static bool IsServer => typeof(Item).Assembly.GetName().Name == "DedicatedServer";
        internal static string Role => IsServer ? "server" : "client";

        // Only admits a build to per-method checks. Never a substitute for the
        // exact instruction, wire format and third-party patch checks at the site.
        internal static bool CanAudit(Version version) =>
            IsPluginEra(version) && version.Build >= 40;
        internal static bool SupportsMethodAudit { get; } = CanAudit(Current);

        internal static bool IsPluginEra(Version version) =>
            version != null && version.Major == 1 && version.Minor == 15 && version >= PluginEraFirst;

        // Shape-validated patches: the transpiler throws on unknown IL, and the caller
        // isolates that failure to the single feature.
        internal static bool AllowsShapeValidatedPatches(Version version) => version == Legacy || IsPluginEra(version);
    }
}
