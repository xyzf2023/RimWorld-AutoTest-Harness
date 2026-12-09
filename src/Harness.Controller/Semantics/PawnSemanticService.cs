using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.Semantics
{
    internal static class PawnSemanticService
    {
        public static async Task<PawnSnapshot> FindAsync(
            IGameRuntime runtime,
            string pawnId,
            string name,
            CancellationToken cancellationToken)
        {
            if (!string.IsNullOrWhiteSpace(pawnId))
                return await SnapshotAsync(runtime, pawnId, cancellationToken);

            List<PawnSnapshot> pawns = await ListColonistsAsync(runtime, true, cancellationToken);
            if (!string.IsNullOrWhiteSpace(name))
            {
                List<PawnSnapshot> matches = pawns
                    .Where(pawn => string.Equals(pawn.Name, name, StringComparison.Ordinal) ||
                                   string.Equals(pawn.FullName, name, StringComparison.Ordinal))
                    .ToList();
                if (matches.Count == 0)
                    throw new SemanticException(SemanticErrorKind.PawnNotFound,
                        "No colonist matched name '" + name + "' on the current map.");
                if (matches.Count > 1)
                {
                    JsonObject details = new JsonObject();
                    details.Add("selector", "name");
                    details.Add("name", name);
                    details.Add("matchCount", matches.Count);
                    JsonArray ids = new JsonArray();
                    foreach (PawnSnapshot pawn in matches) ids.Add(new JsonString(pawn.PawnId));
                    details.Add("pawnIds", ids);
                    throw new SemanticException(SemanticErrorKind.AmbiguousPawn,
                        "Multiple colonists matched name '" + name + "'; use --pawn-id instead.", details);
                }
                return matches[0];
            }

            if (pawns.Count == 0)
                throw new SemanticException(SemanticErrorKind.PawnNotFound,
                    "No colonists were found on the current map.");
            if (pawns.Count == 1) return pawns[0];

            JsonObject selectorDetails = new JsonObject();
            selectorDetails.Add("colonistCount", pawns.Count);
            throw new SemanticException(SemanticErrorKind.PawnSelectorRequired,
                "Multiple colonists are present; specify --pawn-id or --name.", selectorDetails);
        }

        public static async Task<JsonObject> ObservePawnKindAsync(
            IGameRuntime runtime,
            string pawnKindDefName,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(pawnKindDefName))
                throw new ArgumentException("pawnKindDefName is required.", "pawnKindDefName");

            IMapPawnQueryRuntime query = AgentMapPawnQueryRuntime.Resolve(runtime);
            JsonObject result = SemanticJson.ResultObject(
                await query.FindMapPawnsAsync(pawnKindDefName, cancellationToken),
                "find_map_pawns returned a non-object result.");
            if (SemanticJson.GetBool(result, "success") != true)
            {
                JsonObject error = SemanticJson.GetObject(result, "error");
                throw new SemanticException(
                    SemanticErrorKind.PawnNotFound,
                    "Current-map PawnKind query failed for '" + pawnKindDefName + "': " +
                    (SemanticJson.GetString(error, "code") ?? "Unknown") + " - " +
                    (SemanticJson.GetString(error, "message") ?? "no message"),
                    result);
            }
            return result;
        }

        public static async Task<JsonObject> FindByPawnKindAsync(
            IGameRuntime runtime,
            string pawnKindDefName,
            CancellationToken cancellationToken)
        {
            JsonObject result = await ObservePawnKindAsync(runtime, pawnKindDefName, cancellationToken);
            int count = SemanticJson.GetInt(result, "matchCount") ?? -1;
            JsonValue pawnsValue;
            JsonArray pawns = result.TryGet("pawns", out pawnsValue) && pawnsValue.IsArray
                ? pawnsValue.AsArray()
                : new JsonArray();

            if (count == 0)
            {
                JsonObject details = new JsonObject();
                details.Add("selector", "pawnKindDefName");
                details.Add("pawnKindDefName", pawnKindDefName);
                throw new SemanticException(SemanticErrorKind.PawnNotFound,
                    "No spawned current-map Pawn matched PawnKindDef '" + pawnKindDefName + "'.", details);
            }
            if (count != 1 || pawns.Count != 1 || !pawns[0].IsObject)
            {
                JsonObject details = new JsonObject();
                details.Add("selector", "pawnKindDefName");
                details.Add("pawnKindDefName", pawnKindDefName);
                details.Add("matchCount", count);
                throw new SemanticException(SemanticErrorKind.AmbiguousPawn,
                    "Expected exactly one spawned current-map Pawn with PawnKindDef '" +
                    pawnKindDefName + "'; observed " + count + ".", details);
            }

            JsonObject pawn = pawns[0].AsObject();
            string pawnId = SemanticJson.GetString(pawn, "pawnId");
            string returnedKind = SemanticJson.GetString(pawn, "pawnKindDefName");
            if (string.IsNullOrWhiteSpace(pawnId) ||
                !string.Equals(returnedKind, pawnKindDefName, StringComparison.Ordinal))
                throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed,
                    "find_map_pawns returned a match without the requested stable pawn identity.", pawn);
            return pawn;
        }

        public static async Task<PawnSnapshot> SnapshotAsync(
            IGameRuntime runtime,
            string pawnId,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(pawnId))
                throw new ArgumentException("--pawn-id is required.");

            JsonValue value;
            try
            {
                value = await runtime.GetMapTargetInfoAsync(pawnId, cancellationToken);
            }
            catch (ToolCallFailedException ex)
            {
                throw new SemanticException(SemanticErrorKind.PawnNotFound,
                    "Pawn '" + pawnId + "' was not found: " + ex.Message);
            }

            JsonObject result = SemanticJson.ResultObject(value,
                "get_map_target_info returned a non-object result.");
            JsonObject target = SemanticJson.GetObject(result, "target");
            PawnSnapshot snapshot = PawnSnapshot.Parse(target);
            if (snapshot == null ||
                !string.Equals(snapshot.PawnId, pawnId, StringComparison.OrdinalIgnoreCase))
                throw new SemanticException(SemanticErrorKind.PawnNotFound,
                    "Pawn '" + pawnId + "' was not found on the current map.");
            return snapshot;
        }

        internal static async Task<List<PawnSnapshot>> ListColonistsAsync(
            IGameRuntime runtime,
            bool currentMapOnly,
            CancellationToken cancellationToken)
        {
            JsonObject result = SemanticJson.ResultObject(
                await runtime.ListColonistsAsync(currentMapOnly, cancellationToken),
                "list_colonists returned a non-object result.");
            List<PawnSnapshot> pawns = new List<PawnSnapshot>();
            JsonValue entriesValue;
            if (result.TryGet("colonists", out entriesValue) && entriesValue.IsArray)
            {
                JsonArray array = entriesValue.AsArray();
                for (int i = 0; i < array.Count; i++)
                {
                    if (!array[i].IsObject) continue;
                    PawnSnapshot snapshot = PawnSnapshot.Parse(array[i].AsObject());
                    if (snapshot != null) pawns.Add(snapshot);
                }
            }
            return pawns;
        }
    }
}
