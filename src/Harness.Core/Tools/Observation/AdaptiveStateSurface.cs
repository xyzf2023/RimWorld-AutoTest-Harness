using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;

namespace RimWorldAutoTestHarness.Tools.Observation
{
    /// <summary>
    /// Generic, bounded state-surface discovery for unfamiliar RimWorld mods.
    /// Discovery reads metadata only. Sampling is currently limited to live
    /// GameComponent instances and only executes public scalar getters whose IL
    /// is proven to be side-effect-free by GetterSafetyClassifier.
    ///
    /// This is intentionally NOT a replacement for policy-backed ReadProbe.
    /// Adaptive discovery/sampling is an onboarding aid; formal acceptance should
    /// promote a chosen member to an exact, deny-by-default Probe binding.
    /// </summary>
    internal static class AdaptiveStateSurface
    {
        private const int MaxTypeLimit = 256;
        private const int MaxMemberLimit = 4096;
        private const int MaxSnapshotEntries = 2048;
        private const int MaxQueryLength = 256;
        private const int MaxAssemblyNameLength = 128;

        private static readonly string[] SupportedScopes =
        {
            "game_component",
            "world_component",
            "map_component",
            "comp"
        };

        public static object Discover(
            string assembly,
            string scope,
            string query,
            int maxTypes,
            int maxMembers)
        {
            string normalizedAssembly;
            string normalizedScope;
            string normalizedQuery;
            string error;
            if (!ValidateRequest(
                assembly,
                scope,
                query,
                maxTypes,
                maxMembers,
                out normalizedAssembly,
                out normalizedScope,
                out normalizedQuery,
                out error))
            {
                return Failure("InvalidRequest", error, assembly, scope);
            }

            Assembly targetAssembly;
            try
            {
                targetAssembly = ResolveLoadedAssembly(normalizedAssembly);
            }
            catch (Exception ex)
            {
                return Failure("AssemblyUnavailable", ex.Message, normalizedAssembly, normalizedScope);
            }

            bool typeTruncated;
            bool memberTruncated;
            List<StateMemberCandidate> candidates = CollectCandidates(
                targetAssembly,
                normalizedScope,
                normalizedQuery,
                maxTypes,
                maxMembers,
                out typeTruncated,
                out memberTruncated);

            List<object> members = new List<object>();
            foreach (StateMemberCandidate candidate in candidates)
            {
                members.Add(ToMetadata(candidate));
            }

            Dictionary<string, object> result = BaseSuccess(normalizedAssembly, normalizedScope, normalizedQuery);
            result["mode"] = "metadata_only";
            result["getterExecution"] = false;
            result["typeCount"] = candidates.Select(candidate => candidate.RootType).Distinct().Count();
            result["memberCount"] = candidates.Count;
            result["safeReadableCount"] = candidates.Count(candidate => candidate.SafeRead);
            result["truncated"] = typeTruncated || memberTruncated;
            result["typeTruncated"] = typeTruncated;
            result["memberTruncated"] = memberTruncated;
            result["members"] = members;
            result["verification"] = "metadata enumeration only; no field/property value was read";
            return result;
        }

