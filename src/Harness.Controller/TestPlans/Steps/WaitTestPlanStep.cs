using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps
{
    internal static class WaitTestPlanStep
    {
        private static readonly TimeSpan ObservationResponseTimeout = TimeSpan.FromSeconds(5);

        internal static void Register(TestPlanStepRegistry registry)
        {
            registry.RegisterExecutable(
                new PlanStepSpec("WaitUntil", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
                    .Optional("timeoutSeconds", PlanAttrType.Int)
                    .Optional("pollMilliseconds", PlanAttrType.Int)
                    .Optional("tickWatchdogSeconds", PlanAttrType.Int)
                    .WithChildren(TestPlanStepKind.Predicate, 1, 1)
                    .WithValidation(TestPlanStepValidation.ValidateWaitSettings)
                    .WithMutation(StepMutationMetadata.PureRead),
                Execute);

            registry.RegisterPredicate(
                new PlanStepSpec("PawnAt", TestPlanStepKind.Predicate, TestPlanResultPolicy.Forbidden)
                    .Required("pawn", PlanAttrType.PawnOrRef)
                    .Required("x", PlanAttrType.IntOrRef)
                    .Required("z", PlanAttrType.IntOrRef)
                    .WithMutation(StepMutationMetadata.PureRead),
                WaitPredicateEvaluators.PawnAt);

            registry.RegisterPredicate(
                new PlanStepSpec("PawnDrafted", TestPlanStepKind.Predicate, TestPlanResultPolicy.Forbidden)
                    .Required("pawn", PlanAttrType.PawnOrRef)
                    .Required("value", PlanAttrType.Bool)
                    .WithMutation(StepMutationMetadata.PureRead),
                WaitPredicateEvaluators.PawnDrafted);

            registry.RegisterPredicate(
                new PlanStepSpec("PawnKindExists", TestPlanStepKind.Predicate, TestPlanResultPolicy.Forbidden)
                    .Required("pawnKindDefName", PlanAttrType.String)
                    .Required("exists", PlanAttrType.BoolOrRef)
                    .WithMutation(StepMutationMetadata.PureRead),
                WaitPredicateEvaluators.PawnKindExists);

            registry.RegisterPredicate(
                new PlanStepSpec("ProbeEquals", TestPlanStepKind.Predicate, TestPlanResultPolicy.Forbidden)
                    .Required("root", PlanAttrType.ProbeRoot)
                    .Optional("pawn", PlanAttrType.LiteralOrRef)
                    .Optional("thing", PlanAttrType.LiteralOrRef)
                    .Optional("type", PlanAttrType.TypeLiteral)
                    .Required("path", PlanAttrType.PathLiteral)
                    .Required("policy", PlanAttrType.PolicyLiteral)
                    .Required("expected", PlanAttrType.ValueOrRef)
                    .WithValidation(TestPlanStepValidation.ValidateProbeShape)
                    .WithMutation(StepMutationMetadata.PureRead),
                WaitPredicateEvaluators.ProbeEquals);

            registry.RegisterPredicate(
                new PlanStepSpec("GizmoState", TestPlanStepKind.Predicate, TestPlanResultPolicy.Forbidden)
                    .Optional("pawn", PlanAttrType.PawnOrRef)
                    .Required("label", PlanAttrType.String)
                    .Optional("exists", PlanAttrType.BoolOrRef)
                    .Optional("enabled", PlanAttrType.BoolOrRef)
                    .WithValidation(ValidateStatePredicate)
                    .WithMutation(new StepMutationMetadata(
                        MutationDomain.Ui,
                        ResidueRisk.Low,
                        RecoveryCapability.NormalizeUi,
                        ResourceEffect.None)),
                WaitPredicateEvaluators.GizmoState);

            registry.RegisterPredicate(
                new PlanStepSpec("FloatMenuOptionState", TestPlanStepKind.Predicate, TestPlanResultPolicy.Forbidden)
                    .Required("label", PlanAttrType.String)
                    .Optional("exists", PlanAttrType.BoolOrRef)
                    .Optional("enabled", PlanAttrType.BoolOrRef)
                    .WithValidation(ValidateStatePredicate)
                    .WithMutation(StepMutationMetadata.PureRead),
                WaitPredicateEvaluators.FloatMenuOptionState);

            registry.RegisterPredicate(
                new PlanStepSpec("GameTicksAtLeast", TestPlanStepKind.Predicate, TestPlanResultPolicy.Forbidden)
                    .Required("ticks", PlanAttrType.IntOrRef)
                    .WithMutation(StepMutationMetadata.PureRead),
                WaitPredicateEvaluators.GameTicksAtLeast);
        }

        private static void ValidateStatePredicate(
            TestPlanStepValidationContext context,
            TestStepModel step)
        {
            TestPlanStepValidation.RequireAtLeastOne(context, step, "exists", "enabled");
            TestPlanStepValidation.RequireNonBlankLabel(context, step);
        }

        internal static async Task<object> Execute(
            IGameRuntime runtime,
            TestPlanContext context,
            TestStepModel step,
            CancellationToken cancellationToken)
        {
            int timeoutSeconds = ResolveSetting(context, step, "timeoutSeconds", 30, 1, 3600);
            int pollMilliseconds = ResolveSetting(context, step, "pollMilliseconds", 250, 50, 5000);
            int watchdogSeconds = step.Attributes.ContainsKey("tickWatchdogSeconds")
                ? ResolveSetting(context, step, "tickWatchdogSeconds", 1, 1, 3600)
                : 0;
            if (watchdogSeconds > timeoutSeconds)
                throw new TestPlanException(
                    TestPlanErrorKind.StepError,
                    "tickWatchdogSeconds must not exceed timeoutSeconds.");

            TestStepModel predicate = step.Children[0];
            Stopwatch elapsed = Stopwatch.StartNew();
            Stopwatch stall = Stopwatch.StartNew();
            int polls = 0;
            long? lastTicks = null;
            bool tickProgressObserved = false;
            string lastObservation = null;

            using (CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                deadline.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
                CancellationToken waitToken = deadline.Token;
                try
                {
                    if (watchdogSeconds > 0)
                    {
                        bool paused = await WithResponseDeadlineAsync(
                            token => GameSemanticService.ReadPausedAsync(runtime, token),
                            waitToken,
                            "reading pause state");
                        if (paused)
                            throw new TestPlanException(
                                TestPlanErrorKind.WatchdogInvalidState,
                                "tickWatchdogSeconds requires the game to be unpaused; WaitUntil never changes pause state implicitly.");
                        lastTicks = await ReadTicksResponsiveAsync(runtime, waitToken);
                        // 初始基线读取完成后再重置卡死计时器，避免高延迟下首次检查即误报 GameTickStalled。
                        stall.Restart();
                    }

                    while (true)
                    {
                        TestPlanPredicateObservation observation = await WithResponseDeadlineAsync(
                            token => TestPlanStepRegistry.Default.EvaluatePredicateAsync(
                                runtime, context, predicate, token),
                            waitToken,
                            "evaluating <" + predicate.ElementName + ">");
                        polls++;
                        lastObservation = observation.Summary;
                        if (observation.Satisfied)
                        {
                            JsonObject output = new JsonObject();
                            output.Add("ok", true);
                            output.Add("satisfied", true);
                            output.Add("predicate", predicate.ElementName);
                            output.Add("pollCount", polls);
                            output.Add("elapsedMs", elapsed.ElapsedMilliseconds);
                            output.Add("lastObservation", lastObservation);
                            if (lastTicks.HasValue) output.Add("lastTicksGame", lastTicks.Value);
                            output.Add("tickProgressObserved", tickProgressObserved);
                            return output;
                        }

                        if (watchdogSeconds > 0)
                        {
                            long ticks = observation.ObservedTicksGame ?? await ReadTicksResponsiveAsync(runtime, waitToken);
                            if (!lastTicks.HasValue || ticks > lastTicks.Value)
                            {
                                tickProgressObserved = true;
                                lastTicks = ticks;
                                stall.Restart();
                            }
                            else if (stall.Elapsed >= TimeSpan.FromSeconds(watchdogSeconds))
                            {
                                throw new TestPlanException(
                                    TestPlanErrorKind.GameTickStalled,
                                    "WaitUntil condition was not satisfied and ticksGame did not advance for " +
                                    watchdogSeconds + "s. Last observation: " +
                                    (lastObservation ?? "(none)"));
                            }
                        }

                        await Task.Delay(pollMilliseconds, waitToken);
                    }
                }
                catch (BridgeRequestTimeoutException ex)
                {
                    throw new TestPlanException(
                        TestPlanErrorKind.GameUnresponsive,
                        "Agent request timed out while WaitUntil was polling: " + ex.Message);
                }
                catch (OperationCanceledException)
                {
                    if (cancellationToken.IsCancellationRequested) throw;
                    throw new TestPlanException(
                        TestPlanErrorKind.WaitTimeout,
                        "<WaitUntil> timed out after " + timeoutSeconds +
                        "s. Last observation: " + (lastObservation ?? "(none)"));
                }
            }
        }

        private static Task<long> ReadTicksResponsiveAsync(
            IGameRuntime runtime,
            CancellationToken parentToken)
        {
            return WithResponseDeadlineAsync(
                token => GameSemanticService.ReadTicksAsync(runtime, token),
                parentToken,
                "reading ticksGame");
        }

        private static async Task<T> WithResponseDeadlineAsync<T>(
            Func<CancellationToken, Task<T>> action,
            CancellationToken parentToken,
            string operation)
        {
            using (CancellationTokenSource response = CancellationTokenSource.CreateLinkedTokenSource(parentToken))
            {
                response.CancelAfter(ObservationResponseTimeout);
                try
                {
                    return await action(response.Token);
                }
                catch (OperationCanceledException)
                {
                    if (parentToken.IsCancellationRequested) throw;
                    throw new TestPlanException(
                        TestPlanErrorKind.GameUnresponsive,
                        "RimWorld/Agent did not respond within " +
                        (int)ObservationResponseTimeout.TotalSeconds +
                        "s while " + operation + ".");
                }
            }
        }

        private static int ResolveSetting(
            TestPlanContext context,
            TestStepModel step,
            string name,
            int defaultValue,
            int min,
            int max)
        {
            if (!step.Attributes.ContainsKey(name)) return defaultValue;
            int value = context.ResolveInt(step.Attributes[name], "<WaitUntil " + name + ">");
            if (value < min || value > max)
                throw new TestPlanException(
                    TestPlanErrorKind.StepError,
                    "<WaitUntil " + name + "> must be between " + min + " and " + max + ".");
            return value;
        }
    }
}
