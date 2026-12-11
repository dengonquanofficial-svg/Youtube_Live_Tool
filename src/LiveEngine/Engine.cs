using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using LiveTool.Core;

namespace LiveTool.Engine
{
    /// <summary>
    /// Vòng lặp chính của một luồng. Mỗi giây: đọc config (nếu đổi), đọc lệnh, áp lịch,
    /// giám sát ffmpeg; mỗi 2 giây ghi state\status.json. Không có timer nào khác.
    /// </summary>
    sealed class Engine
    {
        static readonly int[] BackoffSteps = { 2, 5, 10, 30, 60 };
        const int ConnectGraceSec = 20;   // thời gian chờ thêm cho lần kết nối đầu tiên
        const int ErrorAfterMin = 30;     // lỗi liên tục quá 30 phút thì báo trạng thái Lỗi

        readonly StreamPaths _p;
        readonly RotatingLog _log;
        readonly StreamStatus _st = new StreamStatus();
        StreamConfig _cfg;
        DateTime _cfgStamp = DateTime.MinValue;
        FfmpegRunner _ff;
        KillOnCloseJob _job;
        DateTime _nextRetryUtc = DateTime.MinValue;
        int _backoffIdx;
        DateTime? _firstFailureUtc;
        DateTime _lastStatusWrite = DateTime.MinValue;
        DateTime _missingConfigSince = DateTime.MinValue;
        string _activeSignature = "";

        public Engine(StreamPaths p, RotatingLog log)
        {
            _p = p;
            _log = log;
        }