        public static object Snapshot(
            string assembly,
            string scope,
            string query,
            int maxEntries)
        {
            string normalizedAssembly;
            string normalizedScope;
            string normalizedQuery;
            string error;
            if (!ValidateRequest(
                assembly,
                scope,
                query,
                MaxTypeLimit,
                MaxMemberLimit,
                out normalizedAssembly,
                out normalizedScope,
                out normalizedQuery,
                out error))
            {
                return Failure("InvalidRequest", error, assembly, scope);
            }
            if (maxEntries < 1 || maxEntries > MaxSnapshotEntries)
            {
                return Failure(
                    "InvalidRequest",
                    "maxEntries must be between 1 and " + MaxSnapshotEntries + ".",
                    normalizedAssembly,
                    normalizedScope);
            }
            if (!string.Equals(normalizedScope, "game_component", StringComparison.Ordinal))
            {
                return Failure(
                    "UnsupportedScope",
                    "SnapshotStateSurface v1 samples only game_component. Other scopes remain metadata-discovery only.",
                    normalizedAssembly,
                    normalizedScope);
            }

            Assembly targetAssembly;
            try
            {
                targetAssembly = ResolveLoadedAssembly(normalizedAssembly);
            }
            catch (Exception ex)
            {
                return Failure("AssemblyUnavailable", ex.Message, normalizedAssembly, normalizedScope);
            }

            bool typeTruncated;
            bool memberTruncated;
            List<StateMemberCandidate> candidates = CollectCandidates(
                targetAssembly,
                normalizedScope,
                normalizedQuery,
                MaxTypeLimit,
                MaxMemberLimit,
                out typeTruncated,
                out memberTruncated);

            List<object> entries = new List<object>();
            bool entryTruncated = false;
            Dictionary<Type, object> instanceCache = new Dictionary<Type, object>();
            Dictionary<Type, string> instanceErrors = new Dictionary<Type, string>();

            foreach (StateMemberCandidate candidate in candidates)
            {
                if (entries.Count >= maxEntries)
                {
                    entryTruncated = true;
                    break;
                }

                Dictionary<string, object> row = ToMetadata(candidate);
                if (!candidate.ScalarCandidate)
                {
                    row["state"] = "NotSampled";
                    row["reason"] = "UnsupportedValueType";
                    entries.Add(row);
                    continue;
                }
                if (!candidate.SafeRead)
                {
                    row["state"] = "NotSampled";
                    row["reason"] = "GetterPurityNotProven";
                    entries.Add(row);
                    continue;
                }

                object instance;
                string instanceError;
                if (!TryResolveGameComponent(
                    candidate.RootType,
                    instanceCache,
                    instanceErrors,
                    out instance,
                    out instanceError))
                {
                    row["state"] = "Unavailable";
                    row["reason"] = instanceError;
                    entries.Add(row);
                    continue;
                }

                object value;
                try
                {
                    FieldInfo field = candidate.Member as FieldInfo;
                    if (field != null)
                    {
                        value = field.GetValue(instance);
                    }
                    else
                    {
                        PropertyInfo property = (PropertyInfo)candidate.Member;
                        value = property.GetValue(instance, null);
                    }
                }
                catch (TargetInvocationException ex)
                {
                    Exception inner = ex.InnerException ?? ex;
                    row["state"] = "Unavailable";
                    row["reason"] = "ReadFailed:" + inner.GetType().Name + ":" + Bound(inner.Message, 512);
                    entries.Add(row);
                    continue;
                }
                catch (Exception ex)
                {
                    row["state"] = "Unavailable";
                    row["reason"] = "ReadFailed:" + ex.GetType().Name + ":" + Bound(ex.Message, 512);
                    entries.Add(row);
                    continue;
                }

                object serialized;
                string valueKind;
                string valueError;
                if (!TrySerializeScalar(value, candidate.MemberType, out serialized, out valueKind, out valueError))
                {
                    row["state"] = "Unavailable";
                    row["reason"] = valueError;
                    entries.Add(row);
                    continue;
                }

                row["state"] = "Readable";
                row["valueKind"] = valueKind;
                row["value"] = serialized;
                entries.Add(row);
            }

            Dictionary<string, object> result = BaseSuccess(normalizedAssembly, normalizedScope, normalizedQuery);
            result["mode"] = "safe_scalar_snapshot";
            result["getterExecution"] = true;
            result["getterExecutionPolicy"] = "public scalar field or statically proven pure public scalar getter only";
            result["candidateCount"] = candidates.Count;
            result["returnedCount"] = entries.Count;
            result["readableCount"] = entries.Count(entry =>
            {
                Dictionary<string, object> row = entry as Dictionary<string, object>;
                return row != null && row.ContainsKey("state") && string.Equals(row["state"] as string, "Readable", StringComparison.Ordinal);
            });
            result["truncated"] = typeTruncated || memberTruncated || entryTruncated;
            result["typeTruncated"] = typeTruncated;
            result["memberTruncated"] = memberTruncated;
            result["entryTruncated"] = entryTruncated;
            result["entries"] = entries;
            result["verification"] = "every executed property getter passed static pure-getter IL verification before invocation";
            return result;
        }

