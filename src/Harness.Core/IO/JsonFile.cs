using System;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Threading;

namespace RimWorldAutoTestHarness.IO
{
    internal static class JsonFile
    {
        private const int SharingViolation = unchecked((int)0x80070020);
        private const int LockViolation = unchecked((int)0x80070021);
        private const int FileExists = unchecked((int)0x80070050);
        private const int AlreadyExists = unchecked((int)0x800700B7);

        public static T Read<T>(string path)
        {
            using (FileStream stream = File.OpenRead(path))
            {
                SkipUtf8Bom(stream);
                DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(T));
                return (T)serializer.ReadObject(stream);
            }
        }

        public static void WriteAtomic<T>(string path, T value)
        {
            WriteAtomic(path, stream => new DataContractJsonSerializer(typeof(T)).WriteObject(stream, value));
        }

        internal static void WriteAtomic(string path, Action<Stream> write)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException("Output path is empty.", "path");
            }

            string fullPath = Path.GetFullPath(path);
            string directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string tempPath = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            bool created = false;
            try
            {
                using (FileStream stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    write(stream);
                    stream.Flush(true);
                }

                Publish(tempPath, fullPath);
            }
            catch
            {
                if (created)
                {
                    // 清理失败时保留原本的写入或发布异常。
                    try { File.Delete(tempPath); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                throw;
            }
        }

        private static void Publish(string tempPath, string path)
        {
            const int maxAttempts = 5;
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    if (File.Exists(path))
                    {
                        File.Replace(tempPath, path, null);
                    }
                    else
                    {
                        try { File.Move(tempPath, path); }
                        catch (IOException ex) when (ex.HResult is FileExists or AlreadyExists)
                        {
                            // 另一写入者可能已抢先发布了目标文件。
                            File.Replace(tempPath, path, null);
                        }
                    }
                    return;
                }
                catch (IOException ex) when (attempt < maxAttempts && (ex.HResult is SharingViolation or LockViolation))
                {
                    // Windows 的短暂文件锁可能来自并行读取或扫描，最多等待 100 毫秒。
                    Thread.Sleep(25);
                }
            }
        }

        private static void SkipUtf8Bom(Stream stream)
        {
            if (stream == null || !stream.CanSeek || stream.Length < 3)
            {
                return;
            }

            long originalPosition = stream.Position;
            int first = stream.ReadByte();
            int second = stream.ReadByte();
            int third = stream.ReadByte();

            if (first == 0xEF && second == 0xBB && third == 0xBF)
            {
                return;
            }

            stream.Position = originalPosition;
        }
    }
}
