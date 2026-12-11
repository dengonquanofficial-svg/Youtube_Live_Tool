using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.Win32;
using LiveTool.Core;

namespace LiveTool.Manager
{
    /// <summary>Thông tin một thư mục luồng khi quét streams\.</summary>
    sealed class StreamEntry
    {
        public StreamPaths Paths;
        public StreamConfig Config;   // null = thư mục hỏng / xoá dở
        public StreamStatus Status;
        public bool EngineAlive;
    }

    static class StreamRepository
    {
        public static List<StreamEntry> Scan(string root)
        {
            var list = new List<StreamEntry>();
            var dir = RootPaths.StreamsDirOf(root);
            if (!Directory.Exists(dir)) return list;
            foreach (var d in Directory.GetDirectories(dir).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(d);
                if (name.StartsWith(".")) continue;
                var p = new StreamPaths(d);
                list.Add(Load(p));
            }
            return list;
        }

        public static StreamEntry Load(StreamPaths p)
        {
            return new StreamEntry
            {
                Paths = p,
                Config = StreamConfig.Load(p),
                Status = JsonFile.Read<StreamStatus>(p.StatusFile),
                EngineAlive = ProcessUtil.IsEngineRunning(p)
            };
        }
    }

    /// <summary>Tạo thư mục luồng mới: copy engine + cửa sổ luồng, liên kết ffmpeg, ghi config.</summary>
    static class StreamProvisioner
    {
        static readonly string[] Reserved = { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" };

        public static string ValidateName(string root, string name)
        {
            name = (name ?? "").Trim();
            if (name.Length == 0) return "Hãy nhập tên luồng.";
            if (name.Length > 60) return "Tên luồng tối đa 60 ký tự.";
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return "Tên luồng không được chứa các ký tự \\ / : * ? \" < > |";
            if (name.EndsWith(".") || name.StartsWith(".")) return "Tên luồng không được bắt đầu hoặc kết thúc bằng dấu chấm.";
            if (Reserved.Contains(name.ToUpperInvariant())) return "Tên này bị Windows giữ riêng, hãy chọn tên khác.";
            if (Directory.Exists(Path.Combine(RootPaths.StreamsDirOf(root), name))) return "Đã có luồng tên \"" + name + "\".";
            return null;
        }

        public static List<string> MissingBinaries(string root)
        {
            var bin = RootPaths.BinDirOf(root);
            var missing = new List<string>();
            foreach (var f in new[] { StreamPaths.EngineExeName, StreamPaths.ViewExeName, "ffmpeg.exe", "ffprobe.exe" })
                if (!File.Exists(Path.Combine(bin, f))) missing.Add(f);
            return missing;
        }

        public const string StagingPrefix = ".new-";

        /// <summary>Thư mục nháp (ẩn khỏi danh sách) để đưa video vào trong lúc điền pop-up Thêm luồng.</summary>
        public static StreamPaths CreateStaging(string root)
        {
            var missing = MissingBinaries(root);
            if (missing.Count > 0) throw new Exception("Thiếu file trong thư mục _bin: " + string.Join(", ", missing.ToArray()));
            var dir = Path.Combine(RootPaths.StreamsDirOf(root), StagingPrefix + DateTime.Now.ToString("yyyyMMddHHmmssfff"));
            var p = new StreamPaths(dir);
            Directory.CreateDirectory(dir);
            p.EnsureDirs();
            CopyBinaries(root, p);
            var cfg = new StreamConfig { RunMode = RunModes.Stopped };
            RootSettings.Load(root).ApplyTo(cfg);
            cfg.Save(p);
            return p;
        }

        /// <summary>Đổi thư mục nháp thành thư mục luồng thật.</summary>
        public static StreamPaths Promote(string root, StreamPaths staging, string name)
        {
            var dest = Path.Combine(RootPaths.StreamsDirOf(root), name.Trim());
            for (int i = 0; ; i++)
            {
                try { Directory.Move(staging.Dir, dest); break; }
                catch (IOException) { if (i >= 9) throw; Thread.Sleep(300); }
                catch (UnauthorizedAccessException) { if (i >= 9) throw; Thread.Sleep(300); }
            }
            return new StreamPaths(dest);
        }

        /// <summary>Xoá các thư mục nháp còn sót (pop-up bị tắt ngang).</summary>
        public static void CleanStaging(string root)
        {
            try
            {
                foreach (var d in Directory.GetDirectories(RootPaths.StreamsDirOf(root), StagingPrefix + "*"))
                    try { Directory.Delete(d, true); } catch { }
            }
            catch { }
        }

        /// <summary>LiveEngine/LiveView luôn là bản copy riêng; ffmpeg/ffprobe dùng liên kết cứng nếu cùng ổ (không tốn dung lượng).</summary>
        public static void CopyBinaries(string root, StreamPaths p)
        {
            var bin = RootPaths.BinDirOf(root);
            File.Copy(Path.Combine(bin, StreamPaths.EngineExeName), p.EngineExe, true);
            File.Copy(Path.Combine(bin, StreamPaths.ViewExeName), p.ViewExe, true);
            foreach (var tool in new[] { "ffmpeg.exe", "ffprobe.exe" })
            {
                var src = Path.Combine(bin, tool);
                var dst = Path.Combine(p.Dir, tool);
                if (File.Exists(dst)) continue;
                if (!(VideoImporter.SameNtfsVolume(src, p.Dir) && Native.CreateHardLink(dst, src, IntPtr.Zero)))
                    File.Copy(src, dst, true);
            }
        }
    }

