using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;

namespace RimWorldAutoTestHarness.Tools.Observation
{
    /// <summary>
    /// Second-stage control-flow proof for getters already accepted by
    /// GetterSafetyClassifier. The classifier constrains operations/calls; this
    /// guard additionally rejects every backward branch/switch edge so an
    /// automatically sampled getter cannot contain an IL loop.
    /// </summary>
    internal static class AdaptiveStateSurfaceControlFlowGuard
    {
        private const int MaxTypes = 256;
        private const int MaxGetters = 4096;
        private const int MaxIlBytes = 512;
        private static readonly Dictionary<short, OpCode> Opcodes = BuildOpcodeMap();

        internal static bool TryValidateSnapshotAssembly(string assemblyName, out string error)
        {
            error = null;
            Assembly assembly;
            if (!TryResolveLoadedAssembly(assemblyName, out assembly, out error))
                return false;

            List<Type> types = SafeGetTypes(assembly)
                .Where(type => type != null && type.IsClass && !type.IsAbstract &&
                               !type.ContainsGenericParameters && Inherits(type, "Verse.GameComponent"))
                .OrderBy(type => type.FullName ?? type.Name, StringComparer.Ordinal)
                .ToList();

            if (types.Count > MaxTypes)
            {
                error = "Getter control-flow verification exceeded the bounded type limit of " + MaxTypes + ".";
                return false;
            }

            int getterCount = 0;
            HashSet<MethodInfo> seen = new HashSet<MethodInfo>();
            foreach (Type type in types)
            {
                for (Type current = type; current != null && current.Assembly == assembly; current = current.BaseType)
                {
                    PropertyInfo[] properties;
                    try
                    {
                        properties = current.GetProperties(
                            BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                    }
                    catch (Exception ex)
                    {
                        error = "Failed to enumerate public properties on '" +
                                (current.FullName ?? current.Name) + "': " + ex.GetType().Name + ".";
                        return false;
                    }

                    foreach (PropertyInfo property in properties.OrderBy(item => item.Name, StringComparer.Ordinal))
                    {
                        if (property.GetIndexParameters().Length != 0) continue;
                        MethodInfo getter = property.GetGetMethod(false);
                        if (getter == null || getter.IsStatic || !seen.Add(getter)) continue;
                        if (!GetterSafetyClassifier.IsSafe(getter)) continue;

                        getterCount++;
                        if (getterCount > MaxGetters)
                        {
                            error = "Getter control-flow verification exceeded the bounded getter limit of " +
                                    MaxGetters + ".";
                            return false;
                        }

                        string reason;
                        if (!HasForwardOnlyControlFlow(getter, out reason))
                        {
                            error = "Safe-getter control-flow verification rejected '" +
                                    (getter.DeclaringType == null ? "<unknown>" : getter.DeclaringType.FullName) +
                                    "." + getter.Name + "': " + reason;
                            return false;
                        }
                    }
                }
            }

            return true;
        }

        private static bool HasForwardOnlyControlFlow(MethodInfo getter, out string error)
        {
            error = null;
            MethodBody body;
            byte[] il;
            try
            {
                body = getter.GetMethodBody();
                il = body == null ? null : body.GetILAsByteArray();
            }
            catch (Exception ex)
            {
                error = "IL unavailable: " + ex.GetType().Name + ".";
                return false;
            }

            if (il == null || il.Length == 0 || il.Length > MaxIlBytes)
            {
                error = "IL is empty or exceeds the bounded length.";
                return false;
            }

            int offset = 0;
            while (offset < il.Length)
            {
                int instructionStart = offset;
                OpCode opcode;
                if (!TryReadOpcode(il, ref offset, out opcode))
                {
                    error = "Unknown opcode at offset " + instructionStart + ".";
                    return false;
                }

                int operandStart = offset;
                int operandSize;
                if (!TryGetOperandSize(opcode, il, operandStart, out operandSize) ||
                    operandStart + operandSize > il.Length)
                {
                    error = "Malformed operand at offset " + instructionStart + ".";
                    return false;
                }

                int instructionEnd = operandStart + operandSize;
                if (opcode.OperandType == OperandType.ShortInlineBrTarget)
                {
                    sbyte delta = unchecked((sbyte)il[operandStart]);
                    int target = instructionEnd + delta;
                    if (!ValidateForwardTarget(target, instructionEnd, il.Length))
                    {
                        error = "Backward or invalid short branch at offset " + instructionStart + ".";
                        return false;
                    }
                }
                else if (opcode.OperandType == OperandType.InlineBrTarget)
                {
                    int delta = BitConverter.ToInt32(il, operandStart);
                    int target = instructionEnd + delta;
                    if (!ValidateForwardTarget(target, instructionEnd, il.Length))
                    {
                        error = "Backward or invalid branch at offset " + instructionStart + ".";
                        return false;
                    }
                }
                else if (opcode.OperandType == OperandType.InlineSwitch)
                {
                    int count = BitConverter.ToInt32(il, operandStart);
                    int baseOffset = instructionEnd;
                    for (int i = 0; i < count; i++)
                    {
                        int delta = BitConverter.ToInt32(il, operandStart + 4 + (i * 4));
                        int target = baseOffset + delta;
                        if (!ValidateForwardTarget(target, baseOffset, il.Length))
                        {
                            error = "Backward or invalid switch branch at offset " + instructionStart + ".";
                            return false;
                        }
                    }
                }

                offset = instructionEnd;
            }

            return offset == il.Length;
        }

        private static bool ValidateForwardTarget(int target, int baseOffset, int ilLength)
        {
            return target >= baseOffset && target <= ilLength;
        }

        private static bool TryResolveLoadedAssembly(string simpleName, out Assembly found, out string error)
        {
            found = null;
            error = null;
            if (string.IsNullOrWhiteSpace(simpleName))
            {
                error = "Assembly simple name is required.";
                return false;
            }

            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                string name;
                try { name = assembly.GetName().Name; }
                catch { continue; }
                if (!string.Equals(name, simpleName, StringComparison.Ordinal)) continue;
                if (found != null && found != assembly)
                {
                    error = "Multiple loaded assemblies share simple name '" + simpleName + "'.";
                    found = null;
                    return false;
                }
                found = assembly;
            }

            if (found == null)
            {
                error = "Loaded assembly '" + simpleName + "' was not found.";
                return false;
            }
            return true;
        }

