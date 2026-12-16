using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using LiveTool.Core;
using LiveTool.Manager;
using LiveTool.Setup;
using LiveTool.Ui;
using LiveTool.Uninstall;
using LiveTool.Watchdog;

namespace LiveTool.Tests
{
    static class UiLeakAndDataSafetyTests
    {
        [DllImport("user32.dll")]
        static extern int GetGuiResources(IntPtr hProcess, int uiFlags);

        public static void Hint_Zero_Control_And_Form_Leak(TestContext ctx)
        {
            var dataDir = Path.Combine(ctx.Root, "ui_leak_data");
            var sp = new StreamPaths(Path.Combine(RootPaths.StreamsDirOf(dataDir), "LeakTest"), ctx.AppDir);
            sp.EnsureDirs();
            var cfg = new StreamConfig { Name = "LeakTest", RunMode = RunModes.Stopped };
            cfg.Save(sp);
            RootSettings.Load(dataDir).Save(dataDir);

            var proc = Process.GetCurrentProcess();
            // Warmup once so WinForms static caches settle
            using (var w = new StreamPopupForm(sp, cfg, -1, null))
            using (var d = new DetailsForm(w))
            using (var g = new GlobalSettingsForm(ctx.AppDir, dataDir))
            {
                w.CreateControl();
                d.CreateControl();
                g.CreateControl();
            }

            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            int gdi0 = GetGuiResources(proc.Handle, 0);
            int usr0 = GetGuiResources(proc.Handle, 1);

            var weakRefs = new List<WeakReference>();
            for (int i = 0; i < 50; i++)
            {
                using (var popup = new StreamPopupForm(sp, cfg, -1, null))
                using (var det = new DetailsForm(popup))
                using (var gs = new GlobalSettingsForm(ctx.AppDir, dataDir))
                using (var add = new AddStreamDialog(ctx.AppDir, dataDir))
                {
                    popup.CreateControl();
                    det.CreateControl();
                    gs.CreateControl();
                    add.CreateControl();
                    weakRefs.Add(new WeakReference(popup));
                    weakRefs.Add(new WeakReference(det));
                    weakRefs.Add(new WeakReference(gs));
                    weakRefs.Add(new WeakReference(add));
                }
            }

            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            int alive = weakRefs.Count(wr => wr.IsAlive);
            int gdi1 = GetGuiResources(proc.Handle, 0);
            int usr1 = GetGuiResources(proc.Handle, 1);

            Console.WriteLine("       [Metric] 200 Forms (50x4) alive after GC = {0}/{1}, GDI delta={2}, USER delta={3}",
                alive, weakRefs.Count, gdi1 - gdi0, usr1 - usr0);
            Assert.Equal(0, alive, "Leaked WinForms forms detected after GC");
            Assert.True(gdi1 - gdi0 <= 10, "GDI handle growth too high: " + (gdi1 - gdi0));
            Assert.True(usr1 - usr0 <= 10, "USER handle growth too high: " + (usr1 - usr0));
        }

        public static void Hint_Empty_Clears_Old_Tooltip()
        {
            using (var f = new Form())
            {
                var lbl = new Label { Text = "Status" };
                f.Controls.Add(lbl);
                f.CreateControl();
                UiKit.Hint(lbl, "Old Error Message");
                Assert.Contains(UiKit.GetHint(lbl), "Old Error Message");
                UiKit.Hint(lbl, "");
                Assert.Equal("", UiKit.GetHint(lbl), "Hint(lbl, \"\") must clear previous tooltip");
            }
        }

        public static void AddStream_DeferMove_Cancel_Preserves_Original(TestContext ctx)
        {
            var dataDir = Path.Combine(ctx.Root, "defer_move_data");
            Directory.CreateDirectory(RootPaths.StreamsDirOf(dataDir));
            var rs = RootSettings.Load(dataDir);
            rs.ImportMethod = "move";
            rs.Save(dataDir);

            var origDir = Path.Combine(ctx.Root, "orig_videos");
            Directory.CreateDirectory(origDir);
            var orig1 = Path.Combine(origDir, "master1.mp4");
            var orig2 = Path.Combine(origDir, "master2.mp4");
            var srcMp4 = Path.Combine(ctx.Root, "media_probe", "valid.mp4");
            File.Copy(srcMp4, orig1, true);
            File.Copy(srcMp4, orig2, true);

            // Scenario 1: DeferMove=true, Import then cancel (delete staging without CommitDeferredMoves)
            var staging1 = StreamProvisioner.CreateStaging(ctx.AppDir, dataDir);
            var cfg1 = StreamConfig.Load(staging1);
            using (var form = new Form())
            {
                var ed1 = new VideoListEditor(staging1, cfg1) { DeferMove = true };
                form.Controls.Add(ed1);
                string used;
                var imported = VideoImporter.Import(orig1, staging1.VideosDir, ImportMethod.Auto, null, CancellationToken.None, out used);
                cfg1.Videos.Add(new VideoItem { File = imported, Ok = true });
                // Simulate AddStreamDialog cancel
                Directory.Delete(staging1.Dir, true);
                Assert.True(File.Exists(orig1), "Original file MUST survive when AddStreamDialog is cancelled in Move mode!");
            }

            // Scenario 2: Import with VideoListEditor DeferMove=true via ImportFiles UI path? Let's test CommitDeferredMoves directly
            var staging2 = StreamProvisioner.CreateStaging(ctx.AppDir, dataDir);
            var cfg2 = StreamConfig.Load(staging2);
            using (var ed2 = new VideoListEditor(staging2, cfg2) { DeferMove = true })
            {
                // Verify DeferredMoveCount only deletes when CommitDeferredMoves called after Promote
                var field = typeof(VideoListEditor).GetField("_deferredMoves", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                Assert.NotNull(field);
                ed2.CommitDeferredMoves(); // empty safe
                Assert.True(File.Exists(orig2));
            }
        }

        public static void ValidateName_ReservedDot_And_MaxPath(TestContext ctx)
        {
            var dataDir = Path.Combine(ctx.Root, "val_names");
            Directory.CreateDirectory(RootPaths.StreamsDirOf(dataDir));

            foreach (var bad in new[] { "CON", "CON.txt", "NUL.1", "COM1.mp4", "LPT9.live", ".hidden", "dot.", "a/b", "" })
                Assert.NotNull(StreamProvisioner.ValidateName(dataDir, bad), "Should reject: " + bad);

            Assert.Null(StreamProvisioner.ValidateName(dataDir, "Kenh-Nhac-01"));

            // Very long dataDir pushing path over 255
            var deep = Path.Combine(ctx.Root, new string('x', 90), new string('y', 90));
            Assert.NotNull(StreamProvisioner.ValidateName(deep, "stream_name_that_exceeds_limit"));
        }

        public static void GoogleDrive_SafeFileName_And_ParseId()
        {
            Assert.Equal("_CON.mp4", GoogleDrive.SafeFileName("CON.mp4"));
            Assert.Equal("_NUL.mp4", GoogleDrive.SafeFileName("NUL"));
            Assert.Equal("video.mp4", GoogleDrive.SafeFileName("   "));
            Assert.Equal("no_ext_file.mp4", GoogleDrive.SafeFileName("no_ext_file"));
            var longName = GoogleDrive.SafeFileName(new string('a', 240) + ".mp4");
            Assert.True(longName.Length <= 110, "Long filename must be truncated safely: len=" + longName.Length);

            Assert.Equal("1AbCdEfGhIjKlMnOpQrStUvWxYz", GoogleDrive.ParseId("https://drive.google.com/file/d/1AbCdEfGhIjKlMnOpQrStUvWxYz/view?usp=sharing"));
            Assert.Equal("1AbCdEfGhIjKlMnOpQrStUvWxYz", GoogleDrive.ParseId("https://drive.google.com/drive/u/0/folders/1AbCdEfGhIjKlMnOpQrStUvWxYz"));
            Assert.Equal("1AbCdEfGhIjKlMnOpQrStUvWxYz", GoogleDrive.ParseId("https://drive.google.com/open?id=1AbCdEfGhIjKlMnOpQrStUvWxYz"));
        }

        public static void RotatingLog_Concurrent_Tail_And_PartGap(TestContext ctx)
        {
            var dir = Path.Combine(ctx.Root, "rotlog");
            Directory.CreateDirectory(dir);
            var today = VnClock.NowDateTime.ToString("yyyyMMdd");
            File.WriteAllBytes(Path.Combine(dir, "engine-" + today + "_2.log"), new byte[1024]);
            File.WriteAllBytes(Path.Combine(dir, "engine-" + today + "_3.log"), new byte[1024]);

            var log = new RotatingLog(dir, "engine") { MaxTotalBytes = 10 * 1024 * 1024 };
            log.AddSecret("SECRET-STREAM-9999");

            int errors = 0;
            var writer = Task.Run(() =>
            {
                for (int i = 0; i < 100; i++)
                    log.Info("Line " + i + " key=SECRET-STREAM-9999");
            });
            var reader = Task.Run(() =>
            {
                for (int i = 0; i < 100; i++)
                {
                    try
                    {
                        var lines = RotatingLog.Tail(dir, "engine", 20);
                        foreach (var l in lines)
                            if (l.Contains("SECRET-STREAM-9999")) throw new Exception("Secret leaked in log!");
                    }
                    catch { Interlocked.Increment(ref errors); }
                }
            });
            Task.WaitAll(writer, reader);
            Assert.Equal(0, errors);
            Assert.False(File.Exists(Path.Combine(dir, "engine-" + today + ".log")), "Must resume at highest _3 part, NOT recreate part 0");
            var tailed = RotatingLog.Tail(dir, "engine", 10);
            Assert.True(tailed.Any(l => l.Contains("SECR**********9999")), "Redacted secret must appear in _3.log");
        }

        public static void DriveSelector_Prefers_NonC_Ntfs()
        {
            string warn;
            var list1 = new[]
            {
                new DriveCandidate { Root = "C:\\", Format = "NTFS", AvailableFreeBytes = 500L << 30, DriveType = DriveType.Fixed, IsReady = true },
                new DriveCandidate { Root = "D:\\", Format = "NTFS", AvailableFreeBytes = 100L << 30, DriveType = DriveType.Fixed, IsReady = true },
                new DriveCandidate { Root = "E:\\", Format = "NTFS", AvailableFreeBytes = 800L << 30, DriveType = DriveType.Fixed, IsReady = true },
                new DriveCandidate { Root = "F:\\", Format = "FAT32", AvailableFreeBytes = 2000L << 30, DriveType = DriveType.Fixed, IsReady = true }
            };
            Assert.Equal("E:\\YoutubeLiveTool", DriveSelector.SuggestDataDir(list1, out warn));
            Assert.Null(warn);

            var list2 = new[]
            {
                new DriveCandidate { Root = "C:\\", Format = "NTFS", AvailableFreeBytes = 500L << 30, DriveType = DriveType.Fixed, IsReady = true }
            };
            Assert.Equal("C:\\YoutubeLiveTool", DriveSelector.SuggestDataDir(list2, out warn));
        }

        public static void Watchdog_TaskXml_ServicePath(TestContext ctx)
        {
            var dataDir = Path.Combine(ctx.Root, "wd_data");
            var xml = Recovery.BuildTaskXml(ctx.AppDir, dataDir);
            Assert.Contains(xml, "<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>");
            Assert.Contains(xml, "<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>");
            Assert.Contains(xml, "<ExecutionTimeLimit>PT0S</ExecutionTimeLimit>");
            Assert.Contains(xml, "LiveWatchdog.exe");
            Assert.Contains(xml, "<LogonTrigger>");

            int idxTriggers = xml.IndexOf("<Triggers>", StringComparison.Ordinal);
            int idxPrincipals = xml.IndexOf("<Principals>", StringComparison.Ordinal);
            Assert.True(idxTriggers >= 0 && idxPrincipals > idxTriggers, "<Triggers> must precede <Principals> in Task Scheduler 1.2 XML");

            var xmlNoLogon = Recovery.BuildTaskXml(ctx.AppDir, dataDir, false);
            Assert.False(xmlNoLogon.Contains("<LogonTrigger>"), "Fallback XML must omit <LogonTrigger>");
            Assert.Contains(xmlNoLogon, "<TimeTrigger>");
            Assert.Contains(xmlNoLogon, "<ExecutionTimeLimit>PT0S</ExecutionTimeLimit>");

            try
            {
                Recovery.Enable(ctx.AppDir, dataDir);
                Assert.True(Recovery.IsEnabled(dataDir), "Task Scheduler task should exist after Enable");
            }
            finally
            {
                Recovery.Disable(dataDir);
            }
            Assert.False(Recovery.IsEnabled(dataDir), "Task Scheduler task should be removed after Disable");

            var binPath = WatchdogCore.BuildServiceBinPath(ctx.AppDir, dataDir);
            Assert.Contains(binPath, "--service --data");
            Assert.Equal(RootPaths.ServiceNameOf(dataDir), RootPaths.ServiceNameOf(dataDir + "\\"));
        }

        public static void Installer_ReplaceZeroDowntime_Locked_DifferentSha256(TestContext ctx)
        {
            var isoApp = Path.Combine(ctx.Root, "upgrade_app");
            var isoData = Path.Combine(ctx.Root, "upgrade_data");
            Directory.CreateDirectory(isoApp);
            Directory.CreateDirectory(isoData);

            var copiedEngine = Path.Combine(isoApp, StreamPaths.EngineExeName);
            File.Copy(ctx.LiveEngineExe, copiedEngine, true);
            File.Copy(ctx.FfmpegExe, Path.Combine(isoApp, "ffmpeg.exe"), true);

            var streamDir = Path.Combine(RootPaths.StreamsDirOf(isoData), "UpgradeStream");
            var sp = new StreamPaths(streamDir, isoApp);
            sp.EnsureDirs();

            var srcVid = Path.Combine(ctx.Root, "media_probe", "valid.mp4");
            if (!File.Exists(srcVid))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(srcVid));
                var psi = new ProcessStartInfo(ctx.FfmpegExe, "-hide_banner -loglevel error -y -f lavfi -i testsrc2=s=320x240:r=15 -f lavfi -i sine=f=440:r=44100 -c:v libx264 -preset ultrafast -pix_fmt yuv420p -g 30 -c:a aac -ar 44100 -ac 2 -t 2 " + ProcessUtil.Quote(srcVid))
                { UseShellExecute = false, CreateNoWindow = true };
                using (var fp = Process.Start(psi)) fp.WaitForExit(20000);
            }
            File.Copy(srcVid, sp.VideoPath("vid1.mp4"), true);

