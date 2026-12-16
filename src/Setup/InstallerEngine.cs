using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Win32;
using LiveTool.Core;
using LiveTool.Manager;

namespace LiveTool.Setup
{
    public sealed class InstallOptions
    {
        public string AppDir;
        public string DataDir;
        public bool LaunchAfter = true;
        public bool CreateDesktopShortcut = true;
        public bool CreateStartMenuShortcut = true;
        public bool RegisterWindows = true;
        public bool EnableWatchdog = true;
    }

    public sealed class LegacyV1Install
    {
        public string DataDir;
        public string LegacyExePath;
        public string VersionHint;
        public int StreamCount;
        public string Source;
    }

    public static class InstallerEngine
    {
        public const string CurrentVersion = "2.0.4";
        const string Prefix = "payload/";
        const string UninstallRegKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\YoutubeLiveTool";

        public static InstallConfig DetectExisting(string appDir)
        {
            return InstallConfig.Load(appDir);
        }

        public static string ExtractExePathFromCommand(string cmd)
        {
            return Recovery.ExtractExePath(cmd);
        }

        public static LegacyV1Install DetectLegacyV1FromCandidates(IEnumerable<KeyValuePair<string, string>> candidates, string excludeAppDir = null)
        {
            if (candidates == null) return null;
            string exclude = "";
            if (!string.IsNullOrWhiteSpace(excludeAppDir))
            {
                try { exclude = NormalizeDirPath(excludeAppDir); } catch { }
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var cand in candidates)
            {
                if (string.IsNullOrWhiteSpace(cand.Key)) continue;
                string dir;
                try { dir = NormalizeDirPath(cand.Key); }
                catch { continue; }
                if (string.IsNullOrEmpty(dir) || !seen.Add(dir)) continue;
                if (!string.IsNullOrEmpty(exclude) && string.Equals(dir, exclude, StringComparison.OrdinalIgnoreCase)) continue;
                if (!Directory.Exists(dir)) continue;
                if (File.Exists(RootPaths.InstallFileOf(dir))) continue;

                string err, warn;
                if (!DriveSelector.ValidateDataDir(dir, out err, out warn, false)) continue;

                var streamsDir = RootPaths.StreamsDirOf(dir);
                if (!Directory.Exists(streamsDir)) continue;

                var legacyToolExe = Path.Combine(dir, StreamPaths.ToolExeName);
                var legacyOldExe = Path.Combine(dir, "LiveTool.exe");
                bool hasBin = Directory.Exists(Path.Combine(dir, "_bin"));
                bool hasSettings = File.Exists(Path.Combine(dir, "settings.json"));
                bool hasLegacyExe = File.Exists(legacyToolExe) || File.Exists(legacyOldExe);
                if (!hasBin && !(hasSettings && hasLegacyExe)) continue;

                var legacyExe = File.Exists(legacyToolExe) ? legacyToolExe : (File.Exists(legacyOldExe) ? legacyOldExe : "");
                string versionHint = "1.x";
                if (!string.IsNullOrEmpty(legacyExe))
                {
                    try
                    {
                        var fv = FileVersionInfo.GetVersionInfo(legacyExe).FileVersion;
                        if (!string.IsNullOrEmpty(fv) && fv.StartsWith("1.", StringComparison.Ordinal))
                            versionHint = fv;
                    }
                    catch { }
                }

                int count = 0;
                try
                {
                    foreach (var sd in Directory.GetDirectories(streamsDir))
                    {
                        var name = Path.GetFileName(sd);
                        if (!string.IsNullOrEmpty(name) && !name.StartsWith(".", StringComparison.Ordinal))
                            count++;
                    }
                }
                catch { }

                return new LegacyV1Install
                {
                    DataDir = dir,
                    LegacyExePath = legacyExe,
                    VersionHint = versionHint,
                    StreamCount = count,
                    Source = cand.Value ?? ""
                };
            }
            return null;
        }

