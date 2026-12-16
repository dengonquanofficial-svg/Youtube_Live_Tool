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

        public static void Normalizer_ColorMatrix_Timescale90k_And_48kHz_Match(TestContext ctx)
        {
            var dir = Path.Combine(ctx.Root, "norm_48k_2997");
            Directory.CreateDirectory(dir);
            var ff = ctx.FfmpegExe;

            var v0 = Path.Combine(dir, "clip0_720p_2997_48k.mp4");
            var v1 = Path.Combine(dir, "clip1_360p_25_mp3_full.mp4");

            // Clip đầu: 720p 29.97fps AAC 48kHz nhưng tbn=15360, profile Main, chưa gắn bt709/tv
            RunFf(ff, "-hide_banner -loglevel error -y -f lavfi -i testsrc2=s=1280x720:r=30000/1001:d=2.0 -f lavfi -i sine=f=440:r=48000:d=2.0 -c:v libx264 -preset ultrafast -profile:v main -pix_fmt yuv420p -g 60 -video_track_timescale 15360 -c:a aac -ar 48000 -ac 2 " + ProcessUtil.Quote(v0));
            // Clip hai: 360p 25fps yuvj420p full-range, Baseline, tbn=12800, MP3 44.1kHz
            RunFf(ff, "-hide_banner -loglevel error -y -f lavfi -i testsrc2=s=640x360:r=25:d=2.0 -f lavfi -i sine=f=660:r=44100:d=2.0 -vf format=yuvj420p -c:v libx264 -preset ultrafast -profile:v baseline -pix_fmt yuvj420p -g 50 -video_track_timescale 12800 -c:a libmp3lame -ar 44100 -ac 2 " + ProcessUtil.Quote(v1));

            var prev = VideoRules.Current;
            try
            {
                VideoRules.Current = new VideoRules { MaxKeyframeSec = 4 };
                var p0 = MediaProbe.Probe(ff, v0, null);
                int w, h, sr; double fps;
                Normalizer.ResolveTargetSpec(p0, out w, out h, out fps, out sr);
                Assert.Equal(1280, w);
                Assert.Equal(720, h);
                Assert.Equal(48000, sr);
                Assert.True(Math.Abs(fps - 29.97) < 0.05, "Expected ~29.97 fps, got " + fps);
                Assert.False(Normalizer.MatchesNormalizedSpec(p0, w, h, fps, sr),
                    "Unnormalized Main-profile 15360-tbn video0 must also be picked up to unify playlist");

                string err;
                var n0 = Normalizer.Run(ff, v0, w, h, fps, sr, null, CancellationToken.None, out err);
                Assert.NotNull(n0, "Normalize clip0 failed: " + err);
                var n1 = Normalizer.Run(ff, v1, w, h, fps, sr, null, CancellationToken.None, out err);
                Assert.NotNull(n1, "Normalize clip1 failed: " + err);

                var r0 = MediaProbe.Probe(ff, n0, null);
                var r1 = MediaProbe.Probe(ff, n1, r0);

                Assert.True(r0.Ok, "Normalized clip0 must be Ok: " + string.Join("; ", r0.Issues.ToArray()));
                Assert.True(r1.Ok, "Normalized clip1 must match clip0 100%: " + string.Join("; ", r1.Issues.ToArray()));
                Assert.Equal(r0.Signature, r1.Signature, "Normalized playlist signatures must match 100%");
                Assert.Equal(90000, r0.Timescale);
                Assert.Equal(90000, r1.Timescale);
                Assert.Equal("bt709", r0.ColorSpace);
                Assert.Equal("tv", r0.ColorRange);
                Assert.Equal("bt709", r1.ColorSpace);
                Assert.Equal("tv", r1.ColorRange);
                Assert.False(r0.IsFullRange || r1.IsFullRange);
                Assert.Equal(48000, r0.SampleRate);
                Assert.Equal(48000, r1.SampleRate);
                Assert.True(Math.Abs(r0.Fps - 29.97) <= 0.05 && Math.Abs(r1.Fps - 29.97) <= 0.05, "Expected 29.97 fps output");
                Assert.True(r0.MaxKeyframeGapSec <= 2.2 && r1.MaxKeyframeGapSec <= 2.2, "Expected <= 2s keyframe interval");
                Assert.True(Normalizer.MatchesNormalizedSpec(r0, w, h, fps, sr));

                int code;
                var infoOut = MediaProbe.RunCaptureStderr(ff, "-hide_banner -nostdin -i " + ProcessUtil.Quote(n0), 10000, out code);
                Assert.Contains(infoOut, "Audio: aac");
            }
            finally { VideoRules.Current = prev; }
        }

        public static void Probe_Detects_TbnMismatch_OddRes_HighFps_And_FullRange(TestContext ctx)
        {
            var dir = Path.Combine(ctx.Root, "probe_v204");
            Directory.CreateDirectory(dir);
            var ff = ctx.FfmpegExe;

            var tbn90 = Path.Combine(dir, "tbn90.mp4");
            var tbn15 = Path.Combine(dir, "tbn15.mp4");
            var fps75 = Path.Combine(dir, "fps75.mp4");
            var fullMp4 = Path.Combine(dir, "fullrange.mp4");

            RunFf(ff, "-hide_banner -loglevel error -y -f lavfi -i testsrc2=s=640x360:r=30:d=2 -f lavfi -i sine=f=440:r=44100:d=2 -c:v libx264 -preset ultrafast -profile:v high -pix_fmt yuv420p -g 60 -video_track_timescale 90000 -c:a aac -ar 44100 -ac 2 " + ProcessUtil.Quote(tbn90));
            RunFf(ff, "-hide_banner -loglevel error -y -f lavfi -i testsrc2=s=640x360:r=30:d=2 -f lavfi -i sine=f=440:r=44100:d=2 -c:v libx264 -preset ultrafast -profile:v high -pix_fmt yuv420p -g 60 -video_track_timescale 15360 -c:a aac -ar 44100 -ac 2 " + ProcessUtil.Quote(tbn15));
            RunFf(ff, "-hide_banner -loglevel error -y -f lavfi -i testsrc2=s=320x240:r=75:d=2 -f lavfi -i sine=f=440:r=44100:d=2 -c:v libx264 -preset ultrafast -pix_fmt yuv420p -g 150 -c:a aac -ar 44100 -ac 2 " + ProcessUtil.Quote(fps75));
            RunFf(ff, "-hide_banner -loglevel error -y -f lavfi -i testsrc2=s=320x240:r=30:d=2 -f lavfi -i sine=f=440:r=44100:d=2 -vf format=yuvj420p -c:v libx264 -preset ultrafast -pix_fmt yuvj420p -g 60 -c:a aac -ar 44100 -ac 2 " + ProcessUtil.Quote(fullMp4));

            var prev = VideoRules.Current;
            try
            {
                VideoRules.Current = new VideoRules { MaxKeyframeSec = 0 };

                var r90 = MediaProbe.Probe(ff, tbn90, null);
                var r15 = MediaProbe.Probe(ff, tbn15, r90);
                Assert.Equal(90000, r90.Timescale);
                Assert.Equal(15360, r15.Timescale);
                Assert.True(r90.Signature != r15.Signature, "Different timescale must yield different Signature");
                Assert.False(r15.Ok, "Different timescale vs clip0 must warn in playlist check");

                var r75 = MediaProbe.Probe(ff, fps75, null);
                Assert.True(r75.Fps > 60 && !r75.Ok, "Expected FPS > 60 warning; Fps=" + r75.Fps + " Ok=" + r75.Ok);
                Assert.True(r75.Issues.Any(s => s.Contains("60 fps")), "Must warn FPS > 60: " + string.Join("; ", r75.Issues.ToArray()));

                var rFull = MediaProbe.Probe(ff, fullMp4, null);
                Assert.True(rFull.IsFullRange && !rFull.Ok, "Must flag yuvj420p full-range video");
                Assert.True(rFull.Issues.Any(s => s.IndexOf("full-range", StringComparison.OrdinalIgnoreCase) >= 0));

                // Kiểm tra độ phân giải lẻ, > 4K, HDR bt2020 và bitrate vượt ngưỡng (>40 Mbps ở >1080p, >15 Mbps ở <=1080p)
                var syn = new ProbeResult();
                MediaProbe.ParseProbeOutput(
                    "  Duration: 00:00:10.00, start: 0.000000, bitrate: 45500 kb/s\n" +
                    "    Stream #0:0[0x1]: Video: h264 (High), yuv420p(tv, bt2020nc/bt2020/smpte2084), 5121x2881, 45000 kb/s, 30 fps, 30 tbr, 90k tbn\n" +
                    "    Stream #0:1[0x2]: Audio: aac, 48000 Hz, stereo, fltp, 192 kb/s\n", syn);
                MediaProbe.EvaluateRules(syn, null, VideoRules.Current);
                Assert.True(syn.IsHdrOrWideGamut, "Must detect HDR/BT.2020");
                Assert.Equal(45000, syn.VideoBitrateKbps);
                Assert.True(syn.Issues.Any(s => s.Contains("cạnh lẻ")), "Missing odd resolution warning");
                Assert.True(syn.Issues.Any(s => s.Contains("4K")), "Missing >4K warning");
                Assert.True(syn.Issues.Any(s => s.Contains("HDR/BT.2020")), "Missing HDR/BT.2020 warning");
                Assert.True(syn.Issues.Any(s => s.Contains("Bitrate nguồn cao")), "Missing >40Mbps 4K high bitrate warning");

                var syn1080 = new ProbeResult();
                MediaProbe.ParseProbeOutput(
                    "  Duration: 00:00:10.00, start: 0.000000, bitrate: 18500 kb/s\n" +
                    "    Stream #0:0[0x1]: Video: h264 (High), yuv420p(tv, bt709), 1920x1080, 18000 kb/s, 30 fps, 30 tbr, 90k tbn\n" +
                    "    Stream #0:1[0x2]: Audio: aac, 48000 Hz, stereo, fltp, 192 kb/s\n", syn1080);
                MediaProbe.EvaluateRules(syn1080, null, VideoRules.Current);
                Assert.True(syn1080.Issues.Any(s => s.Contains("Bitrate nguồn cao")), "Missing >15Mbps 1080p high bitrate warning");
            }
            finally { VideoRules.Current = prev; }
        }

        public static void Normalizer_Playlist3Videos_SinglePass_CollectsAllTargets(TestContext ctx)
        {
            var dir = Path.Combine(ctx.Root, "norm_playlist3");
            Directory.CreateDirectory(dir);
            var ff = ctx.FfmpegExe;

            var f0 = Path.Combine(dir, "v0.mp4");
            var f1 = Path.Combine(dir, "v1.mp4");
            var f2 = Path.Combine(dir, "v2.mp4");
            var f3 = Path.Combine(dir, "v3_bad.mp4");

            // v0 & v1 khớp chữ ký gốc (720p Main 15360 tbn), nhưng đều chưa đạt MatchesNormalizedSpec (High, 90k tbn, bt709/tv).
            RunFf(ff, "-hide_banner -loglevel error -y -f lavfi -i testsrc2=s=1280x720:r=30:d=1.5 -f lavfi -i sine=f=440:r=48000:d=1.5 -c:v libx264 -preset ultrafast -profile:v main -pix_fmt yuv420p -g 60 -video_track_timescale 15360 -c:a aac -ar 48000 -ac 2 " + ProcessUtil.Quote(f0));
            File.Copy(f0, f1, true);
            // v2 lệch chuẩn hoàn toàn (360p Baseline 25fps MP3 44.1kHz).
            RunFf(ff, "-hide_banner -loglevel error -y -f lavfi -i testsrc2=s=640x360:r=25:d=1.5 -f lavfi -i sine=f=660:r=44100:d=1.5 -c:v libx264 -preset ultrafast -profile:v baseline -pix_fmt yuv420p -g 50 -video_track_timescale 12800 -c:a libmp3lame -ar 44100 -ac 2 " + ProcessUtil.Quote(f2));
            File.Copy(f2, f3, true);

            var prev = VideoRules.Current;
            try
            {
                VideoRules.Current = new VideoRules { MaxKeyframeSec = 4 };
                var p0 = MediaProbe.Probe(ff, f0, null);
                var p1 = MediaProbe.Probe(ff, f1, p0);
                var p2 = MediaProbe.Probe(ff, f2, p0);
                Assert.True(p0.Ok, "v0 alone must initially look Ok");
                Assert.True(p1.Ok, "v1 matching v0 initially must look Ok");
                Assert.False(p2.Ok, "v2 mismatching v0 must fail Ok");

                var items = new List<VideoItem>
                {
                    new VideoItem { File = "v0.mp4", DurationSec = p0.DurationSec, Info = p0.Short, Ok = p0.Ok },
                    new VideoItem { File = "v1.mp4", DurationSec = p1.DurationSec, Info = p1.Short, Ok = p1.Ok },
                    new VideoItem { File = "v2.mp4", DurationSec = p2.DurationSec, Info = p2.Short, Ok = p2.Ok }
                };

                int w, h, sr; double fps;
                var targets = Normalizer.SelectPlaylistTargets(items, v => MediaProbe.Probe(ff, Path.Combine(dir, v.File), null), out w, out h, out fps, out sr);
                Assert.Equal(3, targets.Count, "Single pass must collect v0, v1, AND v2 together");
                Assert.Equal("v0.mp4", targets[0].File);
                Assert.Equal("v1.mp4", targets[1].File);
                Assert.Equal("v2.mp4", targets[2].File);
                Assert.Equal(1280, w);
                Assert.Equal(720, h);
                Assert.Equal(48000, sr);

                foreach (var t in targets)
                {
                    string err;
                    var outPath = Normalizer.Run(ff, Path.Combine(dir, t.File), w, h, fps, sr, null, CancellationToken.None, out err);
                    Assert.NotNull(outPath, "Normalize " + t.File + " failed: " + err);
                    t.File = Path.GetFileName(outPath);
                }

                var r0 = MediaProbe.Probe(ff, Path.Combine(dir, items[0].File), null);
                var r1 = MediaProbe.Probe(ff, Path.Combine(dir, items[1].File), r0);
                var r2 = MediaProbe.Probe(ff, Path.Combine(dir, items[2].File), r0);
                Assert.True(r0.Ok, "Normalized v0 must be Ok: " + string.Join("; ", r0.Issues.ToArray()));
                Assert.True(r1.Ok, "Normalized v1 must match r0: " + string.Join("; ", r1.Issues.ToArray()));
                Assert.True(r2.Ok, "Normalized v2 must match r0: " + string.Join("; ", r2.Issues.ToArray()));
                Assert.Equal(r0.Signature, r1.Signature);
                Assert.Equal(r0.Signature, r2.Signature);
                Assert.Equal(90000, r0.Timescale);
                Assert.Equal(90000, r1.Timescale);
                Assert.Equal(90000, r2.Timescale);

                // Khi 3 video đầu đã đạt NormalizedSpec và thêm 1 video lỗi, chỉ chọn đúng video lỗi mới.
                items[0].Info = r0.Short; items[0].Ok = true;
                items[1].Info = r1.Short; items[1].Ok = true;
                items[2].Info = r2.Short; items[2].Ok = true;
                var badItem = new VideoItem { File = "v3_bad.mp4", Info = p2.Short, Ok = false };
                items.Add(badItem);

                var targets2 = Normalizer.SelectPlaylistTargets(items, v => MediaProbe.Probe(ff, Path.Combine(dir, v.File), null), out w, out h, out fps, out sr);
                Assert.Equal(1, targets2.Count, "Already-normalized v0/v1/v2 must not be re-encoded");
                Assert.Equal("v3_bad.mp4", targets2[0].File);
            }
            finally { VideoRules.Current = prev; }
        }

        public static void Portrait_1080x1920_And_720x1280_Bitrate_Level_And_Threshold()
        {
            Assert.Equal(4500, Normalizer.BitrateFor(1080, 30));
            Assert.Equal(6800, Normalizer.BitrateFor(1080, 60));
            Assert.Equal(3000, Normalizer.BitrateFor(720, 30));
            Assert.Equal(4500, Normalizer.BitrateFor(720, 60));

            int br; string level; bool useBt709;
            Normalizer.ResolveEncodeParams(1080, 1920, 30, out br, out level, out useBt709);
            Assert.Equal(4500, br); Assert.Equal("4.1", level); Assert.True(useBt709);

            Normalizer.ResolveEncodeParams(1080, 1920, 60, out br, out level, out useBt709);
            Assert.Equal(6800, br); Assert.Equal("4.2", level); Assert.True(useBt709);

            Normalizer.ResolveEncodeParams(720, 1280, 30, out br, out level, out useBt709);
            Assert.Equal(3000, br); Assert.Equal("4.1", level); Assert.True(useBt709);

            Normalizer.ResolveEncodeParams(720, 1280, 60, out br, out level, out useBt709);
            Assert.Equal(4500, br); Assert.Equal("4.2", level); Assert.True(useBt709);

            Normalizer.ResolveEncodeParams(480, 854, 30, out br, out level, out useBt709);
            Assert.Equal(1500, br); Assert.Equal("4.1", level); Assert.False(useBt709);

            Normalizer.ResolveEncodeParams(2160, 3840, 30, out br, out level, out useBt709);
            Assert.Equal(18000, br); Assert.Equal("5.1", level); Assert.True(useBt709);

            // Portrait SD 480x854 (shortSide < 720) không đòi hỏi bt709 trong MatchesNormalizedSpec
            var rules = new VideoRules { MaxKeyframeSec = 0 };
            var sdPortrait = new ProbeResult();
            MediaProbe.ParseProbeOutput(
                "  Duration: 00:00:10.00, start: 0.000000, bitrate: 1700 kb/s\n" +
                "    Stream #0:0[0x1]: Video: h264 (High), yuv420p(tv, progressive), 480x854, 1500 kb/s, 30 fps, 30 tbr, 90k tbn\n" +
                "    Stream #0:1[0x2]: Audio: aac, 48000 Hz, stereo, fltp, 192 kb/s\n", sdPortrait);
            MediaProbe.EvaluateRules(sdPortrait, null, rules);
            Assert.True(sdPortrait.Ok, "480x854 portrait normalized clip should be Ok");
            Assert.True(Normalizer.MatchesNormalizedSpec(sdPortrait, 480, 854, 30, 48000));

            // 1080x1920 dùng ngưỡng 15 Mbps (không phải 40 Mbps của 4K)
            var portrait1080High = new ProbeResult();
            MediaProbe.ParseProbeOutput(
                "  Duration: 00:00:10.00, start: 0.000000, bitrate: 18500 kb/s\n" +
                "    Stream #0:0[0x1]: Video: h264 (High), yuv420p(tv, bt709), 1080x1920, 18000 kb/s, 30 fps, 30 tbr, 90k tbn\n" +
                "    Stream #0:1[0x2]: Audio: aac, 48000 Hz, stereo, fltp, 192 kb/s\n", portrait1080High);
            MediaProbe.EvaluateRules(portrait1080High, null, rules);
            Assert.True(portrait1080High.Issues.Any(s => s.Contains("Bitrate nguồn cao") && s.Contains("15.0 Mbps")),
                "1080x1920 at 18000 kb/s must trigger 15.0 Mbps warning, got: " + string.Join("; ", portrait1080High.Issues.ToArray()));

            var portrait1080Good = new ProbeResult();
            MediaProbe.ParseProbeOutput(
                "  Duration: 00:00:10.00, start: 0.000000, bitrate: 6200 kb/s\n" +
                "    Stream #0:0[0x1]: Video: h264 (High), yuv420p(tv, bt709), 1080x1920, 6000 kb/s, 30 fps, 30 tbr, 90k tbn\n" +
                "    Stream #0:1[0x2]: Audio: aac, 48000 Hz, stereo, fltp, 192 kb/s\n", portrait1080Good);
            MediaProbe.EvaluateRules(portrait1080Good, null, rules);
            Assert.True(portrait1080Good.Ok, "1080x1920 at 6000 kb/s must pass Ok");

            // 720x1280 dùng ngưỡng 15 Mbps
            var portrait720High = new ProbeResult();
            MediaProbe.ParseProbeOutput(
                "  Duration: 00:00:10.00, start: 0.000000, bitrate: 16500 kb/s\n" +
                "    Stream #0:0[0x1]: Video: h264 (High), yuv420p(tv, bt709), 720x1280, 16000 kb/s, 30 fps, 30 tbr, 90k tbn\n" +
                "    Stream #0:1[0x2]: Audio: aac, 48000 Hz, stereo, fltp, 192 kb/s\n", portrait720High);
            MediaProbe.EvaluateRules(portrait720High, null, rules);
            Assert.True(portrait720High.Issues.Any(s => s.Contains("Bitrate nguồn cao")), "720x1280 at 16000 kb/s must trigger high bitrate warning");

            var portrait720Good = new ProbeResult();
            MediaProbe.ParseProbeOutput(
                "  Duration: 00:00:10.00, start: 0.000000, bitrate: 4700 kb/s\n" +
                "    Stream #0:0[0x1]: Video: h264 (High), yuv420p(tv, bt709), 720x1280, 4500 kb/s, 60 fps, 60 tbr, 90k tbn\n" +
                "    Stream #0:1[0x2]: Audio: aac, 48000 Hz, stereo, fltp, 192 kb/s\n", portrait720Good);
            MediaProbe.EvaluateRules(portrait720Good, null, rules);
            Assert.True(portrait720Good.Ok, "720x1280 at 4500 kb/s 60fps must pass Ok");

            // 1920x1080 có cờ xoay 90° (effective portrait 1080x1920) cũng áp dụng shortSide=1080
            var rotatedHigh = new ProbeResult();
            MediaProbe.ParseProbeOutput(
                "  Duration: 00:00:10.00, start: 0.000000, bitrate: 18500 kb/s\n" +
                "    Stream #0:0[0x1]: Video: h264 (High), yuv420p(tv, bt709), 1920x1080, 18000 kb/s, 30 fps, 30 tbr, 90k tbn\n" +
                "    Side data:\n" +
                "      displaymatrix: rotation of -90.00 degrees\n" +
                "    Stream #0:1[0x2]: Audio: aac, 48000 Hz, stereo, fltp, 192 kb/s\n", rotatedHigh);
            MediaProbe.EvaluateRules(rotatedHigh, null, rules);
            Assert.True(rotatedHigh.Issues.Any(s => s.Contains("Bitrate nguồn cao")), "Rotated 1920x1080 at 18000 kb/s must warn");
        }
    }
}
