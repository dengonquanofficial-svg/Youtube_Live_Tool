using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using LiveTool.Core;

namespace LiveTool.Engine
{
    /// <summary>
    /// Vòng lặp chính của một luồng. Dùng đồng hồ đơn điệu VnClock.MonoMs cho mọi timeout/backoff/status,
    /// đồng hồ Việt Nam VnClock.Now (UTC+7) cho lịch phát, và giám sát RAM ffmpeg vượt ngưỡng 500 MB.
    /// </summary>
    sealed class Engine
    {
        static readonly int[] BackoffSteps = { 2, 5, 10, 30, 60 };
        const int ConnectGraceSec = 20;
        const int ErrorAfterMin = 30;
        const long DefaultMaxFfmpegRamBytes = 500L * 1024 * 1024;
        const long RamCheckIntervalMs = 30000;
        const long DefaultFlvRefreshSec = 14L * 24 * 3600; // 14 ngày: tránh tràn mốc thời gian FLV 32-bit ở ngày 24.85.
        static readonly Regex RxInfoFps = new Regex(@"(\d+(?:\.\d+)?)\s*fps", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxStreamVideoFps = new Regex(@"^\s*Stream\s+#0:\d+[^:]*:\s*Video:\s*(.+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxStreamTbr = new Regex(@"\b(\d+(?:\.\d+)?)\s+tbr\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        readonly StreamPaths _p;
        readonly RotatingLog _log;
        readonly StreamStatus _st = new StreamStatus();
        readonly Dictionary<string, double> _fpsCache = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        readonly long _maxFfmpegRamBytes;
        readonly long _maxSessionSec;
        readonly long _maxSessionMs;
        StreamConfig _cfg;
        DateTime _cfgStamp = DateTime.MinValue;
        long _cfgLength = -1;
        FfmpegRunner _ff;
        PipeReaderWorker _outWorker;
        PipeReaderWorker _errWorker;
        KillOnCloseJob _job;
        int _ffDisposeCount;
        long _nextRetryMs;
        int _backoffIdx;
        int _consecutiveFails;
        bool _useBackupServer;
        long _firstFailureMs = -1;
        long _lastStatusWriteMs = -100000;
        long _missingConfigSinceMs = -1;
        long _nextRamCheckMs;
        double _currentSourceFps;
        List<VideoItem> _sequence = new List<VideoItem>();
        static readonly Random Rng = new Random();

        public Engine(StreamPaths p, RotatingLog log)
        {
            _p = p;
            _log = log;
            _maxFfmpegRamBytes = ResolveMaxRamBytes();
            _maxSessionSec = ResolveFlvRefreshSec();
            _maxSessionMs = _maxSessionSec * 1000L;
        }

        static long ResolveFlvRefreshSec()
        {
            try
            {
                var env = Environment.GetEnvironmentVariable("LIVETOOL_FLV_REFRESH_SEC");
                long sec;
                if (!string.IsNullOrEmpty(env) && long.TryParse(env, out sec) && sec >= 2)
                    return sec;
            }
            catch { }
            return DefaultFlvRefreshSec;
        }

        static long ResolveMaxRamBytes()
        {
            try
            {
                var env = Environment.GetEnvironmentVariable("LIVETOOL_MAX_FFMPEG_MB");
                long mb;
                if (!string.IsNullOrEmpty(env) && long.TryParse(env, out mb) && mb > 0)
                    return mb * 1024L * 1024L;
            }
            catch { }
            return DefaultMaxFfmpegRamBytes;
        }

        public void Run()
        {
            _outWorker = new PipeReaderWorker();
            _errWorker = new PipeReaderWorker();
            _job = new KillOnCloseJob();
            if (!_job.IsValid) _log.Warn("Không tạo được Job Object.");
            KillOrphanFfmpeg();
            _st.EngineStartedUtc = StreamStatus.Iso(DateTime.UtcNow);
            _st.EnginePid = Process.GetCurrentProcess().Id;
            _log.Info("Engine khởi động (pid " + _st.EnginePid + ").");

            try
            {
                long nextLogPruneMs = 0;
                while (true)
                {
                    long nowMono = VnClock.MonoMs;
                    if (nowMono >= nextLogPruneMs)
                    {
                        nextLogPruneMs = nowMono + 10L * 60 * 1000;
                        try { RootSettings.Load(_p.DataDir).ApplyLogLimits(_log); _log.Prune(); } catch { }
                    }
                    if (!Tick()) break;
                    Thread.Sleep(1000);
                }
            }
            catch (Exception ex)
            {
                _log.Error("Engine lỗi nghiêm trọng: " + ex);
                _st.State = StreamStates.Error;
                _st.LastError = ex.Message;
                WriteStatus(true);
                throw;
            }
            finally
            {
                StopFfmpeg("Engine thoát");
                if (_outWorker != null) _outWorker.Dispose();
                if (_errWorker != null) _errWorker.Dispose();
                _job.Dispose();
                _log.Info("Engine đã thoát.");
            }
        }

        /// <summary>Trả về false khi engine nên thoát.</summary>
        bool Tick()
        {
            var nowVn = VnClock.Now;
            long nowMono = VnClock.MonoMs;

            if (!ReloadConfig())
            {
                if (_missingConfigSinceMs < 0) _missingConfigSinceMs = nowMono;
                if (nowMono - _missingConfigSinceMs > 30000)
                {
                    _log.Warn("Không đọc được config.json quá 30 giây, engine thoát.");
                    return false;
                }
                return true;
            }
            _missingConfigSinceMs = -1;
            _st.RunMode = _cfg.RunMode;

            if (_cfg.RunMode == RunModes.Stopped)
            {
                StopFfmpeg("Người dùng dừng luồng");
                // Kiểm tra lại đĩa phòng trường hợp vừa có yêu cầu Bắt đầu lại trong lúc ffmpeg đang đóng kết nối (race Dừng → Bắt đầu).
                if (TryResumeIfRestartedOnDisk(nowVn)) return true;
                SetState(StreamStates.Stopped, "Đã dừng");
                _st.ScheduleText = "";
                _st.EnginePid = 0;
                WriteStatus(true);
                return false;
            }

            if (_cfg.Schedule.IsFinished(nowVn))
            {
                _log.Info("Đã tới giờ dừng (" + _cfg.Schedule.OnceEnd + "), dừng luồng.");
                try
                {
                    var fresh = StreamConfig.Load(_p);
                    if (fresh != null && fresh.Schedule.IsFinished(nowVn)) { fresh.RunMode = RunModes.Stopped; fresh.Save(_p); }
                }
                catch (Exception ex) { _log.Warn("Không ghi được config.json: " + ex.Message); }
                StopFfmpeg("Tới giờ dừng");
                if (TryResumeIfRestartedOnDisk(nowVn)) return true;
                SetState(StreamStates.Stopped, "Đã dừng (tới giờ dừng)");
                _st.ScheduleText = "";
                _st.RunMode = RunModes.Stopped;
                _st.EnginePid = 0;
                WriteStatus(true);
                return false;
            }

            HandleCommand();

            bool active = _cfg.Schedule.IsActive(nowVn);
            UpdateScheduleText(nowVn, active);

            if (!active)
            {
                if (_ff != null) StopFfmpeg("Chưa tới giờ bắt đầu");
                ResetBackoff();
                _st.RetryInSec = 0;
                SetState(StreamStates.Waiting, "Chờ giờ bắt đầu");
            }
            else
            {
                if (_ff != null && _ff.HasExited) OnFfmpegExited(null);

                if (_ff != null)
                {
                    var snap = _ff.GetSnapshot();
                    var stallSec = _cfg.StallTimeoutSec + (!snap.HasFirstAdvance ? ConnectGraceSec : 0);
                    if (nowMono - snap.LastAdvanceMonoMs > stallSec * 1000L)
                    {
                        var why = !snap.HasFirstAdvance
                            ? "Không kết nối được trong " + stallSec + " giây"
                            : "Luồng bị treo (không có dữ liệu mới trong " + stallSec + " giây)";
                        _log.Warn(why + ", khởi động lại ffmpeg.");
                        _ff.Kill();
                        OnFfmpegExited(why);
                    }
                    else if (snap.HasFirstAdvance && ((nowMono - snap.FirstAdvanceMonoMs) >= _maxSessionMs || snap.OutTimeSec >= _maxSessionSec))
                    {
                        _log.Info("Làm mới phiên ffmpeg định kỳ để tránh tràn mốc thời gian FLV 32-bit.");
                        StopFfmpeg("Làm mới phiên FLV định kỳ", preserveLiveSince: true);
                        ResetBackoff();
                        _nextRetryMs = 0;
                    }
                    else if (nowMono >= _nextRamCheckMs)
                    {
                        _nextRamCheckMs = nowMono + RamCheckIntervalMs;
                        long privBytes = _ff.GetPrivateMemoryBytes();
                        if (privBytes > _maxFfmpegRamBytes)
                        {
                            _log.Warn("RAM ffmpeg vượt ngưỡng (" + ProcessUtil.FormatSize(privBytes) + " > " + ProcessUtil.FormatSize(_maxFfmpegRamBytes) + "), tự khởi động lại sạch.");
                            StopFfmpeg("RAM ffmpeg vượt ngưỡng 500 MB");
                            ResetBackoff();
                            _nextRetryMs = 0;
                        }
                    }
                }

                if (_ff == null && nowMono >= _nextRetryMs) TryStartFfmpeg();

                if (_ff != null)
                {
                    var snap = _ff.GetSnapshot();
                    if (snap.HasFirstAdvance && (nowMono - snap.FirstAdvanceMonoMs) >= _cfg.StableResetMin * 60000L)
                    {
                        ResetBackoff();
                        _consecutiveFails = 0;
                    }

                    if (snap.HasFirstAdvance && (nowMono - snap.LastAdvanceMonoMs) < 6000)
                    {
                        SetState(StreamStates.Live, "Đang phát");
                        if (!string.IsNullOrEmpty(_st.LastError) && (nowMono - snap.FirstAdvanceMonoMs) >= 30000)
                            _st.LastError = "";
                        if (string.IsNullOrEmpty(_st.LiveSinceUtc))
                            _st.LiveSinceUtc = StreamStatus.Iso(snap.FirstAdvanceUtc);
                    }
                    else if (!snap.HasFirstAdvance)
                    {
                        SetState(StreamStates.Preparing, "Đang kết nối tới máy chủ...");
                    }

                    _st.RetryInSec = 0;
                    _st.FfmpegPid = _ff.Pid;
                    _st.FfmpegStartTicks = _ff.StartTimeUtcTicks;
                    _st.BitrateKbps = snap.BitrateKbps;
                    _st.Speed = snap.Speed;
                    _st.OutTimeSec = snap.OutTimeSec;
                    UpdateCurrentFile();
                    double effectiveFps = snap.Fps;
                    if (effectiveFps <= 0 && snap.HasFirstAdvance && _currentSourceFps > 0)
                    {
                        double factor = snap.Speed > 0 ? Math.Min(snap.Speed, 1.05) : 1.0;
                        effectiveFps = Math.Round(_currentSourceFps * factor, 1);
                    }
                    _st.Fps = effectiveFps;
                }
                else
                {
                    long remMs = Math.Max(0, _nextRetryMs - nowMono);
                    _st.RetryInSec = remMs > 0 ? (int)Math.Ceiling(remMs / 1000.0) : 0;
                    bool longFailure = _firstFailureMs >= 0 && (nowMono - _firstFailureMs) >= ErrorAfterMin * 60000L;
                    if (_st.State != StreamStates.Error || longFailure)
                    {
                        if (longFailure) SetState(StreamStates.Error, "Lỗi liên tục hơn " + ErrorAfterMin + " phút, vẫn đang thử lại");
                        else if (_st.State != StreamStates.Error) SetState(StreamStates.Reconnecting, "Đang kết nối lại");
                    }
                }
            }

            if (_ff == null)
            {
                _st.BitrateKbps = 0;
                _st.Speed = 0;
                _st.Fps = 0;
                _st.FfmpegPid = 0;
                _st.FfmpegStartTicks = 0;
                _st.LiveSinceUtc = "";
            }
            WriteStatus(false);
            return true;
        }

        bool TryResumeIfRestartedOnDisk(DateTimeOffset nowVn)
        {
            try
            {
                var fresh = StreamConfig.Load(_p);
                if (fresh != null && fresh.RunMode != RunModes.Stopped && !fresh.Schedule.IsFinished(nowVn))
                {
                    _log.Info("Phát hiện yêu cầu chạy lại trong khi đang dừng, giữ engine tiếp tục chạy.");
                    _cfg = fresh;
                    _cfgStamp = File.GetLastWriteTimeUtc(_p.ConfigFile);
                    _st.RunMode = _cfg.RunMode;
                    ResetBackoff();
                    _nextRetryMs = 0;
                    return true;
                }
            }
            catch { }
            return false;
        }

        bool ReloadConfig(bool force = false)
        {
            try
            {
                var fi = new FileInfo(_p.ConfigFile);
                if (!fi.Exists) return false;
                var stamp = fi.LastWriteTimeUtc;
                long len = fi.Length;
                if (!force && _cfg != null && stamp == _cfgStamp && len == _cfgLength) return true;
                var c = StreamConfig.Load(_p);
                if (c == null) return _cfg != null;
                bool first = _cfg == null;
                if (_cfg != null && !string.Equals(_cfg.Server, c.Server, StringComparison.OrdinalIgnoreCase))
                {
                    _useBackupServer = false;
                    _consecutiveFails = 0;
                }
                bool machineScope = false;
                try { machineScope = RootSettings.Load(_p.DataDir).UseServiceMode; } catch { }
                if (c.MigrateStreamKey(machineScope))
                {
                    try { c.Save(_p); fi.Refresh(); stamp = fi.LastWriteTimeUtc; len = fi.Length; _log.Info("Đã chuyển stream key sang định dạng bảo mật hiện tại."); }
                    catch (Exception mex) { _log.Warn("Chưa chuyển được mã hoá key: " + mex.Message); }
                }
                _cfg = c;
                _cfgStamp = stamp;
                _cfgLength = len;
                var key = _cfg.GetStreamKey();
                if (!string.IsNullOrEmpty(key)) _log.AddSecret(key);
                if (first) _log.Info("Đọc cấu hình: chế độ " + _cfg.RunMode + ", " + _cfg.Videos.Count + " video" + (_cfg.ShuffleActive ? ", xáo ngẫu nhiên" : "") + ".");
                else _log.Info("Cấu hình thay đổi: chế độ " + _cfg.RunMode + ".");
                return true;
            }
            catch (Exception ex)
            {
                _log.Warn("Đọc config lỗi: " + ex.Message);
                return _cfg != null;
            }
        }

        void HandleCommand()
        {
            try
            {
                if (!File.Exists(_p.CommandFile)) return;
                string cmd = null;
                for (int i = 0; i < 4; i++)
                {
                    try
                    {
                        using (var fs = new FileStream(_p.CommandFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                        using (var sr = new StreamReader(fs, Encoding.UTF8))
                            cmd = sr.ReadToEnd().Trim().ToLowerInvariant();
                        break;
                    }
                    catch (IOException) { Thread.Sleep(30); }
                }
                if (cmd == null) return;
                try { File.Delete(_p.CommandFile); } catch { }
                if (cmd == "restart")
                {
                    _log.Info("Nhận lệnh áp dụng lại: khởi động lại ffmpeg.");
                    ReloadConfig(true);
                    if (_ff != null) StopFfmpeg("Áp dụng cấu hình mới");
                    ResetBackoff();
                    _nextRetryMs = 0;
                }
            }
            catch (Exception ex)
            {
                _log.Warn("Đọc lệnh lỗi: " + ex.Message);
            }
        }

        void TryStartFfmpeg()
        {
            string args;
            string problem;
            try
            {
                args = BuildArgs(out problem);
            }
            catch (Exception ex)
            {
                _log.Error("Lỗi chuẩn bị chạy ffmpeg: " + ex.Message);
                SetTransientError("Lỗi chuẩn bị chạy ffmpeg: " + ex.Message, 10);
                return;
            }

            if (args == null)
            {
                if (_st.LastError != problem) _log.Error(problem);
                SetTransientError(problem, 30);
                return;
            }

            var exe = _p.FfmpegExe;
            if (!File.Exists(exe))
            {
                var msg = "Không tìm thấy ffmpeg.exe (" + exe + ")";
                if (_st.LastError != msg) _log.Error(msg);
                SetTransientError(msg, 30);
                return;
            }

            try
            {
                _currentSourceFps = _sequence != null && _sequence.Count > 0 ? ResolveVideoFps(_sequence[0]) : 0;
                _ff = new FfmpegRunner(_log);
                _ff.Start(exe, args, _p.Dir, _job, _outWorker, _errWorker);
                _nextRamCheckMs = VnClock.MonoMs + RamCheckIntervalMs;
                WritePidFile(_ff.Pid, _ff.StartTimeUtcTicks);
                _log.Info("Bắt đầu ffmpeg (pid " + _ff.Pid + "): " + _log.Redact(args));
                SetState(StreamStates.Preparing, "Đang kết nối tới máy chủ...");
            }
            catch (Exception ex)
            {
                _log.Error("Không chạy được ffmpeg: " + ex.Message);
                DisposeFfmpegRunner();
                OnFfmpegExited("Không chạy được ffmpeg: " + ex.Message);
            }
        }

        void SetTransientError(string msg, int retrySec)
        {
            _st.LastError = msg;
            SetState(StreamStates.Error, msg);
            long nowMono = VnClock.MonoMs;
            _nextRetryMs = nowMono + retrySec * 1000L;
            if (_firstFailureMs < 0) _firstFailureMs = nowMono;
        }

        public static string BackupServerFor(string server)
        {
            var s = (server ?? "").Trim().TrimEnd('/');
            if (string.Equals(s, "rtmp://a.rtmp.youtube.com/live2", StringComparison.OrdinalIgnoreCase))
                return "rtmp://b.rtmp.youtube.com/live2?backup=1";
            if (string.Equals(s, "rtmps://a.rtmps.youtube.com/live2", StringComparison.OrdinalIgnoreCase))
                return "rtmps://b.rtmps.youtube.com/live2?backup=1";
            return null;
        }

        public static string FormatRtmpUrl(string server, string key)
        {
            var raw = (server ?? "").Trim();
            int qIdx = raw.IndexOf('?');
            if (qIdx >= 0)
            {
                var basePart = raw.Substring(0, qIdx).TrimEnd('/');
                var query = raw.Substring(qIdx);
                return basePart + "/" + key + query;
            }
            return raw.TrimEnd('/') + "/" + key;
        }

        string BuildArgs(out string problem)
        {
            problem = null;
            var key = _cfg.GetStreamKey();
            if (key == null) { problem = "Không giải mã được stream key (khác tài khoản/máy hoặc cần bật Windows Service?). Hãy nhập lại key."; return null; }
            if (key.Length == 0) { problem = "Chưa nhập stream key."; return null; }
            string extraErr;
            if (!StreamConfig.ValidateExtraOutputArgs(_cfg.ExtraOutputArgs, out extraErr)) { problem = extraErr; return null; }
            var videos = _cfg.ActiveVideos();
            if (videos.Count == 0) { problem = "Chưa có video nào."; return null; }
            foreach (var v in videos)
                if (!File.Exists(_p.VideoPath(v.File))) { problem = "Thiếu file video: " + v.File; return null; }

            var sb = new StringBuilder();
            sb.Append("-hide_banner -nostats -loglevel warning -fflags +genpts -re -stream_loop -1 ");
            if (videos.Count == 1)
            {
                sb.Append("-i ").Append(ProcessUtil.Quote(_p.VideoPath(videos[0].File)));
                _sequence = videos;
            }
            else
            {
                var seq = BuildSequence(videos, _cfg.ShuffleActive);
                var list = new StringBuilder("ffconcat version 1.0\n");
                foreach (var v in seq)
                    list.Append("file '").Append(_p.VideoPath(v.File).Replace("'", "'\\''")).Append("'\n");
                JsonFile.WriteTextAtomic(_p.PlaylistFile, list.ToString());
                sb.Append("-f concat -safe 0 -i ").Append(ProcessUtil.Quote(_p.PlaylistFile));
                _sequence = seq;
            }
            sb.Append(" -map 0:V:0 -map 0:a:0? -c copy -max_interleave_delta 0 -avoid_negative_ts make_zero -map_metadata -1 -metadata creation_time=now -f flv -flvflags no_duration_filesize");
            if (StreamConfig.IsDemoServer(_cfg.Server))
            {
                sb.Append(" -progress pipe:1");
                if (!string.IsNullOrWhiteSpace(_cfg.ExtraOutputArgs)) sb.Append(' ').Append(_cfg.ExtraOutputArgs.Trim());
                sb.Append(" -y NUL");
                return sb.ToString();
            }
            sb.Append(" -rtmp_live live -tcp_nodelay 1 -rw_timeout 15000000 -progress pipe:1");
            if (!string.IsNullOrWhiteSpace(_cfg.ExtraOutputArgs)) sb.Append(' ').Append(_cfg.ExtraOutputArgs.Trim());
            var effectiveServer = (_useBackupServer ? BackupServerFor(_cfg.Server) : null) ?? _cfg.Server;
            var url = FormatRtmpUrl(effectiveServer, key);
            sb.Append(' ').Append(ProcessUtil.Quote(url));
            return sb.ToString();
        }

        /// <summary>
        /// Thứ tự phát của playlist. Xáo: ghép nhiều vòng (đủ ~1 ngày, tổng tối đa 3.000 mục),
        /// bài đầu vòng sau không trùng bài cuối vòng trước.
        /// </summary>
        public static List<VideoItem> BuildSequence(List<VideoItem> videos, bool shuffle)
        {
            if (!shuffle || videos == null || videos.Count == 0) return new List<VideoItem>(videos ?? new List<VideoItem>());
            double total = 0;
            foreach (var v in videos) total += Math.Max(1, v.DurationSec);
            int maxRounds = Math.Max(1, 3000 / videos.Count);
            int rounds = (int)Math.Ceiling(86400 / Math.Max(1, total));
            rounds = Math.Min(Math.Max(10, rounds), maxRounds);
            var seq = new List<VideoItem>(rounds * videos.Count);
            for (int r = 0; r < rounds; r++)
            {
                var round = new List<VideoItem>(videos);
                for (int i = round.Count - 1; i > 0; i--)
                {
                    int j = Rng.Next(i + 1);
                    var t = round[i]; round[i] = round[j]; round[j] = t;
                }
                if (seq.Count > 0 && round[0] == seq[seq.Count - 1] && round.Count > 1)
                {
                    var t = round[0]; round[0] = round[round.Count - 1]; round[round.Count - 1] = t;
                }
                seq.AddRange(round);
            }
            return seq;
        }

        void OnFfmpegExited(string reason)
        {
            if (_ff == null) return;
            long nowMono = VnClock.MonoMs;
            int code = _ff.ExitCode;
            string last = _ff.LastErrorLine;
            var snap = _ff.GetSnapshot();
            bool wasStable = snap.HasFirstAdvance && (nowMono - snap.FirstAdvanceMonoMs) >= _cfg.StableResetMin * 60000L;
            bool everStreamed = snap.HasFirstAdvance;
            bool livedOver30s = snap.HasFirstAdvance && (nowMono - snap.FirstAdvanceMonoMs) >= 30000;
            var tail = livedOver30s ? _ff.TailRecent(15) : _ff.Tail();
            DisposeFfmpegRunner();
            DeletePidFile();

            if (wasStable) { ResetBackoff(); _consecutiveFails = 0; }
            int delay = BackoffSteps[Math.Min(_backoffIdx, BackoffSteps.Length - 1)];
            delay = Math.Min(delay, Math.Max(2, _cfg.BackoffMaxSec));
            _backoffIdx++;
            _consecutiveFails++;
            if (_firstFailureMs < 0) _firstFailureMs = nowMono;
            _nextRetryMs = nowMono + delay * 1000L;
            _st.RestartCount++;

            if (_consecutiveFails >= 3 && BackupServerFor(_cfg.Server) != null)
            {
                _useBackupServer = !_useBackupServer;
                _consecutiveFails = 0;
                _log.Warn("Kết nối thất bại 3 lần liên tiếp, chuyển sang máy chủ " + (_useBackupServer ? "dự phòng YouTube (?backup=1)." : "chính YouTube."));
            }

            var msg = reason ?? ("ffmpeg dừng (mã " + code + ")" + (string.IsNullOrEmpty(last) ? "" : ": " + last));
            _st.LastError = ClassifyError(msg, tail, everStreamed);
            _log.Warn(msg + ". Thử lại sau " + delay + " giây (lần " + _st.RestartCount + ").");
            SetState(StreamStates.Reconnecting, "Đang kết nối lại");
        }

        public static string ClassifyError(string msg, string[] tail, bool everStreamed)
        {
            var all = (msg ?? "") + "\n" + string.Join("\n", tail ?? new string[0]);
            var lower = all.ToLowerInvariant();
            if (lower.Contains("certificate") || lower.Contains("gnutls"))
                return msg + " → Lỗi chứng chỉ TLS/SSL (trên Windows 7 hãy kiểm tra cập nhật gốc chứng chỉ / thử chuyển rtmp://).";

            if (lower.Contains("connection refused") || lower.Contains("timed out") || lower.Contains("etimedout")
                || lower.Contains("error number -138") || lower.Contains("cannot read rtmp handshake")
                || lower.Contains("cannot open connection") || lower.Contains("error in the pull function")
                || lower.Contains("connection aborted") || lower.Contains("unreachable")
                || (lower.Contains("connection to tcp://") && lower.Contains("failed"))
                || lower.Contains("failed to resolve") || lower.Contains("no such host")
                || lower.Contains("cannot resolve") || lower.Contains("could not resolve"))
                return msg + " → Không kết nối được tới máy chủ. Kiểm tra mạng hoặc tường lửa của VPS.";

            if (!everStreamed && (lower.Contains("i/o error") || lower.Contains("io error") || lower.Contains("broken pipe")
                || lower.Contains("end of file") || lower.Contains("connection reset") || lower.Contains("error writing")
                || lower.Contains("server error") || lower.Contains("input/output")))
                return msg + " → Máy chủ từ chối luồng. Kiểm tra stream key (đúng, chưa bị đổi) và luồng trên YouTube Studio.";

            if (lower.Contains("i/o error") || lower.Contains("io error") || lower.Contains("network"))
                return msg + " → Mất kết nối khi đang phát. Kiểm tra mạng của VPS.";
            if (lower.Contains("non-monotonous") || lower.Contains("non monotonically"))
                return msg + " → Video trong playlist khác thông số, hãy kiểm tra và chuẩn hoá.";
            if (lower.Contains("no such file") || lower.Contains("could not open"))
                return msg + " → Kiểm tra file video.";
            if (lower.Contains("broken pipe") || lower.Contains("end of file") || lower.Contains("connection reset"))
                return msg + " → Máy chủ đóng kết nối; kiểm tra stream key.";
            return msg;
        }

        void DisposeFfmpegRunner()
        {
            if (_ff == null) return;
            _ff.Dispose();
            _ff = null;
            if ((++_ffDisposeCount % 5) == 0)
            {
                try { GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, false); } catch { }
            }
        }

        void StopFfmpeg(string reason, bool preserveLiveSince = false)
        {
            if (_ff == null) return;
            _log.Info("Dừng ffmpeg: " + reason + ".");
            _ff.Stop(5000);
            DisposeFfmpegRunner();
            DeletePidFile();
            if (!preserveLiveSince) _st.LiveSinceUtc = "";
        }

        void ResetBackoff()
        {
            _backoffIdx = 0;
            _firstFailureMs = -1;
        }

        void SetState(string state, string message)
        {
            if (_st.State != state)
            {
                _log.Info("Trạng thái: " + state + " – " + message);
                _lastStatusWriteMs = -100000;
            }
            _st.State = state;
            _st.Message = message;
        }

        void UpdateScheduleText(DateTimeOffset nowVn, bool active)
        {
            var next = _cfg.Schedule.NextChange(nowVn);
            if (active) _st.ScheduleText = next == null ? "" : "Dừng " + ScheduleConfig.FormatWhen(next.Value, nowVn);
            else _st.ScheduleText = next == null ? "" : "Bắt đầu " + ScheduleConfig.FormatWhen(next.Value, nowVn);
        }

        double ResolveVideoFps(VideoItem item)
        {
            if (item == null || string.IsNullOrEmpty(item.File)) return 0;
            double cached;
            if (_fpsCache.TryGetValue(item.File, out cached)) return cached;

            double fps = 0;
            if (!string.IsNullOrEmpty(item.Info))
            {
                var m = RxInfoFps.Match(item.Info);
                if (m.Success)
                    double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out fps);
            }
            if (fps <= 0)
                fps = ProbeFpsFromFfmpeg(_p.FfmpegExe, _p.VideoPath(item.File));
            if (fps > 0) _fpsCache[item.File] = fps;
            return fps;
        }

        static double ProbeFpsFromFfmpeg(string ffmpegExe, string videoPath)
        {
            try
            {
                if (string.IsNullOrEmpty(ffmpegExe) || !File.Exists(ffmpegExe) || !File.Exists(videoPath)) return 0;
                var psi = new ProcessStartInfo(ffmpegExe, "-hide_banner -nostdin -i " + ProcessUtil.Quote(videoPath))
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    StandardErrorEncoding = Encoding.UTF8
                };
                using (var p = Process.Start(psi))
                {
                    var err = p.StandardError.ReadToEnd();
                    p.WaitForExit(5000);
                    if (string.IsNullOrEmpty(err)) return 0;
                    foreach (var raw in err.Split('\n'))
                    {
                        var m = RxStreamVideoFps.Match(raw);
                        if (!m.Success) continue;
                        var body = m.Groups[1].Value;
                        if (body.IndexOf("(attached pic)", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                        var mf = RxInfoFps.Match(body);
                        double v;
                        if (mf.Success && double.TryParse(mf.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v > 0 && v <= 240)
                            return v;
                        var mt = RxStreamTbr.Match(body);
                        if (mt.Success && double.TryParse(mt.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v > 0 && v <= 240)
                            return v;
                    }
                }
            }
            catch { }
            return 0;
        }

        void UpdateCurrentFile()
        {
            var vids = _sequence != null && _sequence.Count > 0 ? _sequence : _cfg.ActiveVideos();
            if (vids.Count == 0) { _st.CurrentFile = ""; _st.NextFile = ""; _currentSourceFps = 0; return; }
            if (vids.Count == 1)
            {
                _st.CurrentFile = vids[0].File;
                _st.NextFile = "";
                _currentSourceFps = ResolveVideoFps(vids[0]);
                return;
            }
            double total = 0;
            foreach (var v in vids) total += Math.Max(0, v.DurationSec);
            if (total <= 0)
            {
                _st.CurrentFile = _cfg.Videos.Count + " video";
                _st.NextFile = "";
                _currentSourceFps = ResolveVideoFps(vids[0]);
                return;
            }
            int n = _cfg.Videos.Count;
            double pos = _st.OutTimeSec % total;
            for (int i = 0; i < vids.Count; i++)
            {
                if (pos < vids[i].DurationSec || i == vids.Count - 1)
                {
                    var f = vids[i].File;
                    int idx = _cfg.Videos.FindIndex(x => x.File == f);
                    _st.CurrentFile = (idx >= 0 ? (idx + 1) + "/" + n + " · " : "") + vids[i].File;
                    _st.NextFile = vids[(i + 1) % vids.Count].File;
                    _currentSourceFps = ResolveVideoFps(vids[i]);
                    return;
                }
                pos -= vids[i].DurationSec;
            }
        }

        void WriteStatus(bool force)
        {
            long nowMono = VnClock.MonoMs;
            int intervalMs = (_ff != null) ? 1900 : 4500;
            if (!force && (nowMono - _lastStatusWriteMs) < intervalMs) return;
            _lastStatusWriteMs = nowMono;
            _st.UpdatedUtc = StreamStatus.Iso(DateTime.UtcNow);
            try { JsonFile.WriteDict(_p.StatusFile, _st.ToDict(), false, false); }
            catch (Exception ex) { _log.Warn("Ghi status lỗi: " + ex.Message); }
        }

        // ---------- Dọn ffmpeg mồ côi ----------

        void WritePidFile(int pid, long ticks)
        {
            try
            {
                if (pid <= 0) return;
                if (ticks <= 0)
                {
                    using (var proc = Process.GetProcessById(pid))
                        ticks = proc.StartTime.ToUniversalTime().Ticks;
                }
                JsonFile.WriteTextAtomic(_p.FfmpegPidFile, pid + ";" + ticks.ToString(CultureInfo.InvariantCulture));
            }
            catch { }
        }

        void DeletePidFile()
        {
            try { if (File.Exists(_p.FfmpegPidFile)) File.Delete(_p.FfmpegPidFile); } catch { }
        }

        void KillOrphanFfmpeg()
        {
            try
            {
                if (!File.Exists(_p.FfmpegPidFile)) return;
                var parts = File.ReadAllText(_p.FfmpegPidFile).Trim().Split(';');
                int pid; long ticks;
                if (parts.Length == 2 && int.TryParse(parts[0], out pid) && long.TryParse(parts[1], out ticks))
                {
                    if (ProcessUtil.KillProcessIfMatch(pid, ticks, "ffmpeg"))
                        _log.Warn("Phát hiện ffmpeg mồ côi (pid " + pid + ") từ lần chạy trước, đã dừng để tránh đẩy trùng luồng.");
                }
                DeletePidFile();
            }
            catch (Exception ex)
            {
                _log.Warn("Kiểm tra ffmpeg mồ côi lỗi: " + ex.Message);
            }
        }
    }
}
