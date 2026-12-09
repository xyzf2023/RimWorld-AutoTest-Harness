using System;
using System.Globalization;
using System.Text.RegularExpressions;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.Semantics
{
    internal static class ScenarioReceipt
    {
        private const SemanticErrorKind SaveError = SemanticErrorKind.SaveVerificationFailed;
        private const SemanticErrorKind LoadError = SemanticErrorKind.LoadVerificationFailed;

        internal static JsonObject VerifySaveReply(JsonObject reply, string name, string operationId)
        {
            CheckUniqueFields(reply, SaveError);
            if (SemanticJson.GetBool(reply, "success") != true)
                throw Failure(SaveError, "insufficient", "success", "save_game did not confirm a completed write");
            JsonObject receipt = SemanticJson.GetObject(reply, "receipt");
            VerifySaved(receipt, name, SaveError);
            Equal(receipt, "operationId", operationId, SaveError);
            return receipt;
        }

        internal static void VerifyExpectedSave(JsonObject saved, string name)
        {
            VerifySaved(saved, name, LoadError);
        }

        private static void VerifySaved(JsonObject saved, string name, SemanticErrorKind error)
        {
            VerifyCommon(saved, error);
            Equal(saved, "byteEvidence", "writtenSave", error);
            Equal(saved, "saveName", name, error, StringComparison.OrdinalIgnoreCase);
            Equal(saved, "saveOperationId", SemanticJson.GetString(saved, "operationId"), error);
        }

        internal static JsonObject VerifyLoadReply(JsonObject reply, JsonObject saved, string operationId)
        {
            CheckUniqueFields(reply, LoadError);
            JsonObject loaded = SemanticJson.GetObject(reply, "receipt");
            VerifyCommon(loaded, LoadError);
            Equal(loaded, "operationId", operationId, LoadError);
            Equal(loaded, "byteEvidence", "lockedScribeInput", LoadError);

            // 档内操作戳与读取字节来自游戏端；期望值仅在此处参与比较。
            Equal(loaded, "saveName", SemanticJson.GetString(saved, "saveName"), LoadError, StringComparison.OrdinalIgnoreCase);
            Equal(loaded, "sha256", SemanticJson.GetString(saved, "sha256"), LoadError, StringComparison.OrdinalIgnoreCase);
            foreach (string field in new[] { "runId", "saveOperationId", "processStartUtc" })
                Equal(loaded, field, SemanticJson.GetString(saved, field), LoadError);
            int? savedPid = SemanticJson.GetInt(saved, "processId");
            int? loadedPid = SemanticJson.GetInt(loaded, "processId");
            if (loadedPid != savedPid)
                throw Failure(LoadError, "mismatch", "processId", "the save and load were observed in different processes",
                    savedPid, loadedPid);

            string gameId = Text(loaded, "gameId", LoadError);
            string previous = Text(loaded, "previousGameId", LoadError);
            if (gameId == previous || gameId == SemanticJson.GetString(saved, "gameId"))
                throw Failure(LoadError, "mismatch", "gameId", "the loaded Game reuses the pre-load or saved Game identity",
                    gameId == previous ? previous : SemanticJson.GetString(saved, "gameId"), gameId, "notEqual");
            Equal(loaded, "callbackGameId", gameId, LoadError);
            Text(loaded, "callbackMapId", LoadError);
            long savedTick = Tick(saved, "ticksGame", LoadError);
            long callbackTick = Tick(loaded, "callbackTicksGame", LoadError);
            long playableTick = Tick(loaded, "ticksGame", LoadError);
            if (callbackTick < savedTick)
                throw Failure(LoadError, "mismatch", "callbackTicksGame", "the callback clock precedes the saved clock",
                    savedTick, callbackTick, "atLeast");
            if (playableTick < callbackTick)
                throw Failure(LoadError, "mismatch", "ticksGame", "the playable clock precedes the callback",
                    callbackTick, playableTick, "atLeast");
            return loaded;
        }

        internal static JsonObject VerifyCurrentGame(JsonObject loaded, JsonObject info)
        {
            CheckUniqueFields(info, LoadError);
            JsonObject state = SemanticJson.GetObject(info, "state");
            CheckUniqueFields(state, LoadError);
            Equal(state, "gameId", SemanticJson.GetString(loaded, "gameId"), LoadError);
            Equal(state, "currentMapId", SemanticJson.GetString(loaded, "mapId"), LoadError);
            if (SemanticJson.GetBool(state, "paused") != true || SemanticJson.GetBool(state, "playable") != true)
                throw Failure(LoadError, "insufficient", "state", "final Game sample did not confirm a paused playable map");
            long finalTick = Tick(info, "ticksGame", LoadError);
            long playableTick = Tick(loaded, "ticksGame", LoadError);
            if (finalTick < playableTick)
                throw Failure(LoadError, "mismatch", "ticksGame", "the final Game clock precedes the playable sample",
                    playableTick, finalTick, "atLeast");
            JsonObject sample = new JsonObject();
            sample.Add("gameId", SemanticJson.GetString(state, "gameId"));
            sample.Add("mapId", SemanticJson.GetString(state, "currentMapId"));
            sample.Add("ticksGame", finalTick);
            sample.Add("paused", true);
            sample.Add("playable", true);
            return sample;
        }

        private static void VerifyCommon(JsonObject receipt, SemanticErrorKind error)
        {
            if (receipt == null) throw Failure(error, "insufficient", "receipt", "missing receipt object");
            CheckUniqueFields(receipt, error);
            foreach (string field in new[] { "runId", "saveName", "gameId", "mapId" })
                Text(receipt, field, error);
            foreach (string field in new[] { "operationId", "saveOperationId" })
            {
                if (!Guid.TryParseExact(Text(receipt, field, error), "N", out Guid id) || id == Guid.Empty)
                    throw Failure(error, "insufficient", field, "expected a nonempty operation GUID in N format");
            }
            if (!Regex.IsMatch(Text(receipt, "sha256", error), @"\A[0-9a-fA-F]{64}\z"))
                throw Failure(error, "insufficient", "sha256", "expected a 64-digit hexadecimal SHA-256");
            if ((SemanticJson.GetInt(receipt, "processId") ?? 0) < 1)
                throw Failure(error, "insufficient", "processId", "expected a positive integer PID");
            if (!DateTime.TryParseExact(Text(receipt, "processStartUtc", error), "O", CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out DateTime started) || started.Kind != DateTimeKind.Utc)
                throw Failure(error, "insufficient", "processStartUtc", "expected an ISO round-trip UTC timestamp");
            Tick(receipt, "ticksGame", error);
        }

        private static void CheckUniqueFields(JsonObject source, SemanticErrorKind error)
        {
            string duplicate = source?.FirstDuplicateName();
            if (duplicate != null) throw Failure(error, "insufficient", duplicate, "duplicate receipt evidence field");
        }

        private static long Tick(JsonObject source, string field, SemanticErrorKind error)
        {
            long? tick = SemanticJson.GetLong(source, field);
            if (!tick.HasValue || tick.Value < 0) throw Failure(error, "insufficient", field, "expected a nonnegative tick");
            return tick.Value;
        }

        private static string Text(JsonObject source, string field, SemanticErrorKind error)
        {
            string value = SemanticJson.GetString(source, field);
            if (string.IsNullOrWhiteSpace(value)) throw Failure(error, "insufficient", field, "expected a nonempty string");
            return value;
        }

        private static void Equal(JsonObject source, string field, string expected, SemanticErrorKind error,
            StringComparison comparison = StringComparison.Ordinal)
        {
            string actual = Text(source, field, error);
            if (!string.Equals(expected, actual, comparison))
                throw Failure(error, "mismatch", field, "expected '" + expected + "', observed '" + actual + "'",
                    expected, actual);
        }

        private static SemanticException Failure(SemanticErrorKind error, string verdict, string field, string reason,
            object expected = null, object actual = null, string comparison = "equal")
        {
            JsonObject details = new JsonObject();
            details.Add("verdict", verdict);
            details.Add("field", field);
            details.Add("reason", reason);
            if (verdict == "mismatch")
            {
                details.Add("comparison", comparison);
                details.Add("expected", JsonValue.FromObject(expected));
                details.Add("actual", JsonValue.FromObject(actual));
            }
            return new SemanticException(error, "Scenario receipt " + verdict + " at " + field + ": " + reason + ".", details);
        }
    }
}
