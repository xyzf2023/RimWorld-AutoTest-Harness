using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using RimWorldAutoTestHarness.Tools.Probe;

namespace RimWorldAutoTestHarness.Tools.Observation
{
    /// <summary>
    /// Narrow read-only current-map Pawn query. The caller supplies only an exact
    /// PawnKindDef defName; no arbitrary member/type path or mutation is exposed.
    /// </summary>
    internal static class MapPawnQuery
    {
        private const int MaxMatches = 32;

        public static object FindByPawnKind(string pawnKindDefName)
        {
            if (string.IsNullOrWhiteSpace(pawnKindDefName))
                return Failure("InvalidRequest", "A non-empty pawnKindDefName is required.", pawnKindDefName);

            try
            {
                Type findType = ProbeTypeResolver.Resolve("Verse.Find", null);
                object map = ReadStaticMember(findType, "CurrentMap");
                if (map == null)
                    return Failure("CurrentMapUnavailable", "Verse.Find.CurrentMap is null.", pawnKindDefName);

                object mapPawns = ReadMember(map, "mapPawns");
                object allPawnsObject = ReadMember(mapPawns, "AllPawnsSpawned");
                IEnumerable allPawns = allPawnsObject as IEnumerable;
                if (allPawns == null)
                    return Failure("PawnCollectionUnavailable", "MapPawns.AllPawnsSpawned is not enumerable.", pawnKindDefName);

                List<object> matches = new List<object>();
                int totalMatches = 0;
                foreach (object pawn in allPawns)
                {
                    if (pawn == null) continue;
                    object kindDef = ReadMember(pawn, "kindDef");
                    string kindDefName = ReadNullableString(ReadMember(kindDef, "defName"));
                    if (!string.Equals(kindDefName, pawnKindDefName, StringComparison.Ordinal)) continue;

                    totalMatches++;
                    if (matches.Count < MaxMatches) matches.Add(SerializePawn(pawn, kindDefName));
                }

                Dictionary<string, object> result = new Dictionary<string, object>(StringComparer.Ordinal);
                result["success"] = true;
                result["pawnKindDefName"] = pawnKindDefName;
                result["matchCount"] = totalMatches;
                result["returnedCount"] = matches.Count;
                result["truncated"] = totalMatches > matches.Count;
                result["pawns"] = matches;
                result["verification"] = "Fresh read of Find.CurrentMap.mapPawns.AllPawnsSpawned filtered by exact PawnKindDef.defName.";
                return result;
            }
            catch (Exception ex)
            {
                return Failure("ObservationFailed", ex.GetType().Name + ": " + ex.Message, pawnKindDefName);
            }
        }

        private static object SerializePawn(object pawn, string pawnKindDefName)
        {
            Dictionary<string, object> output = new Dictionary<string, object>(StringComparer.Ordinal);
            output["pawnId"] = ProbeStableId.Read(pawn);
            output["pawnKindDefName"] = pawnKindDefName;

            object def = ReadMember(pawn, "def");
            output["defName"] = ReadNullableString(ReadMember(def, "defName"));
            output["spawned"] = ReadBool(pawn, "Spawned");
            output["dead"] = ReadBool(pawn, "Dead");
            output["destroyed"] = ReadBool(pawn, "Destroyed");

            object faction = ReadMember(pawn, "Faction");
            output["factionDefName"] = faction == null
                ? null
                : ReadNullableString(ReadMember(ReadMember(faction, "def"), "defName"));

            object position = ReadMember(pawn, "Position");
            output["x"] = Convert.ToInt32(ReadMember(position, "x"));
            output["z"] = Convert.ToInt32(ReadMember(position, "z"));
            return output;
        }

        private static object ReadStaticMember(Type type, string name)
        {
            PropertyInfo property = type.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            if (property != null && property.CanRead && property.GetIndexParameters().Length == 0)
                return property.GetValue(null, null);
            FieldInfo field = type.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            if (field != null) return field.GetValue(null);
            throw new InvalidOperationException("Static member '" + type.FullName + "." + name + "' was not found.");
        }

        private static object ReadMember(object target, string name)
        {
            if (target == null) throw new InvalidOperationException("Cannot read '" + name + "' from null.");
            for (Type current = target.GetType(); current != null; current = current.BaseType)
            {
                PropertyInfo property = current.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                if (property != null && property.CanRead && property.GetIndexParameters().Length == 0)
                    return property.GetValue(target, null);
                FieldInfo field = current.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                if (field != null) return field.GetValue(target);
            }
            throw new InvalidOperationException("Member '" + name + "' was not found on '" + target.GetType().FullName + "'.");
        }

        private static bool ReadBool(object target, string name)
        {
            object value = ReadMember(target, name);
            if (!(value is bool)) throw new InvalidOperationException("Member '" + name + "' is not Boolean.");
            return (bool)value;
        }

        private static string ReadNullableString(object value)
        {
            return value == null ? null : value as string;
        }

        private static object Failure(string code, string message, string pawnKindDefName)
        {
            Dictionary<string, object> error = new Dictionary<string, object>(StringComparer.Ordinal);
            error["code"] = code;
            error["message"] = message;
            Dictionary<string, object> result = new Dictionary<string, object>(StringComparer.Ordinal);
            result["success"] = false;
            result["pawnKindDefName"] = pawnKindDefName;
            result["error"] = error;
            return result;
        }
    }
}
