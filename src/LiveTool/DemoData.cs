using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using LiveTool.Core;
using LiveTool.Ui;

namespace LiveTool.Manager
{
    static class DemoData
    {
        const string Common = "-c:v libx264 -preset veryfast -pix_fmt yuv420p -r 30 -g 60 -keyint_min 60 -sc_threshold 0 -b:v 1800k -maxrate 1800k -bufsize 3600k -c:a aac -b:a 128k -ar 44100 -ac 2 -t 30 -shortest";

        static readonly string[][] Media =
        {
            new[] { "lofi-1-sang-som.mp4", "-f lavfi -i testsrc2=size=1280x720:rate=30 -f lavfi -i sine=frequency=330:sample_rate=44100 " + Common },
            new[] { "lofi-2-chieu-ta.mp4", "-f lavfi -i smptehdbars=size=1280x720:rate=30 -f lavfi -i sine=frequency=440:sample_rate=44100 " + Common },
            new[] { "lofi-3-dem-khuya.mp4", "-f lavfi -i testsrc=size=1280x720:rate=30 -f lavfi -i sine=frequency=523:sample_rate=44100 " + Common },
            new[] { "mua-roi.mp4", "-f lavfi -i cellauto=s=1280x720:rate=30:rule=110 -f lavfi -i anoisesrc=color=pink:amplitude=0.25:sample_rate=44100 " + Common },
            new[] { "piano-sang.mp4", "-f lavfi -i life=s=1280x720:rate=30:mold=10:ratio=0.1:death_color=#1a1a40:life_color=#e0c070 -f lavfi -i sine=frequency=262:sample_rate=44100 " + Common },
            new[] { "ban-tin-cu.mp4", "-f lavfi -i rgbtestsrc=size=640x360:rate=25 -c:v libx264 -preset veryfast -pix_fmt yuv420p -g 250 -an -t 20" },
        };

