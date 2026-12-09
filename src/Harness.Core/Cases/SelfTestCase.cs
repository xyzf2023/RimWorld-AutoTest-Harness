using System;
using System.Collections.Generic;
using System.IO;
using Verse;

namespace RimWorldAutoTestHarness.Cases
{
    internal sealed class SelfTestCase : AutoTestCaseBase
    {
        // 用例发现通过反射调用公开的无参构造函数。
        public SelfTestCase() { }

        public override string Id
        {
            get { return "Harness.SelfTest.Basic"; }
        }

        public override string DisplayName
        {
            get { return "Harness Basic Self Test"; }
        }

        public override string Category
        {
            get { return "Harness"; }
        }

        protected override IEnumerable<TestYield> Assert(AutoTestCaseContext context)
        {
            TestAssert.Equal(
                ProgramState.Playing,
                Current.ProgramState,
                "RimWorld should be in ProgramState.Playing.");
            TestAssert.NotNull(Current.Game, "Current.Game should exist.");
            TestAssert.NotNull(Find.CurrentMap, "Find.CurrentMap should exist.");
            yield break;
        }
    }

    internal sealed class RuntimeWaitSelfTestCase : AutoTestCaseBase
    {
        // 用例发现通过反射调用公开的无参构造函数。
        public RuntimeWaitSelfTestCase() { }

        private int tickStart;
        private int tickEnd;
        private long frameStart;
        private long frameEnd;
        private double realtimeStart;
        private double realtimeEnd;
        private bool waitUntilSatisfied;

        public override string Id
        {
            get { return "Harness.SelfTest.RuntimeWaits"; }
        }

        public override string DisplayName
        {
            get { return "Harness Runtime Wait Self Test"; }
        }

        public override string Category
        {
            get { return "Harness"; }
        }

        public override int TimeoutSeconds
        {
            get { return 15; }
        }

        protected override IEnumerable<TestYield> Act(AutoTestCaseContext context)
        {
            tickStart = context.CurrentGameTick;
            yield return context.WaitTicks(2);
            tickEnd = context.CurrentGameTick;

            frameStart = context.CurrentFrame;
            yield return context.WaitFrames(2);
            frameEnd = context.CurrentFrame;

            realtimeStart = context.RealtimeSeconds;
            yield return context.WaitRealtime(0.05d);
            realtimeEnd = context.RealtimeSeconds;

            long targetFrame = context.CurrentFrame + 2;
            yield return context.WaitUntil(
                () => context.CurrentFrame >= targetFrame,
                5d,
                "Harness self-test frame predicate");
            waitUntilSatisfied = context.CurrentFrame >= targetFrame;
        }

        protected override IEnumerable<TestYield> Assert(AutoTestCaseContext context)
        {
            TestAssert.True(tickEnd - tickStart >= 2, "WaitTicks should observe at least two game ticks.");
            TestAssert.True(frameEnd - frameStart >= 2, "WaitFrames should observe at least two updates.");
            TestAssert.True(realtimeEnd - realtimeStart >= 0.04d, "WaitRealtime should use monotonic realtime.");
            TestAssert.True(waitUntilSatisfied, "WaitUntil should resume only after its predicate becomes true.");
            yield break;
        }
    }

    internal sealed class CleanupSelfTestCase : AutoTestCaseBase
    {
        // 用例发现通过反射调用公开的无参构造函数。
        public CleanupSelfTestCase() { }

        public override string Id
        {
            get { return "Harness.SelfTest.Cleanup"; }
        }

        public override string DisplayName
        {
            get { return "Harness Cleanup Self Test"; }
        }

        public override string Category
        {
            get { return "Harness"; }
        }

        protected override IEnumerable<TestYield> Cleanup(AutoTestCaseContext context)
        {
            File.WriteAllText(
                Path.Combine(context.OutputDirectory, "SelfTest-Cleanup.txt"),
                "M2 cleanup phase executed successfully.");
            yield break;
        }
    }

    internal sealed class ExpectedAssertionFailureSelfTestCase : AutoTestCaseBase, IExplicitOnlyAutoTestCase
    {
        // 用例发现通过反射调用公开的无参构造函数。
        public ExpectedAssertionFailureSelfTestCase() { }

