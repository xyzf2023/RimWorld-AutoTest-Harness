using System.Collections.Specialized;
using System.Text.Json;
using RimWorldAutoTestHarness.Automation;

namespace RimWorldAutoTestHarness.Panel;

// 只适配既有 HTTP 路由，路径、作业和存储规则统一交给共享自动化核心。
public sealed class PanelService(string repoRoot, PathGuard paths) : IDisposable
{
    private readonly AutomationService automation = new(repoRoot, paths);

    public async Task<object?> HandleAsync(string method, string route, JsonElement body, NameValueCollection query)
    {
        if (method == "GET")
            return route switch
            {
                "/api/environment" => await automation.EnvironmentAsync(query["rimWorldPath"]),
                "/api/environment/detect" => automation.DetectRimWorldInstalls(),
                "/api/preferences" => automation.GetPanelPreferences(),
                "/api/save-perf/player-state" => automation.InspectPlayerSaveEnvironment(query["rimWorldPath"]),
                "/api/profiles" => automation.ListProfiles(),
                "/api/plans/templates" => await automation.ListPlanTemplatesAsync(),
                "/api/jobs" => automation.ListJobs(),
                "/api/job" => await automation.JobAsync(Required(query["id"], "id"), ParseCursor(query["after"])),
                "/api/runs" => await automation.RunsAsync(),
                "/api/run" => await automation.RunAsync(Required(query["id"], "id")),
                _ => throw new KeyNotFoundException("不存在的 API 路由。")
            };
        if (method != "POST") throw new ArgumentException("此 API 仅支持 GET 或 POST。");
        return route switch
        {
            "/api/profile/open" => automation.InspectProfile(Text(body, "path")),
            "/api/mods/scan" => automation.ScanMods(body),
            "/api/command/preview" => automation.PreviewCommand(body),
            "/api/command/start" => await automation.StartCommandAsync(body),
            "/api/job/cancel" => await automation.CancelJobAsync(Text(body, "id")),
            "/api/profile/create" => await automation.WriteProfileAsync(ProfileWriteOperation.Create, body),
            "/api/profile/mods" => await automation.WriteProfileAsync(ProfileWriteOperation.Mods, body),
            "/api/profile/file" => await automation.WriteProfileAsync(ProfileWriteOperation.File, body),
            "/api/plans/save" => await automation.SavePlanAsync(body),
            "/api/save-perf/read-save-mods" => automation.ReadSaveMods(body),
            "/api/save-perf/prepare-profile" => await automation.PrepareSavePerfProfileAsync(body),
            "/api/preferences" => automation.SavePanelPreferences(body),
            _ => throw new KeyNotFoundException("不存在的 API 路由。")
        };
    }

    private static long ParseCursor(string? value) => value is null ? 0 : long.TryParse(value, out long cursor) && cursor >= 0 ? cursor : throw new ArgumentException("日志游标无效。");
    private static string Required(string? value, string name) => !string.IsNullOrWhiteSpace(value) ? value : throw new ArgumentException("缺少 " + name + "。");
    private static string Text(JsonElement body, string name)
    {
        foreach (JsonProperty property in body.EnumerateObject())
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                if (property.Value.ValueKind == JsonValueKind.Null) break;
                if (property.Value.ValueKind != JsonValueKind.String) throw new ArgumentException(name + " 必须为字符串。");
                return Required(property.Value.GetString(), name);
            }
        return Required(null, name);
    }
    public void Dispose() => automation.Dispose();
}