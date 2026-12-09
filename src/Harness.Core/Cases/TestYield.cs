using System;

namespace RimWorldAutoTestHarness.Cases
{
    /// <summary>由 Harness 调度的等待对象；通过用例上下文的等待方法创建。</summary>
    public abstract class TestYield
    {
        private bool begun;

        internal void Begin(int gameTick, long frameIndex, double realtimeSeconds)
        {
            if (begun)
            {
                return;
            }

            begun = true;
            BeginCore(gameTick, frameIndex, realtimeSeconds);
        }

        internal abstract bool IsComplete(int gameTick, long frameIndex, double realtimeSeconds);

        internal virtual bool IsTimedOut(double realtimeSeconds)
        {
            return false;
        }

        internal virtual string DescribeTimeout()
        {
            return "Test wait timed out.";
        }

        /// <summary>首次调度等待对象时记录游戏 tick、帧序号和单调时钟秒数。</summary>
        protected virtual void BeginCore(int gameTick, long frameIndex, double realtimeSeconds)
        {
        }
    }

    internal sealed class WaitTicksYield : TestYield
    {
        private readonly int ticks;
        private int startTick;

        public WaitTicksYield(int ticks)
        {
            if (ticks < 0)
            {
                throw new ArgumentOutOfRangeException("ticks", "WaitTicks requires a non-negative tick count.");
            }

            this.ticks = ticks;
        }

        protected override void BeginCore(int gameTick, long frameIndex, double realtimeSeconds)
        {
            startTick = gameTick;
        }

        internal override bool IsComplete(int gameTick, long frameIndex, double realtimeSeconds)
        {
            return gameTick - startTick >= ticks;
        }
    }

    internal sealed class WaitFramesYield : TestYield
    {
        private readonly long frames;
        private long startFrame;

        public WaitFramesYield(long frames)
        {
            if (frames < 0)
            {
                throw new ArgumentOutOfRangeException("frames", "WaitFrames requires a non-negative frame count.");
            }

            this.frames = frames;
        }

        protected override void BeginCore(int gameTick, long frameIndex, double realtimeSeconds)
        {
            startFrame = frameIndex;
        }

        internal override bool IsComplete(int gameTick, long frameIndex, double realtimeSeconds)
        {
            return frameIndex - startFrame >= frames;
        }
    }

    internal sealed class WaitRealtimeYield : TestYield
    {
        private readonly double seconds;
        private double startSeconds;

        public WaitRealtimeYield(double seconds)
        {
            if (seconds < 0d)
            {
                throw new ArgumentOutOfRangeException("seconds", "WaitRealtime requires a non-negative duration.");
            }

            this.seconds = seconds;
        }

        protected override void BeginCore(int gameTick, long frameIndex, double realtimeSeconds)
        {
            startSeconds = realtimeSeconds;
        }

        internal override bool IsComplete(int gameTick, long frameIndex, double realtimeSeconds)
        {
            return realtimeSeconds - startSeconds >= seconds;
        }
    }

    internal sealed class WaitUntilYield : TestYield
    {
        private readonly Func<bool> predicate;
        private readonly double timeoutSeconds;
        private readonly string description;
        private double startSeconds;

        public WaitUntilYield(Func<bool> predicate, double timeoutSeconds, string description)
        {
            if (predicate == null)
            {
                throw new ArgumentNullException("predicate");
            }

            if (timeoutSeconds <= 0d)
            {
                throw new ArgumentOutOfRangeException("timeoutSeconds", "WaitUntil requires a positive realtime timeout.");
            }

            this.predicate = predicate;
            this.timeoutSeconds = timeoutSeconds;
            this.description = string.IsNullOrWhiteSpace(description) ? "condition" : description;
        }

        protected override void BeginCore(int gameTick, long frameIndex, double realtimeSeconds)
        {
            startSeconds = realtimeSeconds;
        }

        internal override bool IsComplete(int gameTick, long frameIndex, double realtimeSeconds)
        {
            return predicate();
        }

        internal override bool IsTimedOut(double realtimeSeconds)
        {
            return realtimeSeconds - startSeconds >= timeoutSeconds;
        }

        internal override string DescribeTimeout()
        {
            return "WaitUntil timed out after " + timeoutSeconds.ToString("0.###") + " realtime second(s): " + description + ".";
        }
    }
}
