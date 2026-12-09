using System;
using System.Collections.Generic;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;
using static RimWorldAutoTestHarness.Controller.Semantics.SemanticJson;
using Rect = (int X, int Z, int Width, int Height);

namespace RimWorldAutoTestHarness.Controller.TestPlans;

internal static class CorpseEvidence
{
    private const int MaxEntries = 4096;

    internal static Rect? ReadRect(JsonObject sample)
    {
        if (sample.TryGet("rect", out var raw))
        {
            if (raw.IsNull) return null;
            if (raw is JsonObject item && item.FirstDuplicateName() == null && GetInt(item, "x") is int x &&
                GetInt(item, "z") is int z && GetInt(item, "width") is int width && GetInt(item, "height") is int height &&
                ValidRect((x, z, width, height))) return (x, z, width, height);
        }
        throw InvalidReceipt(sample, "回执缺少有效的范围。");
    }

    internal static bool ValidRect(Rect rect) => rect.X >= 0 && rect.Z >= 0 && rect.Width > 0 && rect.Height > 0 &&
        (long)rect.X + rect.Width <= int.MaxValue && (long)rect.Z + rect.Height <= int.MaxValue;

    internal static Dictionary<string, JsonObject> ReadRows(JsonObject sample, Rect? rect)
    {
        if (sample.FirstDuplicateName() != null || GetBool(sample, "success") != true || GetBool(sample, "readOnly") != true ||
            !Guid.TryParseExact(GetString(sample, "gameId"), "N", out Guid game) || game == Guid.Empty ||
            !(GetInt(sample, "gameTick") >= 0) || GetBool(sample, "complete") != true || GetBool(sample, "truncated") != false ||
            !sample.TryGet("entries", out var raw) || raw is not JsonArray entries || entries.Count > MaxEntries ||
            GetInt(sample, "totalCount") != entries.Count)
            throw InvalidReceipt(sample, "回执缺少成功、只读且完整的尸体采样。");

        var corpses = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        var pawns = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < entries.Count; ++i)
        {
            var row = entries[i] as JsonObject;
            string corpse = GetString(row, "corpseId");
            string pawn = GetString(row, "innerPawnId");
            if (row == null || row.FirstDuplicateName() != null || !ExactText(corpse) || !ExactText(pawn) || corpse == pawn ||
                !ExactText(GetString(row, "kind")) || !GetBool(row, "dead").HasValue || !GetBool(row, "forbiddenToPlayer").HasValue ||
                GetInt(row, "x") is not int x || x < 0 || GetInt(row, "z") is not int z || z < 0 ||
                (rect.HasValue && !Contains(rect.Value, x, z)) || corpses.ContainsKey(corpse) || !pawns.Add(pawn))
                throw InvalidReceipt(sample, "尸体行中有缺失或重复的身份、无效属性或越界格位，索引 " + i + "。");
            corpses.Add(corpse, row);
        }
        return corpses;
    }

    private static bool Contains(Rect rect, int x, int z) => x >= rect.X && x < (long)rect.X + rect.Width &&
        z >= rect.Z && z < (long)rect.Z + rect.Height;

    internal static bool ExactText(string text) => !string.IsNullOrWhiteSpace(text) && text == text.Trim();

    internal static SemanticException InvalidReceipt(JsonObject sample, string detail) =>
        new(SemanticErrorKind.SemanticVerificationFailed, "ReadCorpses: " + detail, sample);
}
