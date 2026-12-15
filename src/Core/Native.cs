using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace LiveTool.Core
{
    public static class Native
    {
        // ---------- Job Object ----------
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr h);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool SetInformationJobObject(IntPtr hJob, int infoClass, IntPtr lpInfo, uint cbInfoLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr h);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool QueryFullProcessImageName(IntPtr hProcess, int dwFlags, StringBuilder lpExeName, ref int lpdwSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetProcessTimes(IntPtr hProcess, out long creationTime, out long exitTime, out long kernelTime, out long userTime);

        public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

        /// <summary>Lấy đường dẫn file exe theo PID bất kể 32-bit/64-bit và xuyên mức quyền (Win7+).</summary>
        public static string GetProcessImagePathById(int pid)
        {
            if (pid <= 0) return null;
            IntPtr h = IntPtr.Zero;
            try
            {
                h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                if (h == IntPtr.Zero) return null;
                int cap = 1024;
                var sb = new StringBuilder(cap);
                if (QueryFullProcessImageName(h, 0, sb, ref cap)) return sb.ToString();
            }
            catch { }
            finally
            {
                if (h != IntPtr.Zero) CloseHandle(h);
            }
            return null;
        }

        public static bool TryGetProcessStartUtc(int pid, out DateTime startUtc)
        {
            startUtc = DateTime.MinValue;
            if (pid <= 0) return false;
            IntPtr h = IntPtr.Zero;
            try
            {
                h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                if (h == IntPtr.Zero) return false;
                long created, exit, kernel, user;
                if (!GetProcessTimes(h, out created, out exit, out kernel, out user)) return false;
                startUtc = DateTime.FromFileTimeUtc(created);
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (h != IntPtr.Zero) CloseHandle(h);
            }
        }

        /// <summary>Lấy đường dẫn file exe của tiến trình bất kể 32-bit hay 64-bit (hoạt động từ Vista/Win7+).</summary>
        public static string GetProcessImagePath(Process p)
        {
            if (p == null) return null;
            try
            {
                var byId = GetProcessImagePathById(p.Id);
                if (!string.IsNullOrEmpty(byId)) return byId;
            }
            catch { }
            try { return p.MainModule.FileName; } catch { return null; }
        }

        public const int JobObjectExtendedLimitInformation = 9;
        public const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;
        public const uint JOB_OBJECT_LIMIT_BREAKAWAY_OK = 0x0800;

        [StructLayout(LayoutKind.Sequential)]
        public struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct IO_COUNTERS
        {
            public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
            public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        // ---------- Hardlink ----------
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool CreateHardLink(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);

        // ---------- Cửa sổ ----------
        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        public static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool AllowSetForegroundWindow(int dwProcessId);

        public const int SW_RESTORE = 9;
        public const int SW_SHOW = 5;
        public const int ASFW_ANY = -1;

        [DllImport("dwmapi.dll", PreserveSig = true)]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        public const int DWMWCP_ROUND = 2;
    }

    /// <summary>
    /// Job Object với KILL_ON_JOB_CLOSE: khi tiến trình giữ handle (LiveEngine) chết,
    /// Windows tự kill mọi tiến trình con trong job (ffmpeg), tránh luồng mồ côi.
    /// </summary>
    public sealed class KillOnCloseJob : IDisposable
    {
        IntPtr _handle;

        public bool IsValid { get { return _handle != IntPtr.Zero; } }

        public KillOnCloseJob()
        {
            _handle = Native.CreateJobObject(IntPtr.Zero, null);
            if (_handle == IntPtr.Zero) return;
            var info = new Native.JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            info.BasicLimitInformation.LimitFlags = Native.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
            int len = Marshal.SizeOf(typeof(Native.JOBOBJECT_EXTENDED_LIMIT_INFORMATION));
            IntPtr ptr = Marshal.AllocHGlobal(len);
            try
            {
                Marshal.StructureToPtr(info, ptr, false);
                if (!Native.SetInformationJobObject(_handle, Native.JobObjectExtendedLimitInformation, ptr, (uint)len))
                {
                    Native.CloseHandle(_handle);
                    _handle = IntPtr.Zero;
                }
            }
            finally { Marshal.FreeHGlobal(ptr); }
        }

        public bool Assign(Process p)
        {
            if (_handle == IntPtr.Zero || p == null) return false;
            try { return Native.AssignProcessToJobObject(_handle, p.Handle); }
            catch { return false; }
        }

        public void Dispose()
        {
            if (_handle != IntPtr.Zero) { Native.CloseHandle(_handle); _handle = IntPtr.Zero; }
        }
    }
}
