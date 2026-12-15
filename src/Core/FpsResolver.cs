using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace LiveTool.Core
{
    /// <summary>
    /// Suy luận và đo FPS chuẩn xác dùng chung giữa LiveEngine và UI (kể cả luồng đang chạy từ engine bản cũ).
    /// </summary>
    public static class FpsResolver
    {
        static readonly Regex RxInfoFps = new Regex(@"(?<!\d)(\d+(?:[.,]\d+)?)\s*fps\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxStreamVideo = new Regex(@"^\s*Stream\s+#0:\d+[^:]*:\s*Video:\s*(.+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxStreamTbr = new Regex(@"\b(\d+(?:[.,]\d+)?)\s+tbr\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        sealed class CacheItem
        {
            public long Length;
            public long LastWriteTicks;
            public double Fps;
        }

        const int MaxCacheEntries = 512;
        static readonly object CacheLock = new object();
        static readonly Dictionary<string, CacheItem> Cache = new Dictionary<string, CacheItem>(StringComparer.OrdinalIgnoreCase);

        static double ParseValidFps(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return 0;
            double v;
            if (double.TryParse(raw.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v > 0 && v <= 240)
                return v;
            return 0;
        }

        public static double ParseFpsFromInfo(string info)
        {
            if (string.IsNullOrEmpty(info)) return 0;
            var m = RxInfoFps.Match(info);
            return m.Success ? ParseValidFps(m.Groups[1].Value) : 0;
        }

        public static double ProbeVideoFps(string ffmpegExe, string videoPath)
        {
            try
            {
                if (string.IsNullOrEmpty(videoPath)) return 0;
                var full = Path.GetFullPath(videoPath);
                var fi = new FileInfo(full);
                if (!fi.Exists) return 0;

                long len = fi.Length;
                long ticks = fi.LastWriteTimeUtc.Ticks;

                lock (CacheLock)
                {
                    CacheItem hit;
                    if (Cache.TryGetValue(full, out hit) && hit.Length == len && hit.LastWriteTicks == ticks)
                        return hit.Fps;
                }

                double fps = 0;
                if (!string.IsNullOrEmpty(ffmpegExe) && File.Exists(ffmpegExe))
                {
                    var psi = new ProcessStartInfo(ffmpegExe, "-hide_banner -nostdin -i " + ProcessUtil.Quote(full))
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardError = true,
                        StandardErrorEncoding = Encoding.UTF8
                    };
                    using (var p = Process.Start(psi))
                    {
                        var errTask = p.StandardError.ReadToEndAsync();
                        if (!p.WaitForExit(5000))
                        {
                            try { p.Kill(); } catch { }
                            try { p.WaitForExit(1000); } catch { }
                        }
                        else
                        {
                            p.WaitForExit();
                        }
                        string err = "";
                        try { err = errTask.Result; } catch { }
                        if (!string.IsNullOrEmpty(err))
                        {
                            foreach (var raw in err.Split('\n'))
                            {
                                var m = RxStreamVideo.Match(raw);
                                if (!m.Success) continue;
                                var body = m.Groups[1].Value;
                                if (body.IndexOf("(attached pic)", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                                var mf = RxInfoFps.Match(body);
                                fps = mf.Success ? ParseValidFps(mf.Groups[1].Value) : 0;
                                if (fps <= 0)
                                {
                                    var mt = RxStreamTbr.Match(body);
                                    fps = mt.Success ? ParseValidFps(mt.Groups[1].Value) : 0;
                                }
                                if (fps > 0) break;
                            }
                        }
                    }
                }

                lock (CacheLock)
                {
                    if (Cache.Count >= MaxCacheEntries) Cache.Clear();
                    Cache[full] = new CacheItem { Length = len, LastWriteTicks = ticks, Fps = fps };
                }
                return fps;
            }
            catch
            {
                return 0;
            }
        }

        public static double ResolveVideoItemFps(StreamPaths p, VideoItem item)
        {
            if (p == null || item == null || string.IsNullOrEmpty(item.File)) return 0;
            double fps = ParseFpsFromInfo(item.Info);
            if (fps > 0) return fps;
            return ProbeVideoFps(p.FfmpegExe, p.VideoPath(item.File));
        }

        public static VideoItem FindActiveVideoItem(StreamConfig cfg, string currentFile)
        {
            if (cfg == null || cfg.Videos == null || cfg.Videos.Count == 0) return null;
            if (!string.IsNullOrWhiteSpace(currentFile))
            {
                var name = currentFile.Trim();
                int sep = name.IndexOf(" · ", StringComparison.Ordinal);
                if (sep >= 0) name = name.Substring(sep + 3).Trim();
                for (int i = 0; i < cfg.Videos.Count; i++)
                {
                    var v = cfg.Videos[i];
                    if (v != null && string.Equals(v.File, name, StringComparison.OrdinalIgnoreCase))
                        return v;
                }
            }
            return cfg.Videos[0];
        }

        public static double ComputeEffectiveFps(double reportedFps, double measuredFps, double sourceFps, double speed, bool isLive)
        {
            if (reportedFps > 0 && reportedFps <= 240) return reportedFps;
            if (measuredFps > 0 && measuredFps <= 240) return measuredFps;
            if (isLive && sourceFps > 0)
            {
                double factor = speed > 0 ? Math.Min(speed, 1.05) : 1.0;
                return Math.Round(sourceFps * factor, 1);
            }
            return 0;
        }

        /// <summary>Bù FPS ngay trên giao diện cho luồng đang phát từ LiveEngine bản cũ chưa ghi Fps > 0 vào status.json.</summary>
        public static void EnsureLiveFps(StreamPaths p, StreamConfig cfg, StreamStatus st, bool engineAlive)
        {
            if (p == null || cfg == null || st == null || !engineAlive || st.Fps > 0) return;
            if (!string.Equals(st.State, StreamStates.Live, StringComparison.OrdinalIgnoreCase)) return;
            var item = FindActiveVideoItem(cfg, st.CurrentFile);
            double srcFps = ResolveVideoItemFps(p, item);
            double eff = ComputeEffectiveFps(0, 0, srcFps, st.Speed, true);
            if (eff > 0) st.Fps = eff;
        }
    }
}
