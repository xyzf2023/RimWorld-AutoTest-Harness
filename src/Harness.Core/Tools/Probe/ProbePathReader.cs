using System;
using System.Reflection;

namespace RimWorldAutoTestHarness.Tools.Probe
{
    internal static class ProbePathReader
    {
        public static ProbeReadResult Read(object root, Type rootType, string path, ProbePolicyRule rule)
        {
            string[] segments = path.Split('.');
            object current = root;
            Type currentType = rootType;

            for (int i = 0; i < segments.Length; i++)
            {
                if (current == null)
                {
                    throw new ProbeException(
                        ProbeErrorCode.MemberNotFound,
                        "Cannot read member '" + segments[i] + "': parent value is null.");
                }

                MemberInfo member = ResolveMember(currentType, segments[i], rule.AllowNonPublic);
                current = ReadMember(current, segments[i], member);
                currentType = current == null ? null : current.GetType();
            }

            return ProbeValueSerializer.Serialize(current, rule);
        }

        private static MemberInfo ResolveMember(Type type, string segment, bool allowNonPublic)
        {
            BindingFlags flags = BindingFlags.Instance | BindingFlags.DeclaredOnly;
            flags |= allowNonPublic
                ? BindingFlags.Public | BindingFlags.NonPublic
                : BindingFlags.Public;

            for (Type current = type; current != null; current = current.BaseType)
            {
                PropertyInfo property;
                try
                {
                    property = current.GetProperty(segment, flags);
                }
                catch (System.Reflection.AmbiguousMatchException)
                {
                    throw new ProbeException(
                        ProbeErrorCode.AmbiguousMatch,
                        "Member '" + segment + "' is ambiguous on type '" + current.FullName + "'.");
                }

                MethodInfo getter = property == null ? null : property.GetGetMethod(allowNonPublic);
                bool propertyOk = property != null &&
                    property.CanRead &&
                    property.GetIndexParameters().Length == 0 &&
                    getter != null &&
                    !getter.IsStatic;

                FieldInfo field = current.GetField(segment, flags);
                bool fieldOk = field != null && !field.IsStatic;

                if (propertyOk && fieldOk)
                {
                    throw new ProbeException(
                        ProbeErrorCode.AmbiguousMatch,
                        "Member '" + segment + "' is ambiguous (both a property and a field at the same level).");
                }

                if (propertyOk)
                {
                    return property;
                }

                if (fieldOk)
                {
                    return field;
                }
            }

            throw new ProbeException(
                ProbeErrorCode.MemberNotFound,
                "Member '" + segment + "' was not found on type '" +
                (type == null ? "<null>" : type.FullName) + "'.");
        }

        private static object ReadMember(object target, string memberName, MemberInfo member)
        {
            try
            {
                PropertyInfo property = member as PropertyInfo;
                if (property != null)
                {
                    return property.GetValue(target, null);
                }

                FieldInfo field = member as FieldInfo;
                if (field != null)
                {
                    return field.GetValue(target);
                }
            }
            catch (TargetInvocationException ex)
            {
                Exception inner = ex.InnerException ?? ex;
                throw new ProbeException(
                    ProbeErrorCode.ProbeReadFailed,
                    "Failed to read member '" + memberName + "': " +
                    inner.GetType().Name + " - " + inner.Message);
            }
            catch (ProbeException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new ProbeException(
                    ProbeErrorCode.ProbeReadFailed,
                    "Failed to read member '" + memberName + "': " + ex.GetType().Name + " - " + ex.Message);
            }

            throw new ProbeException(
                ProbeErrorCode.ProbeReadFailed,
                "Unsupported member kind for probe read.");
        }
    }

    internal sealed class ProbeReadResult
    {
        public object Value;
        public string ValueKind;
        public string ValueType;
        public bool Truncated;
        public int? ReturnedCount;
        public int? TotalCount;
    }
}
