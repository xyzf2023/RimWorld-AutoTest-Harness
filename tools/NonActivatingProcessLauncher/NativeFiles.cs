using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace RathPool
{
    public sealed class FileDigest
    {
        public string Path { get; internal set; }
        public long Length { get; internal set; }
        public long UtcTicks { get; internal set; }
        public string Sha256 { get; internal set; }
    }

    public sealed class VerifiedCopy : IDisposable
    {
        public FileDigest[] Files { get; private set; }
        private readonly FileStream[] sources;
        private readonly FileStream[] targets;

        internal VerifiedCopy(int count)
        {
            Files = new FileDigest[count];
            sources = new FileStream[count];
            targets = new FileStream[count];
        }

        internal void SetSource(int index, FileStream stream) { sources[index] = stream; }
        internal void SetTarget(int index, FileStream stream) { targets[index] = stream; }

        public void Dispose()
        {
            Exception failure = null;
            // 即使某个句柄关闭失败，也要尝试释放其余句柄。
            foreach (var stream in targets)
                if (stream != null) try { stream.Dispose(); } catch (Exception error) { if (failure == null) failure = error; }
            foreach (var stream in sources)
                if (stream != null) try { stream.Dispose(); } catch (Exception error) { if (failure == null) failure = error; }
            if (failure != null) throw failure;
        }
    }

    public static class NativeFiles
    {
        private const int BufferSize = 128 * 1024;
        // 快照期间逐文件保留句柄，避免每个句柄长期持有大缓冲区。
        private const int HeldStreamBufferSize = 4096;

        public static void AssertRegularPath(string path)
        {
            for (string part = System.IO.Path.GetFullPath(path); part != null; part = System.IO.Path.GetDirectoryName(part))
            {
                FileAttributes attributes;
                try { attributes = File.GetAttributes(part); }
                catch (FileNotFoundException) { continue; }
                catch (DirectoryNotFoundException) { continue; }
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Linked path (reparse point): " + part);
            }
        }

        private static string[] ResolvePaths(string root, string[] relativePaths)
        {
            if (relativePaths == null) throw new ArgumentNullException(nameof(relativePaths));
            root = System.IO.Path.GetFullPath(root).TrimEnd('\\') + "\\";
            AssertRegularPath(root);
            var result = new string[relativePaths.Length];
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < relativePaths.Length; i++)
            {
                string relative = relativePaths[i];
                if (string.IsNullOrEmpty(relative) || System.IO.Path.IsPathRooted(relative) || relative.IndexOf(':') >= 0)
                    throw new IOException("Invalid relative file path: " + relative);
                foreach (string segment in relative.Replace('/', '\\').Split('\\'))
                    if (segment.Length == 0 || segment == "." || segment == ".." || segment.EndsWith(".") || segment.EndsWith(" "))
                        throw new IOException("Invalid relative file path: " + relative);
                string full = System.IO.Path.GetFullPath(System.IO.Path.Combine(root, relative));
                if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !seen.Add(full))
                    throw new IOException("Escaped or duplicate file path: " + relative);
                result[i] = full;
            }
            return result;
        }

        private static FileDigest ReadMetadata(string full, string relative)
        {
            AssertRegularPath(full);
            var info = new FileInfo(full);
            if (!info.Exists) throw new FileNotFoundException("Input file disappeared.", full);
            return new FileDigest { Path = relative, Length = info.Length, UtcTicks = info.LastWriteTimeUtc.Ticks };
        }

        private static void AssertUnchanged(string full, FileDigest before, FileStream stream)
        {
            var after = ReadMetadata(full, before.Path);
            if (stream.Length != before.Length || after.Length != before.Length || after.UtcTicks != before.UtcTicks)
                throw new IOException("Input changed during snapshot: " + full);
        }

        private static string Hash(Stream stream)
        {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
        }

        private static void Run(int count, Action<int> action)
        {
            try { Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(4, Environment.ProcessorCount) }, action); }
            catch (AggregateException error)
            {
                // 保留原始边界错误，避免 PowerShell 只显示并行任务的包装异常。
                throw error.Flatten().InnerExceptions[0];
            }
        }

        public static FileDigest[] HashFiles(string root, string[] relativePaths)
        {
            string[] paths = ResolvePaths(root, relativePaths);
            var result = new FileDigest[paths.Length];
            Run(paths.Length, i =>
            {
                var metadata = ReadMetadata(paths[i], relativePaths[i]);
                using (var stream = new FileStream(paths[i], FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, FileOptions.SequentialScan))
                {
                    metadata.Sha256 = Hash(stream);
                    AssertUnchanged(paths[i], metadata, stream);
                }
                result[i] = metadata;
            });
            return result;
        }

        public static FileDigest[] CopyFiles(string sourceRoot, string destinationRoot, string[] relativePaths)
        {
            using (var copy = CopyFilesVerified(sourceRoot, destinationRoot, relativePaths)) return copy.Files;
        }

        public static VerifiedCopy CopyFilesVerified(string sourceRoot, string destinationRoot, string[] relativePaths)
        {
            string[] sources = ResolvePaths(sourceRoot, relativePaths);
            string[] targets = ResolvePaths(destinationRoot, relativePaths);
            var result = new VerifiedCopy(sources.Length);
            try
            {
              Run(sources.Length, i =>
              {
                var metadata = ReadMetadata(sources[i], relativePaths[i]);
                // 批次由调用方核算总空间，此处在每次写入前复核原有的 2 GiB 下限。
                var drive = new DriveInfo(System.IO.Path.GetPathRoot(targets[i]));
                if (!drive.IsReady || drive.AvailableFreeSpace < checked(2L * 1024 * 1024 * 1024 + metadata.Length))
                    throw new IOException("[Disk] Insufficient free space for " + sources[i]);
                AssertRegularPath(targets[i]);
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(targets[i]));
                AssertRegularPath(targets[i]);
                var source = new FileStream(sources[i], FileMode.Open, FileAccess.Read, FileShare.Read, HeldStreamBufferSize, FileOptions.SequentialScan);
                result.SetSource(i, source);
                var target = new FileStream(targets[i], FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, HeldStreamBufferSize, FileOptions.SequentialScan);
                result.SetTarget(i, target);
                using (var sha = SHA256.Create())
                {
                    var buffer = new byte[BufferSize];
                    long copied = 0;
                    int read;
                    while ((read = source.Read(buffer, 0, buffer.Length)) != 0)
                    {
                        sha.TransformBlock(buffer, 0, read, buffer, 0);
                        target.Write(buffer, 0, read);
                        copied += read;
                    }
                    sha.TransformFinalBlock(buffer, 0, 0);
                    metadata.Sha256 = BitConverter.ToString(sha.Hash).Replace("-", "");
                    target.Flush(true);
                    target.Position = 0;
                    if (copied != metadata.Length || target.Length != metadata.Length || Hash(target) != metadata.Sha256)
                        throw new IOException("Input changed during snapshot: " + sources[i]);
                    AssertUnchanged(sources[i], metadata, source);
                    AssertRegularPath(targets[i]);
                }
                result.Files[i] = metadata;
              });
              return result;
            }
            catch
            {
                // 并行任务全部退出后统一释放已取得的源和目标句柄。
                try { result.Dispose(); } catch { }
                throw;
            }
        }
    }
}
