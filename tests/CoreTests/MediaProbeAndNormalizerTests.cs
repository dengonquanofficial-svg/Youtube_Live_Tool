using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using LiveTool.Core;

namespace LiveTool.Tests
{
    static class MediaProbeAndNormalizerTests
    {
        static void RunFf(string ffmpeg, string args)
        {
            var psi = new ProcessStartInfo(ffmpeg, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
            using (var p = Process.Start(psi))
            {
                var err = p.StandardError.ReadToEndAsync();
                p.WaitForExit(30000);
                if (p.ExitCode != 0) throw new Exception("ffmpeg failed: " + err.Result);
            }
        }

        public static void Probe_AllVariants(TestContext ctx)
        {
            var dir = Path.Combine(ctx.Root, "media_probe");
            Directory.CreateDirectory(dir);
            var ff = ctx.FfmpegExe;

            var validMp4 = Path.Combine(dir, "valid.mp4");
            var noAudioMp4 = Path.Combine(dir, "no_audio.mp4");
            var jpg = Path.Combine(dir, "cover.jpg");
            var attachedMp4 = Path.Combine(dir, "attached.mp4");
            var unflaggedMkv = Path.Combine(dir, "unflagged_v0.mkv");

            RunFf(ff, "-hide_banner -loglevel error -y -f lavfi -i testsrc2=s=640x360:r=30 -f lavfi -i sine=f=440:r=44100 -c:v libx264 -preset ultrafast -pix_fmt yuv420p -g 60 -c:a aac -ar 44100 -ac 2 -t 2 " + ProcessUtil.Quote(validMp4));
            RunFf(ff, "-hide_banner -loglevel error -y -f lavfi -i testsrc=s=640x360:r=30 -c:v libx264 -preset ultrafast -pix_fmt yuv420p -g 60 -an -t 2 " + ProcessUtil.Quote(noAudioMp4));
            RunFf(ff, "-hide_banner -loglevel error -y -f lavfi -i color=c=red:s=320x180 -frames:v 1 " + ProcessUtil.Quote(jpg));
            RunFf(ff, "-hide_banner -loglevel error -y -i " + ProcessUtil.Quote(validMp4) + " -i " + ProcessUtil.Quote(jpg) + " -map 0:v:0 -map 0:a:0 -map 1:v:0 -c copy -disposition:v:1 attached_pic " + ProcessUtil.Quote(attachedMp4));
            RunFf(ff, "-hide_banner -loglevel error -y -i " + ProcessUtil.Quote(jpg) + " -i " + ProcessUtil.Quote(validMp4) + " -map 0:v:0 -map 1:v:0 -map 1:a:0 -c copy " + ProcessUtil.Quote(unflaggedMkv));

            var prevRules = VideoRules.Current;
            try
            {
                VideoRules.Current = new VideoRules { MaxKeyframeSec = 0, WarnNoAudio = false, WarnPlaylistMismatch = false };

                var rValid = MediaProbe.Probe(ff, validMp4, null);
                Assert.True(rValid.Readable && rValid.Ok, "valid.mp4 must be Ok");
                Assert.Equal("h264", rValid.VideoCodec);
                Assert.Equal("aac", rValid.AudioCodec);
                Assert.Equal(640, rValid.Width);
                Assert.Equal(360, rValid.Height);
                Assert.Equal(44100, rValid.SampleRate);
                Assert.Equal(2, rValid.Channels);
                Assert.True(rValid.DurationSec >= 1.8 && rValid.DurationSec <= 2.3);

                var rNoAud = MediaProbe.Probe(ff, noAudioMp4, null);
                Assert.True(rNoAud.Readable && !rNoAud.HasAudio && rNoAud.Ok);

                var rAtt = MediaProbe.Probe(ff, attachedMp4, null);
                Assert.True(rAtt.HasAttachedPic, "attached.mp4 must detect attached pic");
                Assert.Equal("h264", rAtt.VideoCodec);
                Assert.False(rAtt.Critical);
                Assert.True(rAtt.Ok);

                var rMkv = MediaProbe.Probe(ff, unflaggedMkv, null);
                Assert.Equal("mjpeg", rMkv.VideoCodec);
                Assert.True(rMkv.Critical, "Unflagged mjpeg at v:0 must be marked Critical");
            }
            finally
            {
                VideoRules.Current = prevRules;
            }
        }

        public static void Probe_Keyframe_Only_When_Enabled(TestContext ctx)
        {
            var validMp4 = Path.Combine(ctx.Root, "media_probe", "valid.mp4");
            var prev = VideoRules.Current;
            try
            {
                VideoRules.Current = new VideoRules { MaxKeyframeSec = 0 };
                var r0 = MediaProbe.Probe(ctx.FfmpegExe, validMp4, null);
                Assert.Equal(0.0, r0.MaxKeyframeGapSec, "Keyframe scan must NOT run when MaxKeyframeSec == 0");

                VideoRules.Current = new VideoRules { MaxKeyframeSec = 4 };
                var r1 = MediaProbe.Probe(ctx.FfmpegExe, validMp4, null);
                Assert.True(r1.MaxKeyframeGapSec > 0, "Keyframe scan MUST run when MaxKeyframeSec > 0");
            }
            finally { VideoRules.Current = prev; }
        }

        public static void Normalizer_Mkv_Avi_And_AttachedPic(TestContext ctx)
        {
            var dir = Path.Combine(ctx.Root, "norm_test");
            Directory.CreateDirectory(dir);
            var ff = ctx.FfmpegExe;
            var srcMp4 = Path.Combine(ctx.Root, "media_probe", "valid.mp4");

            var mkv = Path.Combine(dir, "song.mkv");
            var avi = Path.Combine(dir, "song.avi");
            RunFf(ff, "-hide_banner -loglevel error -y -i " + ProcessUtil.Quote(srcMp4) + " -c copy " + ProcessUtil.Quote(mkv));
            RunFf(ff, "-hide_banner -loglevel error -y -i " + ProcessUtil.Quote(srcMp4) + " -c copy " + ProcessUtil.Quote(avi));

            string err;
            var out1 = Normalizer.Run(ff, mkv, 640, 360, 30, null, CancellationToken.None, out err);
            Assert.NotNull(out1, "Normalize mkv failed: " + err);
            var out2 = Normalizer.Run(ff, avi, 640, 360, 30, null, CancellationToken.None, out err);
            Assert.NotNull(out2, "Normalize avi failed: " + err);

            Assert.True(!string.Equals(out1, out2, StringComparison.OrdinalIgnoreCase), "song.mkv and song.avi must NOT overwrite each other");
            Assert.True(File.Exists(out1) && File.Exists(out2));

            // Attached pic at v:0 (MP4 with attached_pic FIRST, then h264!)
            var jpg = Path.Combine(ctx.Root, "media_probe", "cover.jpg");
            var attFirst = Path.Combine(dir, "att_first.mp4");
            RunFf(ff, "-hide_banner -loglevel error -y -i " + ProcessUtil.Quote(jpg) + " -i " + ProcessUtil.Quote(srcMp4) +
                      " -map 0:v:0 -map 1:v:0 -map 1:a:0 -c copy -disposition:v:0 attached_pic " + ProcessUtil.Quote(attFirst));

            var outAtt = Normalizer.Run(ff, attFirst, 640, 360, 30, null, CancellationToken.None, out err);
            Assert.NotNull(outAtt, "Normalize attached_pic failed: " + err);

            int code;
            var md5Out = MediaProbe.RunCaptureStderr(ff, "-hide_banner -loglevel error -i " + ProcessUtil.Quote(outAtt) + " -map 0:V:0 -frames:v 8 -f framemd5 -", 15000, out code);
            // framemd5 writes to stdout; let's inspect via Process directly
            var psi = new ProcessStartInfo(ff, "-hide_banner -loglevel error -i " + ProcessUtil.Quote(outAtt) + " -map 0:V:0 -frames:v 8 -f framemd5 -")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
            };
            using (var p = Process.Start(psi))
            {
                var stdout = p.StandardOutput.ReadToEnd();
                p.WaitForExit(15000);
                var hashes = stdout.Split('\n')
                    .Where(l => !string.IsNullOrWhiteSpace(l) && !l.StartsWith("#"))
                    .Select(l => l.Split(',').Last().Trim())
                    .Distinct()
                    .Count();
                Assert.True(hashes > 1, "Normalized attached_pic video must contain moving frames, not static cover art (unique=" + hashes + ")");
            }
        }

