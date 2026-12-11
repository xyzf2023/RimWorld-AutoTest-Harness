using System.Text.Json;
using RimWorldAutoTestHarness.Runtime.RuntimeAgent;

namespace Verse
{
    internal static class Current { public static object Game = null; public static ProgramState ProgramState = ProgramState.Playing; }
    internal enum ProgramState { Playing }
    internal enum TimeSpeed { Paused }
    internal sealed class TickManager { public int TicksGame = 0; public TimeSpeed CurTimeSpeed = TimeSpeed.Paused; }
    internal static class Find { public static TickManager TickManager = null; public static object CurrentMap = null; }
    internal static class Log { public static void Warning(string value) { } public static void Message(string value) { } }
}
namespace UnityEngine
{
    internal static class Application { public static bool runInBackground = false; }
    internal static class Screen { public static int width = 0, height = 0; public static bool fullScreen = false; }
    internal static class Debug { public static void LogWarning(object value) { } }
}
namespace Waylith { internal static class Time { public static int FrameCount; } }
namespace RimWorldAutoTestHarness.Bootstrap
{
    internal static class RuntimeAgentProcessHost
    {
        public static string TokenHash(string value) => value;
        public static void RequestGracefulShutdown() { }
    }
}
namespace RimWorldAutoTestHarness.Tools
{
    internal static class FixtureState
    {
        public static int Calls;
        public static int DelayMs;
        public static TaskCompletionSource<object> Pending;
        public static int StepStops;
        public static Func<string, JsonElement, CancellationToken, Task<object>> Invoke;
    }
    internal static class FrameProfilerTool
    {
        public const string Name = "harness/frame_profiler";
        public static Action<bool> TryStartRequestStep(string json) => _ => FixtureState.StepStops++;
    }
    internal static class NativeToolCatalog
    {
        public static IEnumerable<string> Names => Array.Empty<string>();
        public static void Update() { }
        public static bool IsReadOnly(string name) => name is "rimautotest/read_probe" or "rimautotest/fixture_async";
        public static Task<object> InvokeAsync(string name, JsonElement args, CancellationToken token) => VanillaToolCatalog.InvokeAsync(name, args, token);
    }
    internal static class VanillaToolCatalog
    {
        public static IEnumerable<string> Names => new[] { "harness/get_status", "rimworld/pause_game" };
        public static void Update() { }
        public static object Describe(string name) => name;
        public static void BeginOperation(string id, string name) { }
        public static void EndOperation(string id, bool success, string error) { }
        public static Task<object> InvokeAsync(string name, JsonElement args, CancellationToken token)
        {
            Interlocked.Increment(ref FixtureState.Calls);
            if (FixtureState.Invoke != null) return FixtureState.Invoke(name, args, token);
            if (FixtureState.DelayMs > 0) Thread.Sleep(FixtureState.DelayMs);
            return FixtureState.Pending?.Task ?? Task.FromResult<object>(new { success = true, name });
        }
    }
}
namespace RimWorldAutoTestHarness.Runtime.Environment
{
    internal static class HarnessGameEpochService { public static bool IsTainted; }
    internal static class FixtureResponse
    {
        public static AgentResponse Make(AgentRequest r) => new() { RequestId = r.RequestId, ProtocolVersion = AgentProtocol.CurrentProtocolVersion, Success = true };
    }
    internal static class BuildingFixtureCommand
    {
        public static AgentResponse Ensure(AgentRequest r) => FixtureResponse.Make(r);
        public static AgentResponse Cleanup(AgentRequest r) => FixtureResponse.Make(r);
    }
    internal static class HarnessPocketMapCommand
    {
        public static AgentResponse CreatePocketMap(AgentRequest r) => FixtureResponse.Make(r);
        public static AgentResponse DestroyPocketMap(AgentRequest r) => FixtureResponse.Make(r);
        public static AgentResponse Status(AgentRequest r) => FixtureResponse.Make(r);
        public static AgentResponse DiscardStale(AgentRequest r) => FixtureResponse.Make(r);
    }
    internal static class HarnessGameEpochCommand { public static AgentResponse CreateFreshGameEpoch(AgentRequest r) => FixtureResponse.Make(r); }
    internal static class HarnessPlayerSemanticCommand
    {
        public static AgentResponse EnsurePawn(AgentRequest r) => FixtureResponse.Make(r);
        public static AgentResponse FloatMenuProbe(AgentRequest r) => FixtureResponse.Make(r);
        public static AgentResponse PawnGizmos(AgentRequest r) => FixtureResponse.Make(r);
        public static AgentResponse WindowProbe(AgentRequest r) => FixtureResponse.Make(r);
    }
    internal static class HarnessMapContextCommand
    {
        public static AgentResponse ActivateMapContext(AgentRequest r) => FixtureResponse.Make(r);
        public static AgentResponse RestoreMapContext(AgentRequest r) => FixtureResponse.Make(r);
        public static AgentResponse MapContextStatus(AgentRequest r) => FixtureResponse.Make(r);
    }
}
namespace RimWorldAutoTestHarness.Runtime.Developer
{
    internal static class HarnessDeveloperActionCommand
    {
        public static AgentResponse SearchActions(AgentRequest r) => Environment.FixtureResponse.Make(r);
        public static AgentResponse GetAction(AgentRequest r) => Environment.FixtureResponse.Make(r);
        public static AgentResponse ExecuteAction(AgentRequest r) => Environment.FixtureResponse.Make(r);
    }
}
