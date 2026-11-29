using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using Barotrauma;
using FarseerPhysics.Dynamics.Contacts;
using HarmonyLib;

namespace ReboundGuard
{
    internal static class BinaryEvidence
    {
        // Startup only. Different LuaCs builds can have identical version numbers.
        internal static void Report()
        {
            Plugin.Log("environment: mod=" + Plugin.ModVersion + "; role=" + (typeof(Item).Assembly.GetName().Name == "DedicatedServer" ? "server" : "client") +
                "; build=" + Plugin.BuildLabel + "; runtime=" + Environment.Version + "; processors=" + Environment.ProcessorCount + "; max_workers=" + Settings.MaximumWorkers);
            foreach (Assembly assembly in new[] { typeof(Item).Assembly, typeof(ContactSolver).Assembly, typeof(Harmony).Assembly })
            {
                try
                {
                    using (var file = File.OpenRead(assembly.Location))
                        Plugin.Log("binary: name=" + assembly.GetName().Name + "; version=" + assembly.GetName().Version + "; sha256=" + Convert.ToHexString(SHA256.HashData(file)) +
                            "; debug_flags=" + (assembly.GetCustomAttribute<DebuggableAttribute>()?.DebuggingFlags.ToString() ?? "none"));
                }
                catch (Exception error) { Plugin.Log("binary evidence unavailable: " + assembly.GetName().Name + "; " + error.GetType().Name); }
            }
            // Every hash-audited native method, so one client run reports the values a
            // new game build needs (1.15 client fingerprints are not yet audited).
            foreach (MethodBase method in new[] { AccessTools.Method(typeof(GameScreen), "Update", new[] { typeof(double) }),
                AccessTools.Method(typeof(PhysicsBody), "Update"), AccessTools.Method(typeof(StatusEffect), "AddNearbyTargets"),
                AccessTools.Method(typeof(ContactSolver), "InitializeVelocityConstraints"),
                AccessTools.Method(typeof(Barotrauma.Items.Components.ItemContainer), "Update"),
                AccessTools.Method(typeof(Barotrauma.Items.Components.ItemContainer), "ShouldApplyEffects"),
                typeof(StatusEffect).GetMethods().FirstOrDefault(m => m.Name == "Apply" && m.GetParameters().Length == 5 &&
                    m.GetParameters()[3].ParameterType == typeof(System.Collections.Generic.IReadOnlyList<ISerializableEntity>)),
                AccessTools.Method(typeof(Item), "GetTags"),
                AccessTools.Method(typeof(PhysicsBody), "AddOrRemoveToActiveBodyList"), AccessTools.Method(typeof(PhysicsBody), "Remove") }
                .Concat(typeof(Item).GetMethods().Where(m => m.Name == "HasTag"))
                .Concat(typeof(StatusEffect).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Where(m => m.Name == "IsValidTarget")))
            {
                byte[] il = method?.GetMethodBody()?.GetILAsByteArray();
                Plugin.Log("method evidence: " + method?.DeclaringType.Name + "." + method?.Name + "(" + string.Join(",", method?.GetParameters().Select(p => p.ParameterType.Name) ?? Array.Empty<string>()) + "); il_sha256=" + (il == null ? "unavailable" : Convert.ToHexString(SHA256.HashData(il))));
            }
        }
    }
}
