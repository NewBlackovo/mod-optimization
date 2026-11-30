using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;
using System.Text;

namespace ReboundGuard
{
    // Token- and assembly-independent IL fingerprint: every instruction as opcode + resolved
    // operand identity (member/type names without assembly or version, branch targets as
    // instruction indices). Two builds with identical method logic match even when metadata
    // tokens differ (recompilation, publicized reference builds, hotfix versions where the
    // method is unchanged). This is what lets client fingerprints be computed offline from
    // the publicized client assembly LuaCs ships, without the game client.
    // tools/semfp compiles this same file, so offline and runtime results are identical.
    public static class SemanticFingerprint
    {
        private static readonly Dictionary<short, OpCode> OneByte = new Dictionary<short, OpCode>();
        private static readonly Dictionary<short, OpCode> TwoByte = new Dictionary<short, OpCode>();
        private static readonly Dictionary<MethodBase, string> Cache = new Dictionary<MethodBase, string>();

        static SemanticFingerprint()
        {
            foreach (FieldInfo field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                var op = (OpCode)field.GetValue(null);
                if (op.Size == 1) OneByte[op.Value] = op; else TwoByte[(short)(op.Value & 0xff)] = op;
            }
        }

        public static string Of(MethodBase method)
        {
            if (method == null) return "";
            lock (Cache)
            {
                if (Cache.TryGetValue(method, out string cached)) return cached;
                string value;
                try { value = Compute(method); }
                catch (Exception) { value = ""; }
                Cache[method] = value;
                return value;
            }
        }

        private static string Compute(MethodBase method)
        {
            string text = Text(method);
            return text == null ? "" : "S" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        }

        // The normalized listing that Of() hashes (for diagnostics and offline audits).
        public static string Text(MethodBase method)
        {
            byte[] il = method.GetMethodBody()?.GetILAsByteArray();
            if (il == null) return null;
            Module module = method.Module;
            Type[] typeArgs = method.DeclaringType != null && method.DeclaringType.IsGenericType ? method.DeclaringType.GetGenericArguments() : Type.EmptyTypes;
            Type[] methodArgs = method.IsGenericMethod ? method.GetGenericArguments() : Type.EmptyTypes;
            var offsets = new Dictionary<int, int>();
            var lines = new List<(string Text, List<int> Targets)>();
            int i = 0;
            while (i < il.Length)
            {
                offsets[i] = lines.Count;
                OpCode op = il[i] == 0xFE ? TwoByte[il[i + 1]] : OneByte[il[i]];
                i += op.Size;
                string operand = "";
                var targets = new List<int>();
                switch (op.OperandType)
                {
                    case OperandType.InlineNone: break;
                    case OperandType.ShortInlineBrTarget: { int d = (sbyte)il[i]; i += 1; targets.Add(i + d); break; }
                    case OperandType.InlineBrTarget: { int d = BitConverter.ToInt32(il, i); i += 4; targets.Add(i + d); break; }
                    case OperandType.ShortInlineI: case OperandType.ShortInlineVar: operand = il[i].ToString(CultureInfo.InvariantCulture); i += 1; break;
                    case OperandType.InlineVar: operand = BitConverter.ToInt16(il, i).ToString(CultureInfo.InvariantCulture); i += 2; break;
                    case OperandType.InlineI: operand = BitConverter.ToInt32(il, i).ToString(CultureInfo.InvariantCulture); i += 4; break;
                    case OperandType.InlineI8: operand = BitConverter.ToInt64(il, i).ToString(CultureInfo.InvariantCulture); i += 8; break;
                    case OperandType.ShortInlineR: operand = BitConverter.ToSingle(il, i).ToString("R", CultureInfo.InvariantCulture); i += 4; break;
                    case OperandType.InlineR: operand = BitConverter.ToDouble(il, i).ToString("R", CultureInfo.InvariantCulture); i += 8; break;
                    case OperandType.InlineString: operand = "\"" + module.ResolveString(BitConverter.ToInt32(il, i)) + "\""; i += 4; break;
                    case OperandType.InlineSig: i += 4; operand = "sig"; break;
                    case OperandType.InlineSwitch:
                    {
                        int count = BitConverter.ToInt32(il, i); i += 4;
                        int origin = i + 4 * count;
                        for (int k = 0; k < count; k++) { targets.Add(origin + BitConverter.ToInt32(il, i)); i += 4; }
                        break;
                    }
                    default:
                        operand = Describe(module.ResolveMember(BitConverter.ToInt32(il, i), typeArgs, methodArgs)); i += 4;
                        break;
                }
                lines.Add((op.Name + " " + operand, targets));
            }
            var text = new StringBuilder();
            foreach (var (line, targets) in lines)
            {
                text.Append(line);
                foreach (int target in targets) text.Append(" @").Append(offsets.TryGetValue(target, out int index) ? index : -1);
                text.Append('\n');
            }
            // Exception regions shape control flow too.
            foreach (ExceptionHandlingClause clause in method.GetMethodBody().ExceptionHandlingClauses)
            {
                text.Append("eh ").Append(clause.Flags).Append(' ')
                    .Append(Index(offsets, clause.TryOffset)).Append(' ').Append(Index(offsets, clause.TryOffset + clause.TryLength)).Append(' ')
                    .Append(Index(offsets, clause.HandlerOffset)).Append(' ').Append(Index(offsets, clause.HandlerOffset + clause.HandlerLength));
                if (clause.Flags == ExceptionHandlingClauseOptions.Clause) text.Append(' ').Append(Name(clause.CatchType));
                text.Append('\n');
            }
            return text.ToString();
        }

