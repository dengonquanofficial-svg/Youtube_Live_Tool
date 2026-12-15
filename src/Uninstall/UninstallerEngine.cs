using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Microsoft.Win32;
using LiveTool.Core;
using LiveTool.Manager;

namespace LiveTool.Uninstall
{
    public sealed class UninstallSummary
    {
        public string AppDir;
        public string DataDir;
        public int StreamCount;
        public int RunningCount;
        public int VideoCount;
        public long TotalDataBytes;
        public bool ServiceInstalled;
    }

    public sealed class UninstallResult
    {
        public List<string> LockedDataFiles = new List<string>();
        public string SelfDeleteExePath;
        public string SelfDeleteAppDir;
        public bool NeedsSelfDelete { get { return !string.IsNullOrEmpty(SelfDeleteExePath); } }
    }

    public static class UninstallerEngine
    {
        public const string UninstallRegKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\YoutubeLiveTool";

        public static UninstallSummary Inspect(string appDir, string dataOverride = null)
        {
            appDir = Path.GetFullPath(appDir.TrimEnd('\\', '/'));
            var ic = InstallConfig.Load(appDir);
            var dataDir = !string.IsNullOrWhiteSpace(dataOverride)
                ? Path.GetFullPath(dataOverride.TrimEnd('\\', '/'))
                : (ic != null && !string.IsNullOrWhiteSpace(ic.DataDir) ? Path.GetFullPath(ic.DataDir.TrimEnd('\\', '/')) : "");

            var sum = new UninstallSummary
            {
                AppDir = appDir,
                DataDir = dataDir
            };

            if (!string.IsNullOrEmpty(dataDir) && Directory.Exists(dataDir))
            {
                sum.ServiceInstalled = ServiceManager.IsInstalled(dataDir);
                foreach (var entry in StreamRepository.Scan(appDir, dataDir))
                {
                    sum.StreamCount++;
                    if (entry.EngineAlive || (entry.Config != null && entry.Config.RunMode != RunModes.Stopped))
                        sum.RunningCount++;
                    int vc; long bytes;
                    StreamRemover.Summarize(entry.Paths, out vc, out bytes);
                    sum.VideoCount += vc;
                    sum.TotalDataBytes += bytes;
                }
            }
            return sum;
        }

        static string NormalizeDirPath(string path)
        {
            var p = (path ?? "").Trim();
            if (p.Length == 0) return "";
            var t = p.TrimEnd('\\', '/');
            if (t.Length == 2 && char.IsLetter(t[0]) && t[1] == ':') return t + "\\";
            return Path.GetFullPath(t.Length > 0 ? t : p).TrimEnd('\\', '/');
        }

