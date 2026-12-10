using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.Serialization;
using System.Text;
using System.Threading;

namespace LiveTool.Core
{
    [DataContract]
    sealed class ProbeJson
    {
        [DataMember(Name = "streams")] public List<ProbeStream> Streams { get; set; }
        [DataMember(Name = "format")] public ProbeFormat Format { get; set; }
    }

    [DataContract]
    sealed class ProbeStream
    {
        [DataMember(Name = "codec_type")] public string CodecType { get; set; }
        [DataMember(Name = "codec_name")] public string CodecName { get; set; }
        [DataMember(Name = "profile")] public string Profile { get; set; }
        [DataMember(Name = "width")] public int Width { get; set; }
        [DataMember(Name = "height")] public int Height { get; set; }
        [DataMember(Name = "pix_fmt")] public string PixFmt { get; set; }
        [DataMember(Name = "r_frame_rate")] public string RFrameRate { get; set; }
        [DataMember(Name = "avg_frame_rate")] public string AvgFrameRate { get; set; }
        [DataMember(Name = "sample_rate")] public string SampleRate { get; set; }
        [DataMember(Name = "channels")] public int Channels { get; set; }
    }

    [DataContract]
    sealed class ProbeFormat
    {
        [DataMember(Name = "duration")] public string Duration { get; set; }
    }

    /// <summary>Kết quả kiểm tra một file video.</summary>
    public sealed class ProbeResult
    {
        public bool Readable;
        public string Error = "";
        public string VideoCodec = "";
        public string AudioCodec = "";
        public int Width, Height;
        public string PixFmt = "";
        public double Fps;
        public bool VariableFps;
        public int SampleRate;
        public int Channels;
        public bool HasAudio;
        public double DurationSec;
        public double MaxKeyframeGapSec;
        public List<string> Issues = new List<string>();

        public bool Critical;
        public bool Ok { get { return Readable && Issues.Count == 0; } }

        /// <summary>Thông số ngắn để so sánh, ví dụ "1280x720 30fps AAC".</summary>
        public string Short
        {
            get { return string.Format(CultureInfo.InvariantCulture, "{0}x{1} {2:0.##}fps {3}", Width, Height, Fps, HasAudio ? AudioCodec.ToUpperInvariant() + " " + (SampleRate / 1000.0).ToString("0.#", CultureInfo.InvariantCulture) + "kHz" : "không tiếng"); }
        }

        public string Signature
        {
            get
            {
                return string.Format(CultureInfo.InvariantCulture, "{0}|{1}x{2}|{3}|{4:0.##}|{5}|{6}|{7}",
                    VideoCodec, Width, Height, PixFmt, Fps, AudioCodec, SampleRate, Channels);
            }
        }

        public string Summary
        {
            get
            {
                if (!Readable) return "Không đọc được: " + Error;
                var v = string.Format(CultureInfo.InvariantCulture, "{0}x{1} {2:0.##}fps {3}", Width, Height, Fps, VideoCodec.ToUpperInvariant() == "H264" ? "H.264" : VideoCodec);
                var a = HasAudio ? string.Format(CultureInfo.InvariantCulture, "{0} {1:0.#}kHz", AudioCodec.ToUpperInvariant(), SampleRate / 1000.0) : "không tiếng";
                return v + " / " + a + " · " + ProcessUtil.FormatDuration(TimeSpan.FromSeconds(DurationSec));
            }
        }
    }

