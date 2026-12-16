using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace LiveTool.Core
{
    /// <summary>Kết quả kiểm tra một file video.</summary>
    public sealed class ProbeResult
    {
        public bool Readable;
        public string Error = "";
        public string VideoCodec = "";
        public string VideoProfile = "";
        public string AudioCodec = "";
        public int Width, Height;
        public string PixFmt = "";
        public double Fps;
        public int Timescale;
        public string ColorSpace = "";
        public string ColorRange = "";
        public bool IsFullRange;
        public bool IsHdrOrWideGamut;
        public int TotalBitrateKbps;
        public int VideoBitrateKbps;
        public bool VariableFps;
        public int SampleRate;
        public int Channels;
        public bool HasAudio;
        public bool HasAttachedPic;
        public int RotationDegrees;
        public double DurationSec;
        public double StartSec;
        public double AvDurationDiffSec;
        public double MaxKeyframeGapSec;
        public List<string> Issues = new List<string>();

        public bool Critical;
        public bool Ok { get { return Readable && Issues.Count == 0; } }

        public string Short
        {
            get
            {
                return string.Format(CultureInfo.InvariantCulture, "{0}x{1} {2:0.##}fps {3}",
                    Width, Height, Fps,
                    HasAudio ? AudioCodec.ToUpperInvariant() + " " + (SampleRate / 1000.0).ToString("0.#", CultureInfo.InvariantCulture) + "kHz" : "không tiếng");
            }
        }

        public string Signature
        {
            get
            {
                return string.Format(CultureInfo.InvariantCulture, "{0}|{1}|{2}x{3}|{4}|{5:0.##}|{6}|{7}|{8}|{9}",
                    VideoCodec, VideoProfile, Width, Height, PixFmt, Fps, Timescale, AudioCodec, SampleRate, Channels);
            }
        }

        public string Summary
        {
            get
            {
                if (!Readable) return "Không đọc được: " + Error;
                var v = string.Format(CultureInfo.InvariantCulture, "{0}x{1} {2:0.##}fps {3}",
                    Width, Height, Fps,
                    VideoCodec.ToUpperInvariant() == "H264" ? "H.264" : VideoCodec.ToUpperInvariant());
                var a = HasAudio
                    ? string.Format(CultureInfo.InvariantCulture, "{0} {1:0.#}kHz", AudioCodec.ToUpperInvariant(), SampleRate / 1000.0)
                    : "không tiếng";
                var safeSec = Math.Max(0, Math.Min(315360000, DurationSec));
                return v + " / " + a + " · " + ProcessUtil.FormatDuration(TimeSpan.FromSeconds(safeSec));
            }
        }
    }

    /// <summary>Phân tích thông số video thuần bằng ffmpeg.exe (không cần ffprobe.exe).</summary>
    public static class MediaProbe
    {
        static readonly Regex RxDuration = new Regex(@"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)", RegexOptions.Compiled);
        static readonly Regex RxDurationBitrate = new Regex(@"bitrate:\s*(\d+)\s*kb/s", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxStream = new Regex(@"^\s*Stream\s+#0:\d+[^:]*:\s*(Video|Audio):\s*(.+)$", RegexOptions.Compiled);
        static readonly Regex RxRes = new Regex(@"\b(\d{2,5})x(\d{2,5})\b", RegexOptions.Compiled);
        static readonly Regex RxFps = new Regex(@"\b(\d+(?:\.\d+)?)\s+fps\b", RegexOptions.Compiled);
        static readonly Regex RxTbr = new Regex(@"\b(\d+(?:\.\d+)?)\s+tbr\b", RegexOptions.Compiled);
        static readonly Regex RxTbn = new Regex(@"\b(\d+(?:\.\d+)?)\s*([kKmM])?\s+tbn\b", RegexOptions.Compiled);
        static readonly Regex RxStreamBitrate = new Regex(@"\b(\d+)\s*kb/s\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxVideoProfile = new Regex(@"^[a-z0-9_]+\s*\(([^)]+)\)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxColorTv = new Regex(@"\btv\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxColorPc = new Regex(@"\bpc\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxHz = new Regex(@"\b(\d+)\s+Hz\b", RegexOptions.Compiled);
        static readonly Regex RxChannels = new Regex(@"\b(\d+)\s+channels?\b", RegexOptions.Compiled);
        static readonly Regex RxPtsTime = new Regex(@"pts_time:([0-9]+(?:\.[0-9]+)?)", RegexOptions.Compiled);
        static readonly Regex RxDisplayRotation = new Regex(@"displaymatrix:\s*rotation\s+of\s+(-?\d+(?:\.\d+)?)\s*degrees", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        static readonly Regex RxRotateMeta = new Regex(@"^\s*rotate\s*:\s*(-?\d+)\s*$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        static readonly Regex RxStartSec = new Regex(@"start:\s*([0-9.\-]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxProgressTime = new Regex(@"time=(\d+):(\d+):(\d+(?:\.\d+)?)", RegexOptions.Compiled);

        public static string RunCaptureStderr(string exe, string args, int timeoutMs, out int exitCode)
        {
            exitCode = -1;
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            using (var p = Process.Start(psi))
            {
                var err = new StringBuilder();
                p.ErrorDataReceived += (s, e) => { if (e.Data != null && err.Length < 256 * 1024) err.AppendLine(e.Data); };
                p.BeginErrorReadLine();
                var outTask = p.StandardOutput.ReadToEndAsync();
                if (!p.WaitForExit(timeoutMs))
                {
                    try { p.Kill(); } catch { }
                    try { p.WaitForExit(3000); } catch { }
                    throw new TimeoutException("ffmpeg chạy quá lâu.");
                }
                p.WaitForExit();
                try { var _ = outTask.Result; } catch { }
                exitCode = p.ExitCode;
                return err.ToString();
            }
        }

        /// <summary>Kiểm tra file bằng ffmpeg.exe. reference != null: so khớp thông số với video đầu playlist.</summary>
        public static ProbeResult Probe(string ffmpegExe, string file, ProbeResult reference)
        {
            var r = new ProbeResult();
            try
            {
                if (string.IsNullOrEmpty(ffmpegExe) || !File.Exists(ffmpegExe)) { r.Error = "Thiếu ffmpeg.exe"; return r; }
                if (!File.Exists(file)) { r.Error = "Không tìm thấy file"; return r; }
                int code;
                var stderr = RunCaptureStderr(ffmpegExe, "-hide_banner -nostdin -i " + ProcessUtil.Quote(file), 30000, out code);
                ParseProbeOutput(stderr, r);
                if (!r.Readable) return r;

                var rules = VideoRules.Current ?? new VideoRules();
                if (rules.MaxKeyframeSec > 0)
                    r.MaxKeyframeGapSec = KeyframeGap(ffmpegExe, file, r.DurationSec);
                if (r.HasAudio && r.DurationSec >= 1.5)
                    r.AvDurationDiffSec = CheckAvTailMismatch(ffmpegExe, file, r.DurationSec);

                EvaluateRules(r, reference, rules);
            }
            catch (Exception ex)
            {
                r.Readable = false;
                r.Error = ex.Message;
            }
            return r;
        }

        public static void EvaluateRules(ProbeResult r, ProbeResult reference, VideoRules rules = null)
        {
            if (r == null || !r.Readable) return;
            rules = rules ?? VideoRules.Current ?? new VideoRules();
            r.Issues.Clear();
            r.Critical = false;

            if (!string.Equals(r.VideoCodec, "h264", StringComparison.OrdinalIgnoreCase))
            {
                r.Critical = true;
                r.Issues.Add("Hình dạng " + r.VideoCodec.ToUpperInvariant() + ": YouTube RTMP chỉ nhận H.264. Bấm Chuẩn hoá trước khi phát.");
            }
            if (r.RotationDegrees != 0)
            {
                r.Critical = true;
                r.Issues.Add("Video có cờ xoay " + r.RotationDegrees + "° (quay điện thoại): đẩy trực tiếp lên FLV/YouTube sẽ bị xoay sai chiều. Bấm Chuẩn hoá trước khi phát.");
            }
            if (r.HasAudio && !string.Equals(r.AudioCodec, "aac", StringComparison.OrdinalIgnoreCase) && !string.Equals(r.AudioCodec, "mp3", StringComparison.OrdinalIgnoreCase))
            {
                r.Critical = true;
                r.Issues.Add("Tiếng dạng " + r.AudioCodec.ToUpperInvariant() + ": RTMP chỉ nhận AAC hoặc MP3. Bấm Chuẩn hoá trước khi phát.");
            }
            if (IsHighBitDepthPixFmt(r.PixFmt))
            {
                r.Critical = true;
                r.Issues.Add("Màu " + r.PixFmt + " (10-bit+): YouTube RTMP H.264 yêu cầu 8-bit (yuv420p). Bấm Chuẩn hoá trước khi phát.");
            }
            else if (r.IsFullRange)
            {
                r.Issues.Add("Màu dải rộng full-range (" + (string.IsNullOrEmpty(r.PixFmt) ? "pc" : r.PixFmt) + "): YouTube Live chuẩn hoá dải TV nên có thể bết tối/cháy sáng. Nên bấm Chuẩn hoá.");
            }
            else if (r.PixFmt != "yuv420p" && r.PixFmt.Length > 0)
            {
                r.Issues.Add("Màu " + r.PixFmt + " (không phải 8-bit thường): YouTube có thể hiển thị sai màu.");
            }

            if (r.IsHdrOrWideGamut)
                r.Issues.Add("Video dùng không gian màu HDR/BT.2020: đẩy RTMP dễ sai/nhạt màu, nên bấm Chuẩn hoá về SDR (BT.709/TV).");

            if (r.Fps > 60.5)
                r.Issues.Add(string.Format(CultureInfo.InvariantCulture, "Tốc độ {0:0.##} fps vượt giới hạn 60 fps của YouTube Live. Hãy bấm Chuẩn hoá.", r.Fps));

            bool oddRes = (r.Width > 0 && r.Width % 2 != 0) || (r.Height > 0 && r.Height % 2 != 0);
            if (oddRes)
                r.Issues.Add("Độ phân giải cạnh lẻ (" + r.Width + "x" + r.Height + "): không tương thích chuẩn H.264/yuv420p. Hãy bấm Chuẩn hoá.");

            bool swapRot = r.RotationDegrees == 90 || r.RotationDegrees == 270;
            int effW = swapRot ? r.Height : r.Width;
            int effH = swapRot ? r.Width : r.Height;
            if (effW > 0 && effH > 0 && (Math.Max(effW, effH) > 3840 || Math.Min(effW, effH) > 2160))
                r.Issues.Add("Độ phân giải " + effW + "x" + effH + " vượt chuẩn 4K (3840x2160) của YouTube Live. Hãy bấm Chuẩn hoá.");

            int checkKbps = r.VideoBitrateKbps > 0 ? r.VideoBitrateKbps : r.TotalBitrateKbps;
            int shortSide = (effW > 0 && effH > 0) ? Math.Min(effW, effH) : effH;
            int maxKbps = shortSide > 1080 ? 40000 : 15000;
            if (checkKbps > maxKbps)
                r.Issues.Add("Bitrate nguồn cao (" + ProcessUtil.FormatBitrate(checkKbps) + " > " + ProcessUtil.FormatBitrate(maxKbps) + "): dễ nghẽn upload VPS hoặc tụt tốc độ < 0.95x. Nên bấm Chuẩn hoá.");

            if (rules.MaxKeyframeSec > 0 && r.MaxKeyframeGapSec > rules.MaxKeyframeSec + 0.1)
                r.Issues.Add(string.Format(CultureInfo.InvariantCulture, "Keyframe cách {0:0.#} giây (quy định ≤ {1}): YouTube có thể báo chất lượng kém.", r.MaxKeyframeGapSec, rules.MaxKeyframeSec));
            if (rules.WarnVariableFps && r.VariableFps)
                r.Issues.Add("Số khung hình mỗi giây không đều: có thể giật nhẹ.");
            if (rules.WarnNoAudio && !r.HasAudio)
            {
                r.Critical = true;
                r.Issues.Add("Video không có tiếng: YouTube Live yêu cầu phải có âm thanh. Bấm Chuẩn hoá để tự thêm track tiếng chuẩn AAC.");
            }
            if (r.HasAudio && r.Channels > 2)
                r.Issues.Add("Âm thanh " + r.Channels + " kênh: YouTube Live ổn định nhất với Stereo (2 kênh). Nên bấm Chuẩn hoá.");
            if (r.HasAudio && string.Equals(r.AudioCodec, "mp3", StringComparison.OrdinalIgnoreCase) &&
                r.SampleRate > 0 && r.SampleRate != 44100 && r.SampleRate != 22050 && r.SampleRate != 11025)
            {
                r.Critical = true;
                r.Issues.Add("Tiếng MP3 " + r.SampleRate + " Hz không tương thích chuẩn FLV/RTMP. Bấm Chuẩn hoá sang AAC.");
            }
            else if (r.HasAudio && r.SampleRate > 0 && r.SampleRate != 44100 && r.SampleRate != 48000)
            {
                r.Issues.Add("Tần số âm thanh " + r.SampleRate + " Hz (YouTube khuyến nghị 44.1 hoặc 48 kHz). Nên bấm Chuẩn hoá.");
            }
            if (rules.MinDurationSec > 0 && r.DurationSec < rules.MinDurationSec)
                r.Issues.Add(string.Format(CultureInfo.InvariantCulture, "Dài {0:0} giây, ngắn hơn mức tối thiểu {1} giây.", r.DurationSec, rules.MinDurationSec));
            if (r.StartSec > 0.15)
                r.Issues.Add("Mốc thời gian bắt đầu lệch (" + r.StartSec.ToString("0.0", CultureInfo.InvariantCulture) + "s): đoạn nối lặp có thể khựng — nên bấm Chuẩn hoá.");
            if (r.HasAudio && r.DurationSec >= 1.5 && r.AvDurationDiffSec >= 0.25)
                r.Issues.Add("Hình và tiếng lệch độ dài " + r.AvDurationDiffSec.ToString("0.0", CultureInfo.InvariantCulture) + "s (đoạn nối lặp sẽ khựng) — nên bấm Chuẩn hoá.");
            if (rules.WarnPlaylistMismatch && reference != null && reference.Readable && r.Signature != reference.Signature)
                r.Issues.Add("Khác video đầu playlist (" + reference.Short + " → " + r.Short + "): chỗ chuyển bài/tbn/profile có thể giật hoặc mất tiếng. Bấm Chuẩn hoá để đồng bộ.");
        }

        public static void ParseProbeOutput(string stderr, ProbeResult r)
        {
            if (string.IsNullOrEmpty(stderr)) { r.Error = "ffmpeg không trả về thông tin."; return; }

            bool foundVideo = false;
            bool inPrimaryVideo = false;
            bool foundAudio = false;
            string lastErr = "";

            foreach (var raw in stderr.Split('\n'))
            {
                var line = raw.TrimEnd('\r');
                var mDur = RxDuration.Match(line);
                if (mDur.Success)
                {
                    double hh, mm, ss;
                    if (double.TryParse(mDur.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out hh) &&
                        double.TryParse(mDur.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out mm) &&
                        double.TryParse(mDur.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out ss))
                    {
                        double sec = hh * 3600.0 + mm * 60.0 + ss;
                        if (sec >= 0 && sec <= 315360000) r.DurationSec = sec;
                    }
                    var mStart = RxStartSec.Match(line);
                    if (mStart.Success)
                    {
                        double st;
                        if (double.TryParse(mStart.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out st) && st >= 0 && st <= 36000)
                            r.StartSec = st;
                    }
                    var mDb = RxDurationBitrate.Match(line);
                    if (mDb.Success)
                    {
                        int kb;
                        if (int.TryParse(mDb.Groups[1].Value, out kb) && kb > 0) r.TotalBitrateKbps = kb;
                    }
                    continue;
                }

                var mStream = RxStream.Match(line);
                if (mStream.Success)
                {
                    inPrimaryVideo = false;
                    var kind = mStream.Groups[1].Value;
                    var body = mStream.Groups[2].Value;
                    if (kind == "Video")
                    {
                        // Bỏ qua ảnh bìa có gắn cờ (attached pic) vì lệnh phát dùng -map 0:V:0 sẽ tự bỏ qua nó.
                        // Ngược lại, nếu mjpeg/png KHÔNG có cờ (attached pic), vẫn giữ để cảnh báo Critical!
                        if (body.IndexOf("(attached pic)", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            r.HasAttachedPic = true;
                            continue;
                        }
                        if (!foundVideo)
                        {
                            foundVideo = true;
                            inPrimaryVideo = true;
                            ParseVideoBody(body, r);
                        }
                    }
                    else if (kind == "Audio" && !foundAudio)
                    {
                        foundAudio = true;
                        r.HasAudio = true;
                        ParseAudioBody(body, r);
                    }
                    continue;
                }

                if (inPrimaryVideo && r.RotationDegrees == 0)
                {
                    var mDisp = RxDisplayRotation.Match(line);
                    if (mDisp.Success)
                    {
                        double deg;
                        if (double.TryParse(mDisp.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out deg))
                        {
                            int normDeg = ((int)Math.Round(deg) % 360 + 360) % 360;
                            if (normDeg != 0) r.RotationDegrees = normDeg;
                        }
                    }
                    else
                    {
                        var mRot = RxRotateMeta.Match(line);
                        if (mRot.Success)
                        {
                            int deg;
                            if (int.TryParse(mRot.Groups[1].Value, out deg))
                            {
                                int normDeg = (deg % 360 + 360) % 360;
                                if (normDeg != 0) r.RotationDegrees = normDeg;
                            }
                        }
                    }
                }

                var t = line.Trim();
                if (t.Length > 0 && !t.StartsWith("At least one output", StringComparison.OrdinalIgnoreCase) && !t.StartsWith("Input #", StringComparison.OrdinalIgnoreCase) && !t.StartsWith("Metadata:", StringComparison.OrdinalIgnoreCase))
                    lastErr = t;
            }

            if (!foundVideo)
            {
                r.Readable = false;
                r.Error = string.IsNullOrEmpty(lastErr) ? "File không có hình." : lastErr;
                return;
            }
            r.Readable = true;
        }

        static bool IsHighBitDepthPixFmt(string pixFmt)
        {
            if (string.IsNullOrEmpty(pixFmt)) return false;
            var p = pixFmt.ToLowerInvariant();
            return p.Contains("10le") || p.Contains("10be") ||
                   p.Contains("12le") || p.Contains("12be") ||
                   p.Contains("14le") || p.Contains("14be") ||
                   p.Contains("16le") || p.Contains("16be") ||
                   p.StartsWith("p010", StringComparison.Ordinal) ||
                   p.StartsWith("p016", StringComparison.Ordinal);
        }

        static List<string> SplitTopLevelCommas(string s)
        {
            var parts = new List<string>();
            int par = 0, brk = 0, start = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '(') par++;
                else if (c == ')' && par > 0) par--;
                else if (c == '[') brk++;
                else if (c == ']' && brk > 0) brk--;
                else if (c == ',' && par == 0 && brk == 0)
                {
                    parts.Add(s.Substring(start, i - start).Trim());
                    start = i + 1;
                }
            }
            parts.Add(s.Substring(start).Trim());
            return parts;
        }

        static string FirstToken(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            s = s.Trim();
            int end = 0;
            while (end < s.Length && !char.IsWhiteSpace(s[end]) && s[end] != '(') end++;
            return s.Substring(0, end).ToLowerInvariant();
        }

        static void ParseVideoBody(string body, ProbeResult r)
        {
            var parts = SplitTopLevelCommas(body);
            if (parts.Count == 0) return;
            r.VideoCodec = FirstToken(parts[0]);
            var mProf = RxVideoProfile.Match(parts[0]);
            if (mProf.Success)
            {
                var prof = mProf.Groups[1].Value.Trim();
                if (!prof.Contains("/")) r.VideoProfile = prof.ToLowerInvariant();
            }

            double fpsVal = 0, tbrVal = 0;
            for (int i = 1; i < parts.Count; i++)
            {
                var p = parts[i];
                var mRes = RxRes.Match(p);
                if (mRes.Success && r.Width == 0)
                {
                    int w, h;
                    if (int.TryParse(mRes.Groups[1].Value, out w) && int.TryParse(mRes.Groups[2].Value, out h))
                    {
                        r.Width = w;
                        r.Height = h;
                    }
                    continue;
                }
                var mBr = RxStreamBitrate.Match(p);
                if (mBr.Success && r.VideoBitrateKbps == 0)
                {
                    int kb;
                    if (int.TryParse(mBr.Groups[1].Value, out kb) && kb > 0) r.VideoBitrateKbps = kb;
                    continue;
                }
                var mFps = RxFps.Match(p);
                if (mFps.Success)
                {
                    double.TryParse(mFps.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out fpsVal);
                    continue;
                }
                var mTbr = RxTbr.Match(p);
                if (mTbr.Success)
                {
                    double.TryParse(mTbr.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out tbrVal);
                    continue;
                }
                var mTbn = RxTbn.Match(p);
                if (mTbn.Success && r.Timescale == 0)
                {
                    double tv;
                    if (double.TryParse(mTbn.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out tv) && tv > 0)
                    {
                        var unit = mTbn.Groups[2].Value.ToLowerInvariant();
                        double mult = unit == "k" ? 1000.0 : (unit == "m" ? 1000000.0 : 1.0);
                        r.Timescale = (int)Math.Round(tv * mult);
                    }
                    continue;
                }
                if (i == 1 && string.IsNullOrEmpty(r.PixFmt) && p.Length > 0 && !char.IsDigit(p[0]))
                {
                    r.PixFmt = FirstToken(p);
                    var low = p.ToLowerInvariant();
                    r.IsFullRange = r.PixFmt.StartsWith("yuvj", StringComparison.OrdinalIgnoreCase) || RxColorPc.IsMatch(low);
                    r.ColorRange = r.IsFullRange ? "pc" : (RxColorTv.IsMatch(low) ? "tv" : "");
                    if (low.Contains("bt2020") || low.Contains("smpte2084") || low.Contains("arib-std-b67"))
                        r.IsHdrOrWideGamut = true;
                    if (low.Contains("bt2020")) r.ColorSpace = "bt2020";
                    else if (low.Contains("bt709")) r.ColorSpace = "bt709";
                    else if (low.Contains("smpte170m") || low.Contains("bt470bg") || low.Contains("bt601")) r.ColorSpace = "bt601";
                }
            }
            r.Fps = fpsVal > 0 ? fpsVal : tbrVal;
            r.VariableFps = fpsVal > 0 && tbrVal > 0 && Math.Abs(tbrVal - fpsVal) / Math.Max(fpsVal, tbrVal) > 0.01;
        }

        static void ParseAudioBody(string body, ProbeResult r)
        {
            var parts = SplitTopLevelCommas(body);
            if (parts.Count == 0) return;
            r.AudioCodec = FirstToken(parts[0]);

            for (int i = 1; i < parts.Count; i++)
            {
                var p = parts[i];
                var mHz = RxHz.Match(p);
                if (mHz.Success)
                {
                    int sr;
                    if (int.TryParse(mHz.Groups[1].Value, out sr)) r.SampleRate = sr;
                    continue;
                }
                if (r.Channels == 0)
                {
                    var lower = p.ToLowerInvariant();
                    if (lower.StartsWith("mono")) r.Channels = 1;
                    else if (lower.StartsWith("stereo")) r.Channels = 2;
                    else if (lower.StartsWith("2.1")) r.Channels = 3;
                    else if (lower.StartsWith("quad")) r.Channels = 4;
                    else if (lower.StartsWith("5.1")) r.Channels = 6;
                    else if (lower.StartsWith("7.1")) r.Channels = 8;
                    else
                    {
                        var mCh = RxChannels.Match(lower);
                        if (mCh.Success)
                        {
                            int ch;
                            if (int.TryParse(mCh.Groups[1].Value, out ch)) r.Channels = ch;
                        }
                    }
                }
            }
        }

        static double KeyframeGap(string ffmpegExe, string file, double duration)
        {
            try
            {
                int code;
                var stderr = RunCaptureStderr(ffmpegExe,
                    "-hide_banner -nostdin -skip_frame nokey -t 30 -i " + ProcessUtil.Quote(file) + " -map 0:V:0 -vf showinfo -an -sn -f null -",
                    60000, out code);
                var keys = new List<double>();
                foreach (Match m in RxPtsTime.Matches(stderr))
                {
                    double t;
                    if (double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out t))
                        keys.Add(t);
                }
                if (keys.Count == 0) return 999;
                keys.Sort();
                double window = Math.Min(30.0, duration > 0 ? duration : 30.0);
                double max = Math.Max(0.0, keys[0]);
                for (int i = 1; i < keys.Count; i++) max = Math.Max(max, keys[i] - keys[i - 1]);
                if (window > keys[keys.Count - 1])
                    max = Math.Max(max, window - keys[keys.Count - 1]);
                return max;
            }
            catch { return 0; }
        }

        static double MeasureStreamCopyDuration(string ffmpegExe, string file, string seekArg, string mapArg)
        {
            int code;
            var stderr = RunCaptureStderr(ffmpegExe,
                "-hide_banner -nostdin -loglevel info " + seekArg + "-i " + ProcessUtil.Quote(file) + " -map " + mapArg + " -c copy -f null -",
                10000, out code);
            if (code != 0 || string.IsNullOrEmpty(stderr)) return -1;
            var matches = RxProgressTime.Matches(stderr);
            if (matches.Count == 0) return -1;
            var last = matches[matches.Count - 1];
            double hh, mm, ss;
            if (double.TryParse(last.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out hh) &&
                double.TryParse(last.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out mm) &&
                double.TryParse(last.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out ss))
                return hh * 3600.0 + mm * 60.0 + ss;
            return -1;
        }

        static double CheckAvTailMismatch(string ffmpegExe, string file, double durationSec)
        {
            try
            {
                var seekArg = durationSec > 12.0 ? "-sseof -10 " : "";
                double vSec = MeasureStreamCopyDuration(ffmpegExe, file, seekArg, "0:V:0");
                if (vSec <= 0) return 0;
                double aSec = MeasureStreamCopyDuration(ffmpegExe, file, seekArg, "0:a:0");
                if (aSec <= 0) return 0;
                return Math.Abs(vSec - aSec);
            }
            catch { return 0; }
        }
    }

    /// <summary>Chuẩn hoá một lần: H.264 High yuv420p (tv/bt709), timescale 90000, keyframe 2 giây, fps chuẩn CFR, AAC 192k stereo.</summary>
    public static class Normalizer
    {
        public static int BitrateFor(int height, double fps)
        {
            bool high = fps > 40;
            if (height <= 360) return 1000;
            if (height <= 480) return 1500;
            if (height <= 720) return high ? 4500 : 3000;
            if (height <= 1080) return high ? 6800 : 4500;
            if (height <= 1440) return high ? 13000 : 9000;
            return high ? 25000 : 18000;
        }

        public static void ResolveEncodeParams(int width, int height, double fps, out int bitrateKbps, out string level, out bool useBt709)
        {
            string fpsExpr; double effFps; int gopFrames;
            FormatFpsSpec(fps, out fpsExpr, out effFps, out gopFrames);
            if (width <= 0 || height <= 0) { width = 1920; height = 1080; }
            width -= width % 2; height -= height % 2;
            int shortSide = Math.Min(width, height);
            bitrateKbps = BitrateFor(shortSide, effFps);
            level = shortSide > 1080 ? "5.1" : (effFps > 40 ? "4.2" : "4.1");
            useBt709 = shortSide >= 720;
        }

        /// <summary>
        /// Gom danh sách video cần chuẩn hoá trong 1 lượt duy nhất cho playlist.
        /// Khi playlist có &gt;= 2 video và video đầu tiên nằm trong targets (vốn lỗi hoặc được chèn vào do chưa đạt NormalizedSpec),
        /// duyệt toàn bộ video còn lại chưa nằm trong targets, probe và gom vào nếu !MatchesNormalizedSpec.
        /// </summary>
        public static List<VideoItem> SelectPlaylistTargets(
            IList<VideoItem> videos,
            Func<VideoItem, ProbeResult> probeVideo,
            out int width, out int height, out double fps, out int sampleRate)
        {
            width = 1920; height = 1080; fps = 30; sampleRate = 48000;
            if (videos == null || videos.Count == 0) return new List<VideoItem>();

            var selected = new HashSet<VideoItem>();
            for (int i = 0; i < videos.Count; i++)
            {
                var v = videos[i];
                if (v != null && !string.IsNullOrEmpty(v.Info) && !v.Ok)
                    selected.Add(v);
            }
            if (selected.Count == 0) return new List<VideoItem>();

            var first = probeVideo != null ? probeVideo(videos[0]) : null;
            ResolveTargetSpec(first, out width, out height, out fps, out sampleRate);

            if (videos.Count > 1 && !selected.Contains(videos[0]) && !MatchesNormalizedSpec(first, width, height, fps, sampleRate))
                selected.Add(videos[0]);

            if (videos.Count > 1 && selected.Contains(videos[0]) && probeVideo != null)
            {
                for (int i = 1; i < videos.Count; i++)
                {
                    var v = videos[i];
                    if (v == null || selected.Contains(v)) continue;
                    var p = probeVideo(v);
                    if (!MatchesNormalizedSpec(p, width, height, fps, sampleRate))
                        selected.Add(v);
                }
            }

            var ordered = new List<VideoItem>();
            for (int i = 0; i < videos.Count; i++)
            {
                if (videos[i] != null && selected.Contains(videos[i]))
                    ordered.Add(videos[i]);
            }
            return ordered;
        }

        public static void FormatFpsSpec(double fps, out string fpsExpr, out double effectiveFps, out int gopFrames)
        {
            if (fps <= 0) fps = 30.0;
            if (fps > 60.0) fps = 60.0;
            if (Math.Abs(fps - 23.976) <= 0.03)
            {
                fpsExpr = "24000/1001";
                effectiveFps = 24000.0 / 1001.0;
                gopFrames = 48;
                return;
            }
            if (Math.Abs(fps - 29.97) <= 0.03)
            {
                fpsExpr = "30000/1001";
                effectiveFps = 30000.0 / 1001.0;
                gopFrames = 60;
                return;
            }
            if (Math.Abs(fps - 59.94) <= 0.06)
            {
                fpsExpr = "60000/1001";
                effectiveFps = 60000.0 / 1001.0;
                gopFrames = 120;
                return;
            }
            int ifps = Math.Max(1, Math.Min(60, (int)Math.Round(fps)));
            fpsExpr = ifps.ToString(CultureInfo.InvariantCulture);
            effectiveFps = ifps;
            gopFrames = ifps * 2;
        }

        public static void ResolveTargetSpec(ProbeResult first, out int width, out int height, out double fps, out int sampleRate)
        {
            width = 1920;
            height = 1080;
            fps = 30;
            sampleRate = 48000;
            if (first == null || !first.Readable) return;

            if (first.Width > 0 && first.Height > 0)
            {
                bool swap = first.RotationDegrees == 90 || first.RotationDegrees == 270;
                int rw = swap ? first.Height : first.Width;
                int rh = swap ? first.Width : first.Height;
                if (Math.Max(rw, rh) > 3840 || Math.Min(rw, rh) > 2160)
                {
                    double s = rw >= rh
                        ? Math.Min(3840.0 / rw, 2160.0 / rh)
                        : Math.Min(2160.0 / rw, 3840.0 / rh);
                    rw = (int)Math.Round(rw * s);
                    rh = (int)Math.Round(rh * s);
                }
                width = Math.Max(2, rw - (rw % 2));
                height = Math.Max(2, rh - (rh % 2));
            }
            if (first.Fps > 0) fps = Math.Min(first.Fps, 60.0);
            if (first.HasAudio && (first.SampleRate == 44100 || first.SampleRate == 48000))
                sampleRate = first.SampleRate;
        }

        public static bool MatchesNormalizedSpec(ProbeResult p, int width, int height, double fps, int sampleRate)
        {
            if (p == null || !p.Readable || !p.Ok) return false;
            int targetSr = (sampleRate == 44100 || sampleRate == 48000) ? sampleRate : 48000;
            string fpsExpr; double effFps; int gopFrames;
            FormatFpsSpec(fps, out fpsExpr, out effFps, out gopFrames);
            int targetW = width <= 0 ? 1920 : width - (width % 2);
            int targetH = height <= 0 ? 1080 : height - (height % 2);

            if (!string.Equals(p.VideoCodec, "h264", StringComparison.OrdinalIgnoreCase)) return false;
            if (!string.Equals(p.VideoProfile, "high", StringComparison.OrdinalIgnoreCase)) return false;
            if (!string.Equals(p.PixFmt, "yuv420p", StringComparison.OrdinalIgnoreCase)) return false;
            if (p.IsFullRange || p.IsHdrOrWideGamut) return false;
            if (p.Width != targetW || p.Height != targetH || p.RotationDegrees != 0) return false;
            if (Math.Abs(p.Fps - effFps) > 0.05) return false;
            if (p.Timescale != 90000) return false;
            if (!p.HasAudio || !string.Equals(p.AudioCodec, "aac", StringComparison.OrdinalIgnoreCase) || p.SampleRate != targetSr || p.Channels != 2)
                return false;
            if (Math.Min(targetW, targetH) >= 720 && (!string.Equals(p.ColorSpace, "bt709", StringComparison.OrdinalIgnoreCase) || !string.Equals(p.ColorRange, "tv", StringComparison.OrdinalIgnoreCase)))
                return false;
            return true;
        }

        /// <summary>
        /// Chuyển mã file theo thông số đích (giữ tương thích 8 tham số, mặc định 48 kHz AAC 192k).
        /// </summary>
        public static string Run(string ffmpeg, string input, int width, int height, double fps, Action<int> progress, CancellationToken ct, out string error)
        {
            return Run(ffmpeg, input, width, height, fps, 48000, progress, ct, out error);
        }

        /// <summary>
        /// Chuyển mã file theo thông số đích. Trả về đường dẫn file mới (.mp4) khi thành công.
        /// Dùng -map 0:V:0 để bỏ ảnh bìa, gắn KillOnCloseJob và chỉ thay/xoá file gốc sau khi thành công.
        /// </summary>
        public static string Run(string ffmpeg, string input, int width, int height, double fps, int targetSampleRate, Action<int> progress, CancellationToken ct, out string error)
        {
            error = null;
            int sr = (targetSampleRate == 44100 || targetSampleRate == 48000) ? targetSampleRate : 48000;
            string fpsExpr; double effFps; int gopFrames;
            FormatFpsSpec(fps, out fpsExpr, out effFps, out gopFrames);
            if (width <= 0 || height <= 0) { width = 1920; height = 1080; }
            width -= width % 2; height -= height % 2;
            int br; string level; bool useBt709;
            ResolveEncodeParams(width, height, effFps, out br, out level, out useBt709);
            var dir = Path.GetDirectoryName(input);
            var baseName = Path.GetFileNameWithoutExtension(input);
            var ext = Path.GetExtension(input) ?? "";
            var tmp = Path.Combine(dir, baseName + ".chuanhoa." + Guid.NewGuid().ToString("N").Substring(0, 6) + ".tmp.mp4");

            bool inputIsMp4 = string.Equals(ext, ".mp4", StringComparison.OrdinalIgnoreCase);
            string final;
            if (inputIsMp4)
            {
                final = input;
            }
            else
            {
                var candidate = Path.Combine(dir, baseName + ".mp4");
                if (File.Exists(candidate))
                    candidate = Path.Combine(dir, VideoImporter.UniqueName(dir, baseName + ".mp4"));
                final = candidate;
            }

            double duration = 0;
            var probe = MediaProbe.Probe(ffmpeg, input, null);
            if (probe.Readable) duration = probe.DurationSec;
            bool addSilence = probe.Readable && !probe.HasAudio;

            var sb = new StringBuilder();
            sb.Append("-hide_banner -nostdin -y -loglevel error -i ").Append(ProcessUtil.Quote(input));
            if (addSilence) sb.AppendFormat(CultureInfo.InvariantCulture, " -f lavfi -i anullsrc=channel_layout=stereo:sample_rate={0}", sr);
            sb.Append(" -map 0:V:0 ").Append(addSilence
                ? "-map 1:a:0 -shortest"
                : string.Format(CultureInfo.InvariantCulture, "-map 0:a:0 -af \"aresample={0}:async=1:first_pts=0,apad\" -shortest", sr));

            string colorScaleOpts = useBt709
                ? "flags=lanczos:out_color_matrix=bt709:out_range=tv"
                : "flags=lanczos:out_range=tv";
            sb.AppendFormat(CultureInfo.InvariantCulture,
                " -vf \"scale={0}:{1}:force_original_aspect_ratio=decrease:{3},pad={0}:{1}:(ow-iw)/2:(oh-ih)/2,setsar=1,fps={2}\"",
                width, height, fpsExpr, colorScaleOpts);

            int keyintMin = Math.Max(1, gopFrames / 2);
            sb.AppendFormat(CultureInfo.InvariantCulture,
                " -c:v libx264 -preset veryfast -profile:v high -level:v {3} -bf 2 -fps_mode cfr -pix_fmt yuv420p -g {0} -keyint_min {4} -sc_threshold 0 -force_key_frames \"expr:gte(t,n_forced*2)\" -b:v {1}k -maxrate {1}k -bufsize {2}k -x264-params nal-hrd=cbr:force-cfr=1:open-gop=0 -video_track_timescale 90000 -color_range tv",
                gopFrames, br, br * 2, level, keyintMin);
            if (useBt709)
                sb.Append(" -colorspace bt709 -color_primaries bt709 -color_trc bt709");
            sb.AppendFormat(CultureInfo.InvariantCulture,
                " -c:a aac -b:a 192k -ar {0} -ac 2 -movflags +faststart -threads 2 -progress pipe:1 -nostats ", sr);
            sb.Append(ProcessUtil.Quote(tmp));

            var psi = new ProcessStartInfo(ffmpeg, sb.ToString())
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            var errText = new StringBuilder();
            try
            {
                using (var job = new KillOnCloseJob())
                using (var p = Process.Start(psi))
                {
                    job.Assign(p);
                    try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
                    p.ErrorDataReceived += (s, e) => { if (e.Data != null && errText.Length < 4000) errText.AppendLine(e.Data); };
                    p.OutputDataReceived += (s, e) =>
                    {
                        if (e.Data == null || progress == null || duration <= 0) return;
                        if (e.Data.StartsWith("out_time_us=") || e.Data.StartsWith("out_time_ms="))
                        {
                            long us;
                            if (long.TryParse(e.Data.Substring(e.Data.IndexOf('=') + 1), out us))
                                progress((int)Math.Max(0, Math.Min(99, us / 1e6 / duration * 100)));
                        }
                    };
                    p.BeginErrorReadLine();
                    p.BeginOutputReadLine();
                    while (!p.WaitForExit(300))
                    {
                        if (ct.IsCancellationRequested)
                        {
                            try { p.Kill(); } catch { }
                            p.WaitForExit(5000);
                            TryDelete(tmp);
                            error = "Đã huỷ.";
                            return null;
                        }
                    }
                    p.WaitForExit();
                    if (p.ExitCode != 0 || !File.Exists(tmp))
                    {
                        TryDelete(tmp);
                        error = "ffmpeg lỗi: " + errText.ToString().Trim();
                        return null;
                    }
                }

                // Thay thế an toàn: không bao giờ xoá file gốc trước khi đưa file mới vào đích thành công.
                if (inputIsMp4)
                {
                    File.Replace(tmp, final, null, true);
                }
                else
                {
                    File.Move(tmp, final);
                    TryDelete(input);
                }
                if (progress != null) progress(100);
                return final;
            }
            catch (Exception ex)
            {
                TryDelete(tmp);
                error = ex.Message;
                return null;
            }
        }

        static void TryDelete(string f) { try { if (File.Exists(f)) File.Delete(f); } catch { } }
    }
}
