using System;
using System.Collections.Generic;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.TestPlans
{
    /// <summary>
    /// Per-TestCase variable context. Values are Harness-typed objects
    /// (PawnSnapshot, JsonObject from semantic results, or native literals).
    /// </summary>
    internal sealed class TestPlanContext
    {
        public long LogBaselineSequence = 0;

        public string RunDirectory { get; }

        public string CaseId { get; }

        internal MutationLedger Mutations { get; }

        internal SnapshotComparisonDomain SnapshotDomain { get; } = new SnapshotComparisonDomain();

        internal PawnJobEvidence PawnJobs { get; } = new PawnJobEvidence();

        internal ReservationEvidence Reservations { get; } = new ReservationEvidence();

        internal TargetDamageEvidence TargetDamage { get; } = new TargetDamageEvidence();

        internal QuestSignalEvidence QuestSignals { get; } = new QuestSignalEvidence();

        private readonly Dictionary<string, object> variables =
            new Dictionary<string, object>(StringComparer.Ordinal);

        public TestPlanContext()
            : this(null, null)
        {
        }

        public TestPlanContext(string runDirectory, string caseId)
        {
            RunDirectory = runDirectory;
            CaseId = caseId;
            Mutations = new MutationLedger(caseId);
        }

        public void SetResult(string name, object value, string producer = null)
        {
            SnapshotDomain.RecordSample(producer, value as JsonObject);
            variables[name] = value;
        }

        public object GetVariable(string name)
        {
            object value;
            if (!variables.TryGetValue(name, out value))
            {
                throw new TestPlanException(
                    TestPlanErrorKind.VariablePropertyNotFound,
                    "Variable '$" + name + "' is not defined.");
            }

            return value;
        }

        public object ResolveValue(string raw)
        {
            if (raw == null)
            {
                return null;
            }

            if (raw.StartsWith("$", StringComparison.Ordinal))
            {
                return NativeValue(ResolveReference(raw), raw);
            }

            if (TestPlanValidator.TryParseBool(raw, out bool boolValue))
            {
                return boolValue;
            }

            if (string.Equals(raw, "null", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (TestPlanValidator.TryParseInt(raw, out long intValue))
            {
                return intValue;
            }

            if (TestPlanValidator.TryParseFloating(raw, out double floatValue))
            {
                return floatValue;
            }

            return raw;
        }

        internal object ResolveReference(string raw)
        {
            string[] parts = raw.Substring(1).Split('.');
            object current = GetVariable(parts[0]);
            for (int i = 1; i < parts.Length; i++)
            {
                current = NavigateProperty(current, parts[i], raw);
            }
            return current;
        }

        public bool ResolveBool(string raw, string description)
        {
            object value = ResolveValue(raw);
            if (value is bool)
            {
                return (bool)value;
            }

            if (value is string)
            {
                bool parsed;
                if (TestPlanValidator.TryParseBool((string)value, out parsed))
                {
                    return parsed;
                }
            }

            throw new TestPlanException(
                TestPlanErrorKind.StepError,
                description + " must resolve to a boolean.");
        }

        public int ResolveInt(string raw, string description)
        {
            object value = ResolveValue(raw);
            if (value is long)
            {
                long longValue = (long)value;
                if (longValue >= int.MinValue && longValue <= int.MaxValue)
                {
                    return (int)longValue;
                }
            }

            if (value is int)
            {
                return (int)value;
            }

            if (value is string)
            {
                long parsed;
                if (TestPlanValidator.TryParseInt((string)value, out parsed) &&
                    parsed >= int.MinValue && parsed <= int.MaxValue)
                {
                    return (int)parsed;
                }
            }

            throw new TestPlanException(
                TestPlanErrorKind.StepError,
                description + " must resolve to an integer.");
        }

        public string ResolveString(string raw)
        {
            if (raw == null || !raw.StartsWith("$", StringComparison.Ordinal))
            {
                return raw;
            }
            object value = ResolveValue(raw);
            return value == null ? null : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
        }

        public string ResolvePawnId(string raw)
        {
            object value = ResolveValue(raw);
            PawnSnapshot snapshot = value as PawnSnapshot;
            if (snapshot != null)
            {
                return snapshot.PawnId;
            }

            if (value is string)
            {
                return (string)value;
            }

            if (value is JsonValue)
            {
                JsonObject asObject = value as JsonObject;
                string id = asObject == null ? null : SemanticJson.GetString(asObject, "pawnId");
                if (!string.IsNullOrEmpty(id))
                {
                    return id;
                }
            }

            throw new TestPlanException(
                TestPlanErrorKind.StepError,
                "'" + raw + "' must resolve to a pawn reference (pawnId).");
        }

        public string ResolveThingId(string raw)
        {
            object value = ResolveValue(raw);
            JsonObject asObject = value as JsonObject;
            if (asObject != null)
            {
                string id = SemanticJson.GetString(asObject, "thingId");
                if (!string.IsNullOrEmpty(id))
                {
                    return id;
                }
            }

            if (value is string)
            {
                return (string)value;
            }

            throw new TestPlanException(
                TestPlanErrorKind.StepError,
                "'" + raw + "' must resolve to a thing reference (thingId).");
        }

        private static object NavigateProperty(object current, string property, string raw)
        {
            JsonObject json = current as JsonObject;
            if (json == null)
            {
                PawnSnapshot snapshot = current as PawnSnapshot;
                if (snapshot != null)
                {
                    json = snapshot.ToJsonObject();
                }
            }

            if (json != null)
            {
                JsonValue next;
                if (json.TryGet(property, out next))
                {
                    return next;
                }
            }

            throw new TestPlanException(
                TestPlanErrorKind.VariablePropertyNotFound,
                "Property '" + raw + "' was not found.");
        }

        private static object NativeValue(object value, string raw)
        {
            JsonValue json = value as JsonValue;
            if (json == null)
            {
                return value;
            }

            if (json.IsBool)
            {
                return json.AsBool();
            }

            if (json.IsNumber)
            {
                JsonNumber number = (JsonNumber)json;
                long result;
                if (number.TryGetInt64(out result))
                {
                    return result;
                }

                double asDouble;
                if (double.TryParse(
                    number.Raw,
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out asDouble))
                {
                    return asDouble;
                }

                return json.ToJsonString();
            }

            if (json.IsString)
            {
                return json.AsString();
            }

            if (json.IsNull)
            {
                return null;
            }

            return json;
        }
    }
}
