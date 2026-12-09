using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Semantics;
using RimWorldAutoTestHarness.Controller.TestPlans.Steps;

namespace RimWorldAutoTestHarness.Controller.TestPlans
{
    internal enum TestPlanStepKind
    {
        Executable,
        Predicate
    }

    internal enum TestPlanResultPolicy
    {
        Forbidden,
        Optional,
        Required
    }

    internal sealed class TestPlanPredicateObservation
    {
        public bool Satisfied;
        public string Summary;
        public long? ObservedTicksGame;
    }

    internal sealed class TestPlanStepValidationContext
    {
        public string CaseId { get; }
        public TestPlanStepRegistry Registry { get; }
        public List<string> Errors { get; }

        public TestPlanStepValidationContext(
            string caseId,
            TestPlanStepRegistry registry,
            List<string> errors)
        {
            CaseId = caseId;
            Registry = registry;
            Errors = errors;
        }

        public void Error(string message)
        {
            Errors.Add(message);
        }
    }

    internal interface ITestPlanStepSpec
    {
        string ElementName { get; }
        TestPlanStepKind Kind { get; }
        TestPlanResultPolicy ResultPolicy { get; }
        string Summary { get; }
        bool HeadlessCompatible { get; }
        StepMutationMetadata Mutation { get; }
        IReadOnlyDictionary<string, PlanAttrSpec> Attributes { get; }
        TestPlanStepKind? AllowedChildKind { get; }
        int MinimumChildren { get; }
        int MaximumChildren { get; }

        void Validate(TestPlanStepValidationContext context, TestStepModel step);
    }

    internal interface ITestPlanStepExecutor
    {
        Task<object> ExecuteAsync(
            IGameRuntime runtime,
            TestPlanContext context,
            TestStepModel step,
            CancellationToken cancellationToken);
    }

    internal interface ITestPlanPredicateEvaluator
    {
        Task<TestPlanPredicateObservation> EvaluateAsync(
            IGameRuntime runtime,
            TestPlanContext context,
            TestStepModel predicate,
            CancellationToken cancellationToken);
    }

    /// <summary>
    /// Optional exact-recovery seam for top-level executable TestPlan steps.
    /// B3.2 uses it only for Draft and Pause. Predicate recovery remains unsupported
    /// because the runtime ledger currently declares ExecutableStepsOnly coverage.
    /// </summary>
    internal interface ITestPlanRecoveryAdapter
    {
        Task<CapturedPreState> CaptureAsync(
            IGameRuntime runtime,
            TestPlanContext context,
            TestStepModel step,
            CancellationToken cancellationToken);

        void ObserveSuccess(
            MutationLedger ledger,
            MutationRecord record,
            object result);

        void ObserveFailure(
            MutationLedger ledger,
            MutationRecord record,
            Exception exception);

        Task<RecoveryProof> RecoverAndVerifyAsync(
            IGameRuntime runtime,
            TestPlanContext context,
            MutationRecord record,
            CancellationToken cancellationToken);
    }

    /// <summary>
    /// Optional bookkeeping seam for executable steps that create resources owned
    /// by the Harness. It observes only a successful semantic result and records a
    /// stable resource identity in MutationLedger. It performs no cleanup or recovery.
    /// </summary>
    internal interface ITestPlanOwnedResourceObserver
    {
        void ObserveSuccess(
            MutationLedger ledger,
            MutationRecord record,
            object result);
    }

    internal delegate Task<object> TestPlanStepExecuteDelegate(
        IGameRuntime runtime,
        TestPlanContext context,
        TestStepModel step,
        CancellationToken cancellationToken);

    internal delegate Task<TestPlanPredicateObservation> TestPlanPredicateEvaluateDelegate(
        IGameRuntime runtime,
        TestPlanContext context,
        TestStepModel predicate,
        CancellationToken cancellationToken);

    internal sealed class PlanStepSpec : ITestPlanStepSpec
    {
        private readonly Dictionary<string, PlanAttrSpec> attributes =
            new Dictionary<string, PlanAttrSpec>(StringComparer.Ordinal);
        private Action<TestPlanStepValidationContext, TestStepModel> customValidation;

        public string ElementName { get; }
        public TestPlanStepKind Kind { get; }
        public TestPlanResultPolicy ResultPolicy { get; }
        public string Summary { get; private set; }
        public bool HeadlessCompatible { get; private set; }
        public StepMutationMetadata Mutation { get; private set; }
        public IReadOnlyDictionary<string, PlanAttrSpec> Attributes => attributes;
        public TestPlanStepKind? AllowedChildKind { get; private set; }
        public int MinimumChildren { get; private set; }
        public int MaximumChildren { get; private set; }
        public bool SingleGameRequest { get; private set; }

        public PlanStepSpec(
            string elementName,
            TestPlanStepKind kind,
            TestPlanResultPolicy resultPolicy)
        {
            if (string.IsNullOrWhiteSpace(elementName))
                throw new ArgumentException("A non-empty TestPlan element name is required.", "elementName");

            ElementName = elementName;
            Kind = kind;
            ResultPolicy = resultPolicy;
        }

        public PlanStepSpec Required(string name, PlanAttrType type)
        {
            attributes.Add(name, new PlanAttrSpec(type, true));
            return this;
        }

        public PlanStepSpec Optional(string name, PlanAttrType type)
        {
            attributes.Add(name, new PlanAttrSpec(type, false));
            return this;
        }

        public PlanStepSpec WithChildren(TestPlanStepKind childKind, int minimum, int maximum)
        {
            if (minimum < 0 || maximum < minimum)
                throw new ArgumentOutOfRangeException("minimum", "Invalid TestPlan child-count range.");
            AllowedChildKind = childKind;
            MinimumChildren = minimum;
            MaximumChildren = maximum;
            return this;
        }

        public PlanStepSpec WithValidation(
            Action<TestPlanStepValidationContext, TestStepModel> validation)
        {
            customValidation = validation;
            return this;
        }

        public PlanStepSpec WithMutation(StepMutationMetadata mutation)
        {
            if (mutation == null) throw new ArgumentNullException("mutation");
            if (Mutation != null)
                throw new InvalidOperationException(
                    "Mutation metadata is already assigned for TestPlan step '" + ElementName + "'.");
            Mutation = mutation;
            return this;
        }

        public PlanStepSpec WithSingleGameRequest()
        {
            SingleGameRequest = true;
            return this;
        }

        internal void SetDiscoveryMetadata(string summary, bool headlessCompatible)
        {
            Summary = summary;
            HeadlessCompatible = headlessCompatible;
        }

        public void Validate(TestPlanStepValidationContext context, TestStepModel step)
        {
            customValidation?.Invoke(context, step);
        }
    }

    internal sealed class TestPlanStepRegistration
    {
        public ITestPlanStepSpec Spec { get; }
        public ITestPlanStepExecutor Executor { get; }
        public ITestPlanPredicateEvaluator PredicateEvaluator { get; }
        public ITestPlanRecoveryAdapter RecoveryAdapter { get; private set; }
        public ITestPlanOwnedResourceObserver OwnedResourceObserver { get; private set; }

        // Keep the existing three-argument constructor stable for local reflection
        // regression scripts and external harness diagnostics.
        public TestPlanStepRegistration(
            ITestPlanStepSpec spec,
            ITestPlanStepExecutor executor,
            ITestPlanPredicateEvaluator predicateEvaluator)
        {
            Spec = spec ?? throw new ArgumentNullException("spec");
            Executor = executor;
            PredicateEvaluator = predicateEvaluator;

            if (spec.Mutation == null)
                throw new InvalidOperationException(
                    "TestPlan step '" + spec.ElementName + "' must declare mutation metadata.");

            if (spec.Kind == TestPlanStepKind.Executable)
            {
                if (executor == null || predicateEvaluator != null)
                    throw new InvalidOperationException(
                        "Executable TestPlan step '" + spec.ElementName +
                        "' must have exactly one executor and no predicate evaluator.");
            }
            else
            {
                if (executor != null || predicateEvaluator == null)
                    throw new InvalidOperationException(
                        "Predicate TestPlan step '" + spec.ElementName +
                        "' must have exactly one predicate evaluator and no executor.");
            }
        }

