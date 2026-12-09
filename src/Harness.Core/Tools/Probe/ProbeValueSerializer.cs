using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;

namespace RimWorldAutoTestHarness.Tools.Probe
{
    internal static class ProbeValueSerializer
    {
        public static ProbeReadResult Serialize(object value, ProbePolicyRule rule)
        {
            try
            {
                return SerializeCore(value, rule.AllowCollection, true);
            }
            catch (ProbeException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new ProbeException(
                    ProbeErrorCode.ProbeSerializationFailed,
                    "Unexpected serialization failure: " + ex.GetType().Name + " - " + ex.Message);
            }
        }

        private static ProbeReadResult SerializeCore(object value, bool allowCollection, bool isLeaf)
        {
            if (value == null) return Make(null, "null", null);

            string text = value as string;
            if (text != null)
            {
                if (text.Length > ProbeLimits.MaxStringLength)
                    throw new ProbeException(ProbeErrorCode.UnsupportedProbeValue,
                        "String value exceeds the maximum allowed length (" + ProbeLimits.MaxStringLength + ").");
                return Make(text, "string", "System.String");
            }
            if (value is bool) return Make((bool)value, "bool", "System.Boolean");

            Type type = value.GetType();
            if (type.IsEnum) return Make(value.ToString(), "enum", type.FullName);
            if (ProbeWellKnown.IsDefType(type)) return Make(ReadDefName(value), "def", type.FullName);
            if (ProbeWellKnown.IsPawnType(type)) return Make(BuildRefObject(value), "pawn_ref", type.FullName);
            if (ProbeWellKnown.IsThingType(type)) return Make(BuildRefObject(value), "thing_ref", type.FullName);
            if (ProbeWellKnown.IsIntVec3Type(type)) return Make(BuildIntVec3(value), "intvec3", ProbeWellKnown.VerseIntVec3);

            if (value is decimal) return Make((decimal)value, "floating", "System.Decimal");
            if (value is float || value is double)
            {
                double number = value is float ? (double)(float)value : (double)value;
                if (double.IsNaN(number) || double.IsInfinity(number))
                    throw new ProbeException(ProbeErrorCode.UnsupportedProbeValue,
                        "Non-finite floating point values are not supported.");
                return Make(number, "floating", type.FullName);
            }

            if (value is ulong)
            {
                ulong unsigned = (ulong)value;
                if (unsigned > long.MaxValue)
                    throw new ProbeException(ProbeErrorCode.UnsupportedProbeValue,
                        "ulong value cannot be represented losslessly as a signed JSON integer.");
                return Make((long)unsigned, "integer", type.FullName);
            }
            if (IsInteger(value))
                return Make(Convert.ToInt64(value, CultureInfo.InvariantCulture), "integer", type.FullName);

            if (value is IDictionary)
                throw new ProbeException(ProbeErrorCode.UnsupportedProbeValue,
                    "Dictionary values are not expanded; probe Dictionary.Count instead.");
            if (value is IEnumerable)
            {
                if (!allowCollection)
                    throw new ProbeException(
                        isLeaf ? ProbeErrorCode.AccessDenied : ProbeErrorCode.UnsupportedProbeValue,
                        isLeaf
                            ? "Collection read requires allowCollection=\"true\" on the policy rule."
                            : "Nested collections are not supported.");
                return SerializeCollection((IEnumerable)value);
            }

            throw new ProbeException(ProbeErrorCode.UnsupportedProbeValue,
                "Unsupported probe value type '" + type.FullName + "'.");
        }

        private static ProbeReadResult SerializeCollection(IEnumerable enumerable)
        {
            List<object> array = new List<object>();
            int returned = 0;
            bool truncated = false;
            int? total = null;
            ICollection collection = enumerable as ICollection;
            if (collection != null) total = collection.Count;

            foreach (object item in enumerable)
            {
                if (returned >= ProbeLimits.MaxCollectionElements)
                {
                    truncated = true;
                    break;
                }
                ProbeReadResult element = SerializeCore(item, false, false);
                array.Add(element.Value);
                returned++;
            }

            if (total == null) total = truncated ? (int?)null : returned;
            return new ProbeReadResult
            {
                Value = array,
                ValueKind = "collection",
                ValueType = enumerable.GetType().FullName,
                Truncated = truncated,
                ReturnedCount = returned,
                TotalCount = total
            };
        }

        private static Dictionary<string, object> BuildRefObject(object thing)
        {
            return new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "id", ProbeStableId.Read(thing) },
                { "defName", ReadDefName(thing) }
            };
        }

        private static Dictionary<string, object> BuildIntVec3(object value)
        {
            return new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "x", ToInt(GetInstanceMember(value, ProbeWellKnown.MemberX)) },
                { "y", ToInt(GetInstanceMember(value, ProbeWellKnown.MemberY)) },
                { "z", ToInt(GetInstanceMember(value, ProbeWellKnown.MemberZ)) }
            };
        }

        private static long ToInt(object value)
        {
            return Convert.ToInt64(value, CultureInfo.InvariantCulture);
        }

        private static string ReadDefName(object value)
        {
            string direct = GetInstanceMember(value, ProbeWellKnown.MemberDefName) as string;
            if (!string.IsNullOrEmpty(direct)) return direct;
            object def = GetInstanceMember(value, "def");
            return def == null ? null : GetInstanceMember(def, ProbeWellKnown.MemberDefName) as string;
        }

        private static bool IsInteger(object value)
        {
            return value is byte || value is sbyte || value is short || value is ushort ||
                   value is int || value is uint || value is long || value is char;
        }

        private static object GetInstanceMember(object target, string name)
        {
            if (target == null) return null;
            for (Type current = target.GetType(); current != null; current = current.BaseType)
            {
                PropertyInfo property = current.GetProperty(name,
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                if (property != null && property.CanRead && property.GetIndexParameters().Length == 0)
                    return property.GetValue(target, null);
                FieldInfo field = current.GetField(name,
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                if (field != null) return field.GetValue(target);
            }
            return null;
        }

        private static ProbeReadResult Make(object value, string valueKind, string valueType)
        {
            return new ProbeReadResult
            {
                Value = value,
                ValueKind = valueKind,
                ValueType = valueType,
                Truncated = false
            };
        }
    }
}
