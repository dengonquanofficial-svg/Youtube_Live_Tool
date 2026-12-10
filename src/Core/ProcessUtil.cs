using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace LiveTool.Core
{
    /// <summary>Mutex đặt tên theo thư mục luồng: chặn chạy trùng và cho biết tiến trình còn sống.</summary>
    public static class InstanceLock
    {
        public static string EngineName(StreamPaths p) { return "LiveTool.Engine." + p.Key; }
        public static string ViewName(StreamPaths p) { return "LiveTool.View." + p.Key; }
        public const string ToolName = "LiveTool.Main.";

        /// <summary>Tạo và giữ mutex. Trả về null nếu đã có tiến trình khác giữ.</summary>
        public static Mutex TryAcquire(string name)
        {
            foreach (var prefix in new[] { "Global\\", "Local\\" })
            {
                try
                {
                    bool created;
                    var m = new Mutex(true, prefix + name, out created);
                    if (created) return m;
                    // Mutex bị bỏ rơi (tiến trình cũ chết) vẫn có thể chiếm lại được.
                    try
                    {
                        if (m.WaitOne(0)) return m;
                    }
                    catch (AbandonedMutexException) { return m; }
                    m.Dispose();
                    return null;
                }
                catch (UnauthorizedAccessException) { return null; }
                catch (Exception) { /* thử Local\ */ }
            }
            return null;
        }

        public static bool IsHeld(string name)
        {
            foreach (var prefix in new[] { "Global\\", "Local\\" })
            {
                try
                {
                    Mutex m;
                    if (Mutex.TryOpenExisting(prefix + name, out m))
                    {
                        m.Dispose();
                        return true;
                    }
                }
                catch (UnauthorizedAccessException) { return true; }
                catch { }
            }
            return false;
        }
    }

    public static class ProcessUtil
    {
        public static bool IsEngineRunning(StreamPaths p) { return InstanceLock.IsHeld(InstanceLock.EngineName(p)); }
        public static bool IsViewRunning(StreamPaths p) { return InstanceLock.IsHeld(InstanceLock.ViewName(p)); }

        /// <summary>Khởi động LiveEngine.exe của luồng (ẩn, không cửa sổ). Bỏ qua nếu đã chạy.</summary>
        public static bool StartEngine(StreamPaths p, out string error)
        {
            error = null;
            if (IsEngineRunning(p)) return true;
            if (!File.Exists(p.EngineExe)) { error = "Không tìm thấy " + p.EngineExe; return false; }
            try
            {
                var psi = new ProcessStartInfo(p.EngineExe)
                {
                    WorkingDirectory = p.Dir,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                Process.Start(psi);
                // Chờ engine giữ mutex (tối đa 5 giây) để giao diện báo đúng.
                for (int i = 0; i < 50; i++)
                {
                    if (IsEngineRunning(p)) return true;
                    Thread.Sleep(100);
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        /// <summary>Mở cửa sổ luồng, hoặc đưa lên trước nếu đang mở.</summary>
        public static bool OpenView(StreamPaths p, out string error)
        {
            error = null;
            if (IsViewRunning(p))
            {
                if (ActivateExisting(p.ViewExe)) return true;
            }
            if (!File.Exists(p.ViewExe)) { error = "Không tìm thấy " + p.ViewExe; return false; }
            try
            {
                Native.AllowSetForegroundWindow(Native.ASFW_ANY);
                Process.Start(new ProcessStartInfo(p.ViewExe) { WorkingDirectory = p.Dir, UseShellExecute = false });
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public static List<Process> FindByExePath(string exePath)
        {
            var list = new List<Process>();
            var name = Path.GetFileNameWithoutExtension(exePath);
            foreach (var proc in Process.GetProcessesByName(name))
            {
                try
                {
                    var f = proc.MainModule.FileName;
                    // Bản cũ đang chạy có thể đã bị đổi tên thành <exe>.old-... khi cập nhật (xem Bootstrap).
                    if (string.Equals(f, exePath, StringComparison.OrdinalIgnoreCase) || f.StartsWith(exePath + ".old", StringComparison.OrdinalIgnoreCase))
                    {
                        list.Add(proc);
                        continue;
                    }
                }
                catch { }
                proc.Dispose();
            }
            return list;
        }

        public static bool ActivateExisting(string exePath)
        {
            bool ok = false;
            foreach (var proc in FindByExePath(exePath))
            {
                using (proc)
                {
                    var h = proc.MainWindowHandle;
                    if (h == IntPtr.Zero) continue;
                    if (Native.IsIconic(h)) Native.ShowWindow(h, Native.SW_RESTORE);
                    else Native.ShowWindow(h, Native.SW_SHOW);
                    Native.SetForegroundWindow(h);
                    ok = true;
                }
            }
            return ok;
        }

        /// <summary>Đóng mọi tiến trình chạy từ exePath: đóng cửa sổ trước, quá hạn thì kill.</summary>
        public static void CloseAll(string exePath, int waitMs)
        {
            foreach (var proc in FindByExePath(exePath))
            {
                using (proc)
                {
                    try
                    {
                        proc.CloseMainWindow();
                        if (!proc.WaitForExit(waitMs)) { proc.Kill(); proc.WaitForExit(3000); }
                    }
                    catch { }
                }
            }
        }

        /// <summary>Độ dài video: hh:mm:ss (có ngày nếu ≥ 24 giờ).</summary>
        public static string FormatDuration(TimeSpan t)
        {
            if (t.TotalSeconds < 0) t = TimeSpan.Zero;
            if (t.TotalDays >= 1) return FormatUptime(t);
            return string.Format("{0:00}:{1:00}:{2:00}", t.Hours, t.Minutes, t.Seconds);
        }

        /// <summary>Thời gian đã phát: d:hh:mm:ss (luôn có ngày, chạy nhiều tháng vẫn đúng).</summary>
        public static string FormatUptime(TimeSpan t)
        {
            if (t.TotalSeconds < 0) t = TimeSpan.Zero;
            return string.Format("{0}:{1:00}:{2:00}:{3:00}", (int)t.TotalDays, t.Hours, t.Minutes, t.Seconds);
        }

        public static string FormatSize(long bytes)
        {
            if (bytes >= 1L << 30) return (bytes / (double)(1L << 30)).ToString("0.00") + " GB";
            if (bytes >= 1L << 20) return (bytes / (double)(1L << 20)).ToString("0.0") + " MB";
            if (bytes >= 1L << 10) return (bytes / 1024.0).ToString("0") + " KB";
            return bytes + " B";
        }

        /// <summary>Đặt tham số dòng lệnh Windows an toàn.</summary>
        public static string Quote(string arg)
        {
            if (string.IsNullOrEmpty(arg)) return "\"\"";
            if (arg.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return arg;
            var sb = new System.Text.StringBuilder("\"");
            int bs = 0;
            foreach (var c in arg)
            {
                if (c == '\\') { bs++; continue; }
                if (c == '"') { sb.Append('\\', bs * 2 + 1); sb.Append('"'); bs = 0; continue; }
                sb.Append('\\', bs); bs = 0; sb.Append(c);
            }
            sb.Append('\\', bs * 2);
            sb.Append('"');
            return sb.ToString();
        }
    }
}
