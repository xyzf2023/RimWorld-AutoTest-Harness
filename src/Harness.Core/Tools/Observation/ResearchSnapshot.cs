using System;
using System.Collections.Generic;
using System.Reflection;
using RimWorld;
using Verse;

namespace RimWorldAutoTestHarness.Tools.Observation;

internal static class ResearchSnapshot
{
    // GetProgress 及间接调用它的 IsFinished 会补写零值，观察只能读取已有字典。
    private static readonly FieldInfo ProgressField = typeof(ResearchManager).GetField("progress",
        BindingFlags.Instance | BindingFlags.NonPublic);

    [NativeTool("rimautotest/read_research", ReadOnly = true)]
    public static object ReadResearch(string projectDef, string expectedGameId = null)
    {
        object Failure(string state, string error) => new { success = false, readOnly = true, state, projectDef, error };
        try
        {
            if (string.IsNullOrWhiteSpace(projectDef) || projectDef.Length > 256 || projectDef != projectDef.Trim())
                return Failure("insufficient", "An exact ResearchProjectDef name is required.");
            var game = Current.Game;
            var manager = game?.researchManager;
            if (Current.ProgramState != ProgramState.Playing || LongEventHandler.AnyEventNowOrWaiting ||
                !PlayDataLoader.Loaded || manager == null)
                return Failure("insufficient", "A loaded Game with a research manager and runtime Def database is required.");
            var moment = new SnapshotMoment(game);
            if (expectedGameId != null && expectedGameId != moment.VerifiedGameId())
                return Failure("insufficient", "The supplied Game identity does not match the current Game.");

            var lookup = LoadedDefSnapshot.Lookup<ResearchProjectDef>(projectDef);
            if (lookup.status == "missing")
                return Failure("missingDef", "The requested ResearchProjectDef is not registered.");
            if (lookup.status != "found" || lookup.def is not ResearchProjectDef project)
                return Failure("insufficient", "ResearchProjectDef registration is ambiguous.");
            float baseCost = project.baseCost;
            if (!float.IsFinite(baseCost) || baseCost < 0 || !float.IsFinite(project.knowledgeCost) ||
                project.knowledgeCost < 0 || project.techprintCount < 0)
                return Failure("insufficient", "Research project costs are invalid.");
            if (baseCost == 0 || project.knowledgeCategory != null || project.knowledgeCost != 0 || project.techprintCount != 0)
                return Failure("unsupportedProject", "Only ordinary base-cost research projects are supported.");

            if (ProgressField?.GetValue(manager) is not Dictionary<ResearchProjectDef, float> points)
                return Failure("insufficient", "The regular research progress dictionary is unavailable.");
            bool recorded = points.TryGetValue(project, out float progress);
            if (!float.IsFinite(progress) || progress < 0 || progress > baseCost)
                return Failure("insufficient", "Recorded research points are outside the ordinary project's range.");
            // 无参数时仅取普通科研槽；换项目不会清除原项目的累计点数。
            bool isCurrent = ReferenceEquals(manager.GetProject(), project);
            if (!ReferenceEquals(game.researchManager, manager))
                return Failure("insufficient", "The research manager changed during sampling.");
            return new { success = true, readOnly = true, state = "observed", projectDef, isCurrent, recorded,
                progress, baseCost, finished = progress >= baseCost, unit = "researchPoints", source = "ResearchManager.progress",
                gameId = moment.VerifiedGameId(), gameTick = moment.Tick };
        }
        catch (Exception ex)
        {
            return Failure("insufficient", ex.GetType().Name + ": " + ex.Message);
        }
    }
}