        public static void YouTube_Rules_Defaults_And_EdgeCases(TestContext ctx)
        {
            var dir = Path.Combine(ctx.Root, "yt_rules");
            Directory.CreateDirectory(dir);
            var ff = ctx.FfmpegExe;

            var noAudioMp4 = Path.Combine(ctx.Root, "media_probe", "no_audio.mp4");
            var gop10Mp4 = Path.Combine(dir, "gop10.mp4");
            var tailGapMp4 = Path.Combine(dir, "tailgap.mp4");
            var bit10Mp4 = Path.Combine(dir, "tenbit.mp4");
            var aac51Mp4 = Path.Combine(dir, "aac51.mp4");
            var mp3_48kMp4 = Path.Combine(dir, "mp3_48k.mp4");
            var rot90Mp4 = Path.Combine(dir, "rot90.mp4");

            var validSrc = Path.Combine(ctx.Root, "media_probe", "valid.mp4");
            RunFf(ff, "-hide_banner -loglevel error -y -f lavfi -i testsrc2=s=320x240:r=30:d=12 -f lavfi -i sine=f=440:r=44100:d=12 -c:v libx264 -preset ultrafast -pix_fmt yuv420p -g 300 -keyint_min 300 -sc_threshold 0 -c:a aac -ar 44100 -ac 2 " + ProcessUtil.Quote(gop10Mp4));
            RunFf(ff, "-hide_banner -loglevel error -y -f lavfi -i color=c=blue:s=320x240:r=30:d=16 -f lavfi -i sine=f=440:r=44100:d=16 -c:v libx264 -preset ultrafast -pix_fmt yuv420p -g 900 -keyint_min 900 -sc_threshold 0 -force_key_frames \"expr:eq(n,0)+eq(n,30)\" -c:a aac -ar 44100 -ac 2 " + ProcessUtil.Quote(tailGapMp4));
            RunFf(ff, "-hide_banner -loglevel error -y -f lavfi -i testsrc2=s=320x240:r=30:d=2 -f lavfi -i sine=f=440:r=44100:d=2 -c:v libx264 -preset ultrafast -pix_fmt yuv420p10le -g 60 -c:a aac -ar 44100 -ac 2 " + ProcessUtil.Quote(bit10Mp4));
            RunFf(ff, "-hide_banner -loglevel error -y -f lavfi -i testsrc2=s=320x240:r=30:d=2 -f lavfi -i sine=f=440:r=48000:d=2 -af \"pan=5.1|c0=c0|c1=c0|c2=c0|c3=c0|c4=c0|c5=c0\" -c:v libx264 -preset ultrafast -pix_fmt yuv420p -g 60 -c:a aac -ar 48000 -ac 6 " + ProcessUtil.Quote(aac51Mp4));
            RunFf(ff, "-hide_banner -loglevel error -y -f lavfi -i testsrc2=s=320x240:r=30:d=2 -f lavfi -i sine=f=440:r=48000:d=2 -c:v libx264 -preset ultrafast -pix_fmt yuv420p -g 60 -c:a libmp3lame -ar 48000 -ac 2 " + ProcessUtil.Quote(mp3_48kMp4));
            RunFf(ff, "-hide_banner -loglevel error -y -display_rotation 90 -i " + ProcessUtil.Quote(validSrc) + " -c copy " + ProcessUtil.Quote(rot90Mp4));

            var prev = VideoRules.Current;
            try
            {
                VideoRules.Current = new VideoRules();
                Assert.Equal(4, VideoRules.Current.MaxKeyframeSec);
                Assert.True(VideoRules.Current.WarnNoAudio);

                var rNoAud = MediaProbe.Probe(ff, noAudioMp4, null);
                Assert.True(rNoAud.Critical && !rNoAud.Ok, "Audio-less video must be Critical under default rules");

                var rGop = MediaProbe.Probe(ff, gop10Mp4, null);
                Assert.True(rGop.MaxKeyframeGapSec >= 9.0 && !rGop.Ok, "10s GOP must fail <= 4s check: gap=" + rGop.MaxKeyframeGapSec);

                var rTail = MediaProbe.Probe(ff, tailGapMp4, null);
                Assert.True(rTail.MaxKeyframeGapSec >= 14.0 && !rTail.Ok, "Trailing 15s keyframe gap must be caught: gap=" + rTail.MaxKeyframeGapSec);

                var r10 = MediaProbe.Probe(ff, bit10Mp4, null);
                Assert.True(r10.Critical && !r10.Ok, "10-bit H.264 must be marked Critical");

                var r51 = MediaProbe.Probe(ff, aac51Mp4, null);
                Assert.False(r51.Ok, "5.1 audio must emit channel warning");

                var rMp3 = MediaProbe.Probe(ff, mp3_48kMp4, null);
                Assert.True(rMp3.Critical && !rMp3.Ok, "MP3 48kHz incompatible with FLV must be Critical");

                var rRot = MediaProbe.Probe(ff, rot90Mp4, null);
                Assert.Equal(90, rRot.RotationDegrees, "Rotated video must report RotationDegrees == 90");
                Assert.True(rRot.Critical && !rRot.Ok, "Rotated video must be marked Critical");
            }
            finally { VideoRules.Current = prev; }
        }

        public static void Normalizer_AudioAligned_Zero_NonMonotonicDts_In_Concat(TestContext ctx)
        {
            var dir = Path.Combine(ctx.Root, "norm_concat");
            Directory.CreateDirectory(dir);
            var ff = ctx.FfmpegExe;

            var c1 = Path.Combine(dir, "clip1.mp4");
            var c2Raw = Path.Combine(dir, "clip2_raw.mp4");
            var c2 = Path.Combine(dir, "clip2.mp4");
            // Clip 1: audio 70ms longer; Clip 2: audio 180ms shorter + rotated 90 deg 640x360 -> visually 360x640
            RunFf(ff, "-hide_banner -loglevel error -y -f lavfi -i testsrc2=s=360x640:r=30:d=2.00 -f lavfi -i sine=f=440:r=44100:d=2.07 -c:v libx264 -preset ultrafast -pix_fmt yuv420p -g 60 -c:a aac -ar 44100 -ac 2 " + ProcessUtil.Quote(c1));
            RunFf(ff, "-hide_banner -loglevel error -y -f lavfi -i testsrc2=s=640x360:r=25:d=2.20 -f lavfi -i sine=f=660:r=48000:d=2.02 -c:v libx264 -preset ultrafast -pix_fmt yuv420p -g 60 -c:a aac -ar 48000 -ac 2 " + ProcessUtil.Quote(c2Raw));
            RunFf(ff, "-hide_banner -loglevel error -y -display_rotation 90 -i " + ProcessUtil.Quote(c2Raw) + " -c copy " + ProcessUtil.Quote(c2));

            var prev = VideoRules.Current;
            try
            {
                VideoRules.Current = new VideoRules();
                var rawProbe = MediaProbe.Probe(ff, c2, null);
                Assert.Equal(90, rawProbe.RotationDegrees, "Input clip2 must carry 90-degree rotation before normalization");

                string err;
                var n1 = Normalizer.Run(ff, c1, 360, 640, 30, null, CancellationToken.None, out err);
                Assert.NotNull(n1, "Clip1 normalize failed: " + err);
                var n2 = Normalizer.Run(ff, c2, 360, 640, 30, null, CancellationToken.None, out err);
                Assert.NotNull(n2, "Clip2 normalize failed: " + err);

                var p1 = MediaProbe.Probe(ff, n1, null);
                var p2 = MediaProbe.Probe(ff, n2, p1);
                Assert.True(p1.Ok, "Normalized clip1 must be Ok: " + string.Join("; ", p1.Issues.ToArray()));
                Assert.True(p2.Ok, "Normalized clip2 must match clip1 cleanly: " + string.Join("; ", p2.Issues.ToArray()));
                Assert.Equal(0, p2.RotationDegrees, "Normalized rotated clip must clear rotation metadata");
                Assert.Equal(360, p2.Width);
                Assert.Equal(640, p2.Height);

                var pl = Path.Combine(dir, "pl.ffconcat");
                File.WriteAllText(pl, "ffconcat version 1.0\nfile '" + n1.Replace("'", "'\\''") + "'\nfile '" + n2.Replace("'", "'\\''") + "'\n");
                int code;
                var stderr = MediaProbe.RunCaptureStderr(ff,
                    "-hide_banner -nostats -loglevel warning -fflags +genpts -stream_loop 10 -f concat -safe 0 -i " + ProcessUtil.Quote(pl) +
                    " -map 0:V:0 -map 0:a:0? -c copy -avoid_negative_ts make_zero -f flv -flvflags no_duration_filesize -y NUL",
                    30000, out code);
                Assert.Equal(0, code, "Concat loop exited non-zero: " + stderr);
                Assert.False(stderr.IndexOf("non-monoton", StringComparison.OrdinalIgnoreCase) >= 0, "Normalized concat must emit zero Non-monotonic DTS warnings, got: " + stderr);
            }
            finally { VideoRules.Current = prev; }
        }

