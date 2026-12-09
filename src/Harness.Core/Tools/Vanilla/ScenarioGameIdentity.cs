using System;
using System.Runtime.CompilerServices;
using Verse;

namespace RimWorldAutoTestHarness.Tools;

internal static partial class ScenarioIdentity
{
    private static readonly ConditionalWeakTable<Game, string> InstanceIds = new();

    internal static string GameId(Game game) => game == null ? null :
        InstanceIds.GetValue(game, static _ => Guid.NewGuid().ToString("N"));
}