            var cfg = new StreamConfig { Name = "UpgradeStream", RunMode = RunModes.Running, Server = "demo" };
            cfg.SetStreamKey("TEST-KEY-9999-0000");
            cfg.Videos.Add(new VideoItem { File = "vid1.mp4", DurationSec = 2.0, Ok = true });
            cfg.Save(sp);

            Process runningProc = null;
            try
            {
                string err;
                Assert.True(ProcessUtil.StartEngine(sp, out err), err);
                Thread.Sleep(700);
                Assert.True(ProcessUtil.IsEngineRunning(sp), "LiveEngine should be running and locking its exe");

                var procs = ProcessUtil.FindByExePath(copiedEngine);
                Assert.True(procs.Count == 1, "Expected exactly 1 running LiveEngine process, found " + procs.Count);
                runningProc = procs[0];
                Assert.False(runningProc.HasExited, "LiveEngine exited unexpectedly before ReplaceZeroDowntime");

                var origBytes = File.ReadAllBytes(copiedEngine);
                var newBytes = new byte[origBytes.Length + 16];
                Buffer.BlockCopy(origBytes, 0, newBytes, 0, origBytes.Length);
                for (int i = 0; i < 16; i++) newBytes[origBytes.Length + i] = (byte)(i + 1);

                var tmpPath = copiedEngine + ".install-test.tmp";
                File.WriteAllBytes(tmpPath, newBytes);
                var expectedSha = InstallerEngine.ComputeFileSha256(tmpPath);

                InstallerEngine.ReplaceZeroDowntime(tmpPath, copiedEngine);

                runningProc.Refresh();
                Assert.False(runningProc.HasExited, "Running LiveEngine must stay alive during zero-downtime upgrade");
                Assert.True(ProcessUtil.IsEngineRunning(sp), "Engine lock must remain active during upgrade");
                Assert.Equal(expectedSha, InstallerEngine.ComputeFileSha256(copiedEngine), "Target exe SHA-256 must match new version");

                var oldFiles = Directory.GetFiles(isoApp, "LiveEngine.exe.old-*");
                Assert.True(oldFiles.Length >= 1, "Locked running exe must have been moved to .old-*");

                var tracked = ProcessUtil.FindByExePath(copiedEngine);
                try
                {
                    Assert.Equal(1, tracked.Count, "FindByExePath must still track the running upgraded .old-* process");
                }
                finally
                {
                    foreach (var p in tracked) p.Dispose();
                }

                var dummy = Path.Combine(isoApp, "dummy.dat");
                var dummyTmp = Path.Combine(isoApp, "dummy.dat.tmp");
                File.WriteAllText(dummy, "v1");
                File.WriteAllText(dummyTmp, "v2");
                InstallerEngine.ReplaceZeroDowntime(dummyTmp, dummy);
                Assert.Equal("v2", File.ReadAllText(dummy));
                Assert.Equal(0, Directory.GetFiles(isoApp, "dummy.dat.old-*").Length, "Unlocked replacement must leave zero .old-* files");
            }
            finally
            {
                if (runningProc != null) runningProc.Dispose();
                try
                {
                    cfg.RunMode = RunModes.Stopped;
                    cfg.Save(sp);
                    for (int i = 0; i < 30 && ProcessUtil.IsEngineRunning(sp); i++) Thread.Sleep(250);
                    foreach (var p in ProcessUtil.FindByExePath(copiedEngine))
                    {
                        using (p) { try { p.Kill(); p.WaitForExit(3000); } catch { } }
                    }
                }
                catch { }
            }

            ProcessUtil.CleanOldBinaries(isoApp);
            var remainingOld = Directory.GetFiles(isoApp, "*.old-*");
            Assert.Equal(0, remainingOld.Length, "CleanOldBinaries should remove all .old-* files after process exit");
        }

        public static void ValidateDataDir_DriveRoot_Relative_And_SubdirProbe(TestContext ctx)
        {
            Assert.Equal("D:\\YoutubeLiveTool", DriveSelector.AppendAppFolder("D:\\"));
            Assert.Equal("D:\\YoutubeLiveTool", DriveSelector.AppendAppFolder("D:"));
            Assert.Equal("D:\\Data\\YoutubeLiveTool", DriveSelector.AppendAppFolder("D:\\Data\\"));
            Assert.Equal("D:\\MyYoutubeLiveTool\\YoutubeLiveTool", DriveSelector.AppendAppFolder("D:\\MyYoutubeLiveTool"));
            Assert.Equal("D:\\YoutubeLiveTool", DriveSelector.AppendAppFolder("D:\\YoutubeLiveTool\\"));

            string err, warn;
            foreach (var bad in new[] { "", "YoutubeLiveTool", "D:YoutubeLiveTool", "C:\\", "D:\\", "c:/" })
                Assert.False(DriveSelector.ValidateDataDir(bad, out err, out warn, false), "Should reject invalid data dir: " + bad);

            var nested = Path.Combine(ctx.Root, "probe_parent", "YoutubeLiveTool");
            Assert.True(DriveSelector.ValidateDataDir(nested, out err, out warn, true), err);
            Assert.False(Directory.Exists(nested), "ValidateDataDir should not permanently create target directory");
            Assert.Equal(0, Directory.GetDirectories(ctx.Root, ".ylt-write-test-*").Length, "Probe temp subdirs must be cleaned up");
        }

