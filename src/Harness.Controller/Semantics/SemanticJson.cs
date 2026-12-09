using System;
using System.Text.RegularExpressions;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.Semantics
{
    /// <summary>
    /// Small helpers for reading the dependency-free JSON value model used by
    /// the Runtime Agent client. Semantic services never see raw JSON strings.
    /// </summary>
    internal static class SemanticJson
    {
        public static JsonObject ResultObject(JsonValue value, string message)
        {
            if (value == null || !value.IsObject)
            {
                throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed, message);
            }

            return value.AsObject();
        }

        public static string GetString(JsonObject obj, string name)
        {
            JsonValue value;
            if (obj != null && obj.TryGet(name, out value) && value.IsString)
            {
                return value.AsString();
            }

            return null;
        }

        public static int? GetInt(JsonObject obj, string name)
        {
            long? value = GetLong(obj, name);
            if (value.HasValue && value.Value >= int.MinValue && value.Value <= int.MaxValue)
            {
                return (int)value.Value;
            }

            return null;
        }

        public static long? GetLong(JsonObject obj, string name)
        {
            JsonValue value;
            if (obj != null && obj.TryGet(name, out value) && value.IsNumber)
            {
                long result;
                if (((JsonNumber)value).TryGetInt64(out result))
                {
                    return result;
                }
            }

            return null;
        }

        public static bool? GetBool(JsonObject obj, string name)
        {
            JsonValue value;
            if (obj != null && obj.TryGet(name, out value) && value.IsBool)
            {
                return value.AsBool();
            }

            return null;
        }

        public static JsonObject GetObject(JsonObject obj, string name)
        {
            JsonValue value;
            if (obj != null && obj.TryGet(name, out value) && value.IsObject)
            {
                return value.AsObject();
            }

            return null;
        }

        public static string GetOperationId(JsonValue toolResult)
        {
            if (toolResult == null || !toolResult.IsObject)
            {
                return null;
            }

            JsonObject operation = GetObject(toolResult.AsObject(), "operation");
            return GetString(operation, "OperationId");
        }

        public static JsonObject PositionObject(int x, int z)
        {
            JsonObject position = new JsonObject();
            position.Add("x", x);
            position.Add("z", z);
            return position;
        }

        public static JsonValue GetPathValue(JsonValue root, string path)
        {
            if (string.IsNullOrWhiteSpace(path) || root == null)
            {
                return root;
            }

            JsonValue current = root;
            string[] parts = path.Split('.');
            for (int i = 0; i < parts.Length; i++)
            {
                if (current == null || !current.IsObject)
                {
                    return null;
                }

                JsonValue next;
                if (!current.AsObject().TryGet(parts[i], out next))
                {
                    return null;
                }

                current = next;
            }

            return current;
        }

        public static bool SameJsonValue(JsonValue left, JsonValue right)
        {
            if (left == null || right == null)
            {
                return left == right;
            }

            return string.Equals(
                left.ToJsonString(),
                right.ToJsonString(),
                StringComparison.Ordinal);
        }

        private static readonly Regex SaveNamePattern = new Regex(
            @"^[A-Za-z0-9_-]+$",
            RegexOptions.Compiled);

        public static bool IsSaveNameSafe(string saveName)
        {
            return !string.IsNullOrWhiteSpace(saveName) && SaveNamePattern.IsMatch(saveName);
        }

        public static bool CellContainsDef(JsonObject cell, string defName)
        {
            if (cell == null || string.IsNullOrWhiteSpace(defName))
            {
                return false;
            }

            JsonValue solidDefs;
            if (cell.TryGet("solidThingDefs", out solidDefs) && solidDefs.IsArray)
            {
                JsonArray array = solidDefs.AsArray();
                for (int i = 0; i < array.Count; i++)
                {
                    if (array[i].IsString &&
                        string.Equals(array[i].AsString(), defName, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }

            JsonValue things;
            if (cell.TryGet("things", out things) && things.IsArray)
            {
                JsonArray array = things.AsArray();
                for (int i = 0; i < array.Count; i++)
                {
                    if (array[i].IsObject)
                    {
                        string thingDef = GetString(array[i].AsObject(), "defName");
                        if (string.Equals(thingDef, defName, StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }
                    }
                }
            }

            return false;
        }
    }
}
