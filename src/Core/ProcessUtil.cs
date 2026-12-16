using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace LiveTool.Core
{
    /// <summary>Mutex đặt tên theo thư mục luồng: chặn chạy trùng và cho biết tiến trình còn sống.</summary>
    public static class InstanceLock
    {
        public static string EngineName(StreamPaths p) { return "LiveTool.Engine." + p.Key; }
        public const string ToolName = "LiveTool.Main.";
        public static string MainQuitEventName(string appDir) { return "Local\\LiveTool.MainQuit." + StreamPaths.HashOf(appDir); }

        static string NormalizePathKey(string path)
        {
            var t = (path ?? "").Trim().TrimEnd('\\', '/');
            if (t.Length == 2 && char.IsLetter(t[0]) && t[1] == ':') t += "\\";
            if (string.IsNullOrEmpty(t)) return "";
            var full = Path.GetFullPath(t);
            return (full.Length == 3 && full[1] == ':' && full[2] == '\\') ? full : full.TrimEnd('\\', '/');
        }

        public static string MainShowEventName(string dataDir)
        {
            return "Local\\LiveTool.MainShow." + StreamPaths.HashOf(NormalizePathKey(dataDir));
        }

        public static bool SignalMainShow(string dataDir)
        {
            try
            {
                EventWaitHandle ev;
                if (EventWaitHandle.TryOpenExisting(MainShowEventName(dataDir), out ev))
                {
                    using (ev)
                    {
                        try { Native.AllowSetForegroundWindow(Native.ASFW_ANY); } catch { }
                        ev.Set();
                    }
                    return true;
                }
            }
            catch { }
            return false;
        }

        public static string WatchdogWakeKey(string dataDir)
        {
            return "LiveTool.Watchdog.Wake." + StreamPaths.HashOf(NormalizePathKey(dataDir));
        }

        public static string WatchdogWakeEventName(string dataDir)
        {
            return "Global\\" + WatchdogWakeKey(dataDir);
        }

        static EventWaitHandleSecurity BuildSharedEventSecurity()
        {
            try
            {
                var sec = new EventWaitHandleSecurity();
                sec.AddAccessRule(new EventWaitHandleAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), EventWaitHandleRights.FullControl, AccessControlType.Allow));
                sec.AddAccessRule(new EventWaitHandleAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), EventWaitHandleRights.FullControl, AccessControlType.Allow));
                sec.AddAccessRule(new EventWaitHandleAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), EventWaitHandleRights.Modify | EventWaitHandleRights.Synchronize, AccessControlType.Allow));
                return sec;
            }
            catch
            {
                return null;
            }
        }

        public static EventWaitHandle CreateSharedWakeEvent(string dataDir)
        {
            var key = WatchdogWakeKey(dataDir);
            try
            {
                bool created;
                var sec = BuildSharedEventSecurity();
                if (sec != null)
                    return new EventWaitHandle(false, EventResetMode.AutoReset, "Global\\" + key, out created, sec);
                return new EventWaitHandle(false, EventResetMode.AutoReset, "Global\\" + key, out created);
            }
            catch { }

            try
            {
                bool created;
                return new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\" + key, out created);
            }
            catch
            {
                return null;
            }
        }

        public static bool SignalWatchdogWake(string dataDir)
        {
            var key = WatchdogWakeKey(dataDir);
            foreach (var prefix in new[] { "Global\\", "Local\\" })
            {
                try
                {
                    EventWaitHandle ev;
                    if (EventWaitHandle.TryOpenExisting(prefix + key, out ev))
                    {
                        using (ev) ev.Set();
                        return true;
                    }
                }
                catch { }
            }
            return false;
        }

        static MutexSecurity BuildSharedSecurity()
        {
            try
            {
                var sec = new MutexSecurity();
                sec.AddAccessRule(new MutexAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), MutexRights.FullControl, AccessControlType.Allow));
                sec.AddAccessRule(new MutexAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), MutexRights.FullControl, AccessControlType.Allow));
                sec.AddAccessRule(new MutexAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), MutexRights.Modify | MutexRights.Synchronize, AccessControlType.Allow));
                return sec;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Tạo và giữ mutex. Trả về null nếu đã có tiến trình khác giữ.</summary>
        public static Mutex TryAcquire(string name)
        {
            // Thử Global\ trước (để đồng bộ giữa Session 0 Service và Session 1 UI).
            try
            {
                bool created;
                var sec = BuildSharedSecurity();
                Mutex m = sec != null ? new Mutex(true, "Global\\" + name, out created, sec) : new Mutex(true, "Global\\" + name, out created);
                if (created) return m;
                try
                {
                    if (m.WaitOne(0)) return m;
                }
                catch (AbandonedMutexException) { return m; }
                m.Dispose();
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                // Phân biệt: mutex Global\ đang thuộc tiến trình user khác hay user hiện tại thiếu quyền tạo Global\.
                try
                {
                    Mutex existing;
                    if (Mutex.TryOpenExisting("Global\\" + name, out existing))
                    {
                        existing.Dispose();
                        return null;
                    }
                    // TryOpenExisting trả về false => chưa có mutex Global\ nào, chỉ thiếu quyền SeCreateGlobalPrivilege -> chuyển xuống Local\.
                }
                catch (UnauthorizedAccessException)
                {
                    return null;
                }
                catch { }
            }
            catch { }

            try
            {
                bool created;
                var m = new Mutex(true, "Local\\" + name, out created);
                if (created) return m;
                try
                {
                    if (m.WaitOne(0)) return m;
                }
                catch (AbandonedMutexException) { return m; }
                m.Dispose();
                return null;
            }
            catch
            {
                return null;
            }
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
        public static bool IsEngineRunning(StreamPaths p) { return IsEngineRunning(p, null); }

        /// <summary>
        /// Kiểm tra LiveEngine của luồng có đang chạy: ưu tiên Mutex (Global/Local),
        /// sau đó dự phòng theo EnginePid + đường dẫn exe + thời điểm khởi tạo để tránh spawn trùng giữa Session 1 và Session 0 Service.
        /// </summary>
        public static bool IsEngineRunning(StreamPaths p, StreamStatus cachedStatus)
        {
            if (p == null) return false;
            if (InstanceLock.IsHeld(InstanceLock.EngineName(p))) return true;
            var st = cachedStatus ?? JsonFile.Read(p.StatusFile, StreamStatus.FromDict);
            return IsLiveEnginePidMatch(p, st);
        }

        public static bool IsLiveEnginePidMatch(StreamPaths p, StreamStatus st)
        {
            if (p == null || st == null || st.EnginePid <= 0) return false;
            try
            {
                using (var proc = Process.GetProcessById(st.EnginePid))
                {
                    if (proc.HasExited) return false;
                }
            }
            catch
            {
                return false;
            }

            var img = Native.GetProcessImagePathById(st.EnginePid);
            if (!string.IsNullOrEmpty(img))
            {
                var candidates = new[]
                {
                    Path.GetFullPath(p.EngineExe),
                    Path.GetFullPath(Path.Combine(RootPaths.BinDirOf(p.DataDir), StreamPaths.EngineExeName)),
                    Path.GetFullPath(Path.Combine(p.Dir, StreamPaths.EngineExeName))
                };
                bool matched = false;
                foreach (var exe in candidates)
                {
                    if (string.Equals(img, exe, StringComparison.OrdinalIgnoreCase) ||
                        img.StartsWith(exe + ".old", StringComparison.OrdinalIgnoreCase) ||
                        img.StartsWith(exe + "~RF", StringComparison.OrdinalIgnoreCase))
                    {
                        matched = true;
                        break;
                    }
                }
                if (!matched) return false;
            }
            else
            {
                try
                {
                    using (var proc = Process.GetProcessById(st.EnginePid))
                    {
                        var expectedName = Path.GetFileNameWithoutExtension(StreamPaths.EngineExeName);
                        if (!string.Equals(proc.ProcessName, expectedName, StringComparison.OrdinalIgnoreCase))
                            return false;
                    }
                }
                catch { return false; }
            }

            var recorded = StreamStatus.ParseIso(st.EngineStartedUtc);
            if (recorded != null)
            {
                DateTime actualUtc;
                if (Native.TryGetProcessStartUtc(st.EnginePid, out actualUtc))
                {
                    if (Math.Abs((actualUtc - recorded.Value).TotalSeconds) > 15.0) return false;
                }
            }
            return true;
        }

        /// <summary>Yêu cầu MainForm đang mở tự thoát êm (không hỏi xác nhận và không để lại icon ma) khi cài/nâng cấp/gỡ.</summary>
        public static void RequestMainExit(string appDir, int waitMs)
        {
            if (string.IsNullOrWhiteSpace(appDir)) return;
            var mainExe = Path.Combine(Path.GetFullPath(appDir.TrimEnd('\\', '/')), StreamPaths.ToolExeName);
            try
            {
                EventWaitHandle ev;
                if (EventWaitHandle.TryOpenExisting(InstanceLock.MainQuitEventName(appDir), out ev))
                {
                    using (ev) ev.Set();
                    long deadline = VnClock.MonoMs + Math.Max(500, waitMs);
                    while (VnClock.MonoMs < deadline)
                    {
                        var procs = FindByExePath(mainExe);
                        bool any = procs.Count > 0;
                        foreach (var pr in procs) pr.Dispose();
                        if (!any) return;
                        Thread.Sleep(150);
                    }
                }
            }
            catch { }
            CloseAll(mainExe, 1000);
        }

        /// <summary>Khởi động LiveEngine.exe của luồng (ẩn, không cửa sổ). Bỏ qua nếu đã chạy.</summary>
        public static bool StartEngine(StreamPaths p, out string error)
        {
            error = null;
            if (IsEngineRunning(p)) return true;
            var exe = p.EngineExe;
            if (!File.Exists(exe)) { error = "Không tìm thấy " + exe; return false; }
            try
            {
                var psi = new ProcessStartInfo(exe, "--dir " + Quote(p.Dir))
                {
                    WorkingDirectory = p.Dir,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using (var proc = Process.Start(psi))
                {
                    if (proc == null) { error = "Không khởi chạy được LiveEngine."; return false; }
                }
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

        public static List<Process> FindByExePath(string exePath)
        {
            var list = new List<Process>();
            if (string.IsNullOrEmpty(exePath)) return list;
            var name = Path.GetFileNameWithoutExtension(exePath);
            foreach (var proc in Process.GetProcessesByName(name))
            {
                try
                {
                    var f = Native.GetProcessImagePath(proc);
                    if (!string.IsNullOrEmpty(f) &&
                        (string.Equals(f, exePath, StringComparison.OrdinalIgnoreCase) ||
                         f.StartsWith(exePath + ".old", StringComparison.OrdinalIgnoreCase) ||
                         f.StartsWith(exePath + "~RF", StringComparison.OrdinalIgnoreCase)))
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

        /// <summary>Dừng chính xác tiến trình theo PID + StartTime + tên tiến trình (chống tái sử dụng PID).</summary>
        public static bool KillProcessIfMatch(int pid, long expectedStartTicks, string expectedProcessName)
        {
            if (pid <= 0) return false;
            try
            {
                using (var proc = Process.GetProcessById(pid))
                {
                    if (!string.IsNullOrEmpty(expectedProcessName) &&
                        !string.Equals(proc.ProcessName, expectedProcessName, StringComparison.OrdinalIgnoreCase))
                        return false;
                    if (expectedStartTicks > 0 &&
                        Math.Abs(proc.StartTime.ToUniversalTime().Ticks - expectedStartTicks) > TimeSpan.TicksPerSecond * 2)
                        return false;
                    proc.Kill();
                    proc.WaitForExit(5000);
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Dọn các file tạm/cũ (*.old-*, *.install-*.tmp, ffprobe.exe, LiveView.exe, LiveTool.exe, *.pdb) trong thư mục chương trình.</summary>
        public static void CleanOldBinaries(string dir)
        {
            try
            {
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
                foreach (var pat in new[] { "*.old-*", "*~RF*.TMP", "*.install-*.tmp", "*.pdb", "ffprobe.exe", "LiveView.exe", "LiveTool.exe" })
                    foreach (var old in Directory.GetFiles(dir, pat))
                    {
                        try { File.SetAttributes(old, FileAttributes.Normal); File.Delete(old); } catch { }
                    }
            }
            catch { }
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

        public static string FormatBitrate(double kbps)
        {
            if (kbps <= 0) return "–";
            if (kbps >= 10000) return (kbps / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + " Mbps";
            return kbps.ToString("0", CultureInfo.InvariantCulture) + " kbps";
        }

        /// <summary>Đặt tham số dòng lệnh Windows an toàn.</summary>
        public static string Quote(string arg)
        {
            if (string.IsNullOrEmpty(arg)) return "\"\"";
            if (arg.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return arg;
            var sb = new StringBuilder("\"");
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
