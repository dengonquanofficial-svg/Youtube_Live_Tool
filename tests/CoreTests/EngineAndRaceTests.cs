using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using LiveTool.Core;
using LiveTool.Engine;

namespace LiveTool.Tests
{
    static class EngineAndRaceTests
    {
        public static void BuildSequence_Shuffle_Cap_3000()
        {
            foreach (int count in new[] { 2, 50, 350, 500, 1000 })
            {
                var list = new List<VideoItem>(count);
                for (int i = 0; i < count; i++) list.Add(new VideoItem { File = "v" + i + ".mp4", DurationSec = 60 });
                var seq = LiveTool.Engine.Engine.BuildSequence(list, true);
                Assert.True(seq.Count <= 3000, "Sequence for " + count + " videos exceeded 3000 cap: " + seq.Count);
                Assert.True(seq.Count >= count);
            }
        }

        public static void ExtraOutputArgs_Sanitizer()
        {
            string err;
            Assert.True(StreamConfig.ValidateExtraOutputArgs("", out err));
            Assert.True(StreamConfig.ValidateExtraOutputArgs("-rtmp_buffer 100 -fflags +genpts", out err), err);
            Assert.True(StreamConfig.ValidateExtraOutputArgs("-re -max_muxing_queue_size 1024", out err), err);

            string[] bad =
            {
                "-i C:\\x.mp4",
                "-vf scale=100:100",
                "-vf:0 scale=640:360",
                "-af:0 volume=1.0",
                "-filter:v scale=640:360",
                "-c:v libx264",
                "-c:a aac",
                "-codec:v copy",
                "-map:0",
                "-f:v mp4",
                "-f null",
                "-progress pipe:1",
                "C:\\evil.flv",
                "-re C:\\evil.flv",
                "-rtmp_live live extra.flv",
                "-rtmp_live \"unclosed",
                "-rtmp_live\n-i foo"
            };
            foreach (var b in bad)
                Assert.False(StreamConfig.ValidateExtraOutputArgs(b, out err), "Expected rejection for: " + b);
        }

        public static void Hint_Classifies_Recent_Errors()
        {
            var h1 = LiveTool.Engine.Engine.ClassifyError("ffmpeg dừng", new[] { "Connection timed out" }, false);
            Assert.Contains(h1, "Kiểm tra mạng");

            var h2 = LiveTool.Engine.Engine.ClassifyError("ffmpeg dừng", new[] { "I/O error" }, false);
            Assert.Contains(h2, "Máy chủ từ chối luồng");

            // Stale DTS warning omitted when TailRecent is empty
            var h3 = LiveTool.Engine.Engine.ClassifyError("ffmpeg dừng (mã 1)", new string[0], true);
            Assert.False(h3.Contains("khác thông số"), "Must not misblame playlist mismatch when recent tail has no DTS warning");
        }

        static StreamPaths SetupTestStream(TestContext ctx, string name)
        {
            var dataDir = Path.Combine(ctx.Root, "engine_tests_data");
            var streamDir = Path.Combine(RootPaths.StreamsDirOf(dataDir), name);
            var sp = new StreamPaths(streamDir, ctx.AppDir);
            sp.EnsureDirs();

            var srcVid = Path.Combine(ctx.Root, "media_probe", "valid.mp4");
            Assert.True(File.Exists(srcVid), "Run MediaProbe tests before Engine tests");
            File.Copy(srcVid, sp.VideoPath("vid1.mp4"), true);
            File.Copy(srcVid, sp.VideoPath("vid2.mp4"), true);
            return sp;
        }