        public static void Probe_Detects_AvMismatch_And_Normalizer_Seamless_Loop(TestContext ctx)
        {
            var dir = Path.Combine(ctx.Root, "av_seam");
            Directory.CreateDirectory(dir);
            var ff = ctx.FfmpegExe;

            var mismatchMp4 = Path.Combine(dir, "mismatch.mp4");
            RunFf(ff, "-hide_banner -loglevel error -y -f lavfi -i testsrc2=s=640x360:r=30:d=4.0 -f lavfi -i sine=f=440:r=44100:d=4.8 -c:v libx264 -preset ultrafast -pix_fmt yuv420p -g 60 -bf 2 -c:a aac -ar 44100 -ac 2 " + ProcessUtil.Quote(mismatchMp4));

            var prev = VideoRules.Current;
            try
            {
                VideoRules.Current = new VideoRules { MaxKeyframeSec = 4 };
                var rBad = MediaProbe.Probe(ff, mismatchMp4, null);
                Assert.True(rBad.Readable, rBad.Error);
                Assert.True(rBad.AvDurationDiffSec >= 0.5, "Expected A/V duration diff >= 0.5s, got " + rBad.AvDurationDiffSec);
                Assert.False(rBad.Ok, "Clip with 0.8s A/V mismatch must not pass Ok");
                Assert.True(rBad.Issues.Any(s => s.IndexOf("lệch độ dài", StringComparison.OrdinalIgnoreCase) >= 0),
                    "Expected A/V mismatch warning, got: " + string.Join("; ", rBad.Issues.ToArray()));

                string err;
                var normMp4 = Normalizer.Run(ff, mismatchMp4, 640, 360, 30, null, CancellationToken.None, out err);
                Assert.NotNull(normMp4, "Normalizer failed: " + err);

                var rGood = MediaProbe.Probe(ff, normMp4, null);
                Assert.True(rGood.Ok, "Normalized clip must be Ok: " + string.Join("; ", rGood.Issues.ToArray()));
                Assert.True(rGood.AvDurationDiffSec < 0.25, "Normalized clip must align A/V < 0.25s, got " + rGood.AvDurationDiffSec);

                var loopFlv = Path.Combine(dir, "loop.flv");
                int code;
                var muxErr = MediaProbe.RunCaptureStderr(ff,
                    "-hide_banner -loglevel warning -y -fflags +genpts -stream_loop 2 -i " + ProcessUtil.Quote(normMp4) +
                    " -map 0:V:0 -map 0:a:0? -c copy -max_interleave_delta 0 -avoid_negative_ts make_zero -map_metadata -1 -f flv -flvflags no_duration_filesize -t 9 " +
                    ProcessUtil.Quote(loopFlv),
                    30000, out code);
                Assert.Equal(0, code, "FLV loop failed: " + muxErr);
                Assert.False(muxErr.IndexOf("non-monoton", StringComparison.OrdinalIgnoreCase) >= 0, "FLV loop emitted Non-monotonic DTS: " + muxErr);

                var showInfo = MediaProbe.RunCaptureStderr(ff,
                    "-hide_banner -i " + ProcessUtil.Quote(loopFlv) + " -vf \"select='between(t,2.5,6.0)',showinfo\" -f null -",
                    20000, out code);
                var rxPts = new Regex(@"pts_time:([0-9]+(?:\.[0-9]+)?)", RegexOptions.Compiled);
                var pts = new List<double>();
                foreach (Match m in rxPts.Matches(showInfo))
                {
                    double t;
                    if (double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out t))
                        pts.Add(t);
                }
                Assert.True(pts.Count >= 90, "Expected >= 90 frames in [2.5s..6.0s], got " + pts.Count);
                double maxGap = 0;
                for (int i = 1; i < pts.Count; i++) maxGap = Math.Max(maxGap, pts[i] - pts[i - 1]);
                Assert.True(maxGap <= 0.10, "Normalized loop across 4.0s seam must have max frame gap <= 0.10s, got " + maxGap);
            }
            finally { VideoRules.Current = prev; }
        }
    }
}