    static class StreamRemover
    {
        public static void Summarize(StreamPaths p, out int videoCount, out long totalBytes)
        {
            videoCount = 0; totalBytes = 0;
            try
            {
                if (Directory.Exists(p.VideosDir)) videoCount = Directory.GetFiles(p.VideosDir).Count(f => !f.EndsWith(".part"));
                foreach (var f in Directory.GetFiles(p.Dir, "*", SearchOption.AllDirectories))
                {
                    // ffmpeg/ffprobe thường là liên kết cứng tới _bin: không tính vào dung lượng giải phóng.
                    var n = Path.GetFileName(f).ToLowerInvariant();
                    if (Path.GetDirectoryName(f) == p.Dir && (n == "ffmpeg.exe" || n == "ffprobe.exe")) continue;
                    try { totalBytes += new FileInfo(f).Length; } catch { }
                }
            }
            catch { }
        }

        static bool IsConfig(StreamPaths p, string f)
        {
            return string.Equals(Path.GetFullPath(f), Path.GetFullPath(p.ConfigFile), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>File nằm ngay trong thư mục luồng (exe, ffmpeg, config): giữ tới khi mọi thứ khác đã xoá được.</summary>
        static bool IsCoreFile(StreamPaths p, string f)
        {
            return string.Equals(Path.GetDirectoryName(Path.GetFullPath(f)).TrimEnd('\\'), Path.GetFullPath(p.Dir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Xoá vĩnh viễn thư mục luồng. Trả về danh sách file chưa xoá được (rỗng = xong).</summary>
        public static List<string> Delete(StreamPaths p)
        {
            if (ProcessUtil.IsEngineRunning(p)) throw new Exception("Engine của luồng vẫn đang chạy. Hãy dừng luồng trong cửa sổ luồng trước.");
            ProcessUtil.CloseAll(p.ViewExe, 3000);
            var left = new List<string>();
            for (int attempt = 0; attempt < 3; attempt++)
            {
                left.Clear();
                if (!Directory.Exists(p.Dir)) return left;
                // config.json xoá sau cùng, chỉ khi mọi file khác đã xoá được: xoá dở thì luồng vẫn còn nguyên, không thành "Thư mục hỏng".
                foreach (var f in Directory.GetFiles(p.Dir, "*", SearchOption.AllDirectories))
                {
                    if (IsCoreFile(p, f)) continue;
                    try
                    {
                        File.SetAttributes(f, FileAttributes.Normal);
                        File.Delete(f);
                    }
                    catch { left.Add(f); }
                }
                if (left.Count == 0)
                {
                    // Chương trình của luồng trước, config.json sau cùng.
                    var core = new List<string>(Directory.GetFiles(p.Dir, "*", SearchOption.TopDirectoryOnly));
                    core.Sort((a, b) => IsConfig(p, a).CompareTo(IsConfig(p, b)));
                    foreach (var f in core)
                    {
                        if (left.Count > 0) { left.Add(f); continue; }
                        try { File.SetAttributes(f, FileAttributes.Normal); File.Delete(f); }
                        catch { left.Add(f); }
                    }
                }
                if (left.Count == 0)
                {
                    try { Directory.Delete(p.Dir, true); return left; }
                    catch { }
                }
                Thread.Sleep(700);
            }
            return left;
        }
    }

    /// <summary>
    /// LiveTool.exe --ensure-all: bật lại engine của các luồng đang ở chế độ Phát liên tục / Theo lịch mà
    /// engine không chạy. Không bao giờ dừng luồng nào. Chạy xong thì thoát.
    /// </summary>
    static class EnsureAll
    {
        public static int Run(string root)
        {
            var log = new RotatingLog(RootPaths.LogsDirOf(root), "watchdog");
            try { RootSettings.Load(root).ApplyLogLimits(log); log.Prune(); } catch { }
            int started = 0;
            foreach (var e in StreamRepository.Scan(root))
            {
                if (e.Config == null || e.Config.RunMode == RunModes.Stopped || e.EngineAlive) continue;
                string err;
                if (ProcessUtil.StartEngine(e.Paths, out err))
                {
                    started++;
                    log.Warn("Engine của luồng \"" + e.Paths.Name + "\" không chạy (chế độ " + e.Config.RunMode + "), đã bật lại.");
                }
                else log.Error("Không bật lại được luồng \"" + e.Paths.Name + "\": " + err);
            }
            return started;
        }
    }

    /// <summary>Tác vụ tự phục hồi: Task Scheduler (mỗi 2 phút) + khoá Run (khi đăng nhập). Không cần quyền admin.</summary>
    static class Recovery
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        static string TaskName(string root) { return @"LiveTool\Watch-" + StreamPaths.HashOf(root); }
        static string RunValue(string root) { return "LiveTool-Watch-" + StreamPaths.HashOf(root); }
        static string Command(string root) { return ProcessUtil.Quote(System.Windows.Forms.Application.ExecutablePath) + " --ensure-all"; }

        static int Schtasks(string args, out string output)
        {
            var psi = new ProcessStartInfo("schtasks.exe", args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.Default,
                StandardErrorEncoding = Encoding.Default
            };
            using (var p = Process.Start(psi))
            {
                var o = p.StandardOutput.ReadToEndAsync();
                var e = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(20000)) { try { p.Kill(); } catch { } output = "schtasks không phản hồi"; return -1; }
                output = (o.Result + " " + e.Result).Trim();
                return p.ExitCode;
            }
        }

        public static bool IsEnabled(string root)
        {
            string o;
            return Schtasks("/Query /TN " + ProcessUtil.Quote(TaskName(root)), out o) == 0;
        }

        public static void Enable(string root)
        {
            string o;
            var user = Environment.UserDomainName + "\\" + Environment.UserName;
            int code = Schtasks("/Create /F /TN " + ProcessUtil.Quote(TaskName(root)) +
                                " /SC MINUTE /MO 2 /IT /RU " + ProcessUtil.Quote(user) +
                                " /TR " + ProcessUtil.Quote(Command(root)), out o);
            if (code != 0) throw new Exception("Không tạo được tác vụ trong Task Scheduler: " + o);
            using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                k.SetValue(RunValue(root), Command(root));
        }

        /// <summary>
        /// Tự phục hồi đang bật nhưng trỏ tới exe khác (đổi tên LiveTool.exe → YoutubeLiveTool.exe, chuyển thư mục):
        /// tạo lại tác vụ trỏ đúng exe hiện tại. Chỉ đọc registry, rất nhẹ.
        /// </summary>
        public static void RefreshIfMoved(string root)
        {
            try
            {
                string cur;
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                    cur = k == null ? null : k.GetValue(RunValue(root)) as string;
                if (cur != null && !string.Equals(cur, Command(root), StringComparison.OrdinalIgnoreCase)) Enable(root);
            }
            catch { }
        }

        public static void Disable(string root)
        {
            string o;
            Schtasks("/Delete /F /TN " + ProcessUtil.Quote(TaskName(root)), out o);
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                    if (k != null && k.GetValue(RunValue(root)) != null) k.DeleteValue(RunValue(root));
            }
            catch { }
        }
    }
}
