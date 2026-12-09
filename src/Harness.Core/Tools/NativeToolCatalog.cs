using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace RimWorldAutoTestHarness.Tools
{
    [AttributeUsage(AttributeTargets.Method)]
    internal sealed class NativeToolAttribute : Attribute
    {
        public string Name { get; }
        public bool ReadOnly { get; set; }
        public NativeToolAttribute(string name) => Name = name;
    }

    internal static class NativeToolCatalog
    {
        private static readonly Dictionary<string, MethodInfo> Methods = new[]
        {
            typeof(HarnessTools), typeof(StateSurfaceTools), typeof(DebugRuntimeTools), typeof(DeveloperActionChildrenTools),
            typeof(LetterObservation), typeof(PlayerWealthTools), typeof(PawnHealthTools), typeof(Observation.LordMembershipObservation),
            typeof(Observation.PawnAbilitySnapshot), typeof(Observation.PawnCapacityObservation), typeof(Observation.DesignationSnapshot),
            typeof(Observation.QuestSnapshot), typeof(Observation.LoadedDefSnapshot), typeof(Observation.PawnJobObservation),
            typeof(Observation.TargetDamageObservation), typeof(Observation.ReservationSnapshot),
            typeof(Observation.QueuedIncidentSnapshot), typeof(Observation.PowerNetworkSnapshot), typeof(Observation.GameConditionSnapshot),
            typeof(Observation.WorldPawnMembershipSnapshot), typeof(Observation.ResearchSnapshot), typeof(Observation.BillSnapshot),
            typeof(Observation.CountedResourceSnapshot), typeof(Observation.QuestSignalObservation), typeof(Observation.CorpseSnapshot),
            typeof(Observation.DirectPawnRelationsSnapshot), typeof(Observation.FactionRelationSnapshot),
            typeof(RimWorldAutoTestHarness.Runtime.Environment.PawnFixture), typeof(OwnedResources.CorpseFixture)
        }.SelectMany(type => type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.DeclaredOnly))
         .Where(method => method.IsDefined(typeof(NativeToolAttribute), false))
         .ToDictionary(method => method.GetCustomAttribute<NativeToolAttribute>().Name, StringComparer.Ordinal);

        public static string[] Names => Methods.Keys.OrderBy(name => name, StringComparer.Ordinal).ToArray();

        private static readonly HashSet<string> ReadOnlyNames = Methods
            .Where(entry => entry.Value.GetCustomAttribute<NativeToolAttribute>().ReadOnly &&
                !typeof(Task).IsAssignableFrom(entry.Value.ReturnType))
            .Select(entry => entry.Key).ToHashSet(StringComparer.Ordinal);

        public static bool IsReadOnly(string name) => name != null && ReadOnlyNames.Contains(name);

        public static Task<object> InvokeAsync(string name, JsonElement args)
            => InvokeAsync(name, args, CancellationToken.None);

        public static Task<object> InvokeAsync(string name, JsonElement args, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Methods.TryGetValue(name, out var method))
                throw new ArgumentException($"Unknown Harness tool '{name}'.");
            if (args.ValueKind != JsonValueKind.Object)
                throw new ArgumentException($"Arguments for '{name}' must be a JSON object.");

            var parameters = method.GetParameters();
            var values = new object[parameters.Length];
            var provided = new bool[parameters.Length];
            foreach (var input in args.EnumerateObject())
            {
                int index = Array.FindIndex(parameters, p => p.Name == input.Name && p.ParameterType != typeof(CancellationToken));
                if (index < 0 || provided[index])
                    throw new ArgumentException($"Unknown or duplicate argument '{input.Name}' for '{name}'.");
                var parameter = parameters[index];
                if (input.Value.ValueKind == JsonValueKind.Null && !parameter.HasDefaultValue)
                    throw new ArgumentException($"Argument '{input.Name}' for '{name}' cannot be null.");
                values[index] = input.Value.Deserialize(parameter.ParameterType);
                provided[index] = true;
            }
            for (int i = 0; i < parameters.Length; i++)
            {
                if (provided[i]) continue;
                if (parameters[i].ParameterType == typeof(CancellationToken))
                    values[i] = cancellationToken;
                else if (parameters[i].HasDefaultValue)
                    values[i] = parameters[i].DefaultValue;
                else
                    throw new ArgumentException($"Missing argument '{parameters[i].Name}' for '{name}'.");
            }
            try
            {
                object result = method.Invoke(null, values);
                return result as Task<object> ?? Task.FromResult(result);
            }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }

        // IMGUI prefixes own all input and state reads. Their asynchronous callers wait
        // for a subsequent game update without blocking the main thread running the draw.
        private static readonly object FrameLock = new object();
        private static TaskCompletionSource<bool> nextFrame;

        internal static Task NextFrameAsync(CancellationToken cancellationToken)
        {
            lock (FrameLock)
            {
                nextFrame ??= new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                return nextFrame.Task.WaitAsync(cancellationToken);
            }
        }

        public static void Update()
        {
            TaskCompletionSource<bool> ready;
            lock (FrameLock)
            {
                ready = nextFrame;
                nextFrame = null;
            }
            ready?.TrySetResult(true);
        }
    }
}
