using System;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.Semantics
{
    /// <summary>
    /// Harness-owned stable Pawn snapshot. Fields mirror what Agent 2.1.0
    /// reliably provides through list_colonists / get_map_target_info.
    /// </summary>
    internal sealed class PawnSnapshot
    {
        public string PawnId;
        public string Name;
        public string FullName;
        public string KindDef;
        public string Faction;
        public string FactionDef;
        public bool FactionIsPlayer;
        public string MapId;
        public int MapIndex;
        public int X;
        public int Z;
        public bool Drafted;
        public bool Dead;
        public bool Downed;
        public bool Spawned;
        public string Job;
        public string MentalState;
        public bool Humanlike;
        public bool Animal;
        public bool Mechanoid;
        public bool Insect;

        public static PawnSnapshot Parse(JsonObject obj)
        {
            if (obj == null)
            {
                return null;
            }

            string pawnId = SemanticJson.GetString(obj, "pawnId");
            if (string.IsNullOrEmpty(pawnId))
            {
                return null;
            }

            PawnSnapshot snapshot = new PawnSnapshot
            {
                PawnId = pawnId,
                Name = SemanticJson.GetString(obj, "name"),
                FullName = SemanticJson.GetString(obj, "fullName"),
                KindDef = SemanticJson.GetString(obj, "kindDef"),
                Faction = SemanticJson.GetString(obj, "faction"),
                FactionDef = SemanticJson.GetString(obj, "factionDef"),
                FactionIsPlayer = SemanticJson.GetBool(obj, "factionIsPlayer") ?? false,
                MapId = SemanticJson.GetString(obj, "mapId"),
                MapIndex = SemanticJson.GetInt(obj, "mapIndex") ?? 0,
                Drafted = SemanticJson.GetBool(obj, "drafted") ?? false,
                Dead = SemanticJson.GetBool(obj, "dead") ?? false,
                Downed = SemanticJson.GetBool(obj, "downed") ?? false,
                Spawned = SemanticJson.GetBool(obj, "spawned") ?? false,
                Job = SemanticJson.GetString(obj, "job"),
                MentalState = SemanticJson.GetString(obj, "mentalState"),
                Humanlike = SemanticJson.GetBool(obj, "humanlike") ?? false,
                Animal = SemanticJson.GetBool(obj, "animal") ?? false,
                Mechanoid = SemanticJson.GetBool(obj, "mechanoid") ?? false,
                Insect = SemanticJson.GetBool(obj, "insect") ?? false
            };

            JsonObject position = SemanticJson.GetObject(obj, "position");
            if (position != null)
            {
                snapshot.X = SemanticJson.GetInt(position, "x") ?? 0;
                snapshot.Z = SemanticJson.GetInt(position, "z") ?? 0;
            }

            return snapshot;
        }

        public JsonObject ToJsonObject()
        {
            JsonObject obj = new JsonObject();
            obj.Add("pawnId", PawnId ?? string.Empty);
            obj.Add("name", Name);
            obj.Add("fullName", FullName);
            obj.Add("kindDef", KindDef);
            obj.Add("faction", Faction);
            obj.Add("factionDef", FactionDef);
            obj.Add("factionIsPlayer", FactionIsPlayer);
            obj.Add("mapId", MapId);
            obj.Add("mapIndex", MapIndex);
            obj.Add("position", SemanticJson.PositionObject(X, Z));
            obj.Add("drafted", Drafted);
            obj.Add("dead", Dead);
            obj.Add("downed", Downed);
            obj.Add("spawned", Spawned);
            obj.Add("job", Job);
            obj.Add("mentalState", MentalState);
            obj.Add("humanlike", Humanlike);
            obj.Add("animal", Animal);
            obj.Add("mechanoid", Mechanoid);
            obj.Add("insect", Insect);
            return obj;
        }
    }

    internal sealed class EvidenceLogEntry
    {
        public long Sequence;
        public string EntryId;
        public string Level;
        public string Message;
        public string OperationId;
        public string Source;
        public string TimestampUtc;

        public static EvidenceLogEntry Parse(JsonObject obj)
        {
            if (obj == null)
            {
                return null;
            }

            return new EvidenceLogEntry
            {
                Sequence = SemanticJson.GetLong(obj, "Sequence") ?? 0,
                EntryId = SemanticJson.GetString(obj, "EntryId"),
                Level = SemanticJson.GetString(obj, "Level"),
                Message = SemanticJson.GetString(obj, "Message"),
                OperationId = SemanticJson.GetString(obj, "OperationId"),
                Source = SemanticJson.GetString(obj, "Source"),
                TimestampUtc = SemanticJson.GetString(obj, "TimestampUtc") ??
                    SemanticJson.GetString(obj, "FirstSeenAtUtc")
            };
        }

        public JsonObject ToJsonObject()
        {
            JsonObject obj = new JsonObject();
            obj.Add("sequence", Sequence);
            obj.Add("timestampUtc", TimestampUtc);
            obj.Add("level", Level);
            obj.Add("message", Message);
            obj.Add("operationId", OperationId);
            obj.Add("source", Source);
            obj.Add("entryId", EntryId);
            return obj;
        }
    }

    internal sealed class EvidenceOperation
    {
        public string OperationId;
        public string CapabilityId;
        public bool Success;
        public long Status;
        public string StartedAtUtc;
        public string CompletedAtUtc;
        public long? DurationMs;

        public static EvidenceOperation Parse(JsonObject obj)
        {
            if (obj == null)
            {
                return null;
            }

            return new EvidenceOperation
            {
                OperationId = SemanticJson.GetString(obj, "OperationId"),
                CapabilityId = SemanticJson.GetString(obj, "CapabilityId"),
                Success = SemanticJson.GetBool(obj, "Success") ?? false,
                Status = SemanticJson.GetLong(obj, "Status") ?? 0,
                StartedAtUtc = SemanticJson.GetString(obj, "StartedAtUtc"),
                CompletedAtUtc = SemanticJson.GetString(obj, "CompletedAtUtc"),
                DurationMs = SemanticJson.GetLong(obj, "DurationMs")
            };
        }

        public JsonObject ToJsonObject()
        {
            JsonObject obj = new JsonObject();
            obj.Add("operationId", OperationId);
            obj.Add("capabilityId", CapabilityId);
            obj.Add("success", Success);
            obj.Add("status", Status);
            obj.Add("startedAtUtc", StartedAtUtc);
            obj.Add("completedAtUtc", CompletedAtUtc);
            if (DurationMs.HasValue)
            {
                obj.Add("durationMs", DurationMs.Value);
            }

            return obj;
        }
    }
}