        static bool IsSafeDataDirToDelete(string dataDir)
        {
            if (string.IsNullOrWhiteSpace(dataDir)) return false;
            string full;
            try { full = Path.GetFullPath(dataDir).TrimEnd('\\', '/'); }
            catch { return false; }
            string root = (Path.GetPathRoot(full) ?? "").TrimEnd('\\', '/');
            if (string.Equals(full, root, StringComparison.OrdinalIgnoreCase)) return false;

            var protectedFolders = new[]
            {
                Environment.SpecialFolder.Windows,
                Environment.SpecialFolder.System,
                Environment.SpecialFolder.ProgramFiles,
                Environment.SpecialFolder.ProgramFilesX86,
                Environment.SpecialFolder.UserProfile,
                Environment.SpecialFolder.DesktopDirectory,
                Environment.SpecialFolder.LocalApplicationData,
                Environment.SpecialFolder.ApplicationData
            };
            foreach (var sf in protectedFolders)
            {
                try
                {
                    var p = Environment.GetFolderPath(sf);
                    if (string.IsNullOrEmpty(p)) continue;
                    if (string.Equals(full, Path.GetFullPath(p).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                        return false;
                }
                catch { }
            }
            return true;
        }

        public static UninstallResult Execute(string appDir, string dataDir, bool deleteData, bool unregisterWindows, bool scheduleSelfDelete, Action<string> report)
        {
            var result = new UninstallResult();
            appDir = NormalizeDirPath(appDir);
            if (!string.IsNullOrWhiteSpace(dataDir))
                dataDir = NormalizeDirPath(dataDir);

            if (report != null) report("Đang đóng giao diện Youtube Live Tool...");
            ProcessUtil.RequestMainExit(appDir, 4000);

            if (!string.IsNullOrEmpty(dataDir))
            {
                if (ServiceManager.IsInstalled(dataDir))
                {
                    if (report != null) report("Đang gỡ Windows Service...");
                    ServiceManager.DisableService(null, appDir, dataDir, false);
                }

                if (report != null) report("Đang tắt tác vụ tự phục hồi...");
                try { Recovery.Disable(dataDir); } catch { }

                foreach (var proc in ProcessUtil.FindByExePath(Path.Combine(appDir, StreamPaths.WatchdogExeName)))
                {
                    using (proc) { try { proc.Kill(); proc.WaitForExit(3000); } catch { } }
                }

                if (Directory.Exists(dataDir))
                {
                    if (report != null) report("Đang dừng toàn bộ luồng đang phát...");
                    StopAllStreams(appDir, dataDir);
                }
            }

            // Dừng mọi LiveEngine còn sót đang chạy từ appDir.
            foreach (var proc in ProcessUtil.FindByExePath(Path.Combine(appDir, StreamPaths.EngineExeName)))
            {
                using (proc) { try { proc.Kill(); proc.WaitForExit(3000); } catch { } }
            }

            if (unregisterWindows)
            {
                if (report != null) report("Đang xoá shortcut và thông tin gỡ cài đặt...");
                try { Shortcuts.Remove(Shortcuts.DesktopPath); } catch { }
                try { Shortcuts.Remove(Shortcuts.StartMenuPath); } catch { }
                try { Shortcuts.Remove(Shortcuts.StartMenuUninstallPath); } catch { }
                try { Shortcuts.RemoveStartMenuFolderIfEmpty(); } catch { }
                try { Shortcuts.Remove(Shortcuts.LegacyStartMenuPath); } catch { }
                try { Shortcuts.Remove(Shortcuts.LegacyStartMenuUninstallPath); } catch { }
                try { Registry.CurrentUser.DeleteSubKeyTree(UninstallRegKey, false); } catch { }
            }

            if (deleteData && !string.IsNullOrEmpty(dataDir) && Directory.Exists(dataDir))
            {
                if (!IsSafeDataDirToDelete(dataDir))
                {
                    result.LockedDataFiles.Add("Bỏ qua xoá thư mục không an toàn: " + dataDir);
                }
                else
                {
                    if (report != null) report("Đang xoá thư mục dữ liệu (" + dataDir + ")...");
                    result.LockedDataFiles = DeleteTreeWithRetry(dataDir);
                }
            }

            if (report != null) report("Đang xoá thư mục chương trình...");
            var currentExe = Path.GetFullPath(System.Reflection.Assembly.GetExecutingAssembly().Location);
            bool runningInsideAppDir = currentExe.StartsWith(appDir + "\\", StringComparison.OrdinalIgnoreCase);

            if (!runningInsideAppDir)
            {
                DeleteTreeWithRetry(appDir);
                TryRemoveEmptyParent(appDir);
            }
            else
            {
                if (Directory.Exists(appDir))
                {
                    foreach (var f in Directory.GetFiles(appDir, "*", SearchOption.AllDirectories))
                    {
                        if (string.Equals(Path.GetFullPath(f), currentExe, StringComparison.OrdinalIgnoreCase)) continue;
                        try { File.SetAttributes(f, FileAttributes.Normal); File.Delete(f); } catch { }
                    }
                    foreach (var d in Directory.GetDirectories(appDir))
                    {
                        try { Directory.Delete(d, true); } catch { }
                    }
                }
                result.SelfDeleteExePath = currentExe;
                result.SelfDeleteAppDir = appDir;
                if (scheduleSelfDelete)
                    ScheduleSelfDelete(currentExe, appDir);
            }
            return result;
        }

        static void StopAllStreams(string appDir, string dataDir)
        {
            var entries = StreamRepository.Scan(appDir, dataDir);
            var active = new List<StreamEntry>();
            foreach (var e in entries)
            {
                if (e.Config != null && e.Config.RunMode != RunModes.Stopped)
                {
                    e.Config.RunMode = RunModes.Stopped;
                    try { e.Config.Save(e.Paths); } catch { }
                }
                if (e.EngineAlive) active.Add(e);
            }

            long deadline = VnClock.MonoMs + 15000;
            while (VnClock.MonoMs < deadline)
            {
                bool any = false;
                foreach (var e in active)
                {
                    if (ProcessUtil.IsEngineRunning(e.Paths)) { any = true; break; }
                }
                if (!any) break;
                Thread.Sleep(250);
            }

            foreach (var e in active)
            {
                if (!ProcessUtil.IsEngineRunning(e.Paths)) continue;
                var st = JsonFile.Read(e.Paths.StatusFile, StreamStatus.FromDict);
                if (st != null && st.EnginePid > 0)
                    ProcessUtil.KillProcessIfMatch(st.EnginePid, 0, Path.GetFileNameWithoutExtension(StreamPaths.EngineExeName));
                if (st != null && st.FfmpegPid > 0)
                    ProcessUtil.KillProcessIfMatch(st.FfmpegPid, st.FfmpegStartTicks, "ffmpeg");
            }
        }

        static List<string> DeleteTreeWithRetry(string dir)
        {
            var remaining = new List<string>();
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return remaining;
            for (int i = 0; i < 6; i++)
            {
                try
                {
                    if (!Directory.Exists(dir)) return remaining;
                    foreach (var f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                        try { File.SetAttributes(f, FileAttributes.Normal); } catch { }
                    Directory.Delete(dir, true);
                    return remaining;
                }
                catch { Thread.Sleep(400); }
            }
            try
            {
                if (Directory.Exists(dir))
                {
                    foreach (var f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                    {
                        try { File.SetAttributes(f, FileAttributes.Normal); File.Delete(f); }
                        catch { remaining.Add(f); }
                    }
                    var subDirs = new List<string>(Directory.GetDirectories(dir, "*", SearchOption.AllDirectories));
                    subDirs.Sort((a, b) => b.Length.CompareTo(a.Length));
                    foreach (var d in subDirs)
                        try { Directory.Delete(d, false); } catch { }
                    if (remaining.Count == 0)
                    {
                        try { Directory.Delete(dir, false); }
                        catch { remaining.Add(dir); }
                    }
                }
            }
            catch { remaining.Add(dir); }
            return remaining;
        }

        static void TryRemoveEmptyParent(string appDir)
        {
            try
            {
                var parent = Path.GetDirectoryName(appDir);
                if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent) &&
                    string.Equals(Path.GetFileName(parent), "YoutubeLiveTool", StringComparison.OrdinalIgnoreCase) &&
                    Directory.GetFileSystemEntries(parent).Length == 0)
                {
                    Directory.Delete(parent, false);
                }
            }
            catch { }
        }

        public static void ScheduleSelfDelete(string exePath, string appDir)
        {
            try
            {
                var cleanExe = Path.GetFullPath(exePath);
                var cleanApp = Path.GetFullPath(appDir.TrimEnd('\\', '/'));
                var parent = Path.GetDirectoryName(cleanApp);
                bool cleanParent = !string.IsNullOrEmpty(parent) &&
                    string.Equals(Path.GetFileName(parent), "YoutubeLiveTool", StringComparison.OrdinalIgnoreCase);

                string rmParent = cleanParent ? " & rmdir \"%YLT_PARENT%\" 2>nul" : "";
                string cmd = "/d /c for /l %i in (1,1,60) do @(ping -n 2 127.0.0.1 >nul & del /f /q \"%YLT_EXE%\" 2>nul & rmdir /s /q \"%YLT_APP%\" 2>nul" +
                             rmParent + " & if not exist \"%YLT_APP%\" exit)";
                var psi = new ProcessStartInfo("cmd.exe", cmd)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
                };
                psi.EnvironmentVariables["YLT_EXE"] = cleanExe;
                psi.EnvironmentVariables["YLT_APP"] = cleanApp;
                psi.EnvironmentVariables["YLT_PARENT"] = cleanParent ? parent : "";
                using (Process.Start(psi)) { }
            }
            catch { }
        }
    }
}