        public void Run()
        {
            _job = new KillOnCloseJob();
            if (!_job.IsValid) _log.Warn("Không tạo được Job Object.");
            KillOrphanFfmpeg();
            _st.EngineStartedUtc = StreamStatus.Iso(DateTime.UtcNow);
            _st.EnginePid = Process.GetCurrentProcess().Id;
            _log.Info("Engine khởi động (pid " + _st.EnginePid + ").");

            try
            {
                var nextLogPrune = DateTime.MinValue;
                while (true)
                {
                    if (DateTime.UtcNow >= nextLogPrune)
                    {
                        // Giới hạn log theo Cài đặt chung (đọc lại mỗi 10 phút): chạy nhiều tháng không tràn ổ.
                        nextLogPrune = DateTime.UtcNow.AddMinutes(10);
                        try { RootSettings.Load(_p.RootDir).ApplyLogLimits(_log); _log.Prune(); } catch { }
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
                _job.Dispose();
                _log.Info("Engine đã thoát.");
            }
        }

        /// <summary>Trả về false khi engine nên thoát.</summary>
        bool Tick()
        {
            var now = DateTime.Now;
            var nowUtc = DateTime.UtcNow;

            if (!ReloadConfig())
            {
                // Không có config (ví dụ thư mục đang bị xoá): chờ tối đa 30 giây rồi thoát.
                if (_missingConfigSince == DateTime.MinValue) _missingConfigSince = nowUtc;
                if ((nowUtc - _missingConfigSince).TotalSeconds > 30)
                {
                    _log.Warn("Không đọc được config.json quá 30 giây, engine thoát.");
                    return false;
                }
                return true;
            }
            _missingConfigSince = DateTime.MinValue;
            _st.RunMode = _cfg.RunMode;

            if (_cfg.RunMode == RunModes.Stopped)
            {
                StopFfmpeg("Người dùng dừng luồng");
                SetState(StreamStates.Stopped, "Đã dừng");
                _st.ScheduleText = "";
                WriteStatus(true);
                return false;
            }

            // Đã tới giờ dừng: dừng hẳn luồng (ghi chế độ Đã dừng để không tự bật lại).
            if (_cfg.Schedule.IsFinished(now))
            {
                _log.Info("Đã tới giờ dừng (" + _cfg.Schedule.OnceEnd + "), dừng luồng.");
                try
                {
                    var fresh = StreamConfig.Load(_p);
                    if (fresh != null && fresh.Schedule.IsFinished(now)) { fresh.RunMode = RunModes.Stopped; fresh.Save(_p); }
                }
                catch (Exception ex) { _log.Warn("Không ghi được config.json: " + ex.Message); }
                StopFfmpeg("Tới giờ dừng");
                SetState(StreamStates.Stopped, "Đã dừng (tới giờ dừng)");
                _st.ScheduleText = "";
                _st.RunMode = RunModes.Stopped;
                WriteStatus(true);
                return false;
            }

            HandleCommand();

            // Trong khoảng phát thì luôn phát (video lặp liên tục); trước giờ bắt đầu thì chờ.
            bool active = _cfg.Schedule.IsActive(now);
            UpdateScheduleText(now, active);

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
                    var stallSec = _cfg.StallTimeoutSec + (_ff.FirstAdvanceUtc == null ? ConnectGraceSec : 0);
                    if ((nowUtc - _ff.LastAdvanceUtc).TotalSeconds > stallSec)
                    {
                        var why = _ff.FirstAdvanceUtc == null
                            ? "Không kết nối được trong " + stallSec + " giây"
                            : "Luồng bị treo (không có dữ liệu mới trong " + stallSec + " giây)";
                        _log.Warn(why + ", khởi động lại ffmpeg.");
                        _ff.Kill();
                        OnFfmpegExited(why);
                    }
                }

                if (_ff == null && nowUtc >= _nextRetryUtc) TryStartFfmpeg();

                if (_ff != null)
                {
                    // Chạy ổn định đủ lâu → reset backoff.
                    if (_ff.FirstAdvanceUtc != null && (nowUtc - _ff.FirstAdvanceUtc.Value).TotalMinutes >= _cfg.StableResetMin)
                        ResetBackoff();

                    if (_ff.FirstAdvanceUtc != null && (nowUtc - _ff.LastAdvanceUtc).TotalSeconds < 6)
                    {
                        SetState(StreamStates.Live, "Đang phát");
                        // Đã phát lại ổn định 30 giây: lỗi cũ không còn đúng, xoá khỏi trạng thái (vẫn còn trong log).
                        if (!string.IsNullOrEmpty(_st.LastError) && (nowUtc - _ff.FirstAdvanceUtc.Value).TotalSeconds >= 30) _st.LastError = "";
                        if (string.IsNullOrEmpty(_st.LiveSinceUtc)) _st.LiveSinceUtc = StreamStatus.Iso(_ff.FirstAdvanceUtc.Value);
                    }
                    else if (_ff.FirstAdvanceUtc == null)
                        SetState(StreamStates.Preparing, "Đang kết nối tới máy chủ...");
                    _st.RetryInSec = 0;
                    _st.FfmpegPid = _ff.Pid;
                    _st.BitrateKbps = _ff.BitrateKbps;
                    _st.Speed = _ff.Speed;
                    _st.Fps = _ff.Fps;
                    _st.OutTimeSec = _ff.OutTimeSec;
                    UpdateCurrentFile();
                }
                else
                {
                    _st.RetryInSec = Math.Max(0, (int)Math.Ceiling((_nextRetryUtc - nowUtc).TotalSeconds));
                    bool longFailure = _firstFailureUtc != null && (nowUtc - _firstFailureUtc.Value).TotalMinutes >= ErrorAfterMin;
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
                _st.LiveSinceUtc = "";
            }
            WriteStatus(false);
            return true;
        }

        // ----------------------------------------------------------------

        bool ReloadConfig()
        {
            try
            {
                var stamp = File.GetLastWriteTimeUtc(_p.ConfigFile);
                if (!File.Exists(_p.ConfigFile)) return false;
                if (_cfg != null && stamp == _cfgStamp) return true;
                var c = StreamConfig.Load(_p);
                if (c == null) return _cfg != null;
                bool first = _cfg == null;
                if (c.MigrateStreamKey())
                {
                    // Luồng tạo bằng bản cũ: chuyển stream key sang chìa mã hoá riêng của luồng.
                    try { c.Save(_p); stamp = File.GetLastWriteTimeUtc(_p.ConfigFile); _log.Info("Đã chuyển stream key sang mã hoá riêng của luồng."); }
                    catch (Exception mex) { _log.Warn("Chưa chuyển được mã hoá key: " + mex.Message); }
                }
                _cfg = c;
                _cfgStamp = stamp;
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
                var cmd = File.ReadAllText(_p.CommandFile).Trim().ToLowerInvariant();
                File.Delete(_p.CommandFile);
                if (cmd == "restart")
                {
                    _log.Info("Nhận lệnh áp dụng lại: khởi động lại ffmpeg.");
                    if (_ff != null) StopFfmpeg("Áp dụng cấu hình mới");
                    ResetBackoff();
                    _nextRetryUtc = DateTime.MinValue;
                }
            }
            catch (Exception ex)
            {
                _log.Warn("Đọc lệnh lỗi: " + ex.Message);
            }
        }

        void TryStartFfmpeg()
        {
            string problem;
            var args = BuildArgs(out problem);
            if (args == null)
            {
                // Lỗi cấu hình: không spam, thử lại sau 30 giây (người dùng có thể sửa trong lúc đó).
                if (_st.LastError != problem) _log.Error(problem);
                _st.LastError = problem;
                SetState(StreamStates.Error, problem);
                _nextRetryUtc = DateTime.UtcNow.AddSeconds(30);
                if (_firstFailureUtc == null) _firstFailureUtc = DateTime.UtcNow;
                return;
            }
            var exe = _p.FfmpegExe;
            if (!File.Exists(exe))
            {
                var msg = "Không tìm thấy ffmpeg.exe (" + exe + ")";
                if (_st.LastError != msg) _log.Error(msg);
                _st.LastError = msg;
                SetState(StreamStates.Error, msg);
                _nextRetryUtc = DateTime.UtcNow.AddSeconds(30);
                return;
            }
            try
            {
                _ff = new FfmpegRunner(_log);
                _ff.Start(exe, args, _p.Dir, _job);
                WritePidFile(_ff.Pid);
                _log.Info("Bắt đầu ffmpeg (pid " + _ff.Pid + "): " + _log.Redact(args));
                SetState(StreamStates.Preparing, "Đang kết nối tới máy chủ...");
            }
            catch (Exception ex)
            {
                _log.Error("Không chạy được ffmpeg: " + ex.Message);
                if (_ff != null) { _ff.Dispose(); _ff = null; }
                OnFfmpegExited("Không chạy được ffmpeg: " + ex.Message);
            }
        }

        string BuildArgs(out string problem)
        {
            problem = null;
            var key = _cfg.GetStreamKey();
            if (key == null) { problem = "Không giải mã được stream key (có thể thư mục được copy từ máy khác). Hãy nhập lại key."; return null; }
            if (key.Length == 0) { problem = "Chưa nhập stream key."; return null; }
            var videos = _cfg.ActiveVideos();
            if (videos.Count == 0) { problem = "Chưa có video nào."; return null; }
            foreach (var v in videos)
                if (!File.Exists(_p.VideoPath(v.File))) { problem = "Thiếu file video: " + v.File; return null; }

            var sb = new StringBuilder();
            sb.Append("-hide_banner -nostats -loglevel warning -re -stream_loop -1 ");
            string sig;
            if (videos.Count == 1)
            {
                sb.Append("-i ").Append(ProcessUtil.Quote(_p.VideoPath(videos[0].File)));
                sig = "1|" + videos[0].File;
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
                sig = "n|" + videos.Count + (_cfg.ShuffleActive ? "|shuffle" : "");
                _sequence = seq;
            }
            _activeSignature = sig;
            sb.Append(" -map 0:v:0 -map 0:a:0? -c copy -f flv -flvflags no_duration_filesize -progress pipe:1");
            if (!string.IsNullOrWhiteSpace(_cfg.ExtraOutputArgs)) sb.Append(' ').Append(_cfg.ExtraOutputArgs.Trim());
            if (StreamConfig.IsDemoServer(_cfg.Server)) { sb.Append(" -y NUL"); return sb.ToString(); }
            var url = _cfg.Server.Trim().TrimEnd('/') + "/" + key;
            sb.Append(' ').Append(ProcessUtil.Quote(url));
            return sb.ToString();
        }

        List<VideoItem> _sequence = new List<VideoItem>();
        static readonly Random Rng = new Random();

        /// <summary>
        /// Thứ tự phát của playlist. Không xáo: đúng thứ tự danh sách. Xáo: ghép nhiều vòng, mỗi vòng một thứ tự
        /// ngẫu nhiên (đủ khoảng 1 ngày, tối đa 3000 mục), bài đầu vòng sau không trùng bài cuối vòng trước.
        /// Cả chuỗi chạy trên một kết nối, hết chuỗi thì lặp lại (stream_loop).
        /// </summary>
        static List<VideoItem> BuildSequence(List<VideoItem> videos, bool shuffle)
        {
            if (!shuffle) return new List<VideoItem>(videos);
            double total = 0;
            foreach (var v in videos) total += Math.Max(1, v.DurationSec);
            int rounds = (int)Math.Ceiling(86400 / Math.Max(1, total));
            rounds = Math.Max(10, Math.Min(rounds, Math.Max(1, 3000 / videos.Count)));
            var seq = new List<VideoItem>();
            for (int r = 0; r < rounds; r++)
            {
                var round = new List<VideoItem>(videos);
                for (int i = round.Count - 1; i > 0; i--) { int j = Rng.Next(i + 1); var t = round[i]; round[i] = round[j]; round[j] = t; }
                if (seq.Count > 0 && round[0] == seq[seq.Count - 1]) { var t = round[0]; round[0] = round[round.Count - 1]; round[round.Count - 1] = t; }
                seq.AddRange(round);
            }
            return seq;
        }

        void OnFfmpegExited(string reason)
        {
            if (_ff == null) return;
            var nowUtc = DateTime.UtcNow;
            int code = _ff.ExitCode;
            string last = _ff.LastErrorLine;
            bool wasStable = _ff.FirstAdvanceUtc != null && (nowUtc - _ff.FirstAdvanceUtc.Value).TotalMinutes >= _cfg.StableResetMin;
            var tail = _ff.Tail();
            bool everStreamed = _ff.FirstAdvanceUtc != null;
            _ff.Dispose();
            _ff = null;
            DeletePidFile();

            if (wasStable) ResetBackoff();
            int delay = BackoffSteps[Math.Min(_backoffIdx, BackoffSteps.Length - 1)];
            delay = Math.Min(delay, Math.Max(2, _cfg.BackoffMaxSec));
            _backoffIdx++;
            if (_firstFailureUtc == null) _firstFailureUtc = nowUtc;
            _nextRetryUtc = nowUtc.AddSeconds(delay);
            _st.RestartCount++;

            var msg = reason ?? ("ffmpeg dừng (mã " + code + ")" + (string.IsNullOrEmpty(last) ? "" : ": " + last));
            _st.LastError = Hint(msg, tail, everStreamed);
            _log.Warn(msg + ". Thử lại sau " + delay + " giây (lần " + _st.RestartCount + ").");
            SetState(StreamStates.Reconnecting, "Đang kết nối lại");
        }

        static string Hint(string msg, string[] tail, bool everStreamed)
        {
            var all = msg + "\n" + string.Join("\n", tail);
            var lower = all.ToLowerInvariant();
            // Không tới được máy chủ: lỗi mạng thật.
            if (lower.Contains("connection refused") || lower.Contains("timed out") || lower.Contains("unreachable") || (lower.Contains("connection to tcp://") && lower.Contains("failed"))
                || lower.Contains("failed to resolve") || lower.Contains("no such host") || lower.Contains("cannot resolve") || lower.Contains("could not resolve"))
                return msg + " → Không kết nối được tới máy chủ. Kiểm tra mạng của VPS.";
            // Kết nối được nhưng máy chủ đóng ngay khi bắt đầu phát, chưa gửi được dữ liệu nào: YouTube từ chối stream key.
            if (!everStreamed && (lower.Contains("i/o error") || lower.Contains("broken pipe") || lower.Contains("end of file")
                || lower.Contains("connection reset") || lower.Contains("error writing") || lower.Contains("server error") || lower.Contains("input/output")))
                return msg + " → Máy chủ từ chối luồng. Kiểm tra stream key (đúng, chưa bị đổi) và luồng trên YouTube Studio.";
            if (lower.Contains("i/o error") || lower.Contains("network"))
                return msg + " → Mất kết nối khi đang phát. Kiểm tra mạng của VPS.";
            if (lower.Contains("non-monotonous") || lower.Contains("non monotonically"))
                return msg + " → Video trong playlist khác thông số, hãy kiểm tra và chuẩn hoá.";
            if (lower.Contains("no such file") || lower.Contains("could not open"))
                return msg + " → Kiểm tra file video.";
            if (lower.Contains("broken pipe") || lower.Contains("end of file") || lower.Contains("connection reset"))
                return msg + " → Máy chủ đóng kết nối; kiểm tra stream key.";
            return msg;
        }

        void StopFfmpeg(string reason)
        {
            if (_ff == null) return;
            _log.Info("Dừng ffmpeg: " + reason + ".");
            _ff.Stop(5000);
            _ff.Dispose();
            _ff = null;
            DeletePidFile();
            _st.LiveSinceUtc = "";
        }

        void ResetBackoff()
        {
            _backoffIdx = 0;
            _firstFailureUtc = null;
        }

        void SetState(string state, string message)
        {
            if (_st.State != state) _log.Info("Trạng thái: " + state + " – " + message);
            _st.State = state;
            _st.Message = message;
        }

        void UpdateScheduleText(DateTime now, bool active)
        {
            var next = _cfg.Schedule.NextChange(now);
            if (active) _st.ScheduleText = next == null ? "" : "Dừng " + ScheduleConfig.FormatWhen(next.Value, now);
            else _st.ScheduleText = next == null ? "" : "Bắt đầu " + ScheduleConfig.FormatWhen(next.Value, now);
        }

        void UpdateCurrentFile()
        {
            var vids = _sequence != null && _sequence.Count > 0 ? _sequence : _cfg.ActiveVideos();
            if (vids.Count == 0) { _st.CurrentFile = ""; _st.NextFile = ""; return; }
            if (vids.Count == 1) { _st.CurrentFile = vids[0].File; _st.NextFile = ""; return; }
            double total = 0;
            foreach (var v in vids) total += Math.Max(0, v.DurationSec);
            if (total <= 0) { _st.CurrentFile = _cfg.Videos.Count + " video"; _st.NextFile = ""; return; }
            int n = _cfg.Videos.Count;
            double pos = _st.OutTimeSec % total;
            for (int i = 0; i < vids.Count; i++)
            {
                if (pos < vids[i].DurationSec || i == vids.Count - 1)
                {
                    var f = vids[i].File; int idx = _cfg.Videos.FindIndex(x => x.File == f);
                    _st.CurrentFile = (idx >= 0 ? (idx + 1) + "/" + n + " · " : "") + vids[i].File;
                    _st.NextFile = vids[(i + 1) % vids.Count].File;
                    return;
                }
                pos -= vids[i].DurationSec;
            }
        }

        void WriteStatus(bool force)
        {
            var now = DateTime.UtcNow;
            if (!force && (now - _lastStatusWrite).TotalMilliseconds < 1900) return;
            _lastStatusWrite = now;
            _st.UpdatedUtc = StreamStatus.Iso(now);
            try { JsonFile.Write(_p.StatusFile, _st); }
            catch (Exception ex) { _log.Warn("Ghi status lỗi: " + ex.Message); }
        }

        // ---------- Dọn ffmpeg mồ côi (phòng khi Job Object không dùng được) ----------

        void WritePidFile(int pid)
        {
            try
            {
                using (var proc = Process.GetProcessById(pid))
                    File.WriteAllText(_p.FfmpegPidFile, pid + ";" + proc.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture));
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
                    try
                    {
                        using (var proc = Process.GetProcessById(pid))
                        {
                            if (proc.ProcessName.Equals("ffmpeg", StringComparison.OrdinalIgnoreCase) &&
                                Math.Abs(proc.StartTime.ToUniversalTime().Ticks - ticks) < TimeSpan.TicksPerSecond)
                            {
                                _log.Warn("Phát hiện ffmpeg mồ côi (pid " + pid + ") từ lần chạy trước, dừng nó để tránh đẩy trùng luồng.");
                                proc.Kill();
                                proc.WaitForExit(5000);
                            }
                        }
                    }
                    catch (ArgumentException) { /* không còn tồn tại */ }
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
