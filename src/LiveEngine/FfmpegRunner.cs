using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using LiveTool.Core;

namespace LiveTool.Engine
{
    /// <summary>
    /// Bọc một tiến trình ffmpeg: đọc -progress (stdout) và log (stderr) bất đồng bộ liên tục
    /// để bộ đệm không bao giờ đầy, theo dõi out_time để phát hiện treo, dừng gọn bằng 'q'.
    /// </summary>
    sealed class FfmpegRunner : IDisposable
    {
        readonly RotatingLog _log;
        readonly object _lock = new object();
        readonly Queue<string> _tail = new Queue<string>();
        Process _p;

        public DateTime StartedUtc { get; private set; }
        public DateTime LastAdvanceUtc { get; private set; }
        public DateTime? FirstAdvanceUtc { get; private set; }
        public double OutTimeSec { get; private set; }
        public double BitrateKbps { get; private set; }
        public double Speed { get; private set; }
        public double Fps { get; private set; }
        public string LastErrorLine { get; private set; }
        public int Pid { get { try { return _p == null ? 0 : _p.Id; } catch { return 0; } } }

        // Giới hạn số dòng stderr ghi ra log mỗi phút, chống tràn log khi ffmpeg báo lỗi liên tục.
        int _logLinesThisMinute;
        DateTime _logMinute = DateTime.UtcNow;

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

        public void Start(string exe, string args, string workDir, KillOnCloseJob job)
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
            _p = new Process { StartInfo = psi, EnableRaisingEvents = false };
            _p.OutputDataReceived += OnProgress;
            _p.ErrorDataReceived += OnStderr;
            StartedUtc = DateTime.UtcNow;
            LastAdvanceUtc = StartedUtc;
            _p.Start();
            if (job != null && !job.Assign(_p))
                _log.Warn("Không gắn được ffmpeg vào Job Object; sẽ dùng file pid để dọn tiến trình mồ côi.");
            try { _p.PriorityClass = ProcessPriorityClass.Normal; } catch { }
            _p.BeginOutputReadLine();
            _p.BeginErrorReadLine();
        }

        void OnProgress(object sender, DataReceivedEventArgs e)
        {
            var line = e.Data;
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
                    if (sec > OutTimeSec + 0.01)
                    {
                        OutTimeSec = sec;
                        LastAdvanceUtc = DateTime.UtcNow;
                        if (FirstAdvanceUtc == null) FirstAdvanceUtc = LastAdvanceUtc;
                    }
                }
            }
            else if (key == "bitrate")
            {
                double kb;
                var v = val.Replace("kbits/s", "").Trim();
                if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out kb)) BitrateKbps = kb;
            }
            else if (key == "fps")
            {
                double f;
                if (double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out f)) Fps = f;
            }
            else if (key == "speed")
            {
                double sp;
                var v = val.TrimEnd('x').Trim();
                if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out sp)) Speed = sp;
            }
        }

        void OnStderr(object sender, DataReceivedEventArgs e)
        {
            var line = e.Data;
            if (string.IsNullOrWhiteSpace(line)) return;
            line = _log.Redact(line.Trim());
            lock (_lock)
            {
                _tail.Enqueue(line);
                while (_tail.Count > 200) _tail.Dequeue();
                LastErrorLine = line;
                var now = DateTime.UtcNow;
                if ((now - _logMinute).TotalSeconds >= 60) { _logMinute = now; _logLinesThisMinute = 0; }
                _logLinesThisMinute++;
                if (_logLinesThisMinute <= 30) _log.Write("FFMP", line);
                else if (_logLinesThisMinute == 31) _log.Write("FFMP", "(bỏ bớt log ffmpeg trong phút này)");
            }
        }

        public string[] Tail()
        {
            lock (_lock) return _tail.ToArray();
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
                        _p.StandardInput.Close();
                    }
                    catch { }
                    if (!_p.WaitForExit(graceMs))
                    {
                        _log.Warn("ffmpeg không tự thoát sau " + graceMs / 1000 + " giây, buộc dừng.");
                        Kill();
                    }
                }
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
            if (_p == null) return;
            try
            {
                _p.OutputDataReceived -= OnProgress;
                _p.ErrorDataReceived -= OnStderr;
                if (!_p.HasExited) Kill();
                _p.Dispose();
            }
            catch { }
            _p = null;
        }
    }
}
