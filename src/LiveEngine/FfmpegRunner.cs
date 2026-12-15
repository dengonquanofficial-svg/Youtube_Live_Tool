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
    struct ProgressSnapshot
    {
        public long LastAdvanceMonoMs;
        public long FirstAdvanceMonoMs;
        public bool HasFirstAdvance;
        public DateTime FirstAdvanceUtc;
        public double OutTimeSec;
        public double BitrateKbps;
        public double Speed;
        public double Fps;
        public double MeasuredFps;
    }

    /// <summary>
    /// Luồng đọc pipe bền vững dùng lại suốt vòng đời Engine (chỉ dùng Monitor, không tạo Event hay Thread mới mỗi lần restart ffmpeg).
    /// </summary>
    sealed class PipeReaderWorker : IDisposable
    {
        readonly object _sync = new object();
        readonly Thread _thread;
        StreamReader _reader;
        Action<string> _onLine;
        bool _busy;
        bool _stop;

        public PipeReaderWorker()
        {
            _thread = new Thread(Loop) { IsBackground = true };
            _thread.Start();
        }

        public void Attach(StreamReader reader, Action<string> onLine)
        {
            if (reader == null) return;
            lock (_sync)
            {
                long deadline = VnClock.MonoMs + 1500;
                while (_busy && !_stop)
                {
                    long rem = deadline - VnClock.MonoMs;
                    if (rem <= 0) break;
                    Monitor.Wait(_sync, (int)rem);
                }
                if (_stop || _busy) return;
                _reader = reader;
                _onLine = onLine;
                _busy = true;
                Monitor.PulseAll(_sync);
            }
        }

        public void WaitIdle(int timeoutMs)
        {
            lock (_sync)
            {
                long deadline = VnClock.MonoMs + timeoutMs;
                while (_busy && !_stop)
                {
                    long rem = deadline - VnClock.MonoMs;
                    if (rem <= 0) break;
                    Monitor.Wait(_sync, (int)rem);
                }
            }
        }

        void Loop()
        {
            while (true)
            {
                StreamReader sr;
                Action<string> cb;
                lock (_sync)
                {
                    while (!_busy && !_stop) Monitor.Wait(_sync);
                    if (_stop) return;
                    sr = _reader;
                    cb = _onLine;
                }
                try
                {
                    using (sr)
                    {
                        string line;
                        while ((line = sr.ReadLine()) != null)
                        {
                            if (cb != null) cb(line);
                        }
                    }
                }
                catch { }
                finally
                {
                    lock (_sync)
                    {
                        _reader = null;
                        _onLine = null;
                        _busy = false;
                        Monitor.PulseAll(_sync);
                    }
                }
            }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                _stop = true;
                Monitor.PulseAll(_sync);
            }
            try { if (_thread.IsAlive) _thread.Join(1000); } catch { }
        }
    }

    /// <summary>
    /// Bọc một tiến trình ffmpeg: đọc -progress (stdout) và log (stderr) qua PipeReaderWorker tái sử dụng,
    /// đóng/thu hồi tường minh mọi pipe handle để chạy hàng năm nhiều lần restart không rò rỉ handle/RAM.
    /// </summary>
    sealed class FfmpegRunner : IDisposable
    {
        struct TailEntry
        {
            public long MonoMs;
            public string Line;
        }

        readonly RotatingLog _log;
        readonly object _lock = new object();
        readonly object _statsLock = new object();
        readonly Queue<TailEntry> _tail = new Queue<TailEntry>();
        Process _p;
        PipeReaderWorker _outWorker;
        PipeReaderWorker _errWorker;

        long _lastAdvanceMonoMs;
        long _firstAdvanceMonoMs;
        bool _hasFirstAdvance;
        DateTime _firstAdvanceUtc;
        double _outTimeSec;
        long _lastTotalSize;
        long _lastFrame;
        double _bitrateKbps;
        double _speed;
        double _fps;
        long _fpsWindowStartMonoMs;
        long _fpsWindowStartFrame;
        double _measuredFps;

        public long StartedMonoMs { get; private set; }
        public long StartTimeUtcTicks { get; private set; }
        public string LastErrorLine { get; private set; }
        public int Pid { get; private set; }

        int _logLinesThisMinute;
        long _logMinuteMonoMs;

        public FfmpegRunner(RotatingLog log)
        {
            _log = log;
            LastErrorLine = "";
        }

        public bool HasExited
        {
            get
            {
                try { return _p == null || _p.HasExited; }
                catch { return true; }
            }
        }

        public int ExitCode
        {
            get { try { return _p != null && _p.HasExited ? _p.ExitCode : 0; } catch { return -1; } }
        }

        public ProgressSnapshot GetSnapshot()
        {
            lock (_statsLock)
            {
                return new ProgressSnapshot
                {
                    LastAdvanceMonoMs = _lastAdvanceMonoMs,
                    FirstAdvanceMonoMs = _firstAdvanceMonoMs,
                    HasFirstAdvance = _hasFirstAdvance,
                    FirstAdvanceUtc = _firstAdvanceUtc,
                    OutTimeSec = _outTimeSec,
                    BitrateKbps = _bitrateKbps,
                    Speed = _speed,
                    Fps = _fps,
                    MeasuredFps = _measuredFps
                };
            }
        }

        public long GetPrivateMemoryBytes()
        {
            try
            {
                if (_p == null || _p.HasExited) return 0;
                _p.Refresh();
                return _p.PrivateMemorySize64;
            }
            catch
            {
                return 0;
            }
        }

        public void Start(string exe, string args, string workDir, KillOnCloseJob job, PipeReaderWorker outWorker = null, PipeReaderWorker errWorker = null)
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                WorkingDirectory = workDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            var proc = new Process { StartInfo = psi, EnableRaisingEvents = false };
            _p = proc;

            long nowMono = VnClock.MonoMs;
            StartedMonoMs = nowMono;
            _logMinuteMonoMs = nowMono;
            lock (_statsLock)
            {
                _lastAdvanceMonoMs = nowMono;
                _hasFirstAdvance = false;
                _firstAdvanceMonoMs = 0;
                _firstAdvanceUtc = DateTime.MinValue;
                _outTimeSec = 0;
                _lastTotalSize = 0;
                _lastFrame = 0;
                _bitrateKbps = 0;
                _speed = 0;
                _fps = 0;
                _fpsWindowStartMonoMs = 0;
                _fpsWindowStartFrame = 0;
                _measuredFps = 0;
            }

            proc.Start();
            try { Pid = proc.Id; } catch { Pid = 0; }
            try { StartTimeUtcTicks = proc.StartTime.ToUniversalTime().Ticks; } catch { StartTimeUtcTicks = 0; }

            if (job != null && !job.Assign(proc))
                _log.Warn("Không gắn được ffmpeg vào Job Object; sẽ dùng file pid để dọn tiến trình mồ côi.");
            try { proc.PriorityClass = ProcessPriorityClass.Normal; } catch { }

            _outWorker = outWorker;
            _errWorker = errWorker;
            if (_outWorker != null) _outWorker.Attach(proc.StandardOutput, HandleProgressLine);
            else proc.BeginOutputReadLine();
            if (_errWorker != null) _errWorker.Attach(proc.StandardError, HandleStderrLine);
            else proc.BeginErrorReadLine();
        }

        void HandleProgressLine(string line)
        {
            if (string.IsNullOrEmpty(line)) return;
            int eq = line.IndexOf('=');
            if (eq <= 0) return;
            var key = line.Substring(0, eq);
            var val = line.Substring(eq + 1).Trim();

            if (key == "out_time_us" || key == "out_time_ms")
            {
                long us;
                if (long.TryParse(val, out us) && us > 0)
                {
                    double sec = us / 1000000.0;
                    lock (_statsLock)
                    {
                        if (!_hasFirstAdvance || Math.Abs(sec - _outTimeSec) > 0.01)
                        {
                            _outTimeSec = sec;
                            long nowMono = VnClock.MonoMs;
                            _lastAdvanceMonoMs = nowMono;
                            if (!_hasFirstAdvance)
                            {
                                _hasFirstAdvance = true;
                                _firstAdvanceMonoMs = nowMono;
                                _firstAdvanceUtc = DateTime.UtcNow;
                            }
                        }
                    }
                }
            }
            else if (key == "total_size")
            {
                long sz;
                if (long.TryParse(val, out sz) && sz > 0)
                {
                    lock (_statsLock)
                    {
                        if (sz > _lastTotalSize)
                        {
                            _lastTotalSize = sz;
                            if (_hasFirstAdvance) _lastAdvanceMonoMs = VnClock.MonoMs;
                        }
                    }
                }
            }
            else if (key == "frame")
            {
                long fr;
                if (long.TryParse(val, out fr) && fr > 0)
                {
                    long nowMono = VnClock.MonoMs;
                    lock (_statsLock)
                    {
                        if (fr > _lastFrame)
                        {
                            _lastFrame = fr;
                            if (_hasFirstAdvance) _lastAdvanceMonoMs = nowMono;
                            if (_fpsWindowStartFrame <= 0)
                            {
                                _fpsWindowStartFrame = fr;
                                _fpsWindowStartMonoMs = nowMono;
                            }
                            else
                            {
                                long elapsedMs = nowMono - _fpsWindowStartMonoMs;
                                if (elapsedMs >= 1500)
                                {
                                    if (elapsedMs <= 15000)
                                    {
                                        double mf = (fr - _fpsWindowStartFrame) * 1000.0 / elapsedMs;
                                        if (mf >= 1.0 && mf <= 240.0)
                                            _measuredFps = Math.Round(mf, 1);
                                    }
                                    _fpsWindowStartFrame = fr;
                                    _fpsWindowStartMonoMs = nowMono;
                                }
                            }
                        }
                    }
                }
            }
            else if (key == "bitrate")
            {
                double kb;
                var v = val.Replace("kbits/s", "").Trim();
                if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out kb))
                    lock (_statsLock) _bitrateKbps = kb;
            }
            else if (key == "fps")
            {
                double f;
                if (double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out f))
                    lock (_statsLock) _fps = f;
            }
            else if (key == "speed")
            {
                double sp;
                var v = val.TrimEnd('x').Trim();
                if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out sp))
                    lock (_statsLock) _speed = sp;
            }
        }

        void HandleStderrLine(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            line = _log.Redact(line.Trim());
            long nowMono = VnClock.MonoMs;
            lock (_lock)
            {
                _tail.Enqueue(new TailEntry { MonoMs = nowMono, Line = line });
                while (_tail.Count > 200) _tail.Dequeue();
                LastErrorLine = line;
                if (nowMono - _logMinuteMonoMs >= 60000)
                {
                    _logMinuteMonoMs = nowMono;
                    _logLinesThisMinute = 0;
                }
                _logLinesThisMinute++;
                if (_logLinesThisMinute <= 30) _log.Write("FFMP", line);
                else if (_logLinesThisMinute == 31) _log.Write("FFMP", "(bỏ bớt log ffmpeg trong phút này)");
            }
        }

        public string[] Tail()
        {
            lock (_lock)
            {
                var arr = new string[_tail.Count];
                int i = 0;
                foreach (var item in _tail) arr[i++] = item.Line;
                return arr;
            }
        }

        public string[] TailRecent(int windowSec)
        {
            long cutoff = VnClock.MonoMs - windowSec * 1000L;
            lock (_lock)
            {
                var list = new List<string>();
                foreach (var item in _tail)
                    if (item.MonoMs >= cutoff) list.Add(item.Line);
                return list.ToArray();
            }
        }

        /// <summary>Dừng gọn: gửi 'q' để ffmpeg đóng kết nối FLV, quá hạn thì kill.</summary>
        public void Stop(int graceMs)
        {
            if (_p == null) return;
            try
            {
                if (!_p.HasExited)
                {
                    try
                    {
                        _p.StandardInput.Write("q");
                        _p.StandardInput.Flush();
                    }
                    catch { }
                    try { _p.StandardInput.Close(); } catch { }
                    try { _p.StandardInput.Dispose(); } catch { }
                    if (!_p.WaitForExit(graceMs))
                    {
                        _log.Warn("ffmpeg không tự thoát sau " + graceMs / 1000 + " giây, buộc dừng.");
                        Kill();
                    }
                }
                try { if (_p.HasExited) _p.WaitForExit(); } catch { }
            }
            catch { Kill(); }
        }

        public void Kill()
        {
            try
            {
                if (_p != null && !_p.HasExited)
                {
                    _p.Kill();
                    _p.WaitForExit(5000);
                }
            }
            catch { }
        }

        public void Dispose()
        {
            var proc = _p;
            if (proc != null)
            {
                try { proc.StandardInput.Close(); } catch { }
                try { proc.StandardInput.Dispose(); } catch { }
                try
                {
                    if (!proc.HasExited) Kill();
                    proc.WaitForExit(3000);
                    if (proc.HasExited) proc.WaitForExit();
                }
                catch { }
            }

            try { if (_outWorker != null) _outWorker.WaitIdle(1500); } catch { }
            try { if (_errWorker != null) _errWorker.WaitIdle(1500); } catch { }
            _outWorker = null;
            _errWorker = null;

            if (proc != null)
            {
                try { proc.Dispose(); } catch { }
                _p = null;
            }
            lock (_lock) _tail.Clear();
        }
    }
}