        private static List<Type> SafeGetTypes(Assembly assembly)
        {
            try
            {
                return assembly.GetTypes().Where(type => type != null).ToList();
            }
            catch (ReflectionTypeLoadException ex)
            {
                return ex.Types.Where(type => type != null).ToList();
            }
        }

        private static bool Inherits(Type type, string baseFullName)
        {
            for (Type current = type; current != null; current = current.BaseType)
            {
                if (string.Equals(current.FullName, baseFullName, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        private static bool TryReadOpcode(byte[] il, ref int offset, out OpCode opcode)
        {
            opcode = default(OpCode);
            if (offset >= il.Length) return false;
            byte first = il[offset++];
            short key;
            if (first == 0xfe)
            {
                if (offset >= il.Length) return false;
                key = unchecked((short)(0xfe00 | il[offset++]));
            }
            else
            {
                key = first;
            }
            return Opcodes.TryGetValue(key, out opcode);
        }

        private static bool TryGetOperandSize(OpCode opcode, byte[] il, int offset, out int size)
        {
            size = 0;
            switch (opcode.OperandType)
            {
                case OperandType.InlineNone:
                    return true;
                case OperandType.ShortInlineBrTarget:
                case OperandType.ShortInlineI:
                case OperandType.ShortInlineVar:
                    size = 1;
                    return true;
                case OperandType.InlineVar:
                    size = 2;
                    return true;
                case OperandType.InlineBrTarget:
                case OperandType.InlineField:
                case OperandType.InlineI:
                case OperandType.InlineMethod:
                case OperandType.InlineSig:
                case OperandType.InlineString:
                case OperandType.InlineTok:
                case OperandType.InlineType:
                case OperandType.ShortInlineR:
                    size = 4;
                    return true;
                case OperandType.InlineI8:
                case OperandType.InlineR:
                    size = 8;
                    return true;
                case OperandType.InlineSwitch:
                    if (offset + 4 > il.Length) return false;
                    int count = BitConverter.ToInt32(il, offset);
                    if (count < 0 || count > 1024) return false;
                    long computed = 4L + (count * 4L);
                    if (computed > int.MaxValue) return false;
                    size = (int)computed;
                    return offset + size <= il.Length;
                default:
                    return false;
            }
        }

        private static Dictionary<short, OpCode> BuildOpcodeMap()
        {
            Dictionary<short, OpCode> map = new Dictionary<short, OpCode>();
            foreach (FieldInfo field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                if (field.FieldType != typeof(OpCode)) continue;
                OpCode opcode = (OpCode)field.GetValue(null);
                map[opcode.Value] = opcode;
            }
            return map;
        }
    }
}