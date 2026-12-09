using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.Semantics
{
    /// <summary>
    /// Semantic layer for the Generic Read-only Probe. It does not perform
    /// reflection and does not reference Verse/RimWorld; companion policy remains
    /// the authority for member access.
    /// </summary>
    internal static class ProbeSemanticService
    {
        private static readonly string[] KnownRoots =
        {
            "pawn", "thing", "comp", "game_component", "world_component"
        };

        public static async Task<JsonObject> ReadAsync(
            IGameRuntime runtime,
            string root,
            string objectId,
            string type,
            string path,
            string policy,
            CancellationToken cancellationToken)
        {
            ValidateRequest(root, type, path, policy);
            await GameSemanticService.EnsureReadyAsync(runtime, cancellationToken);

            JsonValue result;
            try
            {
                result = await runtime.ReadProbeAsync(root, objectId, type, path, policy, cancellationToken);
            }
            catch (BridgeRequestTimeoutException)
            {
                throw new ProbeException(
                    ProbeErrorCode.ProbeTimeout,
                    "ReadProbe request timed out before the companion responded.");
            }

            return ParseReadResult(result);
        }

        internal static JsonObject ParseReadResult(JsonValue result)
        {
            JsonObject envelope = SemanticJson.ResultObject(
                result,
                "rimautotest/read_probe returned a non-object result.");

            bool? success = SemanticJson.GetBool(envelope, "success");
            if (success != true)
            {
                JsonObject error = SemanticJson.GetObject(envelope, "error");
                string code = SemanticJson.GetString(error, "code");
                string message = SemanticJson.GetString(error, "message");
                ProbeErrorCode parsed = ProbeException.ParseCode(code);
                throw new ProbeException(parsed, message ?? "ReadProbe failed.", envelope);
            }

            return envelope;
        }

        /// <summary>
        /// Fresh stable-id absence observation for a Thing. ObjectNotFound is the
        /// only result accepted as absence. Access/policy/transport failures remain
        /// failures and are never converted into a false proof of disappearance.
        /// </summary>
        public static async Task<JsonObject> ObserveThingAbsenceAsync(
            IGameRuntime runtime,
            string thingId,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(thingId))
                throw new ArgumentException("A stable thingId is required.", "thingId");

            try
            {
                await ReadAsync(
                    runtime,
                    "thing",
                    thingId,
                    null,
                    "stackCount",
                    "Core",
                    cancellationToken);

                JsonObject present = new JsonObject();
                present.Add("ok", true);
                present.Add("thingId", thingId);
                present.Add("absent", false);
                present.Add("verificationBasis", "fresh stable-id read_probe still resolved the Thing");
                return present;
            }
            catch (ProbeException ex)
            {
                if (ex.Code != ProbeErrorCode.ObjectNotFound) throw;

                JsonObject absent = new JsonObject();
                absent.Add("ok", true);
                absent.Add("thingId", thingId);
                absent.Add("absent", true);
                absent.Add("probeErrorCode", ex.Code.ToString());
                absent.Add("verificationBasis", "fresh stable-id read_probe returned ObjectNotFound");
                return absent;
            }
        }

        internal static void ValidateRequest(string root, string type, string path, string policy)
        {
            if (string.IsNullOrEmpty(root) || !IsKnownRoot(root))
                throw new ProbeException(ProbeErrorCode.ProbeReadFailed,
                    "ReadProbe requires a valid root (pawn/thing/comp/game_component/world_component).");
            if (string.IsNullOrEmpty(path))
                throw new ProbeException(ProbeErrorCode.ProbeReadFailed,
                    "ReadProbe requires a non-empty path.");
            if (string.IsNullOrEmpty(policy))
                throw new ProbeException(ProbeErrorCode.ProbeReadFailed,
                    "ReadProbe requires a non-empty policy id.");
            if (root != "pawn" && root != "thing" && string.IsNullOrEmpty(type))
                throw new ProbeException(ProbeErrorCode.ProbeReadFailed,
                    "ReadProbe root '" + root + "' requires a type.");
        }

        private static bool IsKnownRoot(string root)
        {
            foreach (string known in KnownRoots)
                if (string.Equals(root, known, StringComparison.Ordinal)) return true;
            return false;
        }
    }
}