        internal void AttachRecoveryAdapter(ITestPlanRecoveryAdapter recoveryAdapter)
        {
            if (recoveryAdapter == null) return;
            if (RecoveryAdapter != null)
                throw new InvalidOperationException(
                    "Recovery adapter is already assigned for TestPlan step '" + Spec.ElementName + "'.");
            if (Spec.Kind != TestPlanStepKind.Executable)
                throw new InvalidOperationException(
                    "Recovery adapters are currently supported only for executable TestPlan steps ('" +
                    Spec.ElementName + "').");
            if (Spec.Mutation.Recovery == RecoveryCapability.None)
                throw new InvalidOperationException(
                    "TestPlan step '" + Spec.ElementName +
                    "' cannot attach a recovery adapter without a declared recovery capability.");
            RecoveryAdapter = recoveryAdapter;
        }

        internal void AttachOwnedResourceObserver(
            ITestPlanOwnedResourceObserver ownedResourceObserver)
        {
            if (ownedResourceObserver == null) return;
            if (OwnedResourceObserver != null)
                throw new InvalidOperationException(
                    "Owned-resource observer is already assigned for TestPlan step '" +
                    Spec.ElementName + "'.");
            if (Spec.Kind != TestPlanStepKind.Executable)
                throw new InvalidOperationException(
                    "Owned-resource observers are supported only for executable TestPlan steps ('" +
                    Spec.ElementName + "').");
            if ((Spec.Mutation.ResourceEffect & ResourceEffect.CreatesHarnessOwned) == 0)
                throw new InvalidOperationException(
                    "TestPlan step '" + Spec.ElementName +
                    "' cannot attach an owned-resource observer without CreatesHarnessOwned metadata.");
            OwnedResourceObserver = ownedResourceObserver;
        }
    }

    internal sealed class DelegateTestPlanStepExecutor : ITestPlanStepExecutor
    {
        private readonly TestPlanStepExecuteDelegate execute;

        public DelegateTestPlanStepExecutor(TestPlanStepExecuteDelegate execute)
        {
            this.execute = execute ?? throw new ArgumentNullException("execute");
        }

        public Task<object> ExecuteAsync(
            IGameRuntime runtime,
            TestPlanContext context,
            TestStepModel step,
            CancellationToken cancellationToken)
        {
            return execute(runtime, context, step, cancellationToken);
        }
    }

    internal sealed class DelegateTestPlanPredicateEvaluator : ITestPlanPredicateEvaluator
    {
        private readonly TestPlanPredicateEvaluateDelegate evaluate;

        public DelegateTestPlanPredicateEvaluator(TestPlanPredicateEvaluateDelegate evaluate)
        {
            this.evaluate = evaluate ?? throw new ArgumentNullException("evaluate");
        }

        public Task<TestPlanPredicateObservation> EvaluateAsync(
            IGameRuntime runtime,
            TestPlanContext context,
            TestStepModel predicate,
            CancellationToken cancellationToken)
        {
            return evaluate(runtime, context, predicate, cancellationToken);
        }
    }

    internal sealed class TestPlanStepRegistry
    {
        private readonly Dictionary<string, TestPlanStepRegistration> registrations =
            new Dictionary<string, TestPlanStepRegistration>(StringComparer.Ordinal);

        public static TestPlanStepRegistry Default => defaultRegistry;

        internal ICollection<TestPlanStepRegistration> Registrations => registrations.Values;

        public void RegisterExecutable(
            PlanStepSpec spec,
            TestPlanStepExecuteDelegate executor,
            ITestPlanRecoveryAdapter recoveryAdapter = null)
        {
            if (spec == null) throw new ArgumentNullException("spec");
            if (spec.Kind != TestPlanStepKind.Executable)
                throw new InvalidOperationException(
                    "Cannot register predicate spec '" + spec.ElementName + "' as executable.");

            TestPlanStepRegistration registration = new TestPlanStepRegistration(
                spec,
                new DelegateTestPlanStepExecutor(executor),
                null);
            registration.AttachRecoveryAdapter(recoveryAdapter);
            Register(registration);
        }

