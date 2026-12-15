using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using LiveTool.Core;

namespace LiveTool.Watchdog
{
    public static class WatchdogCore
    {
        public static string ResolveDataDir(string appDir, string explicitDataDir)
        {
            if (!string.IsNullOrWhiteSpace(explicitDataDir))
                return Path.GetFullPath(explicitDataDir.TrimEnd('\\', '/'));
            var ic = InstallConfig.Load(appDir);
            if (ic != null && !string.IsNullOrWhiteSpace(ic.DataDir))
                return Path.GetFullPath(ic.DataDir.TrimEnd('\\', '/'));
            return Path.GetFullPath(appDir.TrimEnd('\\', '/'));
        }

        public static int EnsureAll(string appDir, string dataDir, bool doHousekeeping = true)
        {
            if (doHousekeeping) ProcessUtil.CleanOldBinaries(appDir);
            var log = new RotatingLog(RootPaths.LogsDirOf(dataDir), "watchdog");
            if (doHousekeeping)
            {
                try { RootSettings.Load(dataDir).ApplyLogLimits(log); log.Prune(); } catch { }
            }

            var streamsDir = RootPaths.StreamsDirOf(dataDir);
            if (!Directory.Exists(streamsDir)) return 0;

            int started = 0;
            var nowVn = VnClock.Now;
            foreach (var d in Directory.GetDirectories(streamsDir).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                if (Path.GetFileName(d).StartsWith(".")) continue;
                var sp = new StreamPaths(d, appDir);

                if (File.Exists(sp.ForceStopFile))
                {
                    try { File.Delete(sp.ForceStopFile); } catch { }
                    ForceKillStream(sp, log);
                    continue;
                }

                var cfg = StreamConfig.Load(sp);
                if (cfg == null || cfg.RunMode == RunModes.Stopped) continue;
                if (cfg.Schedule.IsFinished(nowVn))
                {
                    if (ProcessUtil.IsEngineRunning(sp)) continue;
                    try { cfg.RunMode = RunModes.Stopped; cfg.Save(sp); } catch { }
                    continue;
                }
                if (ProcessUtil.IsEngineRunning(sp)) continue;

                string err;
                if (ProcessUtil.StartEngine(sp, out err))
                {
                    started++;
                    log.Warn("Engine của luồng \"" + sp.Name + "\" không chạy (chế độ " + cfg.RunMode + "), đã bật lại.");
                }
                else
                {
                    log.Error("Không bật lại được luồng \"" + sp.Name + "\": " + err);
                }
            }
            return started;
        }

        static void ForceKillStream(StreamPaths sp, RotatingLog log)
        {
            var st = JsonFile.Read(sp.StatusFile, StreamStatus.FromDict);
            if (st != null && st.EnginePid > 0)
                ProcessUtil.KillProcessIfMatch(st.EnginePid, 0, Path.GetFileNameWithoutExtension(StreamPaths.EngineExeName));
            if (st != null && st.FfmpegPid > 0)
                ProcessUtil.KillProcessIfMatch(st.FfmpegPid, st.FfmpegStartTicks, "ffmpeg");
            try
            {
                if (File.Exists(sp.FfmpegPidFile))
                {
                    var parts = File.ReadAllText(sp.FfmpegPidFile).Trim().Split(';');
                    int fpid; long fticks;
                    if (parts.Length == 2 && int.TryParse(parts[0], out fpid) && long.TryParse(parts[1], out fticks))
                        ProcessUtil.KillProcessIfMatch(fpid, fticks, "ffmpeg");
                }
            }
            catch { }
            log.Warn("Đã thực hiện dừng cưỡng bức luồng \"" + sp.Name + "\" theo yêu cầu giao diện.");
        }

        public static bool IsAdmin()
        {
            using (var id = WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }

        public static string BuildServiceBinPath(string appDir, string dataDir)
        {
            var exe = Path.Combine(appDir.TrimEnd('\\', '/'), StreamPaths.WatchdogExeName);
            var cleanData = Path.GetFullPath(dataDir).TrimEnd('\\', '/');
            if (cleanData.Length == 2 && cleanData[1] == ':') cleanData += "\\";
            return ProcessUtil.Quote(exe) + " --service --data " + ProcessUtil.Quote(cleanData);
        }

        public static void InstallService(string appDir, string dataDir, string ownerSidString)
        {
            if (!IsAdmin()) throw new UnauthorizedAccessException("Cần quyền Administrator để cài đặt Windows Service.");
            var ownerSid = !string.IsNullOrWhiteSpace(ownerSidString)
                ? new SecurityIdentifier(ownerSidString.Trim())
                : AclUtil.CurrentUserSid();

            AclUtil.LockDataDirForService(dataDir, ownerSid);
            AclUtil.GrantSystemReadExecute(appDir);

            var svcName = RootPaths.ServiceNameOf(dataDir);
            StopAndDeleteIfExists(svcName);

            var binPath = BuildServiceBinPath(appDir, dataDir);
            var dispName = "Youtube Live Tool Watchdog (" + StreamPaths.HashOf(dataDir).Substring(0, 6) + ")";
            string output;
            int code = RunSc("create " + ProcessUtil.Quote(svcName) +
                             " binPath= " + ProcessUtil.Quote(binPath) +
                             " start= auto DisplayName= " + ProcessUtil.Quote(dispName), out output);
            if (code != 0) throw new Exception("Không tạo được Windows Service: " + output);

            RunSc("description " + ProcessUtil.Quote(svcName) + " " +
                  ProcessUtil.Quote("Tự động khởi động và giám sát các luồng phát Youtube Live Tool (giờ VN UTC+7)."), out output);
            RunSc("failure " + ProcessUtil.Quote(svcName) + " reset= 86400 actions= restart/5000/restart/10000/restart/30000", out output);

            code = RunSc("start " + ProcessUtil.Quote(svcName), out output);
            if (code != 0) throw new Exception("Đã tạo Service nhưng không khởi chạy được: " + output);
        }

        public static void UninstallService(string dataDir)
        {
            if (!IsAdmin()) throw new UnauthorizedAccessException("Cần quyền Administrator để gỡ Windows Service.");
            var svcName = RootPaths.ServiceNameOf(dataDir);
            StopAndDeleteIfExists(svcName);
        }

        static void StopAndDeleteIfExists(string svcName)
        {
            try
            {
                using (var sc = new ServiceController(svcName))
                {
                    ServiceControllerStatus st;
                    try { st = sc.Status; }
                    catch (InvalidOperationException) { return; }

                    if (st != ServiceControllerStatus.Stopped && st != ServiceControllerStatus.StopPending)
                    {
                        try { sc.Stop(); } catch { }
                    }
                    try { sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(15)); } catch { }
                }
            }
            catch { }

            string output;
            RunSc("delete " + ProcessUtil.Quote(svcName), out output);
            for (int i = 0; i < 20; i++)
            {
                try
                {
                    using (var sc = new ServiceController(svcName))
                    {
                        var _ = sc.Status;
                    }
                    Thread.Sleep(250);
                }
                catch { break; }
            }
        }

        static int RunSc(string args, out string output)
        {
            var psi = new ProcessStartInfo("sc.exe", args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.Default,
                StandardErrorEncoding = Encoding.Default
            };
            using (var p = Process.Start(psi))
            {
                var o = p.StandardOutput.ReadToEndAsync();
                var e = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(20000)) { try { p.Kill(); } catch { } output = "sc.exe không phản hồi"; return -1; }
                output = (o.Result + " " + e.Result).Trim();
                return p.ExitCode;
            }
        }
    }
}
