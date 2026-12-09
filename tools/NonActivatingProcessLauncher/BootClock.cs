using System;
using System.IO;
using System.Runtime.InteropServices;
namespace RathPool {
    public static class BootClock {
        [StructLayout(LayoutKind.Sequential)]
        struct TimeOfDay {
            public long BootTime, CurrentTime, TimeZoneBias;
            public uint TimeZoneId, Reserved;
            public ulong BootTimeBias, SleepTimeBias;
        }
        [DllImport("ntdll.dll", EntryPoint="NtQuerySystemInformation")]
        static extern int ReadTime(int infoClass, out TimeOfDay value, uint size, out uint length);
        [DllImport("kernel32.dll")]
        static extern ulong GetTickCount64();
        public static Guid SystemVolumeId() {
            string root=Path.GetPathRoot(Environment.SystemDirectory);
            return Guid.ParseExact(WindowsVolume.GetVolumeId(root),"D");
        }
        public static long[] SampleTimes() {
            TimeOfDay value;
            uint length;
            long utcBefore=DateTime.UtcNow.Ticks;
            long uptimeBefore=checked((long)GetTickCount64());
            int status=ReadTime(3,out value,(uint)Marshal.SizeOf(typeof(TimeOfDay)),out length);
            long uptimeAfter=checked((long)GetTickCount64());
            long utcAfter=DateTime.UtcNow.Ticks;
            if (status!=0 || length<16 || value.BootTime<=0 || value.CurrentTime<=0)
                throw new InvalidOperationException("Kernel time-of-day information unavailable.");
            return new long[] { DateTime.FromFileTimeUtc(value.BootTime).Ticks,
                DateTime.FromFileTimeUtc(value.CurrentTime).Ticks,utcBefore,utcAfter,uptimeBefore,uptimeAfter };
        }
    }
}