        public void RegisterExecutableWithOwnedResourceObserver(
            PlanStepSpec spec,
            TestPlanStepExecuteDelegate executor,
            ITestPlanOwnedResourceObserver ownedResourceObserver,
            ITestPlanRecoveryAdapter recoveryAdapter = null)
        {
            if (spec == null) throw new ArgumentNullException("spec");
            if (spec.Kind != TestPlanStepKind.Executable)
                throw new InvalidOperationException(
                    "Cannot register predicate spec '" + spec.ElementName + "' as executable.");

            TestPlanStepRegistration registration = new TestPlanStepRegistration(
                spec,
                new DelegateTestPlanStepExecutor(executor),
                null);
            registration.AttachOwnedResourceObserver(ownedResourceObserver);
            registration.AttachRecoveryAdapter(recoveryAdapter);
            Register(registration);
        }

        public void RegisterPredicate(
            PlanStepSpec spec,
            TestPlanPredicateEvaluateDelegate evaluator)
        {
            if (spec == null) throw new ArgumentNullException("spec");
            if (spec.Kind != TestPlanStepKind.Predicate)
                throw new InvalidOperationException(
                    "Cannot register executable spec '" + spec.ElementName + "' as predicate.");

            Register(new TestPlanStepRegistration(
                spec,
                null,
                new DelegateTestPlanPredicateEvaluator(evaluator)));
        }

        internal void Register(TestPlanStepRegistration registration)
        {
            if (registration == null) throw new ArgumentNullException("registration");
            string name = registration.Spec.ElementName;
            if (registrations.ContainsKey(name))
                throw new InvalidOperationException(
                    "Duplicate TestPlan step registration '" + name + "'.");
            registrations.Add(name, registration);
        }

        public bool TryGet(string elementName, out TestPlanStepRegistration registration)
        {
            return registrations.TryGetValue(elementName, out registration);
        }

        public TestPlanStepRegistration Get(string elementName)
        {
            TestPlanStepRegistration registration;
            if (!TryGet(elementName, out registration))
                throw new TestPlanException(
                    TestPlanErrorKind.StepError,
                    "Unknown TestPlan step element <" + elementName + ">.");
            return registration;
        }

        public Task<object> ExecuteAsync(
            IGameRuntime runtime,
            TestPlanContext context,
            TestStepModel step,
            CancellationToken cancellationToken)
        {
            TestPlanStepRegistration registration = Get(step.ElementName);
            if (registration.Spec.Kind != TestPlanStepKind.Executable || registration.Executor == null)
                throw new TestPlanException(
                    TestPlanErrorKind.StepError,
                    "Element <" + step.ElementName + "> is not an executable TestPlan step.");
            return registration.Executor.ExecuteAsync(runtime, context, step, cancellationToken);
        }

        public Task<TestPlanPredicateObservation> EvaluatePredicateAsync(
            IGameRuntime runtime,
            TestPlanContext context,
            TestStepModel predicate,
            CancellationToken cancellationToken)
        {
            TestPlanStepRegistration registration = Get(predicate.ElementName);
            if (registration.Spec.Kind != TestPlanStepKind.Predicate || registration.PredicateEvaluator == null)
                throw new TestPlanException(
                    TestPlanErrorKind.StepError,
                    "Element <" + predicate.ElementName + "> is not a TestPlan predicate.");
            return registration.PredicateEvaluator.EvaluateAsync(
                runtime, context, predicate, cancellationToken);
        }

        private static TestPlanStepRegistry BuildDefault()
        {
            TestPlanStepRegistry registry = new TestPlanStepRegistry();
            BuiltInTestPlanSteps.RegisterAll(registry);
            registry.ApplyDiscoveryMetadata();
            registry.ValidateParity();
            return registry;
        }

