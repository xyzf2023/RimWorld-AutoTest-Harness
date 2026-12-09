using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;

namespace RimWorldAutoTestHarness.Tools.Observation
{
    /// <summary>
    /// Extends the top-level control-flow proof through the complete bounded
    /// same-assembly getter call graph accepted by GetterSafetyClassifier.
    /// This closes the case where a safe GameComponent wrapper getter delegates
    /// to another getter whose own IL contains a backward edge.
    /// </summary>
    internal static class AdaptiveStateSurfaceGetterGraphGuard
    {
        private const int MaxTypes = 256;
        private const int MaxGraphGetters = 4096;
        private const int MaxDepth = 4;
        private const int MaxIlBytes = 512;
        private static readonly Dictionary<short, OpCode> Opcodes = BuildOpcodeMap();

        internal static bool TryValidateSnapshotAssembly(string assemblyName, out string error)
        {
            error = null;
            if (!AdaptiveStateSurfaceControlFlowGuard.TryValidateSnapshotAssembly(assemblyName, out error))
                return false;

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
                error = "Getter graph verification exceeded the bounded type limit of " + MaxTypes + ".";
                return false;
            }

            int graphGetterCount = 0;
            HashSet<MethodInfo> validated = new HashSet<MethodInfo>();
            HashSet<MethodInfo> visiting = new HashSet<MethodInfo>();
            HashSet<MethodInfo> roots = new HashSet<MethodInfo>();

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
                        if (getter == null || getter.IsStatic || !roots.Add(getter)) continue;
                        if (!GetterSafetyClassifier.IsSafe(getter)) continue;