        public static void SeedIfNeeded(string appDir, string dataDir)
        {
            var rs = RootSettings.Load(dataDir);
            if (rs.DemoSeeded) return;
            if (StreamRepository.Scan(appDir, dataDir).Count > 0) { rs.DemoSeeded = true; rs.Save(dataDir); return; }
            if (StreamProvisioner.MissingBinaries(appDir).Count > 0) return;

            var toStart = new List<StreamPaths>();
            bool cancelled;
            var err = ProgressDialog.Run(null, "Tạo dữ liệu mẫu (bản preview)", (dlg, ct) =>
            {
                var mediaDir = Path.Combine(dataDir, "demo-media");
                Directory.CreateDirectory(mediaDir);
                var ffmpeg = Path.Combine(appDir, "ffmpeg.exe");
                for (int i = 0; i < Media.Length; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var outFile = Path.Combine(mediaDir, Media[i][0]);
                    if (File.Exists(outFile) && new FileInfo(outFile).Length > 0) continue;
                    dlg.Report("Tạo video mẫu " + (i + 1) + "/" + Media.Length + ": " + Media[i][0], i * 70 / Media.Length);
                    Run(ffmpeg, "-hide_banner -loglevel error -y " + Media[i][1] + " " + ProcessUtil.Quote(outFile), ct);
                }

                var vnNow = VnClock.Now;
                var t0 = new DateTimeOffset(vnNow.Year, vnNow.Month, vnNow.Day, vnNow.Hour, 0, 0, VnClock.Offset).AddHours(2);
                var sched = new ScheduleConfig
                {
                    Kind = ScheduleConfig.KindOnce,
                    OnceStart = ScheduleConfig.FormatDate(t0),
                    OnceEnd = ScheduleConfig.FormatDate(t0.AddHours(3))
                };

                var defs = new[]
                {
                    new Demo { Name = "Lofi Chill 24-7", Mode = PlayModes.Playlist, Run = RunModes.Running, Files = new[] { "lofi-1-sang-som.mp4", "lofi-2-chieu-ta.mp4", "lofi-3-dem-khuya.mp4" } },
                    new Demo { Name = "Mưa Rơi Thư Giãn", Mode = PlayModes.Single, Run = RunModes.Running, Files = new[] { "mua-roi.mp4" } },
                    new Demo { Name = "Piano Thư Giãn", Mode = PlayModes.Single, Run = RunModes.Scheduled, Files = new[] { "piano-sang.mp4" }, Schedule = sched },
                    new Demo { Name = "Tin Tức Tối", Mode = PlayModes.Playlist, Run = RunModes.Stopped, Files = new[] { "lofi-2-chieu-ta.mp4", "ban-tin-cu.mp4" } },
                    new Demo { Name = "Kênh Thử Mất Mạng", Mode = PlayModes.Single, Run = RunModes.Running, Files = new[] { "lofi-3-dem-khuya.mp4" }, Server = "rtmp://127.0.0.1:1/live2" },
                };
                for (int i = 0; i < defs.Length; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var d = defs[i];
                    dlg.Report("Tạo luồng mẫu " + (i + 1) + "/" + defs.Length + ": " + d.Name, 70 + i * 30 / defs.Length);
                    var staging = StreamProvisioner.CreateStaging(appDir, dataDir);
                    var cfg = StreamConfig.Load(staging);
                    cfg.Name = d.Name;
                    cfg.PlayMode = d.Mode;
                    cfg.Shuffle = d.Name.StartsWith("Lofi");
                    cfg.SetStreamKey("demo-" + (1000 + i) + "-abcd-efgh-ijkl", rs.UseServiceMode);
                    if (d.Server != null) cfg.Server = d.Server;
                    if (d.Schedule != null) cfg.Schedule = d.Schedule;
                    ProbeResult reference = null;
                    foreach (var f in d.Files)
                    {
                        string used;
                        var name = VideoImporter.Import(Path.Combine(mediaDir, f), staging.VideosDir, ImportMethod.Auto, pct => { }, ct, out used);
                        var r = MediaProbe.Probe(staging.FfmpegExe, staging.VideoPath(name), d.Mode == PlayModes.Playlist ? reference : null);
                        if (reference == null) reference = r;
                        cfg.Videos.Add(new VideoItem
                        {
                            File = name,
                            Info = r.Summary,
                            DurationSec = r.DurationSec,
                            Ok = r.Ok,
                            Critical = r.Critical,
                            Issues = r.Readable ? string.Join("\n", r.Issues.ToArray()) : r.Error
                        });
                    }
                    cfg.RunMode = d.Run;
                    cfg.Save(staging);
                    var p = StreamProvisioner.Promote(appDir, dataDir, staging, d.Name);
                    if (d.Run != RunModes.Stopped) toStart.Add(p);
                }
            }, out cancelled);

            if (err != null)
            {
                FluentDialog.Error(null, "Chưa tạo đủ dữ liệu mẫu", err.Message);
                return;
            }
            foreach (var p in toStart) { string e; ProcessUtil.StartEngine(p, out e); }
            rs = RootSettings.Load(dataDir);
            rs.DemoSeeded = true;
            rs.Save(dataDir);
        }

        sealed class Demo
        {
            public string Name, Mode, Run, Server;
            public string[] Files;
            public ScheduleConfig Schedule;
        }

        static void Run(string exe, string args, CancellationToken ct)
        {
            var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
            using (var p = Process.Start(psi))
            {
                var err = p.StandardError.ReadToEndAsync();
                while (!p.WaitForExit(300))
                {
                    if (ct.IsCancellationRequested) { try { p.Kill(); } catch { } ct.ThrowIfCancellationRequested(); }
                }
                if (p.ExitCode != 0) throw new Exception("ffmpeg lỗi khi tạo video mẫu: " + err.Result.Trim());
            }
        }
    }
}