        public static void Stop_Immediate_Start_Race_RealEngine(TestContext ctx)
        {
            var sp = SetupTestStream(ctx, "RaceStream");
            var cfg = new StreamConfig
            {
                Name = "RaceStream",
                RunMode = RunModes.Running,
                Server = "rtmp://10.255.255.1/live2", // non-routable -> slow TCP connect during StopFfmpeg(5000)
                StallTimeoutSec = 30
            };
            cfg.SetStreamKey("TEST-KEY-1111-2222");
            cfg.Videos.Add(new VideoItem { File = "vid1.mp4", DurationSec = 2.0, Ok = true });
            cfg.Save(sp);

            try
            {
                string err;
                Assert.True(ProcessUtil.StartEngine(sp, out err), err);
                Thread.Sleep(1500);
                Assert.True(ProcessUtil.IsEngineRunning(sp), "Engine should be running before stop");

                // Trigger stop
                cfg.RunMode = RunModes.Stopped;
                cfg.Save(sp);
                Thread.Sleep(1400); // Engine has entered StopFfmpeg(5000)

                // Immediately re-start during StopFfmpeg
                cfg.Server = "demo";
                cfg.RunMode = RunModes.Running;
                cfg.Save(sp);
                Assert.True(ProcessUtil.StartEngine(sp, out err), err);

                // Wait past StopFfmpeg 5s window -> engine MUST survive and become Live!
                Thread.Sleep(6500);
                Assert.True(ProcessUtil.IsEngineRunning(sp), "Engine died despite immediate re-start!");
                var st = JsonFile.Read(sp.StatusFile, StreamStatus.FromDict);
                Assert.NotNull(st);
                Assert.Equal(StreamStates.Live, st.State, "Stream must recover to Live after Stop->Start race");
            }
            finally
            {
                StopAndWait(sp);
            }
        }

