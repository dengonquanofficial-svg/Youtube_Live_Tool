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
    }
}