        public static LegacyV1Install DetectLegacyV1(string setupDir, string excludeAppDir = null)
        {
            var candidates = new List<KeyValuePair<string, string>>();
            if (!string.IsNullOrWhiteSpace(setupDir))
                candidates.Add(new KeyValuePair<string, string>(setupDir, "setup-dir"));

            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", false))
                {
                    if (k != null)
                    {
                        foreach (var name in k.GetValueNames())
                        {
                            if (!name.StartsWith("LiveTool-Watch-", StringComparison.OrdinalIgnoreCase)) continue;
                            var exe = ExtractExePathFromCommand(k.GetValue(name) as string);
                            if (string.IsNullOrEmpty(exe)) continue;
                            try
                            {
                                var dir = Path.GetDirectoryName(exe);
                                if (!string.IsNullOrEmpty(dir))
                                    candidates.Add(new KeyValuePair<string, string>(dir, "run-key"));
                            }
                            catch { }
                        }
                    }
                }
            }
            catch { }

            foreach (var lnk in new[] { Shortcuts.DesktopPath, Shortcuts.LegacyStartMenuPath })
            {
                try
                {
                    var target = Shortcuts.GetTarget(lnk);
                    if (string.IsNullOrEmpty(target)) continue;
                    var dir = Path.GetDirectoryName(target);
                    if (!string.IsNullOrEmpty(dir))
                        candidates.Add(new KeyValuePair<string, string>(dir, "shortcut"));
                }
                catch { }
            }

            return DetectLegacyV1FromCandidates(candidates, excludeAppDir ?? InstallConfig.DefaultAppDir);
        }

        static void CloseLegacyV1Ui(string dataDir)
        {
            if (string.IsNullOrWhiteSpace(dataDir)) return;
            int selfPid = Process.GetCurrentProcess().Id;
            foreach (var exePath in new[] { Path.Combine(dataDir, StreamPaths.ToolExeName), Path.Combine(dataDir, "LiveTool.exe") })
            {
                foreach (var proc in ProcessUtil.FindByExePath(exePath))
                {
                    using (proc)
                    {
                        if (proc.Id == selfPid) continue;
                        try
                        {
                            proc.CloseMainWindow();
                            if (!proc.WaitForExit(2000)) { proc.Kill(); proc.WaitForExit(3000); }
                        }
                        catch { }
                    }
                }
            }
        }

        static Stream OpenResource(string name)
        {
            return Assembly.GetExecutingAssembly().GetManifestResourceStream(Prefix + name);
        }

        static Dictionary<string, object> ReadPayloadHashes()
        {
            using (var s = OpenResource("payload-hashes.json"))
            {
                if (s == null) return new Dictionary<string, object>();
                using (var sr = new StreamReader(s, Encoding.UTF8))
                    return MiniJson.ParseObject(sr.ReadToEnd());
            }
        }