                        string reason;
                        if (!ValidateGetterGraph(
                            getter,
                            assembly,
                            0,
                            ref graphGetterCount,
                            validated,
                            visiting,
                            out reason))
                        {
                            error = "Safe-getter graph verification rejected '" +
                                    (getter.DeclaringType == null ? "<unknown>" : getter.DeclaringType.FullName) +
                                    "." + getter.Name + "': " + reason;
                            return false;
                        }
                    }
                }
            }

            return true;
        }

        private static bool ValidateGetterGraph(
            MethodInfo getter,
            Assembly assembly,
            int depth,
            ref int graphGetterCount,
            HashSet<MethodInfo> validated,
            HashSet<MethodInfo> visiting,
            out string error)
        {
            error = null;
            if (validated.Contains(getter)) return true;
            if (depth > MaxDepth)
            {
                error = "getter graph exceeded maximum depth " + MaxDepth + ".";
                return false;
            }
            if (!visiting.Add(getter))
            {
                error = "recursive getter cycle detected.";
                return false;
            }

            try
            {
                if (!GetterSafetyClassifier.IsSafe(getter))
                {
                    error = "nested getter no longer satisfies the operation-level purity proof.";
                    return false;
                }

                graphGetterCount++;
                if (graphGetterCount > MaxGraphGetters)
                {
                    error = "getter graph exceeded the bounded getter limit of " + MaxGraphGetters + ".";
                    return false;
                }

                byte[] il;
                try
                {
                    MethodBody body = getter.GetMethodBody();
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
                        error = "unknown opcode at offset " + instructionStart + ".";
                        return false;
                    }

                    int operandStart = offset;
                    int operandSize;
                    if (!TryGetOperandSize(opcode, il, operandStart, out operandSize) ||
                        operandStart + operandSize > il.Length)
                    {
                        error = "malformed operand at offset " + instructionStart + ".";
                        return false;
                    }
                    int instructionEnd = operandStart + operandSize;

                    if (opcode.OperandType == OperandType.ShortInlineBrTarget)
                    {
                        int target = instructionEnd + unchecked((sbyte)il[operandStart]);
                        if (!IsForwardTarget(target, instructionEnd, il.Length))
                        {
                            error = "backward or invalid short branch at offset " + instructionStart + ".";
                            return false;
                        }
                    }
                    else if (opcode.OperandType == OperandType.InlineBrTarget)
                    {
                        int target = instructionEnd + BitConverter.ToInt32(il, operandStart);
                        if (!IsForwardTarget(target, instructionEnd, il.Length))
                        {
                            error = "backward or invalid branch at offset " + instructionStart + ".";
                            return false;
                        }
                    }
                    else if (opcode.OperandType == OperandType.InlineSwitch)
                    {
                        int count = BitConverter.ToInt32(il, operandStart);
                        int baseOffset = instructionEnd;
                        for (int i = 0; i < count; i++)
                        {
                            int target = baseOffset + BitConverter.ToInt32(il, operandStart + 4 + (i * 4));
                            if (!IsForwardTarget(target, baseOffset, il.Length))
                            {
                                error = "backward or invalid switch branch at offset " + instructionStart + ".";
                                return false;
                            }
                        }
                    }
                    else if (opcode == OpCodes.Call || opcode == OpCodes.Callvirt)
                    {
                        if (operandSize != 4)
                        {
                            error = "malformed call operand at offset " + instructionStart + ".";
                            return false;
                        }

                        MethodInfo target;
                        if (!TryResolveCalledMethod(getter, il, operandStart, out target))
                        {
                            error = "called getter could not be resolved at offset " + instructionStart + ".";
                            return false;
                        }

                        if (!IsNullableIntrinsic(target))
                        {
                            if (target.DeclaringType == null || target.DeclaringType.Assembly != assembly ||
                                !target.IsSpecialName ||
                                !target.Name.StartsWith("get_", StringComparison.Ordinal) ||
                                target.GetParameters().Length != 0)
                            {
                                error = "call target escaped the bounded same-assembly getter graph at offset " +
                                        instructionStart + ".";
                                return false;
                            }

                            string nestedError;
                            if (!ValidateGetterGraph(
                                target,
                                assembly,
                                depth + 1,
                                ref graphGetterCount,
                                validated,
                                visiting,
                                out nestedError))
                            {
                                error = "nested " + target.Name + " rejected: " + nestedError;
                                return false;
                            }
                        }
                    }

                    offset = instructionEnd;
                }

                if (offset != il.Length)
                {
                    error = "IL parser did not terminate at the method boundary.";
                    return false;
                }

                validated.Add(getter);
                return true;
            }
            finally
            {
                visiting.Remove(getter);
            }
        }

        private static bool TryResolveCalledMethod(
            MethodInfo caller,
            byte[] il,
            int operandStart,
            out MethodInfo target)
        {
            target = null;
            int token = BitConverter.ToInt32(il, operandStart);
            try
            {
                Type[] typeArgs = caller.DeclaringType != null && caller.DeclaringType.IsGenericType
                    ? caller.DeclaringType.GetGenericArguments()
                    : Type.EmptyTypes;
                Type[] methodArgs = caller.IsGenericMethod
                    ? caller.GetGenericArguments()
                    : Type.EmptyTypes;
                target = caller.Module.ResolveMethod(token, typeArgs, methodArgs) as MethodInfo;
                return target != null;
            }
            catch
            {
                return false;
            }
        }

        private static bool IsNullableIntrinsic(MethodInfo method)
        {
            if (method == null || method.DeclaringType == null || !method.DeclaringType.IsGenericType)
                return false;
            if (method.DeclaringType.GetGenericTypeDefinition() != typeof(Nullable<>))
                return false;
            return method.Name == "get_HasValue" ||
                   method.Name == "get_Value" ||
                   method.Name == "GetValueOrDefault";
        }

        private static bool IsForwardTarget(int target, int baseOffset, int ilLength)
        {
            return target >= baseOffset && target <= ilLength;
        }

        private static bool TryResolveLoadedAssembly(string simpleName, out Assembly found, out string error)
        {
            found = null;
            error = null;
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