using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using LiveTool.Core;
using LiveTool.Ui;

namespace LiveTool.Manager
{
    public sealed class StreamEntry
    {
        public StreamPaths Paths;
        public StreamConfig Config;
        public StreamStatus Status;
        public DateTime ConfigLastWriteUtc;
        public bool EngineAlive;
    }

    public static class StreamRepository
    {
        public static List<StreamEntry> Scan(string appDir, string dataDir)
        {
            var list = new List<StreamEntry>();
            var dir = RootPaths.StreamsDirOf(dataDir);
            if (!Directory.Exists(dir)) return list;
            foreach (var d in Directory.GetDirectories(dir).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(d);
                if (name.StartsWith(".")) continue;
                var p = new StreamPaths(d, appDir);
                list.Add(Load(p));
            }
            return list;
        }

        public static StreamEntry Load(StreamPaths p)
        {
            var st = JsonFile.Read(p.StatusFile, StreamStatus.FromDict);
            var cfg = StreamConfig.Load(p);
            bool alive = ProcessUtil.IsEngineRunning(p, st);
            FpsResolver.EnsureLiveFps(p, cfg, st, alive);
            DateTime cfgStamp = DateTime.MinValue;
            try { if (File.Exists(p.ConfigFile)) cfgStamp = File.GetLastWriteTimeUtc(p.ConfigFile); } catch { }
            return new StreamEntry
            {
                Paths = p,
                Config = cfg,
                Status = st,
                ConfigLastWriteUtc = cfgStamp,
                EngineAlive = alive
            };
        }

        public sealed class StreamConfigHeader
        {
            public string Dir;
            public string FolderName;
            public StreamConfig Config;
        }

        /// <summary>Quét nhẹ danh sách config.json trong DataDir (không đọc status.json, không kiểm tra Mutex/PID, không gọi FpsResolver/ffmpeg).</summary>
        public static List<StreamConfigHeader> ScanConfigs(string dataDir)
        {
            var list = new List<StreamConfigHeader>();
            if (string.IsNullOrWhiteSpace(dataDir)) return list;
            var dir = RootPaths.StreamsDirOf(dataDir);
            if (!Directory.Exists(dir)) return list;
            string[] dirs;
            try { dirs = Directory.GetDirectories(dir); }
            catch { return list; }
            Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
            foreach (var d in dirs)
            {
                var folderName = Path.GetFileName(d);
                if (string.IsNullOrEmpty(folderName) ||
                    folderName.StartsWith(".", StringComparison.Ordinal) ||
                    folderName.StartsWith(StreamProvisioner.StagingPrefix, StringComparison.OrdinalIgnoreCase))
                    continue;
                var p = new StreamPaths(d);
                list.Add(new StreamConfigHeader
                {
                    Dir = p.Dir,
                    FolderName = p.Name,
                    Config = StreamConfig.Load(p)
                });
            }
            return list;
        }

        /// <summary>Tìm luồng khác trong DataDir đang dùng trùng Stream Key (chỉ đọc config.json nhẹ, không lộ raw key).</summary>
        public static string FindDuplicateKeyStream(string appDir, string dataDir, string plainKey, string excludeStreamDir = null)
        {
            var trimmed = (plainKey ?? "").Trim();
            if (trimmed.Length == 0 || string.IsNullOrWhiteSpace(dataDir)) return null;
            string exclFull = "";
            if (!string.IsNullOrWhiteSpace(excludeStreamDir))
            {
                try { exclFull = Path.GetFullPath(excludeStreamDir.TrimEnd('\\', '/')); } catch { exclFull = excludeStreamDir; }
            }

            foreach (var item in ScanConfigs(dataDir))
            {
                if (item == null || item.Config == null) continue;
                if (!string.IsNullOrEmpty(exclFull) && string.Equals(item.Dir, exclFull, StringComparison.OrdinalIgnoreCase))
                    continue;
                var otherKey = item.Config.GetStreamKey();
                if (!string.IsNullOrEmpty(otherKey) && string.Equals(otherKey.Trim(), trimmed, StringComparison.Ordinal))
                    return !string.IsNullOrEmpty(item.Config.Name) ? item.Config.Name : item.FolderName;
            }
            return null;
        }
    }

    public static class StreamProvisioner
    {
        static readonly string[] Reserved =
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

        public static string ValidateName(string dataDir, string name)
        {
            name = (name ?? "").Trim();
            if (name.Length == 0) return "Hãy nhập tên luồng.";
            if (name.Length > 60) return "Tên luồng tối đa 60 ký tự.";
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return "Tên luồng không được chứa các ký tự \\ / : * ? \" < > |";
            if (name.EndsWith(".") || name.StartsWith(".")) return "Tên luồng không được bắt đầu hoặc kết thúc bằng dấu chấm.";

            int dot = name.IndexOf('.');
            var stem = dot >= 0 ? name.Substring(0, dot) : name;
            if (Reserved.Contains(stem.ToUpperInvariant())) return "Tên này bị Windows giữ riêng, hãy chọn tên khác.";

            var targetDir = Path.Combine(RootPaths.StreamsDirOf(dataDir), name);
            if (targetDir.Length + 100 > 255)
                return "Đường dẫn luồng quá dài cho Windows 7 (vượt ngưỡng an toàn 255 ký tự). Hãy rút ngắn tên luồng.";

            if (Directory.Exists(targetDir)) return "Đã có luồng tên \"" + name + "\".";
            foreach (var item in StreamRepository.ScanConfigs(dataDir))
            {
                if (item == null) continue;
                var existingName = item.Config != null && !string.IsNullOrEmpty(item.Config.Name)
                    ? item.Config.Name.Trim()
                    : item.FolderName;
                if (string.Equals(existingName, name, StringComparison.OrdinalIgnoreCase))
                    return "Đã có luồng tên \"" + existingName + "\".";
            }
            return null;
        }

        /// <summary>Kiểm tra tên hiển thị khi đổi tên (chỉ đọc config.json nhẹ, không đụng tên thư mục đang phát).</summary>
        public static string ValidateDisplayName(string appDir, string dataDir, string currentStreamDir, string newName)
        {
            var name = (newName ?? "").Trim();
            if (name.Length == 0) return "Hãy nhập tên luồng.";
            if (name.Length > 60) return "Tên luồng tối đa 60 ký tự.";
            foreach (char ch in name)
            {
                if (char.IsControl(ch)) return "Tên luồng không được chứa ký tự điều khiển.";
            }

            string curFull = "";
            if (!string.IsNullOrWhiteSpace(currentStreamDir))
            {
                try { curFull = Path.GetFullPath(currentStreamDir.TrimEnd('\\', '/')); } catch { curFull = currentStreamDir; }
            }

            foreach (var item in StreamRepository.ScanConfigs(dataDir))
            {
                if (item == null) continue;
                if (!string.IsNullOrEmpty(curFull) && string.Equals(item.Dir, curFull, StringComparison.OrdinalIgnoreCase))
                    continue;
                var existingName = item.Config != null && !string.IsNullOrEmpty(item.Config.Name)
                    ? item.Config.Name.Trim()
                    : item.FolderName;
                if (string.Equals(existingName, name, StringComparison.OrdinalIgnoreCase))
                    return "Đã có luồng tên \"" + existingName + "\".";
            }
            return null;
        }

        /// <summary>Chỉ cập nhật StreamConfig.Name bằng đọc tươi + ghi atomic, không đổi tên thư mục đang chạy.</summary>
        public static bool RenameStreamDisplayName(StreamPaths p, string newName, out string error)
        {
            error = null;
            if (p == null) { error = "Không tìm thấy thông tin luồng."; return false; }
            error = ValidateDisplayName(p.AppDir, p.DataDir, p.Dir, newName);
            if (error != null) return false;
            var fresh = StreamConfig.Load(p);
            if (fresh == null) { error = "Không đọc được config.json của luồng."; return false; }
            fresh.Name = newName.Trim();
            fresh.Save(p);
            return true;
        }

        public static List<string> MissingBinaries(string appDir)
        {
            var missing = new List<string>();
            foreach (var f in new[] { StreamPaths.EngineExeName, StreamPaths.WatchdogExeName, "ffmpeg.exe" })
                if (!File.Exists(Path.Combine(appDir, f))) missing.Add(f);
            return missing;
        }

        public const string StagingPrefix = ".new-";

        /// <summary>Thư mục nháp (không chép bản sao ffmpeg/exe vào từng luồng).</summary>
        public static StreamPaths CreateStaging(string appDir, string dataDir)
        {
            var missing = MissingBinaries(appDir);
            if (missing.Count > 0) throw new Exception("Thiếu file chương trình trong thư mục app: " + string.Join(", ", missing.ToArray()));
            var dir = Path.Combine(RootPaths.StreamsDirOf(dataDir), StagingPrefix + DateTime.Now.ToString("yyyyMMddHHmmssfff"));
            var p = new StreamPaths(dir, appDir);
            Directory.CreateDirectory(dir);
            p.EnsureDirs();
            var cfg = new StreamConfig { RunMode = RunModes.Stopped };
            RootSettings.Load(dataDir).ApplyTo(cfg);
            cfg.Save(p);
            return p;
        }

        public static StreamPaths Promote(string appDir, string dataDir, StreamPaths staging, string name)
        {
            var dest = Path.Combine(RootPaths.StreamsDirOf(dataDir), name.Trim());
            for (int i = 0; ; i++)
            {
                try { Directory.Move(staging.Dir, dest); break; }
                catch (IOException) { if (i >= 9) throw; Thread.Sleep(300); }
                catch (UnauthorizedAccessException) { if (i >= 9) throw; Thread.Sleep(300); }
            }
            return new StreamPaths(dest, appDir);
        }

        public static void CleanStaging(string dataDir)
        {
            try
            {
                var dir = RootPaths.StreamsDirOf(dataDir);
                if (!Directory.Exists(dir)) return;
                foreach (var d in Directory.GetDirectories(dir, StagingPrefix + "*"))
                    try { Directory.Delete(d, true); } catch { }
            }
            catch { }
        }
    }

    public static class StreamRemover
    {
        public static void Summarize(StreamPaths p, out int videoCount, out long totalBytes)
        {
            videoCount = 0; totalBytes = 0;
            try
            {
                if (Directory.Exists(p.VideosDir)) videoCount = Directory.GetFiles(p.VideosDir).Count(f => !f.EndsWith(".part"));
                foreach (var f in Directory.GetFiles(p.Dir, "*", SearchOption.AllDirectories))
                {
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

        static bool IsCoreFile(StreamPaths p, string f)
        {
            return string.Equals(Path.GetDirectoryName(Path.GetFullPath(f)).TrimEnd('\\'), Path.GetFullPath(p.Dir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        }

        public static List<string> Delete(StreamPaths p)
        {
            if (ProcessUtil.IsEngineRunning(p)) throw new Exception("Engine của luồng vẫn đang chạy. Hãy dừng luồng trước.");
            var left = new List<string>();
            for (int attempt = 0; attempt < 3; attempt++)
            {
                left.Clear();
                if (!Directory.Exists(p.Dir)) return left;
                foreach (var f in Directory.GetFiles(p.Dir, "*", SearchOption.AllDirectories))
                {
                    if (IsCoreFile(p, f)) continue;
                    try { File.SetAttributes(f, FileAttributes.Normal); File.Delete(f); }
                    catch { left.Add(f); }
                }
                if (left.Count == 0)
                {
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
    /// Tự phục hồi qua Task Scheduler (XML: không giới hạn pin, không giới hạn 72h) + HKCU Run,
    /// gọi LiveWatchdog.exe (~70 KB) thay vì exe chính. Tên tác vụ tách riêng theo User + DataDir.
    /// </summary>
    public static class Recovery
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        static string SafeUserTag()
        {
            var u = Environment.UserName ?? "user";
            var sb = new StringBuilder();
            foreach (char c in u) sb.Append(char.IsLetterOrDigit(c) ? c : '_');
            var s = sb.ToString();
            return s.Length > 18 ? s.Substring(0, 18) : s;
        }

        public static string TaskName(string dataDir)
        {
            return "YoutubeLiveTool-Watch-" + SafeUserTag() + "-" + StreamPaths.HashOf(dataDir);
        }

        public static string RunValue(string dataDir)
        {
            return "YoutubeLiveTool-Watch-" + SafeUserTag() + "-" + StreamPaths.HashOf(dataDir);
        }

        public static string WatchdogExeOf(string appDir)
        {
            return Path.Combine(appDir.TrimEnd('\\', '/'), StreamPaths.WatchdogExeName);
        }

        public static string WatchdogArgs(string dataDir)
        {
            var clean = Path.GetFullPath((dataDir ?? "").TrimEnd('\\', '/'));
            return "--ensure-all --data " + ProcessUtil.Quote(clean);
        }

        public static string Command(string appDir, string dataDir)
        {
            return ProcessUtil.Quote(WatchdogExeOf(appDir)) + " " + WatchdogArgs(dataDir);
        }

        public static string BuildTaskXml(string appDir, string dataDir, bool includeLogonTrigger = true)
        {
            var user = Environment.UserDomainName + "\\" + Environment.UserName;
            var exe = SecurityElement.Escape(WatchdogExeOf(appDir));
            var args = SecurityElement.Escape(WatchdogArgs(dataDir));
            var work = SecurityElement.Escape(Path.GetFullPath(appDir.TrimEnd('\\', '/')));
            var escapedUser = SecurityElement.Escape(user);

            var triggers = new StringBuilder();
            if (includeLogonTrigger)
            {
                triggers.Append(
                    "    <LogonTrigger>\r\n" +
                    "      <Enabled>true</Enabled>\r\n" +
                    "      <UserId>" + escapedUser + "</UserId>\r\n" +
                    "    </LogonTrigger>\r\n");
            }
            triggers.Append(
                "    <TimeTrigger>\r\n" +
                "      <Repetition>\r\n" +
                "        <Interval>PT2M</Interval>\r\n" +
                "        <StopAtDurationEnd>false</StopAtDurationEnd>\r\n" +
                "      </Repetition>\r\n" +
                "      <StartBoundary>2026-01-01T00:00:00</StartBoundary>\r\n" +
                "      <Enabled>true</Enabled>\r\n" +
                "    </TimeTrigger>\r\n");

            return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
                "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
                "  <Triggers>\r\n" +
                triggers.ToString() +
                "  </Triggers>\r\n" +
                "  <Principals>\r\n" +
                "    <Principal id=\"Author\">\r\n" +
                "      <UserId>" + escapedUser + "</UserId>\r\n" +
                "      <LogonType>InteractiveToken</LogonType>\r\n" +
                "      <RunLevel>LeastPrivilege</RunLevel>\r\n" +
                "    </Principal>\r\n" +
                "  </Principals>\r\n" +
                "  <Settings>\r\n" +
                "    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
                "    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
                "    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
                "    <AllowHardTerminate>true</AllowHardTerminate>\r\n" +
                "    <StartWhenAvailable>true</StartWhenAvailable>\r\n" +
                "    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>\r\n" +
                "    <IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>\r\n" +
                "    <AllowStartOnDemand>true</AllowStartOnDemand>\r\n" +
                "    <Enabled>true</Enabled>\r\n" +
                "    <Hidden>true</Hidden>\r\n" +
                "    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n" +
                "  </Settings>\r\n" +
                "  <Actions Context=\"Author\">\r\n" +
                "    <Exec>\r\n" +
                "      <Command>" + exe + "</Command>\r\n" +
                "      <Arguments>" + args + "</Arguments>\r\n" +
                "      <WorkingDirectory>" + work + "</WorkingDirectory>\r\n" +
                "    </Exec>\r\n" +
                "  </Actions>\r\n" +
                "</Task>";
        }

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

        public static bool IsEnabled(string dataDir)
        {
            string o;
            return Schtasks("/Query /TN " + ProcessUtil.Quote(TaskName(dataDir)), out o) == 0;
        }

        public static void Enable(string appDir, string dataDir)
        {
            var xmlPath = Path.Combine(Path.GetTempPath(), "ylt-task-" + Guid.NewGuid().ToString("N") + ".xml");
            try
            {
                File.WriteAllText(xmlPath, BuildTaskXml(appDir, dataDir, true), Encoding.Unicode);
                string o;
                int code = Schtasks("/Create /F /TN " + ProcessUtil.Quote(TaskName(dataDir)) + " /XML " + ProcessUtil.Quote(xmlPath), out o);
                if (code != 0)
                {
                    // Tài khoản chuẩn không có quyền Admin đôi khi bị Windows từ chối tạo <LogonTrigger>;
                    // rơi về <TimeTrigger> định kỳ mỗi 2 phút vì HKCU\...\Run đã đảm nhiệm khởi động khi đăng nhập.
                    File.WriteAllText(xmlPath, BuildTaskXml(appDir, dataDir, false), Encoding.Unicode);
                    code = Schtasks("/Create /F /TN " + ProcessUtil.Quote(TaskName(dataDir)) + " /XML " + ProcessUtil.Quote(xmlPath), out o);
                }
                if (code != 0) throw new Exception("Không tạo được tác vụ trong Task Scheduler: " + o);
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                    k.SetValue(RunValue(dataDir), Command(appDir, dataDir));
            }
            finally
            {
                try { if (File.Exists(xmlPath)) File.Delete(xmlPath); } catch { }
            }
        }

        public static void RefreshIfMoved(string appDir, string dataDir)
        {
            try
            {
                string cur;
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                    cur = k == null ? null : k.GetValue(RunValue(dataDir)) as string;
                if (cur != null && !string.Equals(cur, Command(appDir, dataDir), StringComparison.OrdinalIgnoreCase))
                    Enable(appDir, dataDir);
            }
            catch { }
        }

        public static void Disable(string dataDir)
        {
            string o;
            Schtasks("/Delete /F /TN " + ProcessUtil.Quote(TaskName(dataDir)), out o);
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                    if (k != null && k.GetValue(RunValue(dataDir)) != null) k.DeleteValue(RunValue(dataDir));
            }
            catch { }
        }

        public static string ExtractExePath(string cmd)
        {
            var s = (cmd ?? "").Trim();
            if (s.Length == 0) return "";
            if (s[0] == '"')
            {
                int end = s.IndexOf('"', 1);
                return end > 1 ? s.Substring(1, end - 1).Trim() : s.Substring(1).Trim();
            }
            int exeIdx = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (exeIdx >= 0)
            {
                int after = exeIdx + 4;
                if (after == s.Length || char.IsWhiteSpace(s[after]))
                    return s.Substring(0, after).Trim();
            }
            int sp = s.IndexOfAny(new[] { ' ', '\t' });
            return sp > 0 ? s.Substring(0, sp).Trim() : s;
        }

        public static void DisableLegacyV1(string dataDir)
        {
            if (string.IsNullOrWhiteSpace(dataDir)) return;
            string cleanData;
            try { cleanData = Path.GetFullPath(dataDir.TrimEnd('\\', '/')).TrimEnd('\\', '/'); }
            catch { return; }
            if (string.IsNullOrEmpty(cleanData)) return;

            var hash = StreamPaths.HashOf(cleanData);
            string o;
            Schtasks("/Delete /F /TN " + ProcessUtil.Quote(@"LiveTool\Watch-" + hash), out o);

            const string prefix = "LiveTool-Watch-";
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    if (k == null) return;
                    var exactName = prefix + hash;
                    if (k.GetValue(exactName) != null)
                        try { k.DeleteValue(exactName, false); } catch { }

                    foreach (var valName in k.GetValueNames())
                    {
                        if (!valName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                        try
                        {
                            var exePath = ExtractExePath(k.GetValue(valName) as string);
                            if (string.IsNullOrEmpty(exePath)) continue;
                            var exeDir = Path.GetDirectoryName(exePath);
                            if (string.IsNullOrEmpty(exeDir)) continue;
                            var normDir = Path.GetFullPath(exeDir.TrimEnd('\\', '/')).TrimEnd('\\', '/');
                            if (!string.Equals(normDir, cleanData, StringComparison.OrdinalIgnoreCase)) continue;

                            k.DeleteValue(valName, false);
                            var suffix = valName.Substring(prefix.Length);
                            if (!string.IsNullOrEmpty(suffix))
                                Schtasks("/Delete /F /TN " + ProcessUtil.Quote(@"LiveTool\Watch-" + suffix), out o);
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }
    }

    public static class ServiceManager
    {
        public static bool IsInstalled(string dataDir)
        {
            try
            {
                using (var sc = new ServiceController(RootPaths.ServiceNameOf(dataDir)))
                {
                    var _ = sc.Status;
                    return true;
                }
            }
            catch { return false; }
        }

        public static bool IsRunning(string dataDir)
        {
            try
            {
                using (var sc = new ServiceController(RootPaths.ServiceNameOf(dataDir)))
                    return sc.Status == ServiceControllerStatus.Running;
            }
            catch { return false; }
        }

        static bool IsAdmin()
        {
            using (var id = WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }

        static void RunWatchdogElevated(string appDir, string args)
        {
            var exe = Recovery.WatchdogExeOf(appDir);
            if (!File.Exists(exe)) throw new Exception("Không tìm thấy " + exe);
            var psi = new ProcessStartInfo(exe, args)
            {
                WorkingDirectory = appDir,
                UseShellExecute = true,
                Verb = IsAdmin() ? "" : "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using (var p = Process.Start(psi))
            {
                p.WaitForExit();
                if (p.ExitCode != 0) throw new Exception("LiveWatchdog trả về mã lỗi " + p.ExitCode + ".");
            }
        }

        public static void EnableService(IWin32Window owner, string appDir, string dataDir, Action<string> report = null)
        {
            if (report != null) report("Đang chuyển mã hoá Stream Key sang Machine scope...");
            List<string> errs;
            Secret.MigrateAllSecrets(dataDir, true, out errs);
            if (errs.Count > 0) throw new Exception(string.Join("\n", errs.ToArray()));

            var rs = RootSettings.Load(dataDir);
            rs.UseServiceMode = true;
            rs.Save(dataDir);

            try
            {
                if (report != null) report("Đang khoá quyền NTFS và cài đặt Windows Service (chờ UAC nếu có)...");
                var ownerSid = AclUtil.CurrentUserSid().Value;
                var cleanData = Path.GetFullPath(dataDir).TrimEnd('\\', '/');
                RunWatchdogElevated(appDir, "--install-service --data " + ProcessUtil.Quote(cleanData) + " --owner " + ProcessUtil.Quote(ownerSid));
                if (report != null) report("Đang dọn tác vụ Task Scheduler cũ...");
                try { Recovery.Disable(dataDir); } catch { }
            }
            catch
            {
                // Hoàn tác về chế độ User nếu UAC bị huỷ hoặc cài Service thất bại.
                List<string> rbErrs;
                Secret.MigrateAllSecrets(dataDir, false, out rbErrs);
                rs = RootSettings.Load(dataDir);
                rs.UseServiceMode = false;
                rs.Save(dataDir);
                throw;
            }
        }

        public static void DisableService(IWin32Window owner, string appDir, string dataDir, bool reenableTaskScheduler = true, Action<string> report = null)
        {
            if (report != null) report("Đang gỡ Windows Service (chờ UAC nếu có)...");
            var cleanData = Path.GetFullPath(dataDir).TrimEnd('\\', '/');
            RunWatchdogElevated(appDir, "--uninstall-service --data " + ProcessUtil.Quote(cleanData));

            if (report != null) report("Đang chuyển Stream Key về tài khoản hiện tại...");
            List<string> errs;
            Secret.MigrateAllSecrets(dataDir, false, out errs);
            var rs = RootSettings.Load(dataDir);
            rs.UseServiceMode = false;
            rs.Save(dataDir);
            if (reenableTaskScheduler)
            {
                if (report != null) report("Đang bật lại tự phục hồi Task Scheduler...");
                try { Recovery.Enable(appDir, dataDir); } catch { }
            }
        }
    }
}