        // 步骤本身的分类不替代探针策略、子谓词和帧性能等计划级检查。
        private static readonly (string Name, string Summary, bool Headless)[] DiscoveryMetadata =
        {
            ("ActivateMainButton", "通过界面激活指定的游戏主按钮", false),
            ("ArrangePlayerWealth", "布置用于财富验证的测试夹具", true),
            ("AssertCorpseDelta", "断言两次尸体快照之间的变化", true),
            ("AssertDesignationDelta", "断言两次标记快照之间的变化", true),
            ("AssertDesignations", "断言场景标记符合指定条件", true),
            ("AssertDirectPawnRelations", "断言角色之间的直接社会关系", true),
            ("AssertEquals", "断言两个解析后的值彼此相等", true),
            ("AssertFalse", "断言指定表达式的结果为假", true),
            ("AssertGameCondition", "断言游戏条件符合指定状态", true),
            ("AssertHediffRemainingTicks", "断言健康状态剩余时长符合条件", true),
            ("AssertHeldThings", "断言持有物快照符合指定条件", true),
            ("AssertHeldThingTransfer", "断言物体持有关系发生指定转移", true),
            ("AssertNoErrorLog", "断言指定范围没有错误日志", true),
            ("AssertNumberInRange", "断言数值处于指定的闭区间", true),
            ("AssertPawnHealth", "断言角色健康快照符合指定条件", true),
            ("AssertPawnJobEvent", "断言角色作业观察区间包含目标事件", true),
            ("AssertPawnPosition", "断言指定角色位于预期地图坐标", true),
            ("AssertPowerNetworkRelation", "断言电力网络中的指定连接关系", true),
            ("AssertQuestDelta", "断言两次任务快照之间的变化", true),
            ("AssertQuests", "断言任务快照符合指定条件", true),
            ("AssertQueuedIncidentOutcome", "断言排队事件产生指定执行结果", true),
            ("AssertQueuedIncidents", "断言排队事件快照符合指定条件", true),
            ("AssertQueuedIncidentsEqual", "断言两次排队事件快照一致", true),
            ("AssertReservation", "断言预订记录符合指定条件", true),
            ("AssertSnapshotDomain", "断言快照来自同一游戏与地图范围", true),
            ("AssertTargetDamage", "断言目标伤害观察区间中的事件", true),
            ("AssertThingAbsent", "断言指定场景物体当前不存在", true),
            ("AssertTrue", "断言指定表达式的结果为真", true),
            ("BeginLordMembership", "开始观察群组成员的变化事件", true),
            ("BeginPawnJobs", "开始观察指定角色的作业事件", true),
            ("BeginQuestSignals", "开始观察任务信号与关联信息", true),
            ("BeginTargetDamage", "开始观察指定目标的伤害事件", true),
            ("CancelCurrentTargeter", "通过输入取消当前活动的目标器", false),
            ("CaptureLetterCursor", "记录当前来信序列作为观察起点", true),
            ("CaptureLogCursor", "记录当前日志序列作为观察起点", true),
            ("CaptureRelevantLogs", "收集指定范围内的相关日志证据", true),
            ("CaptureUiEvidence", "截取指定界面目标的图像证据", false),
            ("CaptureUiLayout", "采集当前窗口和界面控件布局", false),
            ("ChooseFloatMenuOption", "选择当前浮动菜单中的指定选项", false),
            ("ChooseLoadedWorldMap", "通过目标器选择已加载的世界地图", false),
            ("ClearText", "清空指定界面输入控件中的文本", false),
            ("ClickMapTargetCell", "通过目标器点击指定地图单元格", false),
            ("ClickUiControl", "点击匹配条件的界面控件", false),
            ("ClickWorldTarget", "通过目标器点击指定世界目标", false),
            ("CloseFloatMenu", "关闭当前打开的浮动菜单", false),
            ("CloseWindow", "关闭匹配条件的游戏窗口", false),
            ("CountLordHealth", "统计群组成员的指定健康状态", true),
            ("DiffPawnHealth", "比较两次角色健康快照的差异", true),
            ("DiffScene", "比较两次场景实体快照的差异", true),
            ("DiffStateSurface", "比较两次状态面快照的字段差异", true),
            ("DiscoverStateSurface", "发现目标可观察的状态面及字段", true),
            ("Draft", "设置指定角色的征召状态", true),
            ("EndLordMembership", "结束并读取群组成员观察区间", true),
            ("EndPawnJobs", "结束并读取角色作业观察区间", true),
            ("EndQuestSignals", "结束并读取任务信号观察区间", true),
            ("EndTargetDamage", "结束并读取目标伤害观察区间", true),
            ("EnsureDebugState", "设置并核验指定调试运行状态", false),
            ("EnsureGameReady", "等待游戏达到可执行计划的状态", true),
            ("FindDeveloperAction", "查找策略允许的指定开发者动作", false),
            ("FindFloatMenuOption", "查找当前浮动菜单的指定选项", false),
            ("FindGizmo", "查找指定目标上匹配的指令按钮", false),
            ("FindPawn", "按指定条件查找地图上的角色", true),
            ("FindUiControl", "查找匹配条件的界面控件", false),
            ("FindWalkableCell", "查找符合条件的可通行地图格", true),
            ("FindWindow", "查找匹配条件的游戏窗口", false),
            ("FloatMenuOptionState", "判断浮动菜单选项是否达到指定状态", false),
            ("FocusUiControl", "将输入焦点移到指定界面控件", false),
            ("GameTicksAtLeast", "判断游戏时钟是否达到指定刻数", true),
            ("GizmoState", "判断目标指令按钮是否达到指定状态", false),
            ("InvokeDeveloperAction", "执行策略允许的指定开发者动作", false),
            ("InvokeGizmo", "触发指定目标上的指令按钮", false),
            ("LoadScenario", "加载指定场景存档并等待就绪", true),
            ("MovePawn", "通过游戏操作移动指定角色", false),
            ("ObserveDebugState", "读取当前游戏的调试运行状态", false),
            ("ObservePawnJob", "读取指定角色的当前作业状态", true),
            ("ObservePawnReachability", "检查角色到指定位置的可达性", true),
            ("OpenFloatMenu", "为指定角色和目标打开浮动菜单", false),
            ("Pause", "设置或核验游戏的暂停状态", true),
            ("PawnAt", "判断指定角色是否到达目标坐标", true),
            ("PawnDrafted", "判断角色征召状态是否符合预期", true),
            ("PawnJobState", "判断角色当前作业是否符合条件", true),
            ("PawnKindExists", "判断指定种类的角色是否存在", true),
            ("PreparePawn", "准备供后续生成使用的角色夹具", true),
            ("PressAccept", "向指定窗口发送确认输入", false),
            ("PressCancel", "向指定窗口发送取消输入", false),
            ("ProbeEquals", "判断探针读取的值是否等于预期", true),
            ("ReadBills", "读取指定工作台的账单快照", true),
            ("ReadCorpses", "读取符合条件的尸体身份与状态", true),
            ("ReadCountedResource", "读取资源计数器中的指定资源", true),
            ("ReadDesignations", "读取地图中符合条件的标记", true),
            ("ReadDirectPawnRelations", "读取指定角色的直接社会关系", true),
            ("ReadFactionRelation", "读取两个派系之间的关系状态", true),
            ("ReadGameConditions", "读取地图或世界上的游戏条件", true),
            ("ReadGasDensity", "读取指定地图区域的气体密度", true),
            ("ReadHediffInstances", "读取角色符合条件的健康状态实例", true),
            ("ReadHeldThings", "读取目标持有的物体及其关系", false),
            ("ReadLoadedDef", "读取当前已加载的指定定义", true),
            ("ReadLordMembership", "读取当前群组成员观察区间", true),
            ("ReadPawnCapacity", "读取指定角色的身体能力数值", false),
            ("ReadPawnFixture", "读取指定角色测试夹具的状态", true),
            ("ReadPawnJobs", "读取当前角色作业观察区间", true),
            ("ReadPlayerWealth", "读取玩家地图的财富统计数值", true),
            ("ReadPowerNetwork", "读取地图电力网络及其连接关系", true),
            ("ReadProbe", "按策略读取目标对象的指定字段", true),
            ("ReadQuestSignals", "读取当前任务信号观察区间", true),
            ("ReadQueuedIncidents", "读取游戏中当前排队的事件", true),
            ("ReadReceivedLetters", "读取指定序列之后收到的来信", true),
            ("ReadResearch", "读取指定科研项目的当前进度", true),
            ("ReadReservations", "读取地图中符合条件的预订记录", true),
            ("ReadTargetDamage", "读取当前目标伤害观察区间", true),
            ("ReadWorldPawnMembership", "读取角色在世界名册中的归属", true),
            ("RemoveOwnedThing", "移除由测试框架创建的指定物体", false),
            ("RemovePawnFixture", "移除测试框架创建的角色夹具", true),
            ("RemovePlayerWealthFixture", "移除财富测试创建的夹具物体", true),
            ("SaveScenario", "将当前游戏保存为指定场景存档", true),
            ("ScrollUiControl", "滚动匹配条件的界面控件", false),
            ("SelectBill", "从账单快照中选择匹配的账单", true),
            ("SelectQuestSignal", "从观察区间选择匹配的任务信号", true),
            ("SelectQuestSignalPart", "选择任务信号中匹配的关联部分", true),
            ("SnapshotPawn", "采集指定角色的当前状态快照", true),
            ("SnapshotPawnAbilities", "采集角色能力及冷却状态快照", false),
            ("SnapshotPawnHealth", "采集指定角色的健康状态快照", true),
            ("SnapshotQuests", "采集符合条件的游戏任务快照", true),
            ("SnapshotScene", "采集指定地图范围的场景实体快照", true),
            ("SnapshotStateSurface", "采集指定目标状态面的字段快照", false),
            ("SnapshotTargeterState", "采集当前游戏目标器的状态", false),
            ("SnapshotUiControl", "采集匹配界面控件的当前状态", false),
            ("SpawnCorpse", "在指定地图位置生成尸体夹具", false),
            ("SpawnPreparedPawn", "在指定地图位置生成已准备的角色", true),
            ("SpawnThing", "在指定地图位置生成测试物体", true),
            ("StepTicks", "推进游戏指定数量的逻辑刻", true),
            ("TargeterState", "判断当前目标器是否符合指定状态", false),
            ("TypeText", "向指定界面输入控件键入文本", false),
            ("UiControlState", "判断界面控件是否符合指定状态", false),
            ("WaitTicks", "等待游戏时钟推进指定数量的刻", true),
            ("WaitUntil", "轮询子谓词直到满足条件或超时", true),
            ("WindowState", "判断游戏窗口是否符合指定状态", false)
        };

