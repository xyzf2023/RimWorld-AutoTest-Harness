using System;
using Verse;

namespace RimWorldAutoTestHarness.Tools.Observation;

// 在游戏主线程开始采样；读取结束时复核，避免自定义 getter 切换实例或推进时间后仍返回混合样本。
internal readonly struct SnapshotMoment
{
    private readonly Game game;
    internal int Tick { get; }

    internal SnapshotMoment(Game game)
    {
        this.game = game;
        Tick = game?.tickManager?.TicksGame ?? throw new InvalidOperationException("An active Game clock is required.");
    }

    internal string VerifiedGameId()
    {
        if (!ReferenceEquals(Current.Game, game) || game.tickManager?.TicksGame != Tick)
            throw new InvalidOperationException("Game instance or tick changed during observation.");
        return ScenarioIdentity.GameId(game);
    }
}