        private static bool ValidateRequest(
            string assembly,
            string scope,
            string query,
            int maxTypes,
            int maxMembers,
            out string normalizedAssembly,
            out string normalizedScope,
            out string normalizedQuery,
            out string error)
        {
            normalizedAssembly = (assembly ?? string.Empty).Trim();
            normalizedScope = string.IsNullOrWhiteSpace(scope) ? "all" : scope.Trim().ToLowerInvariant();
            normalizedQuery = (query ?? string.Empty).Trim();
            error = null;

            if (normalizedAssembly.Length < 1 || normalizedAssembly.Length > MaxAssemblyNameLength)
            {
                error = "assembly simple name is required and must be at most " + MaxAssemblyNameLength + " characters.";
                return false;
            }
            if (normalizedAssembly.IndexOfAny(new[] { '\\', '/', ':', '\0' }) >= 0)
            {
                error = "assembly must be a loaded assembly simple name, not a filesystem path.";
                return false;
            }
            if (!string.Equals(normalizedScope, "all", StringComparison.Ordinal) &&
                !SupportedScopes.Contains(normalizedScope))
            {
                error = "scope must be all, game_component, world_component, map_component, or comp.";
                return false;
            }
            if (normalizedQuery.Length > MaxQueryLength)
            {
                error = "query must be at most " + MaxQueryLength + " characters.";
                return false;
            }
            if (maxTypes < 1 || maxTypes > MaxTypeLimit)
            {
                error = "maxTypes must be between 1 and " + MaxTypeLimit + ".";
                return false;
            }
            if (maxMembers < 1 || maxMembers > MaxMemberLimit)
            {
                error = "maxMembers must be between 1 and " + MaxMemberLimit + ".";
                return false;
            }
            return true;
        }

        private static Assembly ResolveLoadedAssembly(string simpleName)
        {
            Assembly found = null;
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                string name;
                try { name = assembly.GetName().Name; }
                catch { continue; }
                if (!string.Equals(name, simpleName, StringComparison.Ordinal)) continue;
                if (found != null && found != assembly)
                {
                    throw new InvalidOperationException(
                        "Multiple loaded assemblies share simple name '" + simpleName + "'.");
                }
                found = assembly;
            }
            if (found == null)
            {
                throw new InvalidOperationException(
                    "Loaded assembly '" + simpleName + "' was not found.");
            }
            return found;
        }

        private static List<StateMemberCandidate> CollectCandidates(
            Assembly assembly,
            string scope,
            string query,
            int maxTypes,
            int maxMembers,
            out bool typeTruncated,
            out bool memberTruncated)
        {
            typeTruncated = false;
            memberTruncated = false;
            List<Type> types = SafeGetTypes(assembly)
                .Where(type => type != null && type.IsClass && !type.IsAbstract && !type.ContainsGenericParameters)
                .Select(type => new { Type = type, Scope = GetScope(type) })
                .Where(item => item.Scope != null &&
                    (string.Equals(scope, "all", StringComparison.Ordinal) || string.Equals(scope, item.Scope, StringComparison.Ordinal)))
                .OrderBy(item => item.Type.FullName ?? item.Type.Name, StringComparer.Ordinal)
                .Select(item => item.Type)
                .ToList();

            if (types.Count > maxTypes)
            {
                types = types.Take(maxTypes).ToList();
                typeTruncated = true;
            }

            string[] tokens = QueryTokens(query);
            List<StateMemberCandidate> candidates = new List<StateMemberCandidate>();
            foreach (Type type in types)
            {
                foreach (MemberInfo member in EnumeratePublicInstanceMembersDeclaredInAssembly(type, assembly))
                {
                    Type memberType = GetMemberType(member);
                    if (memberType == null) continue;

                    string valueKind;
                    bool scalar = TryClassifyScalarType(memberType, out valueKind);
                    bool safe = false;
                    string safety;
                    FieldInfo field = member as FieldInfo;
                    if (field != null)
                    {
                        safe = scalar;
                        safety = scalar ? "PublicField" : "UnsupportedValueType";
                    }
                    else
                    {
                        PropertyInfo property = member as PropertyInfo;
                        MethodInfo getter = property == null ? null : property.GetGetMethod(false);
                        if (!scalar)
                        {
                            safety = "UnsupportedValueType";
                        }
                        else if (getter != null && GetterSafetyClassifier.IsSafe(getter))
                        {
                            safe = true;
                            safety = "ProvenPureGetter";
                        }
                        else
                        {
                            safety = "UnprovenGetter";
                        }
                    }

                    StateMemberCandidate candidate = new StateMemberCandidate
                    {
                        RootType = type,
                        Scope = GetScope(type),
                        Member = member,
                        MemberType = memberType,
                        ScalarCandidate = scalar,
                        CandidateValueKind = scalar ? valueKind : null,
                        SafeRead = safe,
                        Safety = safety,
                        RelevanceScore = Score(tokens, type, member, memberType)
                    };
                    candidates.Add(candidate);
                    if (candidates.Count >= maxMembers)
                    {
                        memberTruncated = true;
                        goto DONE;
                    }
                }
            }

        DONE:
            return candidates
                .OrderByDescending(candidate => candidate.RelevanceScore)
                .ThenBy(candidate => candidate.RootType.FullName ?? candidate.RootType.Name, StringComparer.Ordinal)
                .ThenBy(candidate => candidate.Member.Name, StringComparer.Ordinal)
                .ToList();
        }