        // Fingerprint of a method together with every method it reaches inside the given
        // assemblies (e.g. Farseer + XNA math): replaces "whole binary hash" checks, so a
        // different build of the same library still qualifies when this code is unchanged.
        public static string OfClosure(MethodBase root, ICollection<Assembly> within)
        {
            var seen = new HashSet<MethodBase> { root };
            var pending = new Queue<MethodBase>(); pending.Enqueue(root);
            var parts = new List<string>();
            while (pending.Count > 0)
            {
                MethodBase method = pending.Dequeue();
                parts.Add(Name(method.DeclaringType) + "::" + method.Name + "(" + Parameters(method) + ")=" + Of(method));
                foreach (MethodBase callee in Callees(method))
                    if (within.Contains(callee.Module.Assembly) && callee.GetMethodBody() != null && seen.Add(callee)) pending.Enqueue(callee);
            }
            parts.Sort(StringComparer.Ordinal);
            return "C" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", parts))));
        }

        private static IEnumerable<MethodBase> Callees(MethodBase method)
        {
            byte[] il = method.GetMethodBody()?.GetILAsByteArray();
            if (il == null) yield break;
            Type[] typeArgs = method.DeclaringType != null && method.DeclaringType.IsGenericType ? method.DeclaringType.GetGenericArguments() : Type.EmptyTypes;
            Type[] methodArgs = method.IsGenericMethod ? method.GetGenericArguments() : Type.EmptyTypes;
            int i = 0;
            while (i < il.Length)
            {
                OpCode op = il[i] == 0xFE ? TwoByte[il[i + 1]] : OneByte[il[i]];
                i += op.Size;
                switch (op.OperandType)
                {
                    case OperandType.InlineNone: break;
                    case OperandType.ShortInlineBrTarget: case OperandType.ShortInlineI: case OperandType.ShortInlineVar: i += 1; break;
                    case OperandType.InlineVar: i += 2; break;
                    case OperandType.InlineI8: case OperandType.InlineR: i += 8; break;
                    case OperandType.InlineSwitch: i += 4 + 4 * BitConverter.ToInt32(il, i); break;
                    case OperandType.InlineMethod:
                    {
                        MethodBase callee = null;
                        try { callee = method.Module.ResolveMethod(BitConverter.ToInt32(il, i), typeArgs, methodArgs); } catch (Exception) { }
                        i += 4;
                        if (callee != null) yield return callee;
                        break;
                    }
                    default: i += 4; break;
                }
            }
        }

        private static int Index(Dictionary<int, int> offsets, int offset) => offsets.TryGetValue(offset, out int index) ? index : -1;

        private static string Describe(MemberInfo member) => member switch
        {
            MethodBase method => Name(method.DeclaringType) + "::" + method.Name + Generic(method) + "(" + Parameters(method) + ")",
            FieldInfo field => Name(field.DeclaringType) + "::" + field.Name,
            Type type => Name(type),
            null => "?",
            _ => member.ToString(),
        };

        private static string Generic(MethodBase method)
        {
            if (!method.IsGenericMethod) return "";
            var names = new List<string>();
            foreach (Type argument in method.GetGenericArguments()) names.Add(Name(argument));
            return "<" + string.Join(",", names) + ">";
        }

        private static string Parameters(MethodBase method)
        {
            var names = new List<string>();
            foreach (ParameterInfo parameter in method.GetParameters()) names.Add(Name(parameter.ParameterType));
            return string.Join(",", names);
        }

        // Namespace + nested name + generic arguments, never the assembly or its version.
        internal static string Name(Type type)
        {
            if (type == null) return "";
            if (type.IsByRef) return Name(type.GetElementType()) + "&";
            if (type.IsPointer) return Name(type.GetElementType()) + "*";
            if (type.IsArray) return Name(type.GetElementType()) + "[" + new string(',', type.GetArrayRank() - 1) + "]";
            if (type.IsGenericParameter) return (type.DeclaringMethod != null ? "!!" : "!") + type.GenericParameterPosition;
            string name = type.IsNested ? Name(type.DeclaringType) + "+" + type.Name : (type.Namespace == null ? "" : type.Namespace + ".") + type.Name;
            if (type.IsGenericType && !type.IsGenericTypeDefinition)
            {
                var names = new List<string>();
                foreach (Type argument in type.GetGenericArguments()) names.Add(Name(argument));
                name += "[" + string.Join(",", names) + "]";
            }
            return name;
        }
    }
}