        public static string ComputeFileSha256(string path)
        {
            if (!File.Exists(path)) return "";
            using (var sha = SHA256.Create())
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "");
        }

        static string ComputeBytesSha256(byte[] data)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "");
        }

        static string NormalizeDirPath(string path)
        {
            var p = (path ?? "").Trim();
            if (p.Length == 0) return "";
            var t = p.TrimEnd('\\', '/');
            if (t.Length == 2 && char.IsLetter(t[0]) && t[1] == ':') return t + "\\";
            return Path.GetFullPath(t.Length > 0 ? t : p).TrimEnd('\\', '/');
        }

        public static void InstallOrUpgrade(InstallOptions opts, Action<string, int> report)
        {
            if (opts == null) throw new ArgumentNullException("opts");
            var rawData = (opts.DataDir ?? "").Trim();
            string err, warn;
            if (!DriveSelector.ValidateDataDir(rawData, out err, out warn))
                throw new Exception(err);

            var appDir = NormalizeDirPath(opts.AppDir);
            var dataDir = NormalizeDirPath(rawData);

            Directory.CreateDirectory(appDir);
            Directory.CreateDirectory(dataDir);
            Directory.CreateDirectory(RootPaths.StreamsDirOf(dataDir));
            Directory.CreateDirectory(RootPaths.LogsDirOf(dataDir));

            // Đóng UI cũ êm đẹp nếu đang mở (KHÔNG hỏi xác nhận, KHÔNG để lại icon ma và KHÔNG ảnh hưởng các tiến trình LiveEngine / ffmpeg đang phát!).
            if (report != null) report("Kiểm tra tiến trình giao diện...", 5);
            ProcessUtil.RequestMainExit(appDir, 4000);
            if (!string.Equals(appDir, dataDir, StringComparison.OrdinalIgnoreCase))
                CloseLegacyV1Ui(dataDir);
            ProcessUtil.CleanOldBinaries(appDir);

            var hashes = ReadPayloadHashes();
            var plainItems = new[]
            {
                StreamPaths.EngineExeName,
                StreamPaths.WatchdogExeName,
                StreamPaths.ToolExeName,
                StreamPaths.UninstallExeName,
                "HUONG-DAN-VPS.txt"
            };

            int pct = 10;
            foreach (var name in plainItems)
            {
                pct += 8;
                if (report != null) report("Cài đặt " + name + "...", pct);
                using (var s = OpenResource(name))
                {
                    if (s == null) throw new Exception("Gói cài đặt bị thiếu tài nguyên: " + name);
                    byte[] data;
                    using (var ms = new MemoryStream()) { s.CopyTo(ms); data = ms.ToArray(); }
                    var expectedHash = MiniJson.GetStr(hashes, name, ComputeBytesSha256(data));
                    var target = Path.Combine(appDir, name);
                    if (!string.Equals(ComputeFileSha256(target), expectedHash, StringComparison.OrdinalIgnoreCase))
                    {
                        var tmp = target + ".install-" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".tmp";
                        File.WriteAllBytes(tmp, data);
                        ReplaceZeroDowntime(tmp, target);
                    }
                }
            }

            if (report != null) report("Giải nén ffmpeg.exe...", 65);
            string ffmpegTarget = Path.Combine(appDir, "ffmpeg.exe");
            string ffmpegExpected = MiniJson.GetStr(hashes, "ffmpeg.exe", "");
            if (string.IsNullOrEmpty(ffmpegExpected) ||
                !string.Equals(ComputeFileSha256(ffmpegTarget), ffmpegExpected, StringComparison.OrdinalIgnoreCase))
            {
                using (var s = OpenResource("ffmpeg.exe.gz"))
                {
                    if (s == null) throw new Exception("Gói cài đặt bị thiếu tài nguyên: ffmpeg.exe.gz");
                    var tmp = ffmpegTarget + ".install-" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".tmp";
                    try
                    {
                        using (var gz = new GZipStream(s, CompressionMode.Decompress))
                        using (var outFs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
                            gz.CopyTo(outFs);
                        ReplaceZeroDowntime(tmp, ffmpegTarget);
                    }
                    catch
                    {
                        try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                        throw;
                    }
                }
            }
            string actualFfmpegHash = ComputeFileSha256(ffmpegTarget);

            // Chép hướng dẫn sang DataDir để người dùng dễ xem khi mở thư mục dữ liệu.
            try
            {
                var guideSrc = Path.Combine(appDir, "HUONG-DAN-VPS.txt");
                if (File.Exists(guideSrc)) File.Copy(guideSrc, Path.Combine(dataDir, "HUONG-DAN-VPS.txt"), true);
            }
            catch { }

            if (report != null) report("Lưu cấu hình cài đặt...", 80);
            var settingsFile = RootPaths.SettingsFileOf(dataDir);
            var rs = RootSettings.Load(dataDir);
            if (!File.Exists(settingsFile) || !rs.ShortcutAsked)
            {
                rs.ShortcutAsked = true;
                rs.Save(dataDir);
            }

            var ic = new InstallConfig
            {
                Version = CurrentVersion,
                DataDir = dataDir,
                FfmpegSha256 = actualFfmpegHash,
                InstalledUtc = DateTime.UtcNow.ToString("o"),
                InstalledByUser = Environment.UserDomainName + "\\" + Environment.UserName
            };
            ic.Save(appDir);

            // Nếu đã bật Windows Service, đảm bảo SYSTEM có quyền Read+Execute trên appDir.
            try
            {
                if (ServiceManager.IsInstalled(dataDir))
                    AclUtil.GrantSystemReadExecute(appDir);
            }
            catch { }

            var mainExe = Path.Combine(appDir, StreamPaths.ToolExeName);
            var uninstExe = Path.Combine(appDir, StreamPaths.UninstallExeName);

            if (opts.CreateDesktopShortcut || opts.CreateStartMenuShortcut)
            {
                if (report != null) report("Tạo shortcut...", 86);
                if (opts.CreateDesktopShortcut)
                {
                    try { Shortcuts.Create(Shortcuts.DesktopPath, mainExe, null, "Youtube Live Tool - quản lý các luồng live YouTube"); } catch { }
                }
                if (opts.CreateStartMenuShortcut)
                {
                    try { Shortcuts.Remove(Shortcuts.LegacyStartMenuPath); } catch { }
                    try { Shortcuts.Remove(Shortcuts.LegacyStartMenuUninstallPath); } catch { }
                    try { Shortcuts.Create(Shortcuts.StartMenuPath, mainExe, null, "Youtube Live Tool - quản lý các luồng live YouTube"); } catch { }
                    try { Shortcuts.Create(Shortcuts.StartMenuUninstallPath, uninstExe, null, "Gỡ cài đặt Youtube Live Tool"); } catch { }
                }
            }

            if (opts.RegisterWindows)
            {
                if (report != null) report("Đăng ký thông tin với Windows...", 90);
                RegisterUninstall(appDir, mainExe, uninstExe);
            }

            if (opts.RegisterWindows || opts.EnableWatchdog)
            {
                try { Recovery.DisableLegacyV1(dataDir); } catch { }
            }

            if (opts.EnableWatchdog && !ServiceManager.IsInstalled(dataDir))
            {
                if (report != null) report("Bật tác vụ tự phục hồi (LiveWatchdog)...", 94);
                try { Recovery.Enable(appDir, dataDir); } catch { }
            }

            if (report != null) report("Dọn tệp dư của phiên bản cũ...", 97);
            CleanLegacyArtifacts(appDir, dataDir);

            if (opts.LaunchAfter)
            {
                if (report != null) report("Đang mở Youtube Live Tool...", 100);
                using (Process.Start(new ProcessStartInfo(mainExe) { WorkingDirectory = appDir, UseShellExecute = false })) { }
            }
        }

        /// <summary>
        /// Dọn sạch file cũ/rác của v1.x và v2.0.x (LiveView.exe, ffprobe.exe, _bin\, exe v1...) sau khi nâng cấp;
        /// chỉ xoá các file không bị khoá để tuyệt đối không làm gián đoạn luồng đang live.
        /// </summary>
        public static void CleanLegacyArtifacts(string appDir, string dataDir)
        {
            ProcessUtil.CleanOldBinaries(appDir);
            if (string.IsNullOrWhiteSpace(dataDir) || !Directory.Exists(dataDir)) return;

            string normApp = "";
            try { normApp = NormalizeDirPath(appDir); } catch { }
            string normData;
            try { normData = NormalizeDirPath(dataDir); }
            catch { return; }

            if (string.Equals(normApp, normData, StringComparison.OrdinalIgnoreCase)) return;

            var binDir = RootPaths.BinDirOf(normData);
            var streamsDir = RootPaths.StreamsDirOf(normData);

            // 1. Chỉ đóng cửa sổ LiveView.exe cũ thuộc DataDir (không chạm vào LiveEngine.exe hay ffmpeg.exe đang phát).
            try
            {
                var binLiveView = Path.Combine(binDir, "LiveView.exe");
                foreach (var proc in Process.GetProcessesByName("LiveView"))
                {
                    using (proc)
                    {
                        try
                        {
                            var img = Native.GetProcessImagePath(proc);
                            if (string.IsNullOrEmpty(img)) continue;
                            bool matchBin = string.Equals(img, binLiveView, StringComparison.OrdinalIgnoreCase);
                            bool matchStream = img.StartsWith(streamsDir + "\\", StringComparison.OrdinalIgnoreCase);
                            if (!matchBin && !matchStream) continue;
                            try { proc.CloseMainWindow(); } catch { }
                            if (!proc.WaitForExit(1000)) { try { proc.Kill(); proc.WaitForExit(2000); } catch { } }
                        }
                        catch { }
                    }
                }
            }
            catch { }

            // 2. Dọn thư mục _bin\ của v1 (nếu LiveEngine/ffmpeg v1 đang phát thì Windows giữ khoá file -> tự bỏ qua an toàn).
            try
            {
                if (Directory.Exists(binDir))
                {
                    foreach (var pat in new[] { "ffprobe.exe", "LiveView.exe", "ffmpeg.exe", "LiveEngine.exe", "*.old-*", "*.tmp", "*.pdb" })
                    {
                        foreach (var f in Directory.GetFiles(binDir, pat))
                        {
                            try { File.SetAttributes(f, FileAttributes.Normal); File.Delete(f); } catch { }
                        }
                    }
                    try
                    {
                        if (Directory.GetFileSystemEntries(binDir).Length == 0)
                            Directory.Delete(binDir, false);
                    }
                    catch { }
                }
            }
            catch { }

            // 3. Dọn bản sao exe thừa đặt trực tiếp trong từng thư mục streams\<tên>\ (khi appDir đã có bản dùng chung).
            try
            {
                bool hasSharedBins = File.Exists(Path.Combine(normApp, "ffmpeg.exe"))
                    && File.Exists(Path.Combine(normApp, StreamPaths.EngineExeName));
                if (hasSharedBins && Directory.Exists(streamsDir))
                {
                    foreach (var sd in Directory.GetDirectories(streamsDir))
                    {
                        var folderName = Path.GetFileName(sd);
                        if (string.IsNullOrEmpty(folderName) || folderName.StartsWith(StreamProvisioner.StagingPrefix, StringComparison.OrdinalIgnoreCase))
                            continue;
                        foreach (var fName in new[] { "ffprobe.exe", "LiveView.exe", "ffmpeg.exe", StreamPaths.EngineExeName })
                        {
                            var fp = Path.Combine(sd, fName);
                            if (!File.Exists(fp)) continue;
                            try { File.SetAttributes(fp, FileAttributes.Normal); File.Delete(fp); } catch { }
                        }
                    }
                }
            }
            catch { }

            // 4. Dọn file chạy v1 cũ tại gốc DataDir (không bao giờ đụng YoutubeLiveTool-Setup.exe).
            foreach (var exeName in new[] { "LiveTool.exe", StreamPaths.ToolExeName })
            {
                try
                {
                    var fp = Path.Combine(normData, exeName);
                    if (!File.Exists(fp)) continue;
                    var fvi = FileVersionInfo.GetVersionInfo(fp);
                    var fv = fvi.FileVersion ?? "";
                    var pn = fvi.ProductName ?? "";
                    bool isV1 = fv.StartsWith("1.", StringComparison.Ordinal);
                    bool isKnownProduct = pn.IndexOf("LiveTool", StringComparison.OrdinalIgnoreCase) >= 0
                        || pn.IndexOf("Youtube Live Tool", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (isV1 && isKnownProduct)
                    {
                        File.SetAttributes(fp, FileAttributes.Normal);
                        File.Delete(fp);
                    }
                }
                catch { }
            }

            StreamProvisioner.CleanStaging(normData);
        }

        public static void ReplaceZeroDowntime(string tmp, string target)
        {
            for (int attempt = 0; attempt < 4; attempt++)
            {
                var backup = target + ".old-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff") + "-" + Guid.NewGuid().ToString("N").Substring(0, 4);
                try
                {
                    if (!File.Exists(target))
                    {
                        File.Move(tmp, target);
                        return;
                    }
                    File.Replace(tmp, target, backup, true);
                    try { if (File.Exists(backup)) File.Delete(backup); } catch { }
                    return;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }

                // Dự phòng khi File.Replace không thực hiện được: đổi tên bản cũ sang .old-* để giữ luồng không ngắt!
                try
                {
                    if (File.Exists(target)) File.Move(target, backup);
                    File.Move(tmp, target);
                    try { if (File.Exists(backup)) File.Delete(backup); } catch { }
                    return;
                }
                catch
                {
                    if (attempt == 3) throw;
                    Thread.Sleep(250);
                }
            }
        }

        static void RegisterUninstall(string appDir, string mainExe, string uninstExe)
        {
            try
            {
                long sizeBytes = 0;
                foreach (var f in Directory.GetFiles(appDir))
                    try { sizeBytes += new FileInfo(f).Length; } catch { }

                using (var k = Registry.CurrentUser.CreateSubKey(UninstallRegKey))
                {
                    k.SetValue("DisplayName", "Youtube Live Tool");
                    k.SetValue("DisplayVersion", CurrentVersion);
                    k.SetValue("Publisher", "Youtube Live Tool");
                    k.SetValue("InstallLocation", appDir);
                    k.SetValue("DisplayIcon", mainExe + ",0");
                    k.SetValue("UninstallString", ProcessUtil.Quote(uninstExe));
                    k.SetValue("QuietUninstallString", ProcessUtil.Quote(uninstExe) + " --silent");
                    k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                    k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
                    k.SetValue("EstimatedSize", (int)(sizeBytes / 1024), RegistryValueKind.DWord);
                }
            }
            catch { }
        }
    }
}