        public static void Locked_Playlist_No_Crash_RealEngine(TestContext ctx)
        {
            var sp = SetupTestStream(ctx, "LockPlaylistStream");
            var cfg = new StreamConfig
            {
                Name = "LockPlaylistStream",
                RunMode = RunModes.Running,
                Server = "demo",
                Shuffle = true
            };
            cfg.SetStreamKey("TEST-KEY-3333-4444");
            cfg.Videos.Add(new VideoItem { File = "vid1.mp4", DurationSec = 2.0, Ok = true });
            cfg.Videos.Add(new VideoItem { File = "vid2.mp4", DurationSec = 2.0, Ok = true });
            cfg.Save(sp);

            try
            {
                using (var lockFs = new FileStream(sp.PlaylistFile, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
                {
                    string err;
                    Assert.True(ProcessUtil.StartEngine(sp, out err), err);
                    Thread.Sleep(3500);
                    Assert.True(ProcessUtil.IsEngineRunning(sp), "LiveEngine must NOT crash when playlist.ffconcat is locked");
                    var st = JsonFile.Read(sp.StatusFile, StreamStatus.FromDict);
                    Assert.NotNull(st);
                    Assert.True(st.State == StreamStates.Reconnecting || st.State == StreamStates.Error);
                }

                // Once lock is released, engine should automatically recover to Live within backoff (<= 12s)
                bool recovered = false;
                for (int i = 0; i < 28; i++)
                {
                    Thread.Sleep(500);
                    var st = JsonFile.Read(sp.StatusFile, StreamStatus.FromDict);
                    if (st != null && st.State == StreamStates.Live) { recovered = true; break; }
                }
                Assert.True(recovered, "LiveEngine must auto-recover once playlist.ffconcat lock clears");
            }
            finally
            {
                StopAndWait(sp);
            }
        }

        public static void X86_Memory_And_Zero_SystemXml(TestContext ctx)
        {
            var sp = SetupTestStream(ctx, "RamCheckStream");
            var cfg = new StreamConfig { Name = "RamCheckStream", RunMode = RunModes.Running, Server = "demo" };
            cfg.SetStreamKey("TEST-KEY-5555-6666");
            cfg.Videos.Add(new VideoItem { File = "vid1.mp4", DurationSec = 2.0, Ok = true });
            cfg.Save(sp);

            try
            {
                string err;
                Assert.True(ProcessUtil.StartEngine(sp, out err), err);
                Thread.Sleep(4000);
                var st = JsonFile.Read(sp.StatusFile, StreamStatus.FromDict);
                Assert.NotNull(st);
                Assert.Equal(StreamStates.Live, st.State);
                Assert.True(st.EnginePid > 0);

                using (var ep = Process.GetProcessById(st.EnginePid))
                {
                    ep.Refresh();
                    double privMb = ep.PrivateMemorySize64 / (1024.0 * 1024.0);
                    Console.WriteLine("       [Metric] x86 LiveEngine PrivateRAM = {0} MB (WS={1} MB)",
                        privMb.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture),
                        (ep.WorkingSet64 / (1024.0 * 1024.0)).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
                    Assert.True(privMb <= 16.0, "x86 LiveEngine Private RAM too high: " + privMb.ToString("0.0") + " MB");

                    bool hasXml = false;
                    foreach (ProcessModule m in ep.Modules)
                    {
                        if (m.ModuleName.IndexOf("System.Xml", StringComparison.OrdinalIgnoreCase) >= 0) hasXml = true;
                    }
                    Assert.False(hasXml, "LiveEngine.exe must NOT load System.Xml");
                }
            }
            finally
            {
                StopAndWait(sp);
            }
        }

        public static void Ffmpeg_Ram_Guard_Restarts_Cleanly(TestContext ctx)
        {
            var sp = SetupTestStream(ctx, "RamGuardStream");
            var cfg = new StreamConfig { Name = "RamGuardStream", RunMode = RunModes.Running, Server = "demo" };
            cfg.SetStreamKey("TEST-KEY-7777-8888");
            cfg.Videos.Add(new VideoItem { File = "vid1.mp4", DurationSec = 2.0, Ok = true });
            cfg.Save(sp);

            try
            {
                // Launch LiveEngine directly with 1 MB threshold so normal ~20 MB ffmpeg triggers RAM guard at 30s tick!
                var psi = new ProcessStartInfo(sp.EngineExe, "--dir " + ProcessUtil.Quote(sp.Dir))
                {
                    WorkingDirectory = sp.Dir,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.EnvironmentVariables["LIVETOOL_MAX_FFMPEG_MB"] = "1";
                using (Process.Start(psi)) { }

                int pid1 = 0;
                for (int i = 0; i < 20; i++)
                {
                    Thread.Sleep(500);
                    var st = JsonFile.Read(sp.StatusFile, StreamStatus.FromDict);
                    if (st != null && st.State == StreamStates.Live && st.FfmpegPid > 0) { pid1 = st.FfmpegPid; break; }
                }
                Assert.True(pid1 > 0, "ffmpeg failed to start in RAM guard test");

                // Wait for 30s RAM check interval + restart
                int pid2 = pid1;
                for (int i = 0; i < 40; i++)
                {
                    Thread.Sleep(1000);
                    var st = JsonFile.Read(sp.StatusFile, StreamStatus.FromDict);
                    if (st != null && st.FfmpegPid > 0 && st.FfmpegPid != pid1) { pid2 = st.FfmpegPid; break; }
                }
                Assert.True(pid2 != pid1, "RAM guard must restart ffmpeg with a fresh PID");
                var logLines = RotatingLog.Tail(sp.LogsDir, "engine", 50);
                Assert.True(logLines.Any(l => l.Contains("RAM ffmpeg vượt ngưỡng")), "Engine log must record RAM guard restart");
            }
            finally
            {
                StopAndWait(sp);
            }
        }

        public static void Zero_Handle_And_Ram_Leak_Across_25_Restarts(TestContext ctx)
        {
            var sp = SetupTestStream(ctx, "ZeroLeak25Stream");
            var cfg = new StreamConfig { Name = "ZeroLeak25Stream", RunMode = RunModes.Running, Server = "demo" };
            cfg.SetStreamKey("TEST-KEY-LEAK-25");
            cfg.Videos.Add(new VideoItem { File = "vid1.mp4", DurationSec = 2.0, Ok = true });
            cfg.Save(sp);

            try
            {
                string err;
                Assert.True(ProcessUtil.StartEngine(sp, out err), err);
                int pid = 0;
                for (int i = 0; i < 20; i++)
                {
                    Thread.Sleep(250);
                    var st = JsonFile.Read(sp.StatusFile, StreamStatus.FromDict);
                    if (st != null && st.State == StreamStates.Live && st.EnginePid > 0) { pid = st.EnginePid; break; }
                }
                Assert.True(pid > 0, "LiveEngine failed to reach Live state");

                using (var ep = Process.GetProcessById(pid))
                {
                    int h5 = 0, h25 = 0;
                    double m5 = 0, m25 = 0;
                    for (int r = 1; r <= 25; r++)
                    {
                        JsonFile.WriteTextAtomic(sp.CommandFile, "restart", false);
                        Thread.Sleep(1100);
                        if (r == 5)
                        {
                            ep.Refresh();
                            h5 = ep.HandleCount;
                            m5 = ep.PrivateMemorySize64 / (1024.0 * 1024.0);
                        }
                        else if (r == 25)
                        {
                            Thread.Sleep(1500);
                            ep.Refresh();
                            h25 = ep.HandleCount;
                            m25 = ep.PrivateMemorySize64 / (1024.0 * 1024.0);
                        }
                    }
                    Console.WriteLine("       [Metric] 25 restarts: H5={0}, H25={1} (delta={2}) | RAM5={3} MB, RAM25={4} MB (delta={5} MB)",
                        h5, h25, h25 - h5,
                        m5.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
                        m25.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
                        (m25 - m5).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
                    Assert.True((h25 - h5) <= 6, "Handle leak across 20 restarts: H5=" + h5 + " H25=" + h25);
                    Assert.True((m25 - m5) <= 2.5, "Private RAM leak across 20 restarts: RAM5=" + m5.ToString("0.00") + " RAM25=" + m25.ToString("0.00"));
                }
            }
            finally
            {
                StopAndWait(sp);
            }
        }

        public static void Flv_Rollover_Periodic_Refresh_RealEngine(TestContext ctx)
        {
            var sp = SetupTestStream(ctx, "FlvRefreshStream");
            var cfg = new StreamConfig { Name = "FlvRefreshStream", RunMode = RunModes.Running, Server = "demo" };
            cfg.SetStreamKey("TEST-KEY-FLV-14D");
            cfg.Videos.Add(new VideoItem { File = "vid1.mp4", DurationSec = 2.0, Ok = true });
            cfg.Save(sp);

            try
            {
                var psi = new ProcessStartInfo(sp.EngineExe, "--dir " + ProcessUtil.Quote(sp.Dir))
                {
                    WorkingDirectory = sp.Dir,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.EnvironmentVariables["LIVETOOL_FLV_REFRESH_SEC"] = "4";
                using (Process.Start(psi)) { }

                int pid1 = 0;
                for (int i = 0; i < 20; i++)
                {
                    Thread.Sleep(500);
                    var st = JsonFile.Read(sp.StatusFile, StreamStatus.FromDict);
                    if (st != null && st.State == StreamStates.Live && st.FfmpegPid > 0) { pid1 = st.FfmpegPid; break; }
                }
                Assert.True(pid1 > 0, "ffmpeg failed to start in FLV refresh test");

                int pid2 = pid1;
                StreamStatus lastSt = null;
                for (int i = 0; i < 16; i++)
                {
                    Thread.Sleep(500);
                    var st = JsonFile.Read(sp.StatusFile, StreamStatus.FromDict);
                    if (st != null && st.FfmpegPid > 0 && st.FfmpegPid != pid1) { pid2 = st.FfmpegPid; lastSt = st; break; }
                }
                Assert.True(pid2 != pid1, "FLV periodic refresh must swap ffmpeg with a fresh PID");
                Assert.Equal(0, lastSt.RestartCount, "Planned FLV rollover refresh must NOT increment failure RestartCount");
                var logLines = RotatingLog.Tail(sp.LogsDir, "engine", 50);
                Assert.True(logLines.Any(l => l.Contains("FLV 32-bit")), "Engine log must record periodic FLV refresh");
            }
            finally
            {
                StopAndWait(sp);
            }
        }

        public static void Backup_Server_Failover_And_ClassifyError_138()
        {
            var b1 = LiveTool.Engine.Engine.BackupServerFor("rtmp://a.rtmp.youtube.com/live2");
            Assert.Equal("rtmp://b.rtmp.youtube.com/live2?backup=1", b1);
            Assert.Equal("rtmp://b.rtmp.youtube.com/live2/my-key?backup=1", LiveTool.Engine.Engine.FormatRtmpUrl(b1, "my-key"));

            var b2 = LiveTool.Engine.Engine.BackupServerFor("rtmps://a.rtmps.youtube.com/live2/");
            Assert.Equal("rtmps://b.rtmps.youtube.com/live2?backup=1", b2);
            Assert.Equal("rtmps://b.rtmps.youtube.com/live2/my-key?backup=1", LiveTool.Engine.Engine.FormatRtmpUrl(b2, "my-key"));
            Assert.Null(LiveTool.Engine.Engine.BackupServerFor("rtmp://custom.example.com/app"));

            var h138 = LiveTool.Engine.Engine.ClassifyError("ffmpeg dừng (mã -138)", new[] { "Error number -138 occurred" }, false);
            Assert.Contains(h138, "Kiểm tra mạng");
            var hTls = LiveTool.Engine.Engine.ClassifyError("ffmpeg dừng", new[] { "gnutls handshake failed: certificate error" }, false);
            Assert.Contains(hTls, "TLS/SSL");
            var hIo = LiveTool.Engine.Engine.ClassifyError("ffmpeg dừng", new[] { "[tls] IO error" }, false);
            Assert.Contains(hIo, "Máy chủ từ chối");
        }

        public static void Live_Copy_Reports_Accurate_Fps(TestContext ctx)
        {
            var dataDir = Path.Combine(ctx.Root, "engine_fps");
            var sp = new StreamPaths(Path.Combine(RootPaths.StreamsDirOf(dataDir), "FpsStream"), ctx.AppDir);
            sp.EnsureDirs();

            var validSrc = Path.Combine(ctx.Root, "media_probe", "valid.mp4");
            var clip15 = sp.VideoPath("clip15.mp4");
            using (var p = Process.Start(new ProcessStartInfo(ctx.FfmpegExe,
                "-hide_banner -loglevel error -y -f lavfi -i testsrc2=s=320x240:r=15 -f lavfi -i sine=f=440:r=44100 -c:v libx264 -preset ultrafast -pix_fmt yuv420p -g 30 -c:a aac -ar 44100 -ac 2 -t 2 " + ProcessUtil.Quote(clip15))
            { UseShellExecute = false, CreateNoWindow = true }))
            {
                p.WaitForExit(20000);
                Assert.Equal(0, p.ExitCode);
            }

            // Omit Info intentionally so Engine exercises ProbeFpsFromFfmpeg as well
            var cfg = new StreamConfig { Name = "FpsStream", RunMode = RunModes.Running, Server = "demo" };
            cfg.SetStreamKey("TEST-KEY-FPS-1515");
            cfg.Videos.Add(new VideoItem { File = "clip15.mp4", DurationSec = 2.0, Ok = true });
            cfg.Save(sp);

            try
            {
                string err;
                Assert.True(ProcessUtil.StartEngine(sp, out err), err);
                StreamStatus liveSt = null;
                for (int i = 0; i < 24; i++)
                {
                    Thread.Sleep(500);
                    var st = JsonFile.Read(sp.StatusFile, StreamStatus.FromDict);
                    if (st != null && st.State == StreamStates.Live && st.Fps > 0)
                    {
                        liveSt = st;
                        break;
                    }
                }
                Assert.NotNull(liveSt, "LiveEngine in -c copy mode must report State=live and non-zero FPS");
                Assert.Equal(StreamStates.Live, liveSt.State);
                Assert.True(liveSt.Fps >= 10.0 && liveSt.Fps <= 17.0, "Expected ~15 FPS in -c copy mode, got " + liveSt.Fps);
            }
            finally
            {
                StopAndWait(sp);
            }
        }

        public static void Fps_Fallback_On_AlreadyRunning_Old_Engine_Status(TestContext ctx)
        {
            Assert.Equal(29.97, FpsResolver.ParseFpsFromInfo("1920x1080 29.97fps H.264 / AAC 44.1kHz"));
            Assert.Equal(29.97, FpsResolver.ParseFpsFromInfo("1920x1080 29,97fps H.264 / AAC 44.1kHz"));
            Assert.Equal(60.0, FpsResolver.ParseFpsFromInfo("1280x720 60 fps H.264"));

            var dataDir = Path.Combine(ctx.Root, "old_engine_fps");
            var sp = new StreamPaths(Path.Combine(RootPaths.StreamsDirOf(dataDir), "RunningOldEngine"), ctx.AppDir);
            sp.EnsureDirs();

            var clip15 = sp.VideoPath("clip15.mp4");
            using (var p = Process.Start(new ProcessStartInfo(ctx.FfmpegExe,
                "-hide_banner -loglevel error -y -f lavfi -i testsrc2=s=320x240:r=15 -f lavfi -i sine=f=440:r=44100 -c:v libx264 -preset ultrafast -pix_fmt yuv420p -g 30 -c:a aac -ar 44100 -ac 2 -t 2 " + ProcessUtil.Quote(clip15))
            { UseShellExecute = false, CreateNoWindow = true }))
            {
                p.WaitForExit(20000);
                Assert.Equal(0, p.ExitCode);
            }

            // Giữ mutex của engine như một LiveEngine bản cũ đang chạy dở (chưa restart).
            using (var engineLock = InstanceLock.TryAcquire(InstanceLock.EngineName(sp)))
            {
                Assert.NotNull(engineLock, "Must acquire simulated active engine lock");

                // Trường hợp A: status.json của engine cũ ghi Fps=0 nhưng VideoItem.Info có locale cũ (29,97fps).
                var cfgA = new StreamConfig { Name = "RunningOldEngine", RunMode = RunModes.Running, Server = "demo" };
                cfgA.SetStreamKey("TEST-KEY-OLD-FPS-1");
                cfgA.Videos.Add(new VideoItem { File = "clip15.mp4", Info = "1280x720 29,97fps H.264 / AAC 44.1kHz", DurationSec = 2.0, Ok = true });
                cfgA.Save(sp);

                var stA = new StreamStatus
                {
                    State = StreamStates.Live,
                    Message = "Đang phát",
                    UpdatedUtc = StreamStatus.Iso(DateTime.UtcNow),
                    LiveSinceUtc = StreamStatus.Iso(DateTime.UtcNow.AddMinutes(-5)),
                    BitrateKbps = 2200,
                    Speed = 1.0,
                    Fps = 0,
                    CurrentFile = "clip15.mp4",
                    RunMode = RunModes.Running
                };
                JsonFile.WriteDict(sp.StatusFile, stA.ToDict(), false, false);

                var entryA = LiveTool.Manager.StreamRepository.Load(sp);
                Assert.True(entryA.EngineAlive, "Simulated old engine must be detected as alive");
                Assert.True(entryA.Status.Fps >= 29.0 && entryA.Status.Fps <= 31.0, "Case A expected ~30 FPS fallback, got " + entryA.Status.Fps);
                using (var pfA = new LiveTool.Manager.StreamPopupForm(sp, cfgA, -1, null))
                {
                    pfA.ShowInTaskbar = false;
                    pfA.StartPosition = System.Windows.Forms.FormStartPosition.Manual;
                    pfA.Location = new System.Drawing.Point(-3200, -3200);
                    pfA.Show();
                    pfA.ApplySnapshot(entryA);
                    Assert.Equal("30", pfA.GetMetricText("FPS"));
                }

                // Trường hợp B: VideoItem.Info trống, phải probe clip15.mp4 thật và nhân theo Speed 0.98.
                var cfgB = new StreamConfig { Name = "RunningOldEngine", RunMode = RunModes.Running, Server = "demo" };
                cfgB.SetStreamKey("TEST-KEY-OLD-FPS-2");
                cfgB.Videos.Add(new VideoItem { File = "clip15.mp4", Info = "", DurationSec = 2.0, Ok = true });
                cfgB.Save(sp);

                var stB = new StreamStatus
                {
                    State = StreamStates.Live,
                    Message = "Đang phát",
                    UpdatedUtc = StreamStatus.Iso(DateTime.UtcNow),
                    LiveSinceUtc = StreamStatus.Iso(DateTime.UtcNow.AddMinutes(-5)),
                    BitrateKbps = 2200,
                    Speed = 0.98,
                    Fps = 0,
                    CurrentFile = "1/2 · clip15.mp4",
                    RunMode = RunModes.Running
                };
                JsonFile.WriteDict(sp.StatusFile, stB.ToDict(), false, false);

                var entryB = LiveTool.Manager.StreamRepository.Load(sp);
                Assert.True(entryB.EngineAlive);
                Assert.True(entryB.Status.Fps >= 14.0 && entryB.Status.Fps <= 16.0, "Case B expected ~14.7 FPS probe fallback, got " + entryB.Status.Fps);
                using (var pfB = new LiveTool.Manager.StreamPopupForm(sp, cfgB, -1, null))
                {
                    pfB.ShowInTaskbar = false;
                    pfB.StartPosition = System.Windows.Forms.FormStartPosition.Manual;
                    pfB.Location = new System.Drawing.Point(-3200, -3200);
                    pfB.Show();
                    pfB.ApplySnapshot(entryB);
                    Assert.Equal("15", pfB.GetMetricText("FPS"));
                }
            }
        }

        public static void BackupFailover_Sets_UsingBackupServer_In_Status(TestContext ctx)
        {
            // 1. FormatBitrate >= 10000 kbps sang Mbps
            Assert.Equal("–", ProcessUtil.FormatBitrate(0));
            Assert.Equal("4500 kbps", ProcessUtil.FormatBitrate(4500));
            Assert.Equal("9999 kbps", ProcessUtil.FormatBitrate(9999));
            Assert.Equal("10.0 Mbps", ProcessUtil.FormatBitrate(10000));
            Assert.Equal("18.5 Mbps", ProcessUtil.FormatBitrate(18500));

            // 2. Engine.ApplyBackupFailover
            int fails = 0;
            bool useBackup = false;
            fails++; Assert.False(LiveTool.Engine.Engine.ApplyBackupFailover(StreamConfig.DefaultServer, ref fails, ref useBackup));
            fails++; Assert.False(LiveTool.Engine.Engine.ApplyBackupFailover(StreamConfig.DefaultServer, ref fails, ref useBackup));
            fails++; Assert.True(LiveTool.Engine.Engine.ApplyBackupFailover(StreamConfig.DefaultServer, ref fails, ref useBackup));
            Assert.True(useBackup, "After 3 consecutive failures on default YouTube ingest, must switch to backup server");
            Assert.Equal(0, fails);

            fails = 3;
            Assert.True(LiveTool.Engine.Engine.ApplyBackupFailover(StreamConfig.DefaultServer, ref fails, ref useBackup));
            Assert.False(useBackup, "Next 3 consecutive failures must toggle back to primary server");

            fails = 3;
            Assert.False(LiveTool.Engine.Engine.ApplyBackupFailover("demo", ref fails, ref useBackup), "Demo/custom server must not failover");

            // 3. StreamStatus tuần tự hoá UsingBackupServer + tương thích ngược file cũ
            var dataDir = Path.Combine(ctx.Root, "backup_status_data");
            var sp = new StreamPaths(Path.Combine(RootPaths.StreamsDirOf(dataDir), "BackupStream"), ctx.AppDir);
            sp.EnsureDirs();
            RootSettings.Load(dataDir).Save(dataDir);

            var cfg = new StreamConfig { Name = "BackupStream", RunMode = RunModes.Running, Server = StreamConfig.DefaultServer };
            cfg.SetStreamKey("TEST-KEY-BKP-204");
            cfg.Save(sp);

            var legacyDict = new Dictionary<string, object>
            {
                { "State", StreamStates.Live },
                { "Message", "Đang phát" },
                { "UpdatedUtc", StreamStatus.Iso(DateTime.UtcNow) }
            };
            var legacyLoaded = StreamStatus.FromDict(legacyDict);
            Assert.False(legacyLoaded.UsingBackupServer, "Legacy status without UsingBackupServer key must default false");

            var backupSt = new StreamStatus
            {
                State = StreamStates.Live,
                Message = "Đang phát",
                UpdatedUtc = StreamStatus.Iso(DateTime.UtcNow),
                LiveSinceUtc = StreamStatus.Iso(DateTime.UtcNow.AddMinutes(-1)),
                BitrateKbps = 18500,
                Speed = 1.0,
                Fps = 60,
                UsingBackupServer = true,
                RunMode = RunModes.Running
            };
            JsonFile.WriteDict(sp.StatusFile, backupSt.ToDict(), false, false);
            var diskSt = JsonFile.Read(sp.StatusFile, StreamStatus.FromDict);
            Assert.True(diskSt.UsingBackupServer, "UsingBackupServer == true must roundtrip through status.json");

            // 4. Kiểm chứng UI tooltip trên StreamPopupForm & StreamTable + hiển thị 18.5 Mbps
            using (var engineLock = InstanceLock.TryAcquire(InstanceLock.EngineName(sp)))
            {
                Assert.NotNull(engineLock);
                var entry = LiveTool.Manager.StreamRepository.Load(sp);
                Assert.True(entry.EngineAlive);

                using (var pf = new LiveTool.Manager.StreamPopupForm(sp, cfg, -1, null))
                {
                    pf.ShowInTaskbar = false;
                    pf.StartPosition = System.Windows.Forms.FormStartPosition.Manual;
                    pf.Location = new System.Drawing.Point(-3200, -3200);
                    pf.Show();
                    pf.ApplySnapshot(entry);
                    Assert.Equal("18.5 Mbps", pf.GetMetricText("Bitrate"));
                    Assert.Contains(pf.StatusTooltipText, "?backup=1");
                }

                using (var host = new System.Windows.Forms.Form())
                {
                    var table = new LiveTool.Manager.StreamTable();
                    host.Controls.Add(table);
                    host.CreateControl();
                    table.Update(new List<LiveTool.Manager.StreamEntry> { entry });
                    Assert.Contains(table.GetRowTooltip(sp.Dir), "?backup=1");
                }
            }
        }

        static void StopAndWait(StreamPaths sp)
        {
            try
            {
                var cfg = StreamConfig.Load(sp);
                if (cfg != null) { cfg.RunMode = RunModes.Stopped; cfg.Save(sp); }
                for (int i = 0; i < 30 && ProcessUtil.IsEngineRunning(sp); i++) Thread.Sleep(250);
            }
            catch { }
        }
    }
}
