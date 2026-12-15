using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace LiveTool.Core
{
    /// <summary>
    /// Log theo ngày (giờ Việt Nam UTC+7): logs\&lt;prefix&gt;-yyyyMMdd.log,
    /// mở với FileShare.ReadWrite | FileShare.Delete để không tranh chấp khi UI đọc Tail,
    /// nối tiếp đúng số part cao nhất khi khởi động lại cùng ngày sau dọn dẹp.
    /// </summary>
    public sealed class RotatingLog
    {
        static readonly Encoding Utf8NoBom = new UTF8Encoding(false);
        readonly string _dir;
        readonly string _prefix;
        readonly object _lock = new object();
        readonly List<string> _secrets = new List<string>();
        public long MaxBytes = 10L * 1024 * 1024;
        public int KeepDays = 7;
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
                    var now = VnClock.NowDateTime;
                    var date = now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
                    if (date != _currentDate || string.IsNullOrEmpty(_currentFile))
                    {
                        _currentDate = date;
                        _part = 0;
                        Directory.CreateDirectory(_dir);
                        _currentFile = FileFor(date, _part);
                        Cleanup();
                    }
                    else if (!Directory.Exists(_dir))
                    {
                        Directory.CreateDirectory(_dir);
                    }

                    var fi = new FileInfo(_currentFile);
                    long partMax = MaxTotalBytes > 0 ? Math.Max(256 * 1024, Math.Min(MaxBytes, MaxTotalBytes / 3)) : MaxBytes;
                    if (fi.Exists && fi.Length > partMax)
                    {
                        _part++;
                        _currentFile = FileFor(date, _part);
                        Cleanup();
                    }
                    var line = now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " " + level + " " + Redact(msg) + Environment.NewLine;
                    using (var fs = new FileStream(_currentFile, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                    using (var sw = new StreamWriter(fs, Utf8NoBom))
                        sw.Write(line);
                }
            }
            catch
            {
                // Không để lỗi ghi log làm sập tiến trình.
            }
        }

        string FileFor(string date, int part)
        {
            if (part == 0 && Directory.Exists(_dir))
            {
                int maxPart = 0;
                bool anyBase = File.Exists(Path.Combine(_dir, _prefix + "-" + date + ".log"));
                var head = _prefix + "-" + date + "_";
                foreach (var f in Directory.GetFiles(_dir, _prefix + "-" + date + "_*.log"))
                {
                    var name = Path.GetFileNameWithoutExtension(f);
                    if (name.StartsWith(head, StringComparison.OrdinalIgnoreCase))
                    {
                        int p;
                        if (int.TryParse(name.Substring(head.Length), out p) && p > maxPart) maxPart = p;
                    }
                }
                if (maxPart > 0)
                {
                    _part = maxPart;
                    return Path.Combine(_dir, _prefix + "-" + date + "_" + maxPart + ".log");
                }
                if (anyBase) return Path.Combine(_dir, _prefix + "-" + date + ".log");
            }
            var fileName = _prefix + "-" + date + (part > 0 ? "_" + part : "") + ".log";
            return Path.Combine(_dir, fileName);
        }

        /// <summary>Xoá log quá hạn và log cũ nhất khi tổng dung lượng vượt mức.</summary>
        public void Prune()
        {
            lock (_lock) Cleanup();
        }

        void Cleanup()
        {
            try
            {
                if (!Directory.Exists(_dir)) return;
                var limitUtc = DateTime.UtcNow.AddDays(-Math.Max(1, KeepDays));
                var files = new List<FileInfo>();
                foreach (var f in new DirectoryInfo(_dir).GetFiles("*.log"))
                {
                    if (f.LastWriteTimeUtc < limitUtc) { try { f.Delete(); } catch { } continue; }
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

        /// <summary>Đọc N dòng cuối của các file log mới nhất (dùng cho giao diện).</summary>
        public static List<string> Tail(string dir, string prefix, int maxLines)
        {
            var result = new List<string>();
            try
            {
                if (!Directory.Exists(dir)) return result;
                var files = new List<string>(Directory.GetFiles(dir, prefix + "-*.log"));
                files.Sort((a, b) => File.GetLastWriteTimeUtc(a).CompareTo(File.GetLastWriteTimeUtc(b)));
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
                    if (start > 0) sr.ReadLine();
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