        private static IEnumerable<MemberInfo> EnumeratePublicInstanceMembersDeclaredInAssembly(Type type, Assembly assembly)
        {
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            for (Type current = type; current != null && current.Assembly == assembly; current = current.BaseType)
            {
                MemberInfo[] members;
                try
                {
                    members = current.GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                }
                catch
                {
                    continue;
                }

                foreach (MemberInfo member in members.OrderBy(item => item.Name, StringComparer.Ordinal))
                {
                    FieldInfo field = member as FieldInfo;
                    if (field != null)
                    {
                        if (field.IsStatic || !field.IsPublic || !seen.Add(field.Name)) continue;
                        yield return field;
                        continue;
                    }

                    PropertyInfo property = member as PropertyInfo;
                    if (property == null || property.GetIndexParameters().Length != 0) continue;
                    MethodInfo getter = property.GetGetMethod(false);
                    if (getter == null || getter.IsStatic || !getter.IsPublic || !seen.Add(property.Name)) continue;
                    yield return property;
                }
            }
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

        private static string GetScope(Type type)
        {
            if (Inherits(type, "Verse.GameComponent")) return "game_component";
            if (Inherits(type, "RimWorld.Planet.WorldComponent")) return "world_component";
            if (Inherits(type, "Verse.MapComponent")) return "map_component";
            if (Inherits(type, "Verse.ThingComp")) return "comp";
            return null;
        }

        private static bool Inherits(Type type, string baseFullName)
        {
            for (Type current = type; current != null; current = current.BaseType)
            {
                if (string.Equals(current.FullName, baseFullName, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        private static Type GetMemberType(MemberInfo member)
        {
            FieldInfo field = member as FieldInfo;
            if (field != null) return field.FieldType;
            PropertyInfo property = member as PropertyInfo;
            return property == null ? null : property.PropertyType;
        }

        private static bool TryClassifyScalarType(Type type, out string valueKind)
        {
            Type effective = Nullable.GetUnderlyingType(type) ?? type;
            if (effective == typeof(bool)) { valueKind = "bool"; return true; }
            if (effective == typeof(string)) { valueKind = "string"; return true; }
            if (effective.IsEnum) { valueKind = "enum"; return true; }
            if (effective == typeof(byte) || effective == typeof(sbyte) ||
                effective == typeof(short) || effective == typeof(ushort) ||
                effective == typeof(int) || effective == typeof(uint) ||
                effective == typeof(long) || effective == typeof(ulong))
            {
                valueKind = "integer";
                return true;
            }
            if (effective == typeof(float) || effective == typeof(double) || effective == typeof(decimal))
            {
                valueKind = "floating";
                return true;
            }
            valueKind = null;
            return false;
        }

        private static bool TrySerializeScalar(
            object value,
            Type declaredType,
            out object serialized,
            out string valueKind,
            out string error)
        {
            serialized = null;
            error = null;
            string expectedKind;
            if (!TryClassifyScalarType(declaredType, out expectedKind))
            {
                valueKind = null;
                error = "UnsupportedValueType";
                return false;
            }
            if (value == null)
            {
                valueKind = "null";
                return true;
            }

            Type actual = value.GetType();
            if (actual == typeof(bool))
            {
                valueKind = "bool";
                serialized = value;
                return true;
            }
            if (actual == typeof(string))
            {
                string text = (string)value;
                if (text.Length > 2048)
                {
                    valueKind = "string";
                    error = "StringTooLong";
                    return false;
                }
                valueKind = "string";
                serialized = text;
                return true;
            }
            if (actual.IsEnum)
            {
                valueKind = "enum";
                serialized = Enum.GetName(actual, value) ?? value.ToString();
                return true;
            }
            if (actual == typeof(ulong))
            {
                ulong number = (ulong)value;
                if (number > long.MaxValue)
                {
                    valueKind = "integer";
                    error = "IntegerOutOfRange";
                    return false;
                }
                valueKind = "integer";
                serialized = (long)number;
                return true;
            }
            if (actual == typeof(byte) || actual == typeof(sbyte) ||
                actual == typeof(short) || actual == typeof(ushort) ||
                actual == typeof(int) || actual == typeof(uint) || actual == typeof(long))
            {
                valueKind = "integer";
                serialized = Convert.ToInt64(value, CultureInfo.InvariantCulture);
                return true;
            }
            if (actual == typeof(float))
            {
                float number = (float)value;
                if (float.IsNaN(number) || float.IsInfinity(number))
                {
                    valueKind = "floating";
                    error = "NonFiniteNumber";
                    return false;
                }
                valueKind = "floating";
                serialized = number;
                return true;
            }
            if (actual == typeof(double))
            {
                double number = (double)value;
                if (double.IsNaN(number) || double.IsInfinity(number))
                {
                    valueKind = "floating";
                    error = "NonFiniteNumber";
                    return false;
                }
                valueKind = "floating";
                serialized = number;
                return true;
            }
            if (actual == typeof(decimal))
            {
                valueKind = "floating";
                serialized = value;
                return true;
            }

            valueKind = expectedKind;
            error = "RuntimeValueTypeMismatch";
            return false;
        }

        private static bool TryResolveGameComponent(
            Type type,
            Dictionary<Type, object> cache,
            Dictionary<Type, string> errors,
            out object instance,
            out string error)
        {
            if (cache.TryGetValue(type, out instance))
            {
                error = null;
                return true;
            }
            if (errors.TryGetValue(type, out error))
            {
                instance = null;
                return false;
            }

            try
            {
                instance = Probe.ProbeRootResolver.ResolveGameComponent(type);
                cache[type] = instance;
                error = null;
                return true;
            }
            catch (Exception ex)
            {
                error = "ComponentUnavailable:" + ex.GetType().Name + ":" + Bound(ex.Message, 512);
                errors[type] = error;
                instance = null;
                return false;
            }
        }

        private static Dictionary<string, object> ToMetadata(StateMemberCandidate candidate)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["scope"] = candidate.Scope;
            row["type"] = candidate.RootType.FullName ?? candidate.RootType.Name;
            row["typeVisibility"] = candidate.RootType.IsPublic || candidate.RootType.IsNestedPublic ? "public" : "nonpublic";
            row["member"] = candidate.Member.Name;
            row["path"] = candidate.Member.Name;
            row["memberKind"] = candidate.Member is FieldInfo ? "field" : "property";
            row["declaringType"] = candidate.Member.DeclaringType == null
                ? null
                : candidate.Member.DeclaringType.FullName;
            row["memberType"] = candidate.MemberType.FullName ?? candidate.MemberType.Name;
            row["nullable"] = !candidate.MemberType.IsValueType || Nullable.GetUnderlyingType(candidate.MemberType) != null;
            row["scalarCandidate"] = candidate.ScalarCandidate;
            row["candidateValueKind"] = candidate.CandidateValueKind;
            row["safeRead"] = candidate.SafeRead;
            row["safety"] = candidate.Safety;
            row["relevanceScore"] = candidate.RelevanceScore;
            return row;
        }

        private static Dictionary<string, object> BaseSuccess(string assembly, string scope, string query)
        {
            return new Dictionary<string, object>
            {
                { "success", true },
                { "assembly", assembly },
                { "scope", scope },
                { "query", query },
                { "readOnly", true },
                { "formalProbeRequired", true },
                { "supportedScopes", new List<string>(SupportedScopes) }
            };
        }

        private static object Failure(string code, string message, string assembly, string scope)
        {
            return new Dictionary<string, object>
            {
                { "success", false },
                { "assembly", assembly },
                { "scope", scope },
                { "readOnly", true },
                { "error", new Dictionary<string, object>
                    {
                        { "code", code },
                        { "message", Bound(message, 1024) }
                    }
                }
            };
        }

        private static string[] QueryTokens(string query)
        {
            if (string.IsNullOrWhiteSpace(query)) return new string[0];
            return query
                .ToLowerInvariant()
                .Split(new[] { ' ', '\t', '\r', '\n', ',', ';', '/', '\\', '.', ':', '-', '_' }, StringSplitOptions.RemoveEmptyEntries)
                .Where(token => token.Length >= 2)
                .Distinct(StringComparer.Ordinal)
                .Take(24)
                .ToArray();
        }

        private static int Score(string[] tokens, Type type, MemberInfo member, Type memberType)
        {
            if (tokens.Length == 0) return 0;
            string memberName = member.Name.ToLowerInvariant();
            string typeName = (type.FullName ?? type.Name).ToLowerInvariant();
            string valueTypeName = (memberType.FullName ?? memberType.Name).ToLowerInvariant();
            int score = 0;
            foreach (string token in tokens)
            {
                if (memberName.Contains(token)) score += 8;
                if (typeName.Contains(token)) score += 3;
                if (valueTypeName.Contains(token)) score += 1;
            }
            return score;
        }

        private static string Bound(string text, int max)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            return text.Length <= max ? text : text.Substring(0, max);
        }

        private sealed class StateMemberCandidate
        {
            public Type RootType;
            public string Scope;
            public MemberInfo Member;
            public Type MemberType;
            public bool ScalarCandidate;
            public string CandidateValueKind;
            public bool SafeRead;
            public string Safety;
            public int RelevanceScore;
        }
    }

    /// <summary>
    /// Conservative IL verifier for automatically sampled property getters.
    /// It proves absence of writes/allocations/arbitrary calls before a getter is
    /// ever executed. Unknown IL fails closed.
    /// </summary>
    internal static class GetterSafetyClassifier
    {
        private const int MaxDepth = 4;
        private const int MaxIlBytes = 512;
        private static readonly Dictionary<short, OpCode> Opcodes = BuildOpcodeMap();

        public static bool IsSafe(MethodInfo getter)
        {
            return IsSafe(getter, 0, new HashSet<MethodInfo>());
        }

        private static bool IsSafe(MethodInfo getter, int depth, HashSet<MethodInfo> visiting)
        {
            if (getter == null || depth > MaxDepth || getter.IsAbstract || !getter.IsPublic)
                return false;
            if (!getter.IsSpecialName || !getter.Name.StartsWith("get_", StringComparison.Ordinal))
                return false;
            if (getter.GetParameters().Length != 0)
                return false;
            if (getter.IsVirtual && !getter.IsFinal && (getter.DeclaringType == null || !getter.DeclaringType.IsSealed))
                return false;
            if (!visiting.Add(getter))
                return false;

            try
            {
                MethodBody body = getter.GetMethodBody();
                if (body == null || body.ExceptionHandlingClauses.Count != 0)
                    return false;
                byte[] il = body.GetILAsByteArray();
                if (il == null || il.Length == 0 || il.Length > MaxIlBytes)
                    return false;

                int offset = 0;
                while (offset < il.Length)
                {
                    OpCode opcode;
                    int operandStart;
                    int operandSize;
                    if (!TryReadOpcode(il, ref offset, out opcode)) return false;
                    operandStart = offset;
                    if (!TryGetOperandSize(opcode, il, offset, out operandSize)) return false;
                    if (offset + operandSize > il.Length) return false;

                    if (opcode == OpCodes.Call || opcode == OpCodes.Callvirt)
                    {
                        if (operandSize != 4) return false;
                        int token = BitConverter.ToInt32(il, operandStart);
                        MethodBase target;
                        try
                        {
                            Type[] typeArgs = getter.DeclaringType != null && getter.DeclaringType.IsGenericType
                                ? getter.DeclaringType.GetGenericArguments()
                                : Type.EmptyTypes;
                            Type[] methodArgs = getter.IsGenericMethod
                                ? getter.GetGenericArguments()
                                : Type.EmptyTypes;
                            target = getter.Module.ResolveMethod(token, typeArgs, methodArgs);
                        }
                        catch
                        {
                            return false;
                        }
                        MethodInfo targetMethod = target as MethodInfo;
                        if (!IsAllowedCall(getter, targetMethod, opcode == OpCodes.Callvirt, depth, visiting))
                            return false;
                    }
                    else if (!IsAllowedNonCall(opcode))
                    {
                        return false;
                    }

                    offset += operandSize;
                }
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                visiting.Remove(getter);
            }
        }

        private static bool IsAllowedCall(
            MethodInfo caller,
            MethodInfo target,
            bool virtualDispatch,
            int depth,
            HashSet<MethodInfo> visiting)
        {
            if (target == null) return false;

            Type declaring = target.DeclaringType;
            if (declaring != null && declaring.IsGenericType &&
                declaring.GetGenericTypeDefinition() == typeof(Nullable<>))
            {
                return target.Name == "get_HasValue" ||
                       target.Name == "get_Value" ||
                       target.Name == "GetValueOrDefault";
            }

            if (!target.IsSpecialName || !target.Name.StartsWith("get_", StringComparison.Ordinal))
                return false;
            if (target.GetParameters().Length != 0)
                return false;
            if (target.DeclaringType == null || caller.DeclaringType == null ||
                target.DeclaringType.Assembly != caller.DeclaringType.Assembly)
                return false;
            if (virtualDispatch && target.IsVirtual && !target.IsFinal && !target.DeclaringType.IsSealed)
                return false;
            return IsSafe(target, depth + 1, visiting);
        }

        private static bool IsAllowedNonCall(OpCode opcode)
        {
            string name = opcode.Name ?? string.Empty;
            if (opcode == OpCodes.Nop || opcode == OpCodes.Ret ||
                opcode == OpCodes.Dup || opcode == OpCodes.Pop ||
                opcode == OpCodes.Ldnull || opcode == OpCodes.Ldstr ||
                opcode == OpCodes.Ldfld || opcode == OpCodes.Box ||
                opcode == OpCodes.Unbox_Any || opcode == OpCodes.Castclass ||
                opcode == OpCodes.Isinst || opcode == OpCodes.Switch)
                return true;

            if (name == "ldarg" || name == "ldarg.s" || name.StartsWith("ldarg.", StringComparison.Ordinal))
                return true;
            if (name == "ldloc" || name == "ldloc.s" || name.StartsWith("ldloc.", StringComparison.Ordinal))
                return true;
            if (name == "stloc" || name == "stloc.s" || name.StartsWith("stloc.", StringComparison.Ordinal))
                return true;
            if (name.StartsWith("ldc.", StringComparison.Ordinal) ||
                name.StartsWith("conv.", StringComparison.Ordinal))
                return true;
            if (name == "add" || name == "add.ovf" || name == "add.ovf.un" ||
                name == "sub" || name == "sub.ovf" || name == "sub.ovf.un" ||
                name == "mul" || name == "mul.ovf" || name == "mul.ovf.un" ||
                name == "div" || name == "div.un" || name == "rem" || name == "rem.un" ||
                name == "and" || name == "or" || name == "xor" ||
                name == "shl" || name == "shr" || name == "shr.un" ||
                name == "neg" || name == "not" ||
                name == "ceq" || name == "cgt" || name == "cgt.un" || name == "clt" || name == "clt.un")
                return true;
            if (IsBranch(name)) return true;
            return false;
        }

        private static bool IsBranch(string name)
        {
            return name == "br" || name == "br.s" ||
                   name == "brfalse" || name == "brfalse.s" ||
                   name == "brtrue" || name == "brtrue.s" ||
                   name == "beq" || name == "beq.s" ||
                   name == "bne.un" || name == "bne.un.s" ||
                   name == "bge" || name == "bge.s" || name == "bge.un" || name == "bge.un.s" ||
                   name == "bgt" || name == "bgt.s" || name == "bgt.un" || name == "bgt.un.s" ||
                   name == "ble" || name == "ble.s" || name == "ble.un" || name == "ble.un.s" ||
                   name == "blt" || name == "blt.s" || name == "blt.un" || name == "blt.un.s";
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
                    size = 4 + (count * 4);
                    return true;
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
