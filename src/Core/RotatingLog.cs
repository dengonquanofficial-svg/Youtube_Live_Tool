using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace LiveTool.Core
{
    /// <summary>
    /// Log theo ngày: logs\&lt;prefix&gt;-yyyyMMdd.log, tối đa MaxBytes mỗi file (quá thì sang file _1, _2...),
    /// tự xoá file cũ hơn KeepDays. Mọi chuỗi bí mật đăng ký qua AddSecret sẽ bị che.
    /// </summary>
    public sealed class RotatingLog
    {
        readonly string _dir;
        readonly string _prefix;
        readonly object _lock = new object();
        readonly List<string> _secrets = new List<string>();
        public long MaxBytes = 10L * 1024 * 1024;
        public int KeepDays = 14;
        /// <summary>Tổng dung lượng tối đa của thư mục log (mọi file *.log). 0 = không giới hạn. Quá thì xoá file cũ nhất.</summary>
        public long MaxTotalBytes = 0;
        string _currentDate = "";
        string _currentFile;
        int _part;

        public RotatingLog(string dir, string prefix)
        {
            _dir = dir;
            _prefix = prefix;
        }

        public void AddSecret(string s)
        {
            if (string.IsNullOrEmpty(s) || s.Length < 4) return;
            lock (_lock) { if (!_secrets.Contains(s)) _secrets.Add(s); }
        }

        public string Redact(string line)
        {
            if (line == null) return "";
            lock (_lock)
            {
                foreach (var s in _secrets) line = line.Replace(s, Secret.Mask(s));
            }
            return line;
        }

        public void Info(string msg) { Write("INFO", msg); }
        public void Warn(string msg) { Write("WARN", msg); }
        public void Error(string msg) { Write("LỖI ", msg); }

        public void Write(string level, string msg)
        {
            try
            {
                lock (_lock)
                {
                    var now = DateTime.Now;
                    var date = now.ToString("yyyyMMdd");
                    if (date != _currentDate)
                    {
                        _currentDate = date;
                        _part = 0;
                        Directory.CreateDirectory(_dir);
                        _currentFile = FileFor(date, _part);
                        Cleanup();
                    }
                    var fi = new FileInfo(_currentFile);
                    long partMax = MaxTotalBytes > 0 ? Math.Max(256 * 1024, Math.Min(MaxBytes, MaxTotalBytes / 3)) : MaxBytes;
                    if (fi.Exists && fi.Length > partMax)
                    {
                        _part++;
                        _currentFile = FileFor(date, _part);
                        Cleanup();
                    }
                    var line = now.ToString("yyyy-MM-dd HH:mm:ss") + " " + level + " " + Redact(msg) + Environment.NewLine;
                    File.AppendAllText(_currentFile, line, Encoding.UTF8);
                }
            }
            catch
            {
                // Không để lỗi ghi log làm sập tiến trình.
            }
        }

        string FileFor(string date, int part)
        {
            var name = _prefix + "-" + date + (part > 0 ? "_" + part : "") + ".log";
            var path = Path.Combine(_dir, name);
            // Nếu đã có các phần trước đó trong ngày (sau khi khởi động lại), nhảy tới phần cuối.
            if (part == 0)
            {
                int p = 0;
                while (File.Exists(Path.Combine(_dir, _prefix + "-" + date + "_" + (p + 1) + ".log"))) p++;
                if (p > 0) { _part = p; path = Path.Combine(_dir, _prefix + "-" + date + "_" + p + ".log"); }
            }
            return path;
        }

        /// <summary>Xoá log quá hạn và log cũ nhất khi tổng dung lượng vượt mức. Gọi định kỳ được.</summary>
        public void Prune()
        {
            lock (_lock) Cleanup();
        }

        void Cleanup()
        {
            try
            {
                if (!Directory.Exists(_dir)) return;
                var limit = DateTime.Now.AddDays(-Math.Max(1, KeepDays));
                var files = new List<FileInfo>();
                foreach (var f in new DirectoryInfo(_dir).GetFiles("*.log"))
                {
                    if (f.LastWriteTime < limit) { try { f.Delete(); } catch { } continue; }
                    files.Add(f);
                }
                if (MaxTotalBytes <= 0) return;
                files.Sort((a, b) => a.LastWriteTimeUtc.CompareTo(b.LastWriteTimeUtc));
                long total = 0;
                foreach (var f in files) total += f.Length;
                foreach (var f in files)
                {
                    if (total <= MaxTotalBytes) break;
                    if (_currentFile != null && string.Equals(f.FullName, Path.GetFullPath(_currentFile), StringComparison.OrdinalIgnoreCase)) continue;
                    try { long len = f.Length; f.Delete(); total -= len; } catch { }
                }
            }
            catch { }
        }

        /// <summary>Đọc N dòng cuối của file log mới nhất (dùng cho giao diện).</summary>
        public static List<string> Tail(string dir, string prefix, int maxLines)
        {
            var result = new List<string>();
            try
            {
                if (!Directory.Exists(dir)) return result;
                var files = new List<string>(Directory.GetFiles(dir, prefix + "-*.log"));
                files.Sort((a, b) => File.GetLastWriteTimeUtc(a).CompareTo(File.GetLastWriteTimeUtc(b)));
                // Đọc từ file mới nhất trở về trước cho tới khi đủ dòng.
                for (int i = files.Count - 1; i >= 0 && result.Count < maxLines; i--)
                {
                    var lines = ReadLastLines(files[i], maxLines - result.Count);
                    result.InsertRange(0, lines);
                }
            }
            catch { }
            return result;
        }

        static List<string> ReadLastLines(string path, int count)
        {
            var lines = new List<string>();
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                long len = fs.Length;
                long start = Math.Max(0, len - 256 * 1024);
                fs.Seek(start, SeekOrigin.Begin);
                using (var sr = new StreamReader(fs, Encoding.UTF8))
                {
                    if (start > 0) sr.ReadLine(); // bỏ dòng bị cắt dở
                    string l;
                    var q = new Queue<string>();
                    while ((l = sr.ReadLine()) != null)
                    {
                        q.Enqueue(l);
                        if (q.Count > count) q.Dequeue();
                    }
                    lines.AddRange(q);
                }
            }
            return lines;
        }
    }
}
