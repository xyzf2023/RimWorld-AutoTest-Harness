using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Verse;
using RimWorldAutoTestHarness.Runtime;

namespace RimWorldAutoTestHarness.Cases
{
    /// <summary>当前用例的游戏上下文、等待调度和清理入口，由 Harness 创建并传入各阶段。</summary>
    public sealed class AutoTestCaseContext
    {
        private readonly CleanupRegistry cleanupRegistry;
        private long currentFrame;
        internal List<string> StageReceipts { get; } = new List<string>();

        internal AutoTestCaseContext(HarnessRequest request, string caseId, CleanupRegistry cleanupRegistry)
        {
            if (request == null)
            {
                throw new ArgumentNullException("request");
            }

            if (cleanupRegistry == null)
            {
                throw new ArgumentNullException("cleanupRegistry");
            }

            Request = request;
            CaseId = caseId;
            this.cleanupRegistry = cleanupRegistry;
        }

        /// <summary>本轮已验证的请求；用例应只读取，避免改变其他用例的执行配置。</summary>
        public HarnessRequest Request { get; private set; }

        /// <summary>当前测试轮次的唯一标识。</summary>
        public string RunId
        {
            get { return Request.RunId; }
        }

        /// <summary>当前用例的唯一标识。</summary>
        public string CaseId { get; private set; }

        /// <summary>本轮结果及阶段回执的输出目录。</summary>
        public string OutputDirectory
        {
            get { return Request.OutputDirectory; }
        }

        /// <summary>当前加载的游戏实例。</summary>
        public Game Game
        {
            get { return Current.Game; }
        }

        /// <summary>游戏当前选中的地图。</summary>
        public Map CurrentMap
        {
            get { return Find.CurrentMap; }
        }

        /// <summary>当前游戏 tick；计时管理器不存在时返回零。</summary>
        public int CurrentGameTick
        {
            get { return Find.TickManager == null ? 0 : Find.TickManager.TicksGame; }
        }

        /// <summary>Harness 调度器的当前帧序号。</summary>
        public long CurrentFrame
        {
            get { return currentFrame; }
        }

        /// <summary>单调时钟的秒数，用于计算持续时间，不表示日历时间。</summary>
        public double RealtimeSeconds
        {
            get { return (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency; }
        }

        /// <summary>等待指定的非负游戏 tick 数；游戏暂停时不会推进。</summary>
        public TestYield WaitTicks(int ticks)
        {
            return new WaitTicksYield(ticks);
        }

        /// <summary>等待指定的非负调度帧数。</summary>
        public TestYield WaitFrames(long frames)
        {
            return new WaitFramesYield(frames);
        }

        /// <summary>等待指定的非负真实时间，单位为秒。</summary>
        public TestYield WaitRealtime(double seconds)
        {
            return new WaitRealtimeYield(seconds);
        }

        /// <summary>等待条件满足；超时上限使用真实时间秒数，必须大于零。</summary>
        public TestYield WaitUntil(Func<bool> predicate, double timeoutSeconds, string description = null)
        {
            return new WaitUntilYield(predicate, timeoutSeconds, description);
        }

        /// <summary>登记用例结束时执行的清理操作，按登记顺序的逆序执行。</summary>
        public void RegisterCleanup(Action action)
        {
            cleanupRegistry.Register(action);
        }

        // 生产者先写本轮具名 JSON，再按实际发生顺序关联到当前用例的结果。
        /// <summary>将本轮目录内已存在的具名 JSON 回执关联到用例结果，禁止目录路径。</summary>
        public void AttachStageReceipt(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName) || Path.GetFileName(fileName) != fileName ||
                fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                !string.Equals(Path.GetExtension(fileName), ".json", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Expected a run-local JSON file name.", nameof(fileName));
            if (!File.Exists(Path.Combine(OutputDirectory, fileName)))
                throw new FileNotFoundException("Stage receipt is missing.", fileName);
            if (!StageReceipts.Contains(fileName)) StageReceipts.Add(fileName);
        }

        /// <summary>立即结束当前阶段并将用例记为跳过，随后仍执行清理。</summary>
        public void Skip(string reason)
        {
            throw new TestSkipException(string.IsNullOrWhiteSpace(reason) ? "Case skipped." : reason);
        }

        /// <summary>立即结束当前阶段并声明当前环境不支持该用例，随后仍执行清理。</summary>
        public void Unsupported(string reason)
        {
            throw new TestUnsupportedException(string.IsNullOrWhiteSpace(reason) ? "Case is unsupported in the current environment." : reason);
        }

        internal void SetCurrentFrame(long frameIndex)
        {
            currentFrame = frameIndex;
        }
    }
}
