using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using RimWorldAutoTestHarness.Controller.Bridge;
using static RimWorldAutoTestHarness.Controller.Semantics.SemanticJson;

namespace MainButtonPlan;

internal static class StagedReceipts
{
    // 将 Core 离线执行留下的原始回执交给同轮构建的 Controller 程序集验证。
    internal static void Verify(string controllerPath, string nativeReport, string output)
    {
        var payload = JsonValue.Parse(File.ReadAllText(nativeReport)).AsObject();
        if (!payload.TryGet("error", out var nativeError) || !nativeError.IsNull)
            throw new InvalidDataException("Native acceptance did not finish.");
        var cases = GetObject(payload, "receipts");
        var controller = Assembly.LoadFrom(Path.GetFullPath(controllerPath));
        var parser = controller.GetType("RimWorldAutoTestHarness.Controller.Bridge.JsonValue", true)
            .GetMethod("Parse", new[] { typeof(string) });
        var verify = controller.GetType("RimWorldAutoTestHarness.Controller.Semantics.MainButtonEvidence", true)
            .GetMethod("Verify", BindingFlags.Static | BindingFlags.NonPublic);
        var checks = new JsonObject();
        foreach (var (name, def, view, outcome, code) in new[] {
            ("mapToWorld", "World", "map", "world", (string)null),
            ("worldToMap", "World", "world", "map", (string)null),
            ("worldToMapWithInspect", "World", "world", "map", (string)null),
            ("worldTabClosed", "World", "world", "worldTabClosed", (string)null),
            ("customWorker", "FixtureCounter", "map", "workerReturned", (string)null),
            ("declinedWorker", "FixtureCounter", "map", "workerReturned", "MainButtonActivationUnconfirmed"),
            ("repeatedNativeDispatch", "FixtureNeighbor", "map", "workerReturned", "MainButtonWorkerError"),
            ("neighborTab", "FixtureNeighbor", "map", "tabOpened", "MainButtonEvidenceIncomplete"),
            ("duplicateOperation", "FixtureCounter", "map", "workerReturned", "DuplicateMainButtonInput")
        })
        {
            var receipt = GetObject(cases, name) ?? throw new InvalidDataException("Missing Core receipt " + name);
            var raw = parser.Invoke(null, new object[] { receipt.ToJsonString() });
            string operation = GetString(receipt, "operationId");
            if (!Guid.TryParseExact(operation, "N", out var id) || id == Guid.Empty)
                throw new InvalidDataException("Missing native operation ID " + name);
            try
            {
                var actual = verify.Invoke(null, new object[] { raw, def, operation, view, outcome });
                if (code != null || !ReferenceEquals(raw, actual))
                    throw new InvalidDataException("Unexpected acceptance " + name);
                checks.Add(name, "accepted");
            }
            catch (TargetInvocationException e) when (code != null && e.InnerException?.GetType().FullName ==
                    "RimWorldAutoTestHarness.Controller.Semantics.SemanticException")
            {
                var reason = e.InnerException;
                if (reason.GetType().GetProperty("Kind").GetValue(reason).ToString() != "ActionRejected" ||
                    !ReferenceEquals(reason.GetType().GetProperty("Details").GetValue(reason), raw) ||
                    GetString(GetObject(receipt, "error"), "code") != code)
                    throw new InvalidDataException("Wrong rejection " + name, e);
                checks.Add(name, code);
            }
        }

        var result = new JsonObject();
        result.Add("controllerSha256", Sha256(controllerPath));
        result.Add("nativeReportSha256", Sha256(nativeReport));
        result.Add("nativeCoreSha256", GetString(payload, "candidateSha256"));
        result.Add("gameStarted", false);
        result.Add("checks", checks);
        using var report = new StreamWriter(new FileStream(output, FileMode.CreateNew, FileAccess.Write));
        report.WriteLine(result.ToJsonString());
        Console.WriteLine($"{checks.Count} staged Core / Controller receipt checks passed.");
    }

    private static string Sha256(string path)
    {
        using var digest = SHA256.Create();
        using var file = File.OpenRead(path);
        return BitConverter.ToString(digest.ComputeHash(file)).Replace("-", "");
    }
}
