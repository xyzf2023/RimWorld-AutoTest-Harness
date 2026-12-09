using System;
using System.Collections.Generic;
using System.Linq;
using Verse;

namespace RimWorldAutoTestHarness.Tools.Observation
{
    /// <summary>单个健康状态实例的身份、严重度和自动消失计时证据。</summary>
    /// <param name="PawnId">角色实例的稳定标识。</param>
    /// <param name="HediffId">健康状态实例的稳定标识。</param>
    /// <param name="DefName">健康状态的 Hediff Def 名称。</param>
    /// <param name="BodyPartIndex">BodyDef 中的身体部位索引；空值表示全身。</param>
    /// <param name="BodyPartDefName">身体部位的 Def 名称；全身状态时为空。</param>
    /// <param name="Severity">采样时的健康状态严重度。</param>
    /// <param name="TimerType">自动消失计时组件的完整类型名；无计时器时为空。</param>
    /// <param name="TotalTicks">自动消失计时器的初始 tick 数。</param>
    /// <param name="RemainingTicks">自动消失计时器的剩余 tick 数。</param>
    /// <param name="GameTick">采样时的游戏 tick。</param>
    public sealed record PawnHediffInstance(string PawnId, string HediffId, string DefName, int? BodyPartIndex,
        string BodyPartDefName, float Severity, string TimerType, int? TotalTicks, int? RemainingTicks, int GameTick)
    {
        /// <summary>该健康状态是否作用于全身。</summary>
        public bool WholeBody => BodyPartIndex == null;
        /// <summary>该实例是否带有自动消失计时组件。</summary>
        public bool HasDisappearTimer => TimerType != null;

        internal static PawnHediffInstance Read(Pawn pawn, string pawnId, Hediff hediff, int? partIndex, int tick)
        {
            if (hediff.pawn != pawn || hediff.loadID < 0)
                throw new InvalidOperationException("Hediff has an invalid owner or instance ID on " + pawnId + ".");

            HediffComp_Disappears timer = null;
            if (hediff is HediffWithComps withComps && withComps.comps != null)
            {
                foreach (var comp in withComps.comps)
                {
                    if (comp is not HediffComp_Disappears found) continue;
                    if (timer != null || found.parent != hediff)
                        throw new InvalidOperationException("Ambiguous or invalid disappearance timer on " + hediff.GetUniqueLoadID() + ".");
                    timer = found;
                }
            }

            float severity = hediff.Severity;
            if (!float.IsFinite(severity))
                throw new InvalidOperationException("Non-finite severity on " + hediff.GetUniqueLoadID() + ".");
            return new PawnHediffInstance(pawnId, hediff.GetUniqueLoadID(), hediff.def.defName, partIndex,
                hediff.Part?.def.defName, severity, timer?.GetType().FullName, timer?.disappearsAfterTicks,
                timer?.ticksToDisappear, tick);
        }
    }

    /// <summary>健康状态实例筛选结果，区分缺失、唯一和多个匹配。</summary>
    /// <param name="PawnId">角色实例的稳定标识。</param>
    /// <param name="GameTick">采样时的游戏 tick。</param>
    /// <param name="Matches">满足筛选条件的健康状态实例。</param>
    public sealed record PawnHediffSelection(string PawnId, int GameTick, IReadOnlyList<PawnHediffInstance> Matches)
    {
        /// <summary>表示筛选已成功完成。</summary>
        public bool Success => true;
        /// <summary>该筛选只读取已记录证据，不修改游戏状态。</summary>
        public bool ReadOnly => true;
        /// <summary>匹配的健康状态实例数。</summary>
        public int Count => Matches.Count;
        /// <summary>匹配状态：missing、unique 或 multiple。</summary>
        public string State => Count switch { 0 => "missing", 1 => "unique", _ => "multiple" };
        /// <summary>唯一匹配的实例；没有匹配或存在多个匹配时为空。</summary>
        public PawnHediffInstance Single => Count == 1 ? Matches[0] : null;
    }

    internal sealed record PawnHediffChange(PawnHediffInstance Before, PawnHediffInstance After)
    {
        public double SeverityDelta => (double)After.Severity - Before.Severity;
        public long? RemainingTicksDelta => (long?)After.RemainingTicks - Before.RemainingTicks;
    }

    internal sealed record PawnHediffChanges(IReadOnlyList<PawnHediffInstance> Added,
        IReadOnlyList<PawnHediffInstance> Removed, IReadOnlyList<PawnHediffChange> Retained)
    {
        internal static PawnHediffChanges Compare(PawnHealthSnapshot before, PawnHealthSnapshot after)
        {
            var earlier = before.RequireInstances().ToDictionary(row => row.HediffId);
            var later = after.RequireInstances().ToDictionary(row => row.HediffId);
            return new PawnHediffChanges(later.Values.Where(row => !earlier.ContainsKey(row.HediffId)).ToArray(),
                earlier.Values.Where(row => !later.ContainsKey(row.HediffId)).ToArray(),
                later.Values.Where(row => earlier.ContainsKey(row.HediffId))
                    .Select(row => new PawnHediffChange(earlier[row.HediffId], row)).ToArray());
        }
    }
}
