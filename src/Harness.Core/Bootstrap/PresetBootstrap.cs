using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using HarmonyLib;
using RimWorldAutoTestHarness.IO;
using RimWorldAutoTestHarness.Presets;
using RimWorldAutoTestHarness.Results;
using RimWorldAutoTestHarness.Runtime;
using Verse;

namespace RimWorldAutoTestHarness.Bootstrap;

internal static class PresetBootstrap
{
    internal const string ResultToolName = "rimworld/get_start_preset_result";
    private const string ResultFileName = "StartPresetResult.json";
    private static readonly JsonSerializerOptions ResultJsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private sealed record PendingStart(Game Game, HarnessRequest Request, string GenerationId);
    private sealed record PublishedStart(string RunId, string Sha256, string GenerationId, JsonElement Result);

    private static PendingStart pending;
    private static PublishedStart published;

    internal static void Prepare(string requestPath, HarnessRequest request)
    {
        string generationId = Guid.NewGuid().ToString("N");
        try
        {
            var preset = PresetInput.Load(requestPath, request);
            new RunStateWriter(request.OutputDirectory, request.RunId).Write(HarnessRunState.REQUEST_ACCEPTED);
            PresetQuicktestStarter.SetupFromPreset(preset);
            pending = new PendingStart(Current.Game, request, generationId);
        }
        catch (Exception ex)
        {
            Fail(HarnessPaths.GetFallbackOutputDirectory(requestPath), request, generationId, null, ex);
            throw;
        }
    }

    internal static bool IsPendingFor(Game game) => pending != null && ReferenceEquals(pending.Game, game);

    internal static JsonElement GetCurrentResult()
    {
        if (Current.ProgramState != ProgramState.Playing ||
            Current.Game?.GetComponent<HarnessGameComponent>()?.PresetResult is not JsonElement result)
            throw new InvalidOperationException("No completed start preset result is associated with the current game.");
        return result;
    }

    internal static JsonElement? FindPublishedResult(HarnessRequest request, string generationId)
    {
        return published != null && published.GenerationId == generationId &&
            published.RunId == request.RunId && published.Sha256 == request.PresetSha256
            ? published.Result : null;
    }

    [HarmonyPatch(typeof(Game), nameof(Game.InitNewGame))]
    private static class PublishAfterInitNewGame
    {
        [HarmonyPostfix]
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Game __instance)
        {
            if (!IsPendingFor(__instance)) return;

            var start = pending;
            pending = null;
            PresetStartReport report = null;
            try
            {
                if (Current.ProgramState != ProgramState.Playing || __instance.CurrentMap == null)
                    throw new InvalidOperationException("Preset initialization did not produce a playable map.");

                var harness = __instance.GetComponent<HarnessGameComponent>() ??
                    throw new InvalidOperationException("The Harness game component is missing after preset initialization.");
                report = PresetQuicktestStarter.CollectResult(__instance);
                if (report == null || !report.Completed)
                    throw new InvalidOperationException("Preset initialization did not finish applying its opening resources.");
                if (!report.Succeeded)
                    throw new InvalidOperationException("Could not apply the start preset: " +
                        string.Join(", ", report.Errors.Select(error => error.Code)) + ". See " + ResultFileName + ".");

                JsonElement result = WriteResult(start.Request.OutputDirectory, start.Request, start.GenerationId, report, null);
                published = new PublishedStart(start.Request.RunId, start.Request.PresetSha256, start.GenerationId, result);
                harness.StartAfterPreset(start.Request, start.GenerationId, result);
            }
            catch (Exception ex)
            {
                Fail(start.Request.OutputDirectory, start.Request, start.GenerationId, report, ex);
                throw;
            }
        }
    }

    [HarmonyPatch(typeof(GameAndMapInitExceptionHandlers), nameof(GameAndMapInitExceptionHandlers.ErrorWhileGeneratingMap))]
    private static class ReportMapGenerationFailure
    {
        [HarmonyPrefix]
        private static void Prefix(Exception __0)
        {
            var start = pending;
            if (start == null) return;
            pending = null;
            Fail(start.Request.OutputDirectory, start.Request, start.GenerationId, null, __0);
        }
    }

    private static void Fail(string directory, HarnessRequest request, string generationId, PresetStartReport report, Exception exception)
    {
        try
        {
            WriteResult(directory, request, generationId, report, exception);
        }
        catch (Exception writeError)
        {
            Log.Warning("[RimWorldAutoTestHarness] Could not write preset failure result: " + writeError.Message);
        }
        HarnessPaths.WriteBootError(directory, request.RunId, exception);
    }

    private static JsonElement WriteResult(string directory, HarnessRequest request, string generationId,
        PresetStartReport report, Exception failure)
    {
        var errors = report?.Errors ?? Array.Empty<PresetStartDiagnostic>();
        if (failure != null)
            errors = errors.Append(new PresetStartDiagnostic("bootstrap_failed", new object[] { failure.Message })).ToArray();

        JsonElement payload = JsonSerializer.SerializeToElement(new
        {
            protocolVersion = HarnessRequest.CurrentProtocolVersion,
            environmentProfile = HarnessRequest.EnvironmentPreset,
            request.RunId,
            request.PresetFile,
            request.PresetSha256,
            generationId,
            completed = report?.Completed == true,
            succeeded = failure == null && report?.Succeeded == true,
            warnings = report?.Warnings ?? Array.Empty<PresetStartDiagnostic>(),
            errors,
            dependencies = report?.Dependencies ?? Array.Empty<PresetFileDependency>(),
            evidence = report?.Evidence,
            observedAtUtc = DateTime.UtcNow.ToString("o")
        }, ResultJsonOptions);

        JsonFile.WriteAtomic(Path.Combine(directory, ResultFileName), stream =>
        {
            using var writer = new Utf8JsonWriter(stream);
            payload.WriteTo(writer);
        });
        return payload;
    }
}
