namespace RimWorldAutoTestHarness.Automation;

public static class RepositoryLocator
{
    // 未显式指定 --repo 时，从程序目录及当前工作目录逐级向上定位包含 launcher/run-tests.ps1 的仓库根目录。
    public static string ResolveDefaultRepositoryRoot()
    {
        foreach (string start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            if (string.IsNullOrWhiteSpace(start)) continue;
            DirectoryInfo? current;
            try { current = new DirectoryInfo(Path.GetFullPath(start)); }
            catch { continue; }
            for (int depth = 0; current is not null && depth < 12; depth++, current = current.Parent)
            {
                if (File.Exists(Path.Combine(current.FullName, "launcher", "run-tests.ps1")))
                    return current.FullName;
            }
        }
        return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", ".."));
    }

}
