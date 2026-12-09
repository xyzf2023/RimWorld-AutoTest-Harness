using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace RathPool
{
    public static class WindowsVolume
    {
        [DllImport("kernel32.dll", EntryPoint = "GetVolumeNameForVolumeMountPointW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetVolumeNameForVolumeMountPoint(string mountPoint, StringBuilder volume, uint capacity);

        public static string GetVolumeId(string mountPoint)
        {
            var output = new StringBuilder(64);
            if (!GetVolumeNameForVolumeMountPoint(mountPoint, output, (uint)output.Capacity))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            string path = output.ToString();
            const string prefix = @"\\?\Volume";
            Guid volume;
            if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !path.EndsWith(@"\", StringComparison.Ordinal) ||
                !Guid.TryParseExact(path.Substring(prefix.Length, path.Length - prefix.Length - 1), "B", out volume))
                throw new InvalidDataException("Unknown volume identity.");
            return volume.ToString("D");
        }
    }
}