        private static readonly TestPlanStepRegistry defaultRegistry = BuildDefault();

        private void ApplyDiscoveryMetadata()
        {
            var declared = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in DiscoveryMetadata)
            {
                if (!declared.Add(item.Name) || !registrations.TryGetValue(item.Name, out var registration))
                    throw new InvalidOperationException("Invalid discovery metadata for TestPlan step '" + item.Name + "'.");
                if (item.Summary.Length < 10 || item.Summary.Length > 25)
                    throw new InvalidOperationException("Invalid summary length for TestPlan step '" + item.Name + "'.");
                ((PlanStepSpec)registration.Spec).SetDiscoveryMetadata(item.Summary, item.Headless);
            }
            if (declared.Count != registrations.Count)
                throw new InvalidOperationException("Every built-in TestPlan step must declare discovery metadata.");
        }

        private void ValidateParity()
        {
            foreach (TestPlanStepRegistration registration in registrations.Values)
            {
                bool executable = registration.Spec.Kind == TestPlanStepKind.Executable;
                if (executable != (registration.Executor != null) ||
                    executable == (registration.PredicateEvaluator != null))
                {
                    throw new InvalidOperationException(
                        "Invalid TestPlan registration parity for '" +
                        registration.Spec.ElementName + "'.");
                }
                if (registration.RecoveryAdapter != null &&
                    (!executable || registration.Spec.Mutation.Recovery == RecoveryCapability.None))
                {
                    throw new InvalidOperationException(
                        "Invalid recovery-adapter registration for '" +
                        registration.Spec.ElementName + "'.");
                }
                if (registration.OwnedResourceObserver != null &&
                    (!executable ||
                     (registration.Spec.Mutation.ResourceEffect & ResourceEffect.CreatesHarnessOwned) == 0))
                {
                    throw new InvalidOperationException(
                        "Invalid owned-resource observer registration for '" +
                        registration.Spec.ElementName + "'.");
                }
            }
        }
    }
}