    public static class MediaProbe
    {
        static double ParseRate(string r)
        {
            if (string.IsNullOrEmpty(r)) return 0;
            var parts = r.Split('/');
            double n, d = 1;
            if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out n)) return 0;
            if (parts.Length > 1 && (!double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out d) || d == 0)) return 0;
            return n / d;
        }

        public static string RunCapture(string exe, string args, int timeoutMs, out int exitCode)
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
                p.ErrorDataReceived += (s, e) => { if (e.Data != null && err.Length < 8000) err.AppendLine(e.Data); };
                p.BeginErrorReadLine();
                var outTask = p.StandardOutput.ReadToEndAsync();
                if (!p.WaitForExit(timeoutMs))
                {
                    try { p.Kill(); } catch { }
                    throw new TimeoutException("ffprobe chạy quá lâu.");
                }
                p.WaitForExit();
                exitCode = p.ExitCode;
                var o = outTask.Result;
                if (exitCode != 0 && string.IsNullOrWhiteSpace(o)) return "ERR:" + err.ToString();
                return o;
            }
        }

        /// <summary>Kiểm tra file. reference != null: so khớp thông số với video đầu playlist.</summary>
        public static ProbeResult Probe(string ffprobe, string file, ProbeResult reference)
        {
            var r = new ProbeResult();
            try
            {
                if (!File.Exists(ffprobe)) { r.Error = "Thiếu ffprobe.exe"; return r; }
                int code;
                var json = RunCapture(ffprobe,
                    "-v error -show_entries format=duration:stream=codec_type,codec_name,profile,width,height,pix_fmt,r_frame_rate,avg_frame_rate,sample_rate,channels -of json " + ProcessUtil.Quote(file),
                    60000, out code);
                if (json.StartsWith("ERR:")) { r.Error = json.Substring(4).Trim(); return r; }
                var pj = JsonFile.Deserialize<ProbeJson>(json);
                if (pj == null || pj.Streams == null) { r.Error = "Không đọc được thông tin file."; return r; }
                ProbeStream v = null, a = null;
                foreach (var s in pj.Streams)
                {
                    if (s.CodecType == "video" && v == null && s.CodecName != "mjpeg" && s.CodecName != "png") v = s;
                    if (s.CodecType == "audio" && a == null) a = s;
                }
                if (v == null) { r.Error = "File không có hình."; return r; }
                r.Readable = true;
                r.VideoCodec = v.CodecName ?? "";
                r.Width = v.Width; r.Height = v.Height;
                r.PixFmt = v.PixFmt ?? "";
                var rf = ParseRate(v.RFrameRate);
                var af = ParseRate(v.AvgFrameRate);
                r.Fps = af > 0 ? af : rf;
                r.VariableFps = rf > 0 && af > 0 && Math.Abs(rf - af) / rf > 0.01;
                if (a != null)
                {
                    r.HasAudio = true;
                    r.AudioCodec = a.CodecName ?? "";
                    int sr; int.TryParse(a.SampleRate ?? "0", out sr);
                    r.SampleRate = sr;
                    r.Channels = a.Channels;
                }
                double dur;
                if (pj.Format != null && double.TryParse(pj.Format.Duration ?? "", NumberStyles.Float, CultureInfo.InvariantCulture, out dur)) r.DurationSec = dur;

                r.MaxKeyframeGapSec = KeyframeGap(ffprobe, file, r.DurationSec);

                var rules = VideoRules.Current ?? new VideoRules();
                // Không phát được qua RTMP/FLV khi chỉ copy: luôn báo (nghiêm trọng).
                if (r.VideoCodec != "h264") { r.Critical = true; r.Issues.Add("Hình dạng " + r.VideoCodec.ToUpperInvariant() + ": YouTube RTMP chỉ nhận H.264. Bấm Chuẩn hoá trước khi phát."); }
                if (r.HasAudio && r.AudioCodec != "aac" && r.AudioCodec != "mp3") { r.Critical = true; r.Issues.Add("Tiếng dạng " + r.AudioCodec.ToUpperInvariant() + ": RTMP chỉ nhận AAC hoặc MP3. Bấm Chuẩn hoá trước khi phát."); }
                if (r.PixFmt != "yuv420p" && r.PixFmt.Length > 0) r.Issues.Add("Màu " + r.PixFmt + " (không phải 8-bit thường): YouTube có thể hiển thị sai màu.");
                // Theo quy tắc trong Cài đặt chung.
                if (rules.MaxKeyframeSec > 0 && r.MaxKeyframeGapSec > rules.MaxKeyframeSec + 0.1)
                    r.Issues.Add(string.Format(CultureInfo.InvariantCulture, "Keyframe cách {0:0.#} giây (quy định ≤ {1}): YouTube có thể báo chất lượng kém.", r.MaxKeyframeGapSec, rules.MaxKeyframeSec));
                if (rules.WarnVariableFps && r.VariableFps) r.Issues.Add("Số khung hình mỗi giây không đều: có thể giật nhẹ.");
                if (rules.WarnNoAudio && !r.HasAudio) r.Issues.Add("Video không có tiếng.");
                if (rules.MinDurationSec > 0 && r.DurationSec < rules.MinDurationSec)
                    r.Issues.Add(string.Format(CultureInfo.InvariantCulture, "Dài {0:0} giây, ngắn hơn mức tối thiểu {1} giây.", r.DurationSec, rules.MinDurationSec));
                if (rules.WarnPlaylistMismatch && reference != null && reference.Readable && r.Signature != reference.Signature)
                    r.Issues.Add("Khác video đầu playlist (" + reference.Short + " → " + r.Short + "): chỗ chuyển bài có thể giật hoặc mất tiếng. Bấm Chuẩn hoá để đồng bộ.");
            }
            catch (Exception ex)
            {
                r.Readable = false;
                r.Error = ex.Message;
            }
            return r;
        }

        static double KeyframeGap(string ffprobe, string file, double duration)
        {
            try
            {
                int code;
                var csv = RunCapture(ffprobe,
                    "-v error -select_streams v:0 -read_intervals %+40 -show_entries packet=pts_time,flags -of csv=p=0 " + ProcessUtil.Quote(file),
                    60000, out code);
                if (csv.StartsWith("ERR:")) return 0;
                var keys = new List<double>();
                foreach (var line in csv.Split('\n'))
                {
                    var parts = line.Trim().Split(',');
                    if (parts.Length < 2 || parts[1].IndexOf('K') < 0) continue;
                    double t;
                    if (double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out t)) keys.Add(t);
                }
                if (keys.Count == 0) return 999;
                keys.Sort();
                double window = Math.Min(40, duration > 0 ? duration : 40);
                // Chỉ có 1 keyframe trong cửa sổ quét → khoảng cách ít nhất bằng cả cửa sổ.
                if (keys.Count == 1) return window;
                double max = 0;
                for (int i = 1; i < keys.Count; i++) max = Math.Max(max, keys[i] - keys[i - 1]);
                return max;
            }
            catch { return 0; }
        }
    }

    /// <summary>Chuẩn hoá một lần: H.264 yuv420p, keyframe 2 giây, fps cố định, AAC 44.1kHz stereo.</summary>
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

        /// <summary>
        /// Chuyển mã file theo thông số đích. Trả về đường dẫn file mới (.mp4) khi thành công.
        /// progress nhận 0..100. Chạy ở mức ưu tiên thấp, giới hạn 2 luồng CPU.
        /// </summary>
        public static string Run(string ffmpeg, string input, int width, int height, double fps, Action<int> progress, CancellationToken ct, out string error)
        {
            error = null;
            int ifps = (int)Math.Round(fps <= 0 ? 30 : Math.Min(fps, 60));
            if (width <= 0 || height <= 0) { width = 1920; height = 1080; }
            width -= width % 2; height -= height % 2;
            int br = BitrateFor(height, ifps);
            var dir = Path.GetDirectoryName(input);
            var baseName = Path.GetFileNameWithoutExtension(input);
            var tmp = Path.Combine(dir, baseName + ".chuanhoa.tmp.mp4");
            var final = Path.Combine(dir, baseName + ".mp4");

            double duration = 0;
            var probe = MediaProbe.Probe(Path.Combine(Path.GetDirectoryName(ffmpeg), "ffprobe.exe"), input, null);
            if (probe.Readable) duration = probe.DurationSec;
            bool addSilence = probe.Readable && !probe.HasAudio;

            var sb = new StringBuilder();
            sb.Append("-hide_banner -nostdin -y -loglevel error -i ").Append(ProcessUtil.Quote(input));
            if (addSilence) sb.Append(" -f lavfi -i anullsrc=channel_layout=stereo:sample_rate=44100");
            sb.Append(" -map 0:v:0 ").Append(addSilence ? "-map 1:a:0 -shortest" : "-map 0:a:0?");
            sb.AppendFormat(CultureInfo.InvariantCulture,
                " -vf \"scale={0}:{1}:force_original_aspect_ratio=decrease,pad={0}:{1}:(ow-iw)/2:(oh-ih)/2,setsar=1,fps={2}\"", width, height, ifps);
            sb.AppendFormat(CultureInfo.InvariantCulture,
                " -c:v libx264 -preset veryfast -profile:v high -pix_fmt yuv420p -g {0} -keyint_min {0} -sc_threshold 0 -b:v {1}k -maxrate {1}k -bufsize {2}k",
                ifps * 2, br, br * 2);
            sb.Append(" -c:a aac -b:a 128k -ar 44100 -ac 2 -movflags +faststart -threads 2 -progress pipe:1 -nostats ");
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
                using (var p = Process.Start(psi))
                {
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
                // Thay file gốc trong thư mục luồng (nếu là hardlink thì file nguồn bên ngoài không bị ảnh hưởng).
                File.Delete(input);
                if (File.Exists(final)) File.Delete(final);
                File.Move(tmp, final);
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