        public override string Id { get { return "Harness.SelfTest.ExpectedAssertionFail"; } }
        public override string DisplayName { get { return "Harness Expected Assertion Failure"; } }
        public override string Category { get { return "HarnessDiagnostic"; } }

        protected override IEnumerable<TestYield> Arrange(AutoTestCaseContext context)
        {
            context.RegisterCleanup(() => File.WriteAllText(
                Path.Combine(context.OutputDirectory, "SelfTest-ExpectedAssertionFail-Cleanup.txt"),
                "Cleanup registry executed after FAIL."));
            yield break;
        }

        protected override IEnumerable<TestYield> Assert(AutoTestCaseContext context)
        {
            TestAssert.Fail("Intentional assertion failure used to verify FAIL classification.");
            yield break;
        }
    }

    internal sealed class ExpectedExceptionSelfTestCase : AutoTestCaseBase, IExplicitOnlyAutoTestCase
    {
        // 用例发现通过反射调用公开的无参构造函数。
        public ExpectedExceptionSelfTestCase() { }

        public override string Id { get { return "Harness.SelfTest.ExpectedException"; } }
        public override string DisplayName { get { return "Harness Expected Exception"; } }
        public override string Category { get { return "HarnessDiagnostic"; } }

        protected override IEnumerable<TestYield> Arrange(AutoTestCaseContext context)
        {
            context.RegisterCleanup(() => File.WriteAllText(
                Path.Combine(context.OutputDirectory, "SelfTest-ExpectedException-Cleanup.txt"),
                "Cleanup registry executed after ERROR."));
            yield break;
        }

        protected override IEnumerable<TestYield> Act(AutoTestCaseContext context)
        {
            throw new InvalidOperationException("Intentional exception used to verify ERROR classification.");
        }
    }

    internal sealed class ExpectedTimeoutSelfTestCase : AutoTestCaseBase, IExplicitOnlyAutoTestCase
    {
        // 用例发现通过反射调用公开的无参构造函数。
        public ExpectedTimeoutSelfTestCase() { }

        public override string Id { get { return "Harness.SelfTest.ExpectedTimeout"; } }
        public override string DisplayName { get { return "Harness Expected Timeout"; } }
        public override string Category { get { return "HarnessDiagnostic"; } }
        public override int TimeoutSeconds { get { return 5; } }

        protected override IEnumerable<TestYield> Arrange(AutoTestCaseContext context)
        {
            context.RegisterCleanup(() => File.WriteAllText(
                Path.Combine(context.OutputDirectory, "SelfTest-ExpectedTimeout-Cleanup.txt"),
                "Cleanup registry executed after timeout."));
            yield break;
        }

        protected override IEnumerable<TestYield> Act(AutoTestCaseContext context)
        {
            yield return context.WaitUntil(
                () => false,
                0.2d,
                "intentional never-true self-test condition");
        }
    }

    internal sealed class ExpectedSkipSelfTestCase : AutoTestCaseBase, IExplicitOnlyAutoTestCase
    {
        // 用例发现通过反射调用公开的无参构造函数。
        public ExpectedSkipSelfTestCase() { }

        public override string Id { get { return "Harness.SelfTest.ExpectedSkip"; } }
        public override string DisplayName { get { return "Harness Expected Skip"; } }
        public override string Category { get { return "HarnessDiagnostic"; } }

        protected override IEnumerable<TestYield> Arrange(AutoTestCaseContext context)
        {
            context.Skip("Intentional SKIP used to verify status classification.");
            yield break;
        }
    }

    internal sealed class ExpectedUnsupportedSelfTestCase : AutoTestCaseBase, IExplicitOnlyAutoTestCase
    {
        // 用例发现通过反射调用公开的无参构造函数。
        public ExpectedUnsupportedSelfTestCase() { }

        public override string Id { get { return "Harness.SelfTest.ExpectedUnsupported"; } }
        public override string DisplayName { get { return "Harness Expected Unsupported"; } }
        public override string Category { get { return "HarnessDiagnostic"; } }

        protected override IEnumerable<TestYield> Arrange(AutoTestCaseContext context)
        {
            context.Unsupported("Intentional UNSUPPORTED used to verify status classification.");
            yield break;
        }
    }
}
