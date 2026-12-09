using System;
using System.Diagnostics;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
namespace RathPool {
    public sealed class WindowsJob : SafeHandleZeroOrMinusOneIsInvalid {
        private WindowsJob() : base(true) {}
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
        static extern WindowsJob CreateJobObject(IntPtr attributes,string name);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
        static extern WindowsJob OpenJobObject(uint access,bool inherit,string name);
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern bool AssignProcessToJobObject(WindowsJob job,IntPtr process);
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern bool TerminateJobObject(WindowsJob job,uint exitCode);
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern bool IsProcessInJob(IntPtr process,WindowsJob job,out bool result);
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern bool QueryInformationJobObject(WindowsJob job,int infoClass,out Accounting info,uint size,IntPtr length);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        protected override bool ReleaseHandle() { return CloseHandle(handle); }
        [StructLayout(LayoutKind.Sequential)]
        struct Accounting {
            public long User, Kernel, PeriodUser, PeriodKernel;
            public uint Faults, Total, Active, Terminated;
        }
        public static WindowsJob Begin(string name) {
            WindowsJob job=CreateJobObject(IntPtr.Zero,name);
            int error=Marshal.GetLastWin32Error();
            if(job.IsInvalid || error==183) { job.Dispose(); throw new Win32Exception(error); }
            using (Process self=Process.GetCurrentProcess()) {
                if(!AssignProcessToJobObject(job,self.Handle)) {
                    error=Marshal.GetLastWin32Error(); job.Dispose(); throw new Win32Exception(error);
                }
            }
            return job;
        }
        // 嵌套 Job 宿主环境下子进程可能未自动继承内层 Job，核对进程身份后允许显式拉入。
        public void AssignProcess(Process process) {
            if(!AssignProcessToJobObject(this,process.Handle)) throw new Win32Exception();
        }
        public bool ContainsProcess(Process process) {
            bool result;
            if(!IsProcessInJob(process.Handle,this,out result)) throw new Win32Exception();
            return result;
        }
        public uint ActiveCount() {
            Accounting info;
            if(!QueryInformationJobObject(this,1,out info,(uint)Marshal.SizeOf(typeof(Accounting)),IntPtr.Zero))
                throw new Win32Exception();
            return info.Active;
        }
        public static WindowsJob Find(string name) { return Open(name,4); }
        public static WindowsJob OpenForTermination(string name) { return Open(name,4|8); }
        public void Terminate() {
            if(!TerminateJobObject(this,1)) throw new Win32Exception();
        }
        static WindowsJob Open(string name,uint access) {
            WindowsJob job=OpenJobObject(access,false,name);
            if(!job.IsInvalid) return job;
            int error=Marshal.GetLastWin32Error(); job.Dispose();
            if(error==2) return null;
            throw new Win32Exception(error);
        }
        [StructLayout(LayoutKind.Sequential)]
        struct BootEnvironment { public Guid BootId; public int Firmware; public ulong Flags; }
        [DllImport("ntdll.dll")]
        static extern int NtQuerySystemInformation(int infoClass,out BootEnvironment info,uint size,out uint length);
        public static string BootId() {
            BootEnvironment info;
            uint length;
            if(NtQuerySystemInformation(90,out info,(uint)Marshal.SizeOf(typeof(BootEnvironment)),out length)!=0 ||
                length<16 || info.BootId==Guid.Empty) throw new InvalidOperationException("Cannot identify Windows boot.");
            return info.BootId.ToString("D");
        }
    }
}