using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace RimWorldAutoTestHarness.Automation;

// 所有来自浏览器的路径均在实际读写前重新检查，防止目录链接绕过边界。
public sealed class PathGuard
{
    public string RepoRoot { get; }
    public PathGuard(string repoRoot) { RepoRoot = Validate(repoRoot); }

    public string Validate(string path, bool write = false)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 32000)
            throw new ArgumentException("请输入有效的本地绝对路径。");
        string normalized = path.Replace('/', '\\');
        if (!Regex.IsMatch(normalized, @"^[a-zA-Z]:\\[^\\]") ||
            normalized[3..].Any(c => c < 32 || ":*?\"<>|".Contains(c)))
            throw new ArgumentException("路径必须位于本地磁盘，禁止网络、设备路径及数据流。");
        string[] segments = normalized[3..].TrimEnd('\\').Split('\\');
        if (segments.Any(s => s.Length == 0 || s.EndsWith('.') || s.EndsWith(' ') ||
            Regex.IsMatch(s, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)", RegexOptions.IgnoreCase)))
            throw new ArgumentException("路径包含穿越、空段或保留名称。");
        string full = Path.GetFullPath(normalized).TrimEnd('\\');
        if (new DriveInfo(Path.GetPathRoot(full)!).DriveType == DriveType.Network)
            throw new ArgumentException("禁止网络磁盘路径。");
        for (string? part = full; !string.IsNullOrEmpty(part); part = Path.GetDirectoryName(part))
        {
            try
            {
                if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0)
                    throw new ArgumentException("路径不能经过重解析点：" + part);
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
        if (write)
        {
            if (segments.Any(s => s.Equals("game-pool", StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("禁止直接写入游戏池目录。");
            if (segments.Any(s => s.Equals(".git", StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("禁止写入 Git 元数据。");
            if (!string.IsNullOrEmpty(RepoRoot) && IsWithin(RepoRoot, full) &&
                !IsWithin(Path.Combine(RepoRoot, "profiles"), full) &&
                !IsWithin(Path.Combine(RepoRoot, "bin"), full) &&
                !IsWithin(Path.Combine(RepoRoot, "runs"), full))
                throw new ArgumentException("面板不能修改仓库源码或启动脚本。");
        }
        return full;
    }

    public string Within(string root, string relative, bool write = false)
    {
        root = Validate(root);
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative))
            throw new ArgumentException("子路径必须是相对路径。");
        string path = Validate(Path.Combine(root, relative), write);
        if (!IsWithin(root, path)) throw new ArgumentException("路径越过允许的目录。");
        return path;
    }

    public static bool IsWithin(string root, string path)
    {
        string normalizedRoot = root.TrimEnd('\\', '/');
        string normalizedPath = path.TrimEnd('\\', '/');
        return normalizedPath.Equals(normalizedRoot, StringComparison.OrdinalIgnoreCase) ||
            normalizedPath.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    public void AtomicWrite(string path, string text)
    {
        path = Validate(path, true);
        string directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        Validate(directory, true);
        string temporary = Validate(Path.Combine(directory, ".panel-" + Guid.NewGuid().ToString("N") + ".tmp"), true);
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                byte[] bytes = new UTF8Encoding(false).GetBytes(text);
                file.Write(bytes);
                file.Flush(true);
            }
            Validate(path, true);
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(Validate(temporary, true)); }
    }

    public static XDocument ReadXml(string text)
    {
        using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
            MaxCharactersInDocument = 2 * 1024 * 1024
        });
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
    }
}