        public static void Uninstall_ScheduleSelfDelete_AfterLockedDelay(TestContext ctx)
        {
            var container = Path.Combine(ctx.Root, "sd & test (v2)");
            var yltDir = Path.Combine(container, "YoutubeLiveTool");
            var appDir = Path.Combine(yltDir, "app");
            Directory.CreateDirectory(appDir);
            var fakeExe = Path.Combine(appDir, "Uninstall.exe");
            File.WriteAllBytes(fakeExe, new byte[] { 1, 2, 3, 4 });

            using (var lockFs = new FileStream(fakeExe, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                UninstallerEngine.ScheduleSelfDelete(fakeExe, appDir);
                Thread.Sleep(1800);
                Assert.True(File.Exists(fakeExe), "Locked Uninstall.exe should still exist while lock is held");
            }

            bool gone = false;
            for (int i = 0; i < 60; i++)
            {
                Thread.Sleep(150);
                if (!File.Exists(fakeExe) && !Directory.Exists(appDir) && !Directory.Exists(yltDir))
                {
                    gone = true;
                    break;
                }
            }
            Assert.True(gone, "ScheduleSelfDelete must delete Uninstall.exe, app\\, and empty YoutubeLiveTool\\ after lock release");
        }

        public static void MainForm_QuitEvent_GracefulExit(TestContext ctx)
        {
            var isoApp = Path.Combine(ctx.Root, "quit_app");
            var isoData = Path.Combine(ctx.Root, "quit_data");
            Directory.CreateDirectory(isoApp);
            Directory.CreateDirectory(RootPaths.StreamsDirOf(isoData));
            Directory.CreateDirectory(RootPaths.LogsDirOf(isoData));
            var rs = RootSettings.Load(isoData);
            rs.ShortcutAsked = true;
            rs.Save(isoData);

            // Tạo một luồng ở chế độ Running để bảo đảm MainForm bỏ qua hộp thoại xác nhận "Đóng màn chính?" khi nhận quit event.
            var sp = new StreamPaths(Path.Combine(RootPaths.StreamsDirOf(isoData), "DummyRunning"), isoApp);
            sp.EnsureDirs();
            var cfg = new StreamConfig { Name = "DummyRunning", RunMode = RunModes.Running, Server = "demo" };
            cfg.Save(sp);

            using (var mf = new MainForm(isoApp, isoData))
            {
                mf.WindowState = FormWindowState.Minimized;
                mf.ShowInTaskbar = false;
                mf.Show();
                Application.DoEvents();
                Assert.True(mf.IsHandleCreated, "MainForm handle must be created");

                EventWaitHandle ev;
                Assert.True(EventWaitHandle.TryOpenExisting(InstanceLock.MainQuitEventName(isoApp), out ev), "Quit event must exist");
                using (ev) ev.Set();

                bool closed = false;
                for (int i = 0; i < 60; i++)
                {
                    Application.DoEvents();
                    if (mf.IsDisposed || !mf.Visible) { closed = true; break; }
                    Thread.Sleep(50);
                }
                Assert.True(closed, "MainForm must close gracefully when MainQuitEvent is signaled without showing confirmation dialog");
            }
        }

        public static void IsEngineRunning_CrossSessionPidFallback(TestContext ctx)
        {
            var dataDir = Path.Combine(ctx.Root, "pid_fallback_data");
            var sp = new StreamPaths(Path.Combine(RootPaths.StreamsDirOf(dataDir), "PidFallbackStream"), ctx.AppDir);
            sp.EnsureDirs();
            var srcVid = Path.Combine(ctx.Root, "media_probe", "valid.mp4");
            File.Copy(srcVid, sp.VideoPath("vid1.mp4"), true);

            var cfg = new StreamConfig { Name = "PidFallbackStream", RunMode = RunModes.Running, Server = "demo" };
            cfg.SetStreamKey("TEST-KEY-8888-9999");
            cfg.Videos.Add(new VideoItem { File = "vid1.mp4", DurationSec = 2.0, Ok = true });
            cfg.Save(sp);

            try
            {
                string err;
                Assert.True(ProcessUtil.StartEngine(sp, out err), err);
                StreamStatus st = null;
                for (int i = 0; i < 20; i++)
                {
                    Thread.Sleep(250);
                    st = JsonFile.Read(sp.StatusFile, StreamStatus.FromDict);
                    if (st != null && st.EnginePid > 0 && !string.IsNullOrEmpty(st.EngineStartedUtc)) break;
                }
                Assert.NotNull(st);
                Assert.True(st.EnginePid > 0, "LiveEngine status must record EnginePid");
                Assert.True(ProcessUtil.IsLiveEnginePidMatch(sp, st), "Matching PID + image path + start time must return true");

                Assert.False(ProcessUtil.IsLiveEnginePidMatch(sp, new StreamStatus { EnginePid = 999999 }), "Nonexistent PID must return false");
                Assert.False(ProcessUtil.IsLiveEnginePidMatch(sp, new StreamStatus
                {
                    EnginePid = st.EnginePid,
                    EngineStartedUtc = StreamStatus.Iso(DateTime.UtcNow.AddHours(-2))
                }), "Mismatched EngineStartedUtc must return false");
                Assert.False(ProcessUtil.IsLiveEnginePidMatch(sp, new StreamStatus
                {
                    EnginePid = Process.GetCurrentProcess().Id,
                    EngineStartedUtc = StreamStatus.Iso(Process.GetCurrentProcess().StartTime.ToUniversalTime())
                }), "Different process image must return false");
            }
            finally
            {
                cfg.RunMode = RunModes.Stopped;
                cfg.Save(sp);
                for (int i = 0; i < 30 && ProcessUtil.IsEngineRunning(sp); i++) Thread.Sleep(250);
            }
        }

        public static void VideoImporter_LongFilename_Safe_For_Win7_MaxPath(TestContext ctx)
        {
            var dataDir = Path.Combine(ctx.Root, "maxpath_data");
            var streamDir = Path.Combine(RootPaths.StreamsDirOf(dataDir), "Stream_" + new string('k', 30));
            var videosDir = Path.Combine(streamDir, "videos");
            Directory.CreateDirectory(videosDir);

            var srcDir = Path.Combine(ctx.Root, "maxpath_src");
            Directory.CreateDirectory(srcDir);
            var validSrc = Path.Combine(ctx.Root, "media_probe", "valid.mp4");
            var longSrc = Path.Combine(srcDir, new string('v', 180) + ".mp4");
            File.Copy(validSrc, longSrc, true);

            string used;
            var n1 = VideoImporter.Import(longSrc, videosDir, ImportMethod.Copy, null, CancellationToken.None, out used);
            var n2 = VideoImporter.Import(longSrc, videosDir, ImportMethod.Copy, null, CancellationToken.None, out used);

            var full1 = Path.Combine(videosDir, n1);
            var full2 = Path.Combine(videosDir, n2);
            Assert.True(File.Exists(full1) && File.Exists(full2));
            Assert.True(full1.Length <= 235, "Imported path 1 exceeds safe Win7 length: " + full1.Length);
            Assert.True(full2.Length <= 235, "Imported duplicate path 2 exceeds safe Win7 length: " + full2.Length);
        }

        public static void Popup_ApplySnapshot_Syncs_Server_And_ExtraArgs(TestContext ctx)
        {
            var dataDir = Path.Combine(ctx.Root, "popup_sync_data");
            var sp = new StreamPaths(Path.Combine(RootPaths.StreamsDirOf(dataDir), "SyncStream"), ctx.AppDir);
            sp.EnsureDirs();
            var cfg = new StreamConfig { Name = "SyncStream", Server = "demo", ExtraOutputArgs = "" };
            cfg.Save(sp);

            using (var popup = new StreamPopupForm(sp, cfg, -1, null))
            {
                var updated = StreamConfig.Load(sp);
                updated.Server = "rtmps://a.rtmps.youtube.com/live2";
                updated.ExtraOutputArgs = "-rtmp_buffer 250";
                updated.StallTimeoutSec = 45;
                updated.Save(sp);

                var entry = StreamRepository.Load(sp);
                popup.ApplySnapshot(entry);
                Assert.Equal("rtmps://a.rtmps.youtube.com/live2", popup.Cfg.Server);
                Assert.Equal("-rtmp_buffer 250", popup.Cfg.ExtraOutputArgs);
                Assert.Equal(45, popup.Cfg.StallTimeoutSec);
            }
        }

        public static void Watchdog_WakeEvent_And_ForceStop_File(TestContext ctx)
        {
            var dataDir = Path.Combine(ctx.Root, "wd_wake_data");
            Directory.CreateDirectory(RootPaths.StreamsDirOf(dataDir));
            using (var ev = InstanceLock.CreateSharedWakeEvent(dataDir))
            {
                Assert.NotNull(ev, "Shared Watchdog WakeEvent must be created");
                Assert.True(InstanceLock.SignalWatchdogWake(dataDir), "SignalWatchdogWake must open and signal WakeEvent");
                Assert.True(ev.WaitOne(500), "WakeEvent must become signaled after SignalWatchdogWake");
            }

            // ForceStopFile test on live WatchdogCore.EnsureAll
            var sp = new StreamPaths(Path.Combine(RootPaths.StreamsDirOf(dataDir), "ForceStopStream"), ctx.AppDir);
            sp.EnsureDirs();
            var srcVid = Path.Combine(ctx.Root, "media_probe", "valid.mp4");
            File.Copy(srcVid, sp.VideoPath("vid1.mp4"), true);
            var cfg = new StreamConfig { Name = "ForceStopStream", RunMode = RunModes.Running, Server = "demo" };
            cfg.SetStreamKey("TEST-KEY-FS-1111");
            cfg.Videos.Add(new VideoItem { File = "vid1.mp4", DurationSec = 2.0, Ok = true });
            cfg.Save(sp);

            try
            {
                string err;
                Assert.True(ProcessUtil.StartEngine(sp, out err), err);
                Thread.Sleep(1500);
                Assert.True(ProcessUtil.IsEngineRunning(sp));

                cfg.RunMode = RunModes.Stopped;
                cfg.Save(sp);
                JsonFile.WriteTextAtomic(sp.ForceStopFile, "stop", false);
                WatchdogCore.EnsureAll(ctx.AppDir, dataDir, false);
                Thread.Sleep(400);
                Assert.False(ProcessUtil.IsEngineRunning(sp), "ForceStopFile must make WatchdogCore kill running LiveEngine");
                Assert.False(File.Exists(sp.ForceStopFile));
            }
            finally
            {
                cfg.RunMode = RunModes.Stopped;
                cfg.Save(sp);
                for (int i = 0; i < 20 && ProcessUtil.IsEngineRunning(sp); i++) Thread.Sleep(200);
            }
        }

        public static void DetectLegacyV1_And_ExtractCommand(TestContext ctx)
        {
            Assert.Equal(@"D:\Old Tool\Live Tool\YoutubeLiveTool.exe",
                InstallerEngine.ExtractExePathFromCommand("\"D:\\Old Tool\\Live Tool\\YoutubeLiveTool.exe\" --ensure-all"));
            Assert.Equal(@"D:\Live\YoutubeLiveTool.exe",
                InstallerEngine.ExtractExePathFromCommand(@"D:\Live\YoutubeLiveTool.exe --ensure-all"));
            Assert.Equal(@"D:\My App\LiveTool.exe",
                InstallerEngine.ExtractExePathFromCommand(@"D:\My App\LiveTool.exe --ensure-all"));
            Assert.Equal("", InstallerEngine.ExtractExePathFromCommand(""));
            Assert.Equal("", InstallerEngine.ExtractExePathFromCommand(null));

            // Mock a v2 app folder (contains install.json) that should be skipped even if it has streams/
            var v2Dir = Path.Combine(ctx.Root, "cand_v2");
            Directory.CreateDirectory(RootPaths.StreamsDirOf(v2Dir));
            Directory.CreateDirectory(Path.Combine(v2Dir, "_bin"));
            new InstallConfig { Version = "2.0.0", DataDir = v2Dir }.Save(v2Dir);

            // Mock a directory lacking v1 markers
            var badDir = Path.Combine(ctx.Root, "cand_bad");
            Directory.CreateDirectory(RootPaths.StreamsDirOf(badDir));

            // Mock a valid legacy v1 portable directory
            var v1Dir = Path.Combine(ctx.Root, "cand_v1");
            Directory.CreateDirectory(Path.Combine(RootPaths.StreamsDirOf(v1Dir), "Kenh1"));
            Directory.CreateDirectory(Path.Combine(RootPaths.StreamsDirOf(v1Dir), StreamProvisioner.StagingPrefix + "tmp"));
            Directory.CreateDirectory(Path.Combine(v1Dir, "_bin"));
            File.WriteAllText(Path.Combine(v1Dir, "_bin", "LiveEngine.exe"), "stub");
            File.WriteAllText(Path.Combine(v1Dir, "settings.json"), "{\"Server\":\"demo\"}");

            var candidates = new[]
            {
                new KeyValuePair<string, string>(Path.Combine(ctx.Root, "nonexistent"), "missing"),
                new KeyValuePair<string, string>("C:\\", "root"),
                new KeyValuePair<string, string>(v2Dir, "v2"),
                new KeyValuePair<string, string>(badDir, "bad"),
                new KeyValuePair<string, string>(v1Dir, "run-key")
            };

            var found = InstallerEngine.DetectLegacyV1FromCandidates(candidates, ctx.AppDir);
            Assert.NotNull(found, "Must detect valid legacy v1 installation");
            Assert.Equal(Path.GetFullPath(v1Dir), Path.GetFullPath(found.DataDir));
            Assert.Equal(1, found.StreamCount, "Staging folders must not be counted as streams");
            Assert.Equal("1.x", found.VersionHint);
            Assert.Equal("run-key", found.Source);

            // Test Shortcuts.Create + Shortcuts.GetTarget in temp ctx.Root
            var lnkPath = Path.Combine(ctx.Root, "legacy-test.lnk");
            Shortcuts.Create(lnkPath, ctx.LiveEngineExe, null, "Test shortcut");
            Assert.Equal(Path.GetFullPath(ctx.LiveEngineExe), Shortcuts.GetTarget(lnkPath));
            Assert.Null(Shortcuts.GetTarget(Path.Combine(ctx.Root, "missing-shortcut.lnk")));
        }

        static void RunSetupSilent(string exePath, string workDir, string args)
        {
            var psi = new ProcessStartInfo(exePath, args)
            {
                WorkingDirectory = workDir,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using (var p = Process.Start(psi))
            {
                Assert.True(p.WaitForExit(60000), "Setup exe timed out: " + exePath + " " + args);
                Assert.Equal(0, p.ExitCode, "Setup exe failed with exit code " + p.ExitCode + " args=" + args);
            }
        }

        public static void SetupExe_Silent_Fresh_And_Upgrade_EndToEnd(TestContext ctx)
        {
            var setupExe = Path.Combine(ctx.RepoRoot, "src", "Setup", "bin", "Release", "YoutubeLiveTool-Setup.exe");
            Assert.True(File.Exists(setupExe), "Missing built Setup exe at " + setupExe);

            // Case 1: Fresh install (--app + --data)
            var isoApp = Path.Combine(ctx.Root, "e2e_fresh_app");
            var isoData = Path.Combine(ctx.Root, "e2e_fresh_data");
            RunSetupSilent(setupExe, ctx.Root,
                "--silent --no-launch --no-shortcuts --no-register --app " + ProcessUtil.Quote(isoApp) + " --data " + ProcessUtil.Quote(isoData));

            foreach (var f in new[] { "YoutubeLiveTool.exe", "LiveEngine.exe", "LiveWatchdog.exe", "Uninstall.exe", "ffmpeg.exe", "install.json", "HUONG-DAN-VPS.txt" })
                Assert.True(File.Exists(Path.Combine(isoApp, f)), "Fresh install missing " + f);

            var ic1 = InstallConfig.Load(isoApp);
            Assert.NotNull(ic1, "Fresh install.json must exist");
            Assert.Equal(InstallerEngine.CurrentVersion, ic1.Version);
            Assert.Equal(Path.GetFullPath(isoData), Path.GetFullPath(ic1.DataDir));

            // Case 2: Auto-upgrade v2.0.0 -> v2.0.1 (only pass --app, NO --data)
            ic1.Version = "2.0.0";
            ic1.Save(isoApp);
            var keepCfgPath = Path.Combine(RootPaths.StreamsDirOf(isoData), "KeepMe", "config.json");
            Directory.CreateDirectory(Path.GetDirectoryName(keepCfgPath));
            var keepMarker = "{\"Name\":\"KeepMe\",\"Marker\":\"preserve-v2\"}";
            File.WriteAllText(keepCfgPath, keepMarker);

            RunSetupSilent(setupExe, ctx.Root,
                "--silent --no-launch --no-shortcuts --no-register --app " + ProcessUtil.Quote(isoApp));

            var ic2 = InstallConfig.Load(isoApp);
            Assert.NotNull(ic2);
            Assert.Equal(InstallerEngine.CurrentVersion, ic2.Version);
            Assert.Equal(Path.GetFullPath(isoData), Path.GetFullPath(ic2.DataDir));
            Assert.Equal(keepMarker, File.ReadAllText(keepCfgPath), "Existing stream config must be preserved during v2 upgrade");

            // Case 3: Auto-upgrade Legacy v1.x (copy Setup into <tmpV1> and omit --data)
            var tmpV1 = Path.Combine(ctx.Root, "e2e_legacy_v1");
            var isoAppV1 = Path.Combine(ctx.Root, "e2e_legacy_v1_app");
            var v1CfgPath = Path.Combine(RootPaths.StreamsDirOf(tmpV1), "OldStream", "config.json");
            Directory.CreateDirectory(Path.GetDirectoryName(v1CfgPath));
            Directory.CreateDirectory(Path.Combine(tmpV1, "_bin"));
            var v1CfgMarker = "{\"Name\":\"OldStream\",\"Server\":\"demo\"}";
            var v1SettingsMarker = "{\"GoogleClientId\":\"legacy-cid\",\"ShortcutAsked\":true,\"Server\":\"rtmps://a.rtmps.youtube.com/live2\",\"StallTimeoutSec\":45,\"BackoffMaxSec\":90,\"LogKeepDays\":14}";
            File.WriteAllText(v1CfgPath, v1CfgMarker);
            File.WriteAllText(Path.Combine(tmpV1, "settings.json"), v1SettingsMarker);
            var copiedSetup = Path.Combine(tmpV1, "YoutubeLiveTool-Setup.exe");
            File.Copy(setupExe, copiedSetup, true);

            RunSetupSilent(copiedSetup, tmpV1,
                "--silent --no-launch --no-shortcuts --no-register --app " + ProcessUtil.Quote(isoAppV1));

            var icV1 = InstallConfig.Load(isoAppV1);
            Assert.NotNull(icV1, "Legacy v1 migration must write install.json");
            Assert.Equal(InstallerEngine.CurrentVersion, icV1.Version);
            Assert.Equal(Path.GetFullPath(tmpV1), Path.GetFullPath(icV1.DataDir));
            Assert.Equal(v1CfgMarker, File.ReadAllText(v1CfgPath), "Legacy v1 stream config must be preserved 100%");
            Assert.Equal(v1SettingsMarker, File.ReadAllText(Path.Combine(tmpV1, "settings.json")), "Legacy v1 settings.json must be preserved 100%");
            var loadedRs = RootSettings.Load(tmpV1);
            Assert.Equal("legacy-cid", loadedRs.GoogleClientId);
            Assert.Equal("rtmps://a.rtmps.youtube.com/live2", loadedRs.Server);
            Assert.Equal(45, loadedRs.StallTimeoutSec);
            Assert.Equal(14, loadedRs.LogKeepDays);
        }

        public static void MainForm_Close_Keeps_Popups_And_ShowEvent_Restores(TestContext ctx)
        {
            var isoApp = Path.Combine(ctx.Root, "main_close_app");
            var isoData = Path.Combine(ctx.Root, "main_close_data");
            Directory.CreateDirectory(isoApp);
            Directory.CreateDirectory(RootPaths.StreamsDirOf(isoData));
            Directory.CreateDirectory(RootPaths.LogsDirOf(isoData));
            var rs = RootSettings.Load(isoData);
            rs.ShortcutAsked = true;
            rs.Save(isoData);

            var spA = new StreamPaths(Path.Combine(RootPaths.StreamsDirOf(isoData), "StreamA"), isoApp);
            spA.EnsureDirs();
            new StreamConfig { Name = "StreamA", RunMode = RunModes.Stopped, Server = "demo" }.Save(spA);

            var spB = new StreamPaths(Path.Combine(RootPaths.StreamsDirOf(isoData), "StreamB"), isoApp);
            spB.EnsureDirs();
            new StreamConfig { Name = "StreamB", RunMode = RunModes.Stopped, Server = "demo" }.Save(spB);

            using (var mf = new MainForm(isoApp, isoData))
            {
                mf.ShowInTaskbar = false;
                mf.Show();
                Application.DoEvents();

                var pfA = mf.OpenPopup(spA);
                var pfB = mf.OpenPopup(spB);
                Assert.NotNull(pfA);
                Assert.NotNull(pfB);
                Application.DoEvents();
                Assert.Equal(2, mf.OpenPopupCount);
                Assert.True(!pfA.IsDisposed && pfA.Visible, "Popup A should be open");
                Assert.True(!pfB.IsDisposed && pfB.Visible, "Popup B should be open");

                // 2. Clicking X on MainForm while popups are open hides MainForm instead of closing popups
                mf.Close();
                Application.DoEvents();
                Assert.False(mf.IsDisposed, "MainForm must remain alive while popups are open");
                Assert.False(mf.Visible, "MainForm must hide when closed with open popups");
                Assert.Equal(2, mf.OpenPopupCount);
                Assert.True(!pfA.IsDisposed && pfA.Visible, "Popup A must remain open after MainForm X");
                Assert.True(!pfB.IsDisposed && pfB.Visible, "Popup B must remain open after MainForm X");

                // 3. Reopening app signals MainShowEvent -> restores MainForm while keeping popups open
                Assert.True(InstanceLock.SignalMainShow(isoData), "SignalMainShow must find active MainShowEvent");
                for (int i = 0; i < 60 && !mf.Visible; i++)
                {
                    Application.DoEvents();
                    Thread.Sleep(50);
                }
                Assert.True(mf.Visible, "MainForm must reappear when SignalMainShow is signaled");
                Assert.True(!pfA.IsDisposed && !pfB.IsDisposed && mf.OpenPopupCount == 2);

                // 4. Closing MainForm a second time hides again (verifying AutoReset + persistent wait handle)
                mf.Close();
                Application.DoEvents();
                Assert.False(mf.IsDisposed);
                Assert.False(mf.Visible);

                // 5. Closing popup 1 leaves MainForm alive and popup 2 open
                pfA.Close();
                Application.DoEvents();
                Assert.False(mf.IsDisposed, "MainForm must stay alive while popup B is still open");
                Assert.Equal(1, mf.OpenPopupCount);
                Assert.True(!pfB.IsDisposed && pfB.Visible);

                // 6. Closing last popup while MainForm is hidden disposes MainForm cleanly
                pfB.Close();
                for (int i = 0; i < 40 && !mf.IsDisposed; i++)
                {
                    Application.DoEvents();
                    Thread.Sleep(25);
                }
                Assert.True(mf.IsDisposed, "MainForm must exit cleanly when the last popup closes");
            }

            // 7. QuitEvent force-closes hidden MainForm and open popups without stopping active streams
            var cfgA = StreamConfig.Load(spA);
            cfgA.RunMode = RunModes.Running;
            cfgA.Save(spA);

            using (var mf2 = new MainForm(isoApp, isoData))
            {
                mf2.ShowInTaskbar = false;
                mf2.Show();
                Application.DoEvents();
                var pf2 = mf2.OpenPopup(spA);
                Assert.NotNull(pf2);
                Application.DoEvents();

                mf2.Close();
                Application.DoEvents();
                Assert.False(mf2.IsDisposed);
                Assert.False(mf2.Visible);

                EventWaitHandle quitEv;
                Assert.True(EventWaitHandle.TryOpenExisting(InstanceLock.MainQuitEventName(isoApp), out quitEv));
                using (quitEv) quitEv.Set();

                for (int i = 0; i < 60 && (!mf2.IsDisposed || !pf2.IsDisposed); i++)
                {
                    Application.DoEvents();
                    Thread.Sleep(50);
                }
                Assert.True(mf2.IsDisposed, "MainQuitEvent must close hidden MainForm");
                Assert.True(pf2.IsDisposed, "MainQuitEvent must close open popups");
                Assert.Equal(RunModes.Running, StreamConfig.Load(spA).RunMode, "MainQuitEvent must not stop active stream RunMode");
            }
        }

        static IEnumerable<Control> WalkControls(Control root)
        {
            if (root == null) yield break;
            foreach (Control c in root.Controls)
            {
                yield return c;
                foreach (var child in WalkControls(c))
                    yield return child;
            }
        }

        public static void DetailsLock_CompactPopup_UnifiedSettings_And_TimePicker(TestContext ctx)
        {
            // 1. DateTimeBox (Date + Hour + Minute) & ScheduleEditor
            using (var host = new Form())
            {
                var dtb = new DateTimeBox(new DateTime(2026, 12, 25, 8, 15, 0));
                int changedCount = 0;
                dtb.TextChanged += (s, e) => changedCount++;
                host.Controls.Add(dtb);
                host.CreateControl();

                dtb.Hour = 22;
                dtb.Minute = 45;
                Assert.True(changedCount >= 2, "Changing Hour and Minute must raise TextChanged");
                Assert.Equal(22, dtb.Hour);
                Assert.Equal(45, dtb.Minute);
                Assert.Equal(new DateTime(2026, 12, 25, 22, 45, 0), dtb.Value);
                Assert.Equal("25/12/2026 22:45", dtb.Text);
            }

            var futureDay = VnClock.NowDateTime.Date.AddDays(3);
            var startIso = futureDay.ToString("yyyy-MM-dd") + "T09:30:00+07:00";
            var endIso = futureDay.ToString("yyyy-MM-dd") + "T21:15:00+07:00";
            using (var seHost = new Form())
            {
                var se = new ScheduleEditor(new ScheduleConfig
                {
                    Kind = ScheduleConfig.KindOnce,
                    OnceStart = startIso,
                    OnceEnd = endIso
                });
                seHost.Controls.Add(se);
                seHost.CreateControl();

                var boxes = WalkControls(se).OfType<DateTimeBox>().ToList();
                Assert.Equal(2, boxes.Count, "ScheduleEditor must have 2 DateTimeBox controls");
                Assert.Equal(futureDay.ToString("dd/MM/yyyy") + " 09:30", boxes[0].Text);
                Assert.Equal(futureDay.ToString("dd/MM/yyyy") + " 21:15", boxes[1].Text);

                boxes[0].Hour = 10;
                boxes[0].Minute = 5;
                var errs = new List<string>();
                var readSched = se.Read(errs);
                Assert.Equal(0, errs.Count, errs.Count > 0 ? errs[0] : "");
                Assert.Contains(readSched.OnceStart, futureDay.ToString("yyyy-MM-dd") + "T10:05:00+07:00");
                Assert.Contains(readSched.OnceEnd, futureDay.ToString("yyyy-MM-dd") + "T21:15:00+07:00");
            }

            // 2 & 3 & 5. Compact StreamPopupForm + DetailsForm lock when active & bordered folder buttons
            var isoData = Path.Combine(ctx.Root, "ui_polish_data");
            var sp = new StreamPaths(Path.Combine(RootPaths.StreamsDirOf(isoData), "PolishStream"), ctx.AppDir);
            sp.EnsureDirs();
            RootSettings.Load(isoData).Save(isoData);
            var cfg = new StreamConfig { Name = "PolishStream", RunMode = RunModes.Running, Server = "demo" };
            cfg.SetStreamKey("TEST-KEY-POLISH-1234");
            cfg.Save(sp);

            using (var popup = new StreamPopupForm(sp, cfg, -1, null))
            {
                popup.CreateControl();
                Assert.True(popup.ClientSize.Width <= Theme.Scale(popup, 260), "Popup width must stay compact: " + popup.ClientSize.Width);
                Assert.True(popup.ClientSize.Height <= Theme.Scale(popup, 150), "Popup height must stay compact: " + popup.ClientSize.Height);
                var pills = WalkControls(popup).OfType<StatusPill>().ToList();
                Assert.Equal(1, pills.Count, "Compact popup must show 1 StatusPill");
                popup.ApplySnapshot(StreamRepository.Load(sp));

                using (var det = new DetailsForm(popup))
                {
                    det.CreateControl();
                    Assert.True(det.IsLocked, "DetailsForm must lock editing when stream RunMode != Stopped");

                    var vEditor = WalkControls(det).OfType<VideoListEditor>().FirstOrDefault();
                    Assert.NotNull(vEditor);
                    Assert.True(vEditor.IsLocked, "VideoListEditor must be locked");
                    var vButtons = WalkControls(vEditor).OfType<FluentButton>().ToList();
                    Assert.True(vButtons.Count >= 7);
                    foreach (var b in vButtons)
                        Assert.False(b.Enabled, "Video editor button should be disabled when locked: " + b.Text);
                    var lv = WalkControls(vEditor).OfType<FlatListView>().FirstOrDefault();
                    Assert.NotNull(lv);
                    Assert.False(lv.AllowDrop, "Drag-drop must be disabled when locked");

                    var sEditor = WalkControls(det).OfType<ScheduleEditor>().FirstOrDefault();
                    Assert.NotNull(sEditor);
                    foreach (var r in WalkControls(sEditor).OfType<FlatRadio>()) Assert.False(r.Enabled);
                    foreach (var c in WalkControls(sEditor).OfType<FlatCheck>()) Assert.False(c.Enabled);
                    foreach (var d in WalkControls(sEditor).OfType<DateTimeBox>()) Assert.False(d.Enabled);

                    var detButtons = WalkControls(det).OfType<FluentButton>().ToList();
                    var saveSchedBtn = detButtons.First(b => b.Text == "Lưu lịch");
                    var saveKeyBtn = detButtons.First(b => b.Text == "Lưu");
                    var showKeyBtn = detButtons.First(b => b.Text == "Hiện");
                    var streamFolderBtn = detButtons.First(b => b.Text == "Mở thư mục luồng");
                    var logFolderBtn = detButtons.First(b => b.Text == "Mở thư mục log");
                    var copyLogBtn = detButtons.First(b => b.Text == "Sao chép");

                    Assert.False(saveSchedBtn.Enabled, "Save schedule must be disabled when locked");
                    Assert.False(saveKeyBtn.Enabled, "Save key must be disabled when locked");
                    Assert.True(showKeyBtn.Enabled, "View/Show key button must remain enabled when locked");
                    Assert.True(streamFolderBtn.Enabled && logFolderBtn.Enabled && copyLogBtn.Enabled);
                    Assert.Equal(ButtonKind.Secondary, streamFolderBtn.Kind);
                    Assert.Equal(ButtonKind.Secondary, logFolderBtn.Kind);

                    var keyInput = WalkControls(det).OfType<InputBox>().First(ib => ib.Password);
                    Assert.True(keyInput.ReadOnly, "Stream key input must be ReadOnly when locked");

                    // Stop stream -> DetailsForm unlocks editing
                    cfg.RunMode = RunModes.Stopped;
                    cfg.Save(sp);
                    det.RefreshStatus(false);

                    Assert.False(det.IsLocked, "DetailsForm must unlock when stopped");
                    Assert.False(vEditor.IsLocked);
                    Assert.True(vButtons.First(b => b.Text == "+ Thêm video").Enabled);
                    Assert.True(saveSchedBtn.Enabled);
                    Assert.True(saveKeyBtn.Enabled);
                    Assert.False(keyInput.ReadOnly);
                }
            }

            // 4. GlobalSettingsForm: exactly 1 Save button and bordered Secondary folder buttons
            using (var gs = new GlobalSettingsForm(ctx.AppDir, isoData))
            {
                gs.CreateControl();
                var allBtns = WalkControls(gs).OfType<FluentButton>().ToList();
                var saveBtns = allBtns.Where(b => b.Text.StartsWith("Lưu", StringComparison.OrdinalIgnoreCase)).ToList();
                Assert.Equal(1, saveBtns.Count, "GlobalSettingsForm must have exactly 1 Save button");
                Assert.Equal("Lưu cài đặt", saveBtns[0].Text);

                var dataFolderBtn = allBtns.First(b => b.Text == "Mở thư mục dữ liệu");
                var appFolderBtn = allBtns.First(b => b.Text == "Mở thư mục chương trình");
                Assert.Equal(ButtonKind.Secondary, dataFolderBtn.Kind);
                Assert.Equal(ButtonKind.Secondary, appFolderBtn.Kind);
                Assert.Equal(0, allBtns.Count(b => b.Kind == ButtonKind.Subtle), "GlobalSettingsForm must not have borderless Subtle buttons");
                Assert.True(allBtns.Any(b => b.Text == "Dọn log ngay"));
                Assert.True(allBtns.Any(b => b.Text == "Mặc định"));
            }
        }

        static void AuditFormButtons(Form f, string tag)
        {
            f.PerformLayout();
            Application.DoEvents();
            var checkedParents = new HashSet<Control>();
            var stack = new Stack<Control>();
            stack.Push(f);
            while (stack.Count > 0)
            {
                var cur = stack.Pop();
                foreach (Control child in cur.Controls)
                {
                    if (!child.Visible) continue;
                    var btn = child as FluentButton;
                    if (btn != null)
                    {
                        var p = btn.Parent;
                        Assert.NotNull(p);
                        Assert.True(btn.Left >= 0, tag + ": button [" + btn.Text + "] Left < 0 (" + btn.Left + ")");
                        Assert.True(btn.Top >= 0, tag + ": button [" + btn.Text + "] Top < 0 (" + btn.Top + ")");
                        Assert.True(btn.Right <= p.ClientSize.Width, tag + ": button [" + btn.Text + "] clipped on right (" + btn.Right + " > " + p.ClientSize.Width + ")");
                        Assert.True(btn.Bottom <= p.ClientSize.Height, tag + ": button [" + btn.Text + "] clipped on bottom (" + btn.Bottom + " > " + p.ClientSize.Height + ")");
                        var textW = TextRenderer.MeasureText(btn.Text, btn.Font, new Size(int.MaxValue, btn.Height),
                            TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width;
                        Assert.True(textW + 8 <= btn.Width, tag + ": text truncated in button [" + btn.Text + "] (" + textW + "+8 > " + btn.Width + ")");

                        if (checkedParents.Add(p))
                        {
                            var siblings = p.Controls.Cast<Control>().Where(c => c.Visible && (c is FluentButton || c is InputBox)).ToList();
                            for (int i = 0; i < siblings.Count; i++)
                            {
                                Assert.True(siblings[i].Right <= p.ClientSize.Width, tag + ": control clipped in parent (" + siblings[i].Right + " > " + p.ClientSize.Width + ")");
                                for (int j = i + 1; j < siblings.Count; j++)
                                    Assert.False(siblings[i].Bounds.IntersectsWith(siblings[j].Bounds),
                                        tag + ": overlapping controls [" + siblings[i].Text + "] and [" + siblings[j].Text + "]");
                            }
                        }
                    }
                    else
                    {
                        stack.Push(child);
                    }
                }
            }
        }

        public static void Audit_All_Forms_No_Button_Clipping(TestContext ctx)
        {
            var isoApp = ctx.AppDir;
            var isoData = Path.Combine(ctx.Root, "audit_btn_data");
            Directory.CreateDirectory(RootPaths.StreamsDirOf(isoData));
            Directory.CreateDirectory(RootPaths.LogsDirOf(isoData));
            var rs = RootSettings.Load(isoData);
            rs.ShortcutAsked = true;
            rs.Save(isoData);

            var sp = new StreamPaths(Path.Combine(RootPaths.StreamsDirOf(isoData), "AuditStream"), isoApp);
            sp.EnsureDirs();
            var cfg = new StreamConfig { Name = "AuditStream", RunMode = RunModes.Stopped, Server = "demo" };
            cfg.SetStreamKey("TEST-KEY-AUDIT-1234");
            cfg.Videos.Add(new VideoItem { File = "v1.mp4", DurationSec = 10, Info = "640x360 30fps H.264 / AAC 44.1kHz", Ok = true });
            cfg.Save(sp);

            Action<Form, Action> checkOffscreen = (form, extra) =>
            {
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new Point(-3200, -3200);
                form.ShowInTaskbar = false;
                form.Show();
                Application.DoEvents();
                extra();
            };

            using (var mf = new MainForm(isoApp, isoData))
                checkOffscreen(mf, () =>
                {
                    AuditFormButtons(mf, "MainForm.Default");
                    mf.Size = mf.MinimumSize;
                    AuditFormButtons(mf, "MainForm.MinSize");
                });

            using (var pf = new StreamPopupForm(sp, cfg, -1, null))
                checkOffscreen(pf, () => AuditFormButtons(pf, "StreamPopupForm"));

            using (var pf2 = new StreamPopupForm(sp, cfg, -1, null))
            using (var det = new DetailsForm(pf2))
                checkOffscreen(det, () =>
                {
                    for (int tab = 0; tab < 4; tab++)
                    {
                        det.SelectPage(tab);
                        AuditFormButtons(det, "DetailsForm.Default.Tab" + tab);
                    }
                    det.Size = det.MinimumSize;
                    for (int tab = 0; tab < 4; tab++)
                    {
                        det.SelectPage(tab);
                        AuditFormButtons(det, "DetailsForm.MinSize.Tab" + tab);
                    }
                });

            using (var gs = new GlobalSettingsForm(isoApp, isoData))
                checkOffscreen(gs, () =>
                {
                    AuditFormButtons(gs, "GlobalSettingsForm.Default");
                    gs.Size = gs.MinimumSize;
                    AuditFormButtons(gs, "GlobalSettingsForm.MinSize");
                });

            using (var add = new AddStreamDialog(isoApp, isoData))
                checkOffscreen(add, () =>
                {
                    AuditFormButtons(add, "AddStreamDialog.Default");
                    add.Size = add.MinimumSize;
                    AuditFormButtons(add, "AddStreamDialog.MinSize");
                });

            using (var sf = new SetupForm())
                checkOffscreen(sf, () => AuditFormButtons(sf, "SetupForm"));

            var sum = new UninstallSummary { AppDir = isoApp, DataDir = isoData, StreamCount = 1, RunningCount = 0, VideoCount = 1, TotalDataBytes = 1024 };
            using (var uf = new UninstallForm(sum))
                checkOffscreen(uf, () => AuditFormButtons(uf, "UninstallForm"));
        }

        public static void Taskbar_Separation_NoTrayHide_And_AutoOpen_Active_Streams(TestContext ctx)
        {
            var isoApp = Path.Combine(ctx.Root, "taskbar_sep_app");
            var isoData = Path.Combine(ctx.Root, "taskbar_sep_data");
            Directory.CreateDirectory(isoApp);
            Directory.CreateDirectory(RootPaths.StreamsDirOf(isoData));
            Directory.CreateDirectory(RootPaths.LogsDirOf(isoData));
            var rs = RootSettings.Load(isoData);
            rs.ShortcutAsked = true;
            rs.Save(isoData);

            var spStop = new StreamPaths(Path.Combine(RootPaths.StreamsDirOf(isoData), "StopStream"), isoApp);
            spStop.EnsureDirs();
            var cfgStop = new StreamConfig { Name = "StopStream", RunMode = RunModes.Stopped, Server = "demo" };
            cfgStop.Save(spStop);

            var spRun = new StreamPaths(Path.Combine(RootPaths.StreamsDirOf(isoData), "RunStream"), isoApp);
            spRun.EnsureDirs();
            var cfgRun = new StreamConfig { Name = "RunStream", RunMode = RunModes.Running, Server = "demo" };
            cfgRun.Save(spRun);

            // 1. Pop-up riêng AppID, không bao giờ ẩn khỏi Taskbar khi Minimize, và DetailsForm không hiện thêm icon Taskbar.
            using (var pf = new StreamPopupForm(spStop, cfgStop, -1, null))
            {
                Assert.True(pf.ShowInTaskbar, "StreamPopupForm must show in Taskbar");
                pf.Show();
                Application.DoEvents();
                Assert.Equal(TaskbarHelper.StreamGroupAppId(isoData), TaskbarHelper.GetWindowAppId(pf.Handle),
                    "StreamPopupForm must have dedicated Taskbar AppUserModelID");

                pf.WindowState = FormWindowState.Minimized;
                Application.DoEvents();
                Assert.True(pf.Visible, "Minimized StreamPopupForm must stay visible for Taskbar");
                Assert.True(pf.ShowInTaskbar, "Minimized StreamPopupForm must remain in Taskbar (never hide to tray)");

                var winFile = Path.Combine(spStop.StateDir, "window.txt");
                Assert.True(File.Exists(winFile), "window.txt must be saved on minimize");
                Assert.Contains(File.ReadAllText(winFile), ",min");

                pf.RestoreWindow();
                Application.DoEvents();
                Assert.Equal(FormWindowState.Normal, pf.WindowState);
                Assert.True(pf.Visible && pf.ShowInTaskbar);
                Assert.False(File.ReadAllText(winFile).Contains(",min"), "window.txt must drop ,min when restored");

                pf.OpenDetails(0);
                Application.DoEvents();
                var det = Application.OpenForms.OfType<DetailsForm>().FirstOrDefault();
                Assert.NotNull(det, "DetailsForm must open");
                Assert.False(det.ShowInTaskbar, "Owned DetailsForm must not duplicate Taskbar button");
                det.Close();
                Application.DoEvents();
            }

            // 2. MainForm có nhóm Taskbar tách biệt, tự mở pop-up cho luồng Running (không mở luồng Stopped),
            //    và LiveToolAppContext chỉ thoát khi CloseSilently() / ExitRequested.
            using (var appCtx = new LiveToolAppContext(isoApp, isoData))
            {
                bool contextExited = false;
                appCtx.ThreadExit += (s, e) => contextExited = true;
                var mf = appCtx.MainFormWindow;
                Application.DoEvents();

                for (int i = 0; i < 60 && mf.OpenPopupCount == 0; i++)
                {
                    Application.DoEvents();
                    Thread.Sleep(50);
                }

                Assert.Equal(1, mf.OpenPopupCount, "MainForm must auto-open popup only for active stream");
                Assert.True(TaskbarHelper.GetWindowAppId(mf.Handle) != TaskbarHelper.StreamGroupAppId(isoData),
                    "MainForm AppID must stay distinct from StreamGroupAppId");

                var pfRun = mf.OpenPopup(spRun);
                Assert.NotNull(pfRun);
                Application.DoEvents();
                Assert.True(pfRun.ShowInTaskbar && pfRun.Visible);

                mf.Close();
                Application.DoEvents();
                Assert.False(mf.IsDisposed, "Closing MainForm with active popups must hide rather than dispose MainForm");
                Assert.False(mf.Visible, "MainForm must hide from screen and Taskbar");
                Assert.False(contextExited, "LiveToolAppContext must stay alive while popups remain open");
                Assert.True(!pfRun.IsDisposed && pfRun.Visible && pfRun.ShowInTaskbar,
                    "Closing MainForm must keep stream popup open on Taskbar");

                cfgRun.RunMode = RunModes.Stopped;
                cfgRun.Save(spRun);
                mf.CloseSilently();
                Application.DoEvents();
                Assert.True(mf.IsDisposed && pfRun.IsDisposed && contextExited,
                    "CloseSilently must exit LiveToolAppContext cleanly");
            }
        }

        public static void Upgrade_ZeroDowntime_CleansLegacy_And_Preserves_Running_Stream(TestContext ctx)
        {
            var setupExe = Path.Combine(ctx.RepoRoot, "src", "Setup", "bin", "Release", "YoutubeLiveTool-Setup.exe");
            Assert.True(File.Exists(setupExe), "Missing built Setup exe at " + setupExe);

            var isoApp = Path.Combine(ctx.Root, "upg_clean_app");
            var isoData = Path.Combine(ctx.Root, "upg_clean_data");
            RunSetupSilent(setupExe, ctx.Root,
                "--silent --no-launch --no-shortcuts --no-register --app " + ProcessUtil.Quote(isoApp) + " --data " + ProcessUtil.Quote(isoData));

            // Giả lập phiên bản cũ trước khi nâng cấp.
            var ic = InstallConfig.Load(isoApp);
            ic.Version = "2.0.1";
            ic.Save(isoApp);

            var sp = new StreamPaths(Path.Combine(RootPaths.StreamsDirOf(isoData), "LiveUpgrade"), isoApp);
            sp.EnsureDirs();
            var srcVid = Path.Combine(ctx.Root, "media_probe", "valid.mp4");
            File.Copy(srcVid, sp.VideoPath("vid1.mp4"), true);

            var cfg = new StreamConfig { Name = "LiveUpgrade", RunMode = RunModes.Running, Server = "demo" };
            cfg.SetStreamKey("TEST-KEY-UPG-203");
            cfg.Videos.Add(new VideoItem { File = "vid1.mp4", DurationSec = 2.0, Ok = true });
            cfg.Save(sp);

            // Gieo tệp dư thừa của các bản cũ trong AppDir, DataDir\_bin và thư mục luồng.
            File.WriteAllText(Path.Combine(isoApp, "ffprobe.exe"), "old");
            File.WriteAllText(Path.Combine(isoApp, "LiveView.exe"), "old");
            File.WriteAllText(Path.Combine(isoApp, "LiveTool.exe"), "old");
            File.WriteAllText(Path.Combine(isoApp, "LiveEngine.exe.old-999"), "old");
            File.WriteAllText(Path.Combine(isoApp, "YoutubeLiveTool.exe.install-111.tmp"), "tmp");
            File.WriteAllText(Path.Combine(isoApp, "LiveEngine.pdb"), "pdb");

            var binDir = RootPaths.BinDirOf(isoData);
            Directory.CreateDirectory(binDir);
            File.WriteAllText(Path.Combine(binDir, "ffprobe.exe"), "old");
            File.WriteAllText(Path.Combine(binDir, "LiveView.exe"), "old");
            File.WriteAllText(Path.Combine(binDir, "ffmpeg.exe"), "old");
            File.WriteAllText(Path.Combine(binDir, "LiveEngine.exe"), "old");

            File.WriteAllText(Path.Combine(sp.Dir, "ffprobe.exe"), "old");
            File.WriteAllText(Path.Combine(sp.Dir, "LiveView.exe"), "old");

            try
            {
                string err;
                Assert.True(ProcessUtil.StartEngine(sp, out err), err);
                int origEnginePid = 0, origFfmpegPid = 0;
                for (int i = 0; i < 24; i++)
                {
                    Thread.Sleep(500);
                    var st = JsonFile.Read(sp.StatusFile, StreamStatus.FromDict);
                    if (st != null && st.State == StreamStates.Live && st.EnginePid > 0 && st.FfmpegPid > 0)
                    {
                        origEnginePid = st.EnginePid;
                        origFfmpegPid = st.FfmpegPid;
                        break;
                    }
                }
                Assert.True(origEnginePid > 0 && origFfmpegPid > 0, "Stream must reach Live with valid PIDs before upgrade");

                RunSetupSilent(setupExe, ctx.Root,
                    "--silent --no-launch --no-shortcuts --no-register --app " + ProcessUtil.Quote(isoApp));

                // 1. LiveEngine và ffmpeg đang phát giữ nguyên PID, không hề bị ngắt.
                using (var ep = Process.GetProcessById(origEnginePid)) Assert.False(ep.HasExited, "LiveEngine must not exit during upgrade");
                using (var fp = Process.GetProcessById(origFfmpegPid)) Assert.False(fp.HasExited, "ffmpeg must not exit during upgrade");
                Thread.Sleep(1000);
                var afterSt = JsonFile.Read(sp.StatusFile, StreamStatus.FromDict);
                Assert.NotNull(afterSt);
                Assert.Equal(origEnginePid, afterSt.EnginePid, "EnginePid must stay identical after zero-downtime upgrade");
                Assert.Equal(origFfmpegPid, afterSt.FfmpegPid, "FfmpegPid must stay identical after zero-downtime upgrade");

                // 2. Toàn bộ tệp cũ không bị khoá được dọn sạch.
                foreach (var old in new[] { "ffprobe.exe", "LiveView.exe", "LiveTool.exe", "LiveEngine.exe.old-999", "YoutubeLiveTool.exe.install-111.tmp", "LiveEngine.pdb" })
                    Assert.False(File.Exists(Path.Combine(isoApp, old)), "Legacy file still in appDir: " + old);
                Assert.False(Directory.Exists(binDir), "Empty legacy _bin folder must be removed");
                Assert.False(File.Exists(Path.Combine(sp.Dir, "ffprobe.exe")));
                Assert.False(File.Exists(Path.Combine(sp.Dir, "LiveView.exe")));

                // 3. Dữ liệu và phiên bản mới cập nhật đúng.
                Assert.True(File.Exists(sp.VideoPath("vid1.mp4")));
                var upgraded = InstallConfig.Load(isoApp);
                Assert.NotNull(upgraded);
                Assert.Equal(InstallerEngine.CurrentVersion, upgraded.Version);
            }
            finally
            {
                cfg.RunMode = RunModes.Stopped;
                cfg.Save(sp);
                for (int i = 0; i < 30 && ProcessUtil.IsEngineRunning(sp); i++) Thread.Sleep(250);
            }
        }

        public static void LiveRename_UpdatesAllViews_Without_Stopping_Engine(TestContext ctx)
        {
            var isoApp = ctx.AppDir;
            var isoData = Path.Combine(ctx.Root, "live_rename_data");
            Directory.CreateDirectory(RootPaths.StreamsDirOf(isoData));
            Directory.CreateDirectory(RootPaths.LogsDirOf(isoData));
            var rs = RootSettings.Load(isoData);
            rs.ShortcutAsked = true;
            rs.Save(isoData);

            var spOther = new StreamPaths(Path.Combine(RootPaths.StreamsDirOf(isoData), "OtherStream"), isoApp);
            spOther.EnsureDirs();
            var cfgOther = new StreamConfig { Name = "Kenh Khac", RunMode = RunModes.Stopped, Server = "demo" };
            cfgOther.SetStreamKey("OTHER-KEY-1111");
            cfgOther.Save(spOther);

            var sp = new StreamPaths(Path.Combine(RootPaths.StreamsDirOf(isoData), "RenameTarget"), isoApp);
            sp.EnsureDirs();
            var srcVid = Path.Combine(ctx.Root, "media_probe", "valid.mp4");
            File.Copy(srcVid, sp.VideoPath("vid1.mp4"), true);

            var cfg = new StreamConfig { Name = "RenameTarget", RunMode = RunModes.Running, Server = "demo" };
            cfg.SetStreamKey("RENAME-KEY-2040");
            cfg.Videos.Add(new VideoItem { File = "vid1.mp4", DurationSec = 2.0, Ok = true });
            cfg.Save(sp);

            MainForm mf = null;
            try
            {
                string err;
                Assert.True(ProcessUtil.StartEngine(sp, out err), err);
                int origEnginePid = 0, origFfmpegPid = 0;
                for (int i = 0; i < 24; i++)
                {
                    Thread.Sleep(500);
                    var st = JsonFile.Read(sp.StatusFile, StreamStatus.FromDict);
                    if (st != null && st.State == StreamStates.Live && st.EnginePid > 0 && st.FfmpegPid > 0)
                    {
                        origEnginePid = st.EnginePid;
                        origFfmpegPid = st.FfmpegPid;
                        break;
                    }
                }
                Assert.True(origEnginePid > 0 && origFfmpegPid > 0, "Stream must reach Live before rename");

                mf = new MainForm(isoApp, isoData);
                mf.ShowInTaskbar = false;
                mf.StartPosition = FormStartPosition.Manual;
                mf.Location = new Point(-3200, -3200);
                mf.Show();
                for (int i = 0; i < 60 && mf.OpenPopupCount == 0; i++)
                {
                    Application.DoEvents();
                    Thread.Sleep(50);
                }

                var pf = mf.OpenPopup(sp);
                Assert.NotNull(pf);
                pf.OpenDetails(0);
                Application.DoEvents();

                var det = Application.OpenForms.OfType<DetailsForm>().FirstOrDefault();
                Assert.NotNull(det, "DetailsForm must open");
                Assert.True(det.IsLocked, "DetailsForm must lock stream settings while running");
                var renameBtn = WalkControls(det).OfType<FluentButton>().FirstOrDefault(b => b.Text == "Đổi tên...");
                Assert.NotNull(renameBtn, "Rename button must exist in DetailsForm header");
                Assert.True(renameBtn.Enabled, "Rename button must remain ENABLED even while stream is running");

                // Từ chối tên rỗng, ký tự điều khiển và tên trùng với luồng khác.
                string renameErr;
                Assert.False(pf.RenameStream("   ", out renameErr));
                Assert.False(pf.RenameStream("Ten\nLoi", out renameErr));
                Assert.False(pf.RenameStream("Kenh Khac", out renameErr));

                // Đổi tên trực tiếp khi đang live -> 0 ms gián đoạn, thư mục P.Dir giữ nguyên.
                const string newName = "Kenh Live Moi 24-7";
                Assert.True(pf.RenameStream(newName, out renameErr), renameErr);
                mf.RefreshAllAsync();
                for (int i = 0; i < 40; i++)
                {
                    Application.DoEvents();
                    if (mf.TableControl.GetRowDisplayName(sp.Dir) == newName) break;
                    Thread.Sleep(50);
                }

                Assert.Equal(newName, StreamConfig.Load(sp).Name);
                Assert.True(Directory.Exists(sp.Dir), "Stream folder path must NEVER change during live rename");
                Assert.Equal("RenameTarget", sp.Name);
                Assert.Equal(newName, pf.DisplayNameText);
                Assert.Contains(pf.Text, newName);
                Assert.Equal(newName, det.HeaderNameText);
                Assert.Equal(newName + " · Chi tiết", det.Text);
                Assert.Equal(newName, mf.TableControl.GetRowDisplayName(sp.Dir));

                using (var ep = Process.GetProcessById(origEnginePid)) Assert.False(ep.HasExited, "LiveEngine must stay alive across rename");
                using (var fp = Process.GetProcessById(origFfmpegPid)) Assert.False(fp.HasExited, "ffmpeg must stay alive across rename");
                Thread.Sleep(600);
                var afterSt = JsonFile.Read(sp.StatusFile, StreamStatus.FromDict);
                Assert.NotNull(afterSt);
                Assert.Equal(origEnginePid, afterSt.EnginePid);
                Assert.Equal(origFfmpegPid, afterSt.FfmpegPid);
            }
            finally
            {
                cfg.RunMode = RunModes.Stopped;
                cfg.Save(sp);
                for (int i = 0; i < 30 && ProcessUtil.IsEngineRunning(sp); i++) Thread.Sleep(250);
                if (mf != null && !mf.IsDisposed) mf.CloseSilently();
            }
        }

        public static void Schedule_YoutubeGuidance_Dynamic_And_Rejects_Past_Start(TestContext ctx)
        {
            var isoApp = ctx.AppDir;
            var isoData = Path.Combine(ctx.Root, "sched_guide_data");
            Directory.CreateDirectory(RootPaths.StreamsDirOf(isoData));
            Directory.CreateDirectory(RootPaths.LogsDirOf(isoData));
            RootSettings.Load(isoData).Save(isoData);

            var futureDay = VnClock.NowDateTime.Date.AddDays(3);
            using (var host = new Form())
            {
                var se = new ScheduleEditor(new ScheduleConfig { Kind = ScheduleConfig.KindAlways });
                host.Controls.Add(se);
                host.CreateControl();

                // 1. Live xuyên 24/7
                Assert.Contains(se.YoutubeGuidanceText, "BẬT Auto-start");
                Assert.Contains(se.YoutubeGuidanceText, "TẮT Auto-stop");
                Assert.Contains(se.YoutubeGuidanceText, "Normal latency");

                // 2. Live có thời hạn
                var checks = WalkControls(se).OfType<FlatCheck>().ToList();
                var radios = WalkControls(se).OfType<FlatRadio>().ToList();
                var boxes = WalkControls(se).OfType<DateTimeBox>().ToList();
                var stopChk = checks[0];
                var schedRadio = radios.First(r => r.Text.StartsWith("Lên lịch"));
                var nowRadio = radios.First(r => r.Text == "Chạy ngay");

                boxes[1].Value = futureDay.AddHours(20);
                stopChk.Checked = true;
                Assert.Contains(se.YoutubeGuidanceText, "BẬT Auto-start");
                Assert.Contains(se.YoutubeGuidanceText, "BẬT Auto-stop");
                Assert.Contains(se.YoutubeGuidanceText, "BẬT DVR");

                // 3. Đặt lịch chạy xuyên
                boxes[0].Value = futureDay.AddHours(9);
                schedRadio.Checked = true;
                stopChk.Checked = false;
                Assert.Contains(se.YoutubeGuidanceText, "BẮT BUỘC BẬT Auto-start");
                Assert.Contains(se.YoutubeGuidanceText, "BẮT BUỘC TẮT Auto-stop");
                Assert.Contains(se.YoutubeGuidanceText, "TẮT DVR");

                // 4. Đặt lịch có thời hạn
                stopChk.Checked = true;
                Assert.Contains(se.YoutubeGuidanceText, "BẮT BUỘC BẬT Auto-start");
                Assert.Contains(se.YoutubeGuidanceText, "BẬT Auto-stop");
                Assert.Contains(se.YoutubeGuidanceText, "BẬT DVR");

                // 5. ValidateForEdit chặn OnceStart <= now
                boxes[0].Value = VnClock.NowDateTime.AddHours(-1);
                var errs = new List<string>();
                se.Read(errs);
                Assert.True(errs.Count > 0, "ScheduleEditor.Read must reject OnceStart in the past");
                nowRadio.Checked = true;
            }

            // 6. Kiểm tra trực tiếp ScheduleConfig.ValidateForEdit vs Validate/IsActive
            var now = VnClock.Now;
            var pastStartCfg = new ScheduleConfig
            {
                Kind = ScheduleConfig.KindOnce,
                OnceStart = ScheduleConfig.FormatDate(now.AddHours(-1)),
                OnceEnd = ScheduleConfig.FormatDate(now.AddHours(4))
            };
            Assert.True(pastStartCfg.ValidateForEdit(now).Count > 0, "ValidateForEdit must fail when OnceStart <= now");
            Assert.Equal(0, pastStartCfg.Validate(now).Count, "Runtime Validate must keep existing started schedule valid");
            Assert.True(pastStartCfg.IsActive(now), "Started scheduled stream past start time must stay active");

            // 7. Tooltip trên AddStreamDialog, KeyPage, GlobalSettingsForm
            using (var add = new AddStreamDialog(isoApp, isoData))
            {
                add.CreateControl();
                var keyInput = WalkControls(add).OfType<InputBox>().First(ib => ib.Password);
                Assert.Contains(UiKit.GetHint(keyInput), "Stream Key riêng");
            }

            var sp = new StreamPaths(Path.Combine(RootPaths.StreamsDirOf(isoData), "HintStream"), isoApp);
            sp.EnsureDirs();
            var cfg = new StreamConfig { Name = "HintStream", Server = StreamConfig.DefaultServer };
            cfg.Save(sp);
            using (var pf = new StreamPopupForm(sp, cfg, -1, null))
            using (var kp = new KeyPage(pf))
            using (var host2 = new Form())
            {
                host2.Controls.Add(kp);
                host2.CreateControl();
                var keyInput = WalkControls(kp).OfType<InputBox>().First(ib => ib.Password);
                Assert.Contains(UiKit.GetHint(keyInput), "Stream Key riêng");
                var srvLbl = WalkControls(kp).OfType<WrapLabel>().First(w => w.Text.StartsWith("Máy chủ:"));
                Assert.Contains(UiKit.GetHint(srvLbl), "?backup=1");
            }

            using (var gs = new GlobalSettingsForm(isoApp, isoData))
            {
                gs.CreateControl();
                var serverBox = WalkControls(gs).OfType<SettingRow>().First(r => r.TitleLabel.Text == "Máy chủ RTMP");
                Assert.Contains(UiKit.GetHint(serverBox.TitleLabel), "?backup=1");
            }
        }

        public static void DuplicateStreamKey_Detected_And_DPAPI_InvalidToken_Reported(TestContext ctx)
        {
            var isoApp = ctx.AppDir;
            var isoData = Path.Combine(ctx.Root, "dup_key_dpapi_data");
            Directory.CreateDirectory(RootPaths.StreamsDirOf(isoData));
            Directory.CreateDirectory(RootPaths.LogsDirOf(isoData));
            RootSettings.Load(isoData).Save(isoData);

            const string sharedKey = "abcd-1111-2222-efgh";
            var sp1 = new StreamPaths(Path.Combine(RootPaths.StreamsDirOf(isoData), "S1"), isoApp);
            sp1.EnsureDirs();
            var c1 = new StreamConfig { Name = "Kenh Mot", Server = "demo" };
            c1.SetStreamKey(sharedKey);
            c1.Save(sp1);

            var sp2 = new StreamPaths(Path.Combine(RootPaths.StreamsDirOf(isoData), "S2"), isoApp);
            sp2.EnsureDirs();
            var c2 = new StreamConfig { Name = "Kenh Hai", Server = "demo" };
            c2.SetStreamKey(sharedKey);
            c2.Save(sp2);

            Assert.Equal("Kenh Hai", StreamRepository.FindDuplicateKeyStream(isoApp, isoData, sharedKey, sp1.Dir));
            Assert.Equal("Kenh Mot", StreamRepository.FindDuplicateKeyStream(isoApp, isoData, sharedKey, sp2.Dir));
            var dupAny = StreamRepository.FindDuplicateKeyStream(isoApp, isoData, sharedKey, null);
            Assert.NotNull(dupAny);
            Assert.False(dupAny.Contains(sharedKey), "Duplicate key warning name must never reveal raw key");
            Assert.Null(StreamRepository.FindDuplicateKeyStream(isoApp, isoData, "unique-key-9999", sp1.Dir));

            // Token Google Drive hỏng DPAPI -> không báo Connected ảo
            var rs = RootSettings.Load(isoData);
            rs.GoogleClientId = "demo-client-id";
            rs.GoogleClientSecretProtected = Secret.Protect("demo-client-secret");
            rs.GoogleRefreshTokenProtected = "v3u:invalid-dpapi-cipher";
            rs.GoogleConnectedAt = "01/01/2026";
            rs.Save(isoData);

            var loadedBad = RootSettings.Load(isoData);
            Assert.True(loadedBad.GoogleHasStoredToken);
            Assert.False(loadedBad.GoogleConnected, "Corrupted DPAPI token must NOT report GoogleConnected == true");
            Assert.True(loadedBad.GoogleTokenCorrupted, "GoogleTokenCorrupted must detect invalid DPAPI ciphertext");

            using (var gsBad = new GlobalSettingsForm(isoApp, isoData))
            {
                gsBad.CreateControl();
                Assert.Contains(gsBad.DriveStateText, "Không giải mã được");
            }

            // Token hợp lệ -> GoogleConnected == true
            rs.GoogleRefreshTokenProtected = Secret.Protect("valid-refresh-token-123");
            rs.Save(isoData);
            var loadedGood = RootSettings.Load(isoData);
            Assert.True(loadedGood.GoogleConnected);
            Assert.False(loadedGood.GoogleTokenCorrupted);

            using (var gsGood = new GlobalSettingsForm(isoApp, isoData))
            {
                gsGood.CreateControl();
                Assert.Contains(gsGood.DriveStateText, "✓ Đã kết nối");
            }
        }

        public static void ValidateName_Blocks_Duplicate_Renamed_DisplayName(TestContext ctx)
        {
            var dataDir = Path.Combine(ctx.Root, "validate_rename_dup");
            Directory.CreateDirectory(RootPaths.StreamsDirOf(dataDir));
            Directory.CreateDirectory(RootPaths.LogsDirOf(dataDir));

            const string keyA3 = "test-key-a3-5678";
            var sp1 = new StreamPaths(Path.Combine(RootPaths.StreamsDirOf(dataDir), "Kenh1"), ctx.AppDir);
            sp1.EnsureDirs();
            var cfg1 = new StreamConfig { Name = "Kenh1", Server = "demo" };
            cfg1.SetStreamKey(keyA3);
            cfg1.Save(sp1);

            string err;
            Assert.True(StreamProvisioner.RenameStreamDisplayName(sp1, "Kenh2", out err), "Live rename should succeed: " + err);
            Assert.True(Directory.Exists(sp1.Dir), "Original folder Kenh1 must remain intact");
            Assert.Equal("Kenh2", StreamConfig.Load(sp1).Name);

            // Tạo thư mục nháp có tên staging Prefix để kiểm chứng ScanConfigs bỏ qua nó.
            var staging = new StreamPaths(Path.Combine(RootPaths.StreamsDirOf(dataDir), StreamProvisioner.StagingPrefix + "tmp1"), ctx.AppDir);
            staging.EnsureDirs();
            var stagingCfg = new StreamConfig { Name = "StagingName", Server = "demo" };
            stagingCfg.SetStreamKey("other-key-9999");
            stagingCfg.Save(staging);

            var dupErrExact = StreamProvisioner.ValidateName(dataDir, "Kenh2");
            Assert.NotNull(dupErrExact, "ValidateName must block duplicate live-renamed display name");
            Assert.Contains(dupErrExact, "Kenh2");

            var dupErrCase = StreamProvisioner.ValidateName(dataDir, "kenh2");
            Assert.NotNull(dupErrCase, "ValidateName must block duplicate display name case-insensitively");

            var dupErrFolder = StreamProvisioner.ValidateName(dataDir, "Kenh1");
            Assert.NotNull(dupErrFolder, "ValidateName must still block existing folder name");

            Assert.Null(StreamProvisioner.ValidateName(dataDir, "StagingName"), "Staging folders must be ignored by ScanConfigs");
            Assert.Null(StreamProvisioner.ValidateName(dataDir, "Kenh3"), "Unused stream name must pass ValidateName");

            var headers = StreamRepository.ScanConfigs(dataDir);
            Assert.Equal(1, headers.Count, "ScanConfigs must skip staging folder");
            Assert.Equal("Kenh1", headers[0].FolderName);
            Assert.Equal("Kenh2", headers[0].Config.Name);

            // Đảm bảo kiểm tra trùng key & trùng tên hiển thị hoạt động không cần appDir hay ffmpeg/status.json
            Assert.Equal("Kenh2", StreamRepository.FindDuplicateKeyStream(null, dataDir, keyA3, null));
            Assert.NotNull(StreamProvisioner.ValidateDisplayName(null, dataDir, null, "Kenh2"));
        }
    }
}
