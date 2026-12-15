using System;
using System.Collections.Generic;
using System.IO;

namespace LiveTool.Core
{
    /// <summary>Thông tin cài đặt ở %LocalAppData%\YoutubeLiveTool\app\install.json.</summary>
    public sealed class InstallConfig
    {
        public string Version { get; set; }
        public string DataDir { get; set; }
        public string FfmpegSha256 { get; set; }
        public string InstalledUtc { get; set; }
        public string InstalledByUser { get; set; }

        public InstallConfig()
        {
            Version = "2.0.0";
            DataDir = "";
            FfmpegSha256 = "";
            InstalledUtc = "";
            InstalledByUser = "";
        }

        public static string DefaultAppDir
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "YoutubeLiveTool",
                    "app");
            }
        }

        public Dictionary<string, object> ToDict()
        {
            return new Dictionary<string, object>
            {
                { "Version", Version ?? "2.0.0" },
                { "DataDir", DataDir ?? "" },
                { "FfmpegSha256", FfmpegSha256 ?? "" },
                { "InstalledUtc", InstalledUtc ?? "" },
                { "InstalledByUser", InstalledByUser ?? "" }
            };
        }

        public static InstallConfig FromDict(Dictionary<string, object> d)
        {
            if (d == null) return null;
            return new InstallConfig
            {
                Version = MiniJson.GetStr(d, "Version", "2.0.0"),
                DataDir = MiniJson.GetStr(d, "DataDir", ""),
                FfmpegSha256 = MiniJson.GetStr(d, "FfmpegSha256", ""),
                InstalledUtc = MiniJson.GetStr(d, "InstalledUtc", ""),
                InstalledByUser = MiniJson.GetStr(d, "InstalledByUser", "")
            };
        }

        public static InstallConfig Load(string appDir)
        {
            return JsonFile.Read(RootPaths.InstallFileOf(appDir), FromDict);
        }

        public void Save(string appDir)
        {
            JsonFile.WriteDict(RootPaths.InstallFileOf(appDir), ToDict(), true);
        }
    }

    public sealed class DriveCandidate
    {
        public string Root { get; set; }
        public string Format { get; set; }
        public long AvailableFreeBytes { get; set; }
        public DriveType DriveType { get; set; }
        public bool IsReady { get; set; }
    }

    public static class DriveSelector
    {
        public const long LowSpaceThresholdBytes = 2L * 1024 * 1024 * 1024;
        public const int MaxRecommendedPathLength = 90;

        public static List<DriveCandidate> GetFixedDrives()
        {
            var list = new List<DriveCandidate>();
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (!d.IsReady || d.DriveType != DriveType.Fixed) continue;
                    list.Add(new DriveCandidate
                    {
                        Root = d.Name,
                        Format = d.DriveFormat ?? "",
                        AvailableFreeBytes = d.AvailableFreeSpace,
                        DriveType = d.DriveType,
                        IsReady = true
                    });
                }
                catch { }
            }
            return list;
        }

        public static string SuggestDataDir(out string warning)
        {
            return SuggestDataDir(GetFixedDrives(), out warning);
        }

        public static string SuggestDataDir(IEnumerable<DriveCandidate> drives, out string warning)
        {
            warning = null;
            string sysRoot = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            if (string.IsNullOrEmpty(sysRoot)) sysRoot = "C:\\";

            DriveCandidate bestNtfsNonSys = null;
            DriveCandidate bestOtherNonSys = null;
            DriveCandidate sysDrive = null;

            foreach (var d in drives)
            {
                if (d == null || !d.IsReady || d.DriveType != DriveType.Fixed || string.IsNullOrEmpty(d.Root)) continue;
                bool isSys = string.Equals(d.Root.TrimEnd('\\'), sysRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
                if (isSys)
                {
                    sysDrive = d;
                    continue;
                }
                bool ntfs = string.Equals(d.Format, "NTFS", StringComparison.OrdinalIgnoreCase);
                if (ntfs)
                {
                    if (bestNtfsNonSys == null || d.AvailableFreeBytes > bestNtfsNonSys.AvailableFreeBytes)
                        bestNtfsNonSys = d;
                }
                else
                {
                    if (bestOtherNonSys == null || d.AvailableFreeBytes > bestOtherNonSys.AvailableFreeBytes)
                        bestOtherNonSys = d;
                }
            }

            DriveCandidate chosen = bestNtfsNonSys ?? bestOtherNonSys ?? sysDrive;
            if (chosen == null)
                return Path.Combine(sysRoot, "YoutubeLiveTool");

            if (!string.Equals(chosen.Format, "NTFS", StringComparison.OrdinalIgnoreCase))
                warning = "Ổ " + chosen.Root + " không phải NTFS (" + chosen.Format + "): sẽ sao chép video thay vì liên kết cứng.";
            else if (chosen.AvailableFreeBytes < LowSpaceThresholdBytes)
                warning = "Ổ " + chosen.Root + " còn trống dưới 2 GB (" + ProcessUtil.FormatSize(chosen.AvailableFreeBytes) + ").";

            return Path.Combine(chosen.Root, "YoutubeLiveTool");
        }

        public static string AppendAppFolder(string selectedPath)
        {
            var sel = (selectedPath ?? "").Trim().TrimEnd('\\', '/');
            if (sel.Length == 0) return "";
            if (sel.Length == 2 && char.IsLetter(sel[0]) && sel[1] == ':') sel += "\\";
            var last = Path.GetFileName(sel.TrimEnd('\\', '/'));
            if (!string.Equals(last, "YoutubeLiveTool", StringComparison.OrdinalIgnoreCase))
                return Path.Combine(sel, "YoutubeLiveTool");
            return sel;
        }

        public static bool ValidateDataDir(string path, out string error, out string warning, bool probeWrite = true)
        {
            error = null;
            warning = null;
            var warnings = new List<string>();
            if (string.IsNullOrWhiteSpace(path))
            {
                error = "Hãy chọn thư mục dữ liệu.";
                return false;
            }
            var trimmed = path.Trim();
            bool isUnc = trimmed.StartsWith("\\\\", StringComparison.Ordinal);
            bool isDriveAbs = trimmed.Length >= 3 && char.IsLetter(trimmed[0]) && trimmed[1] == ':' && (trimmed[2] == '\\' || trimmed[2] == '/');
            if (!isUnc && !isDriveAbs)
            {
                error = "Đường dẫn phải là đường dẫn đầy đủ (ví dụ D:\\YoutubeLiveTool).";
                return false;
            }

            string full;
            try
            {
                full = Path.GetFullPath(trimmed);
            }
            catch (Exception ex)
            {
                error = "Đường dẫn không hợp lệ: " + ex.Message;
                return false;
            }

            string root = Path.GetPathRoot(full) ?? "";
            string fullNoTrail = full.TrimEnd('\\', '/');
            string rootNoTrail = root.TrimEnd('\\', '/');
            if (string.Equals(fullNoTrail, rootNoTrail, StringComparison.OrdinalIgnoreCase))
            {
                var example = string.IsNullOrEmpty(rootNoTrail) ? "D:\\YoutubeLiveTool" : (rootNoTrail + "\\YoutubeLiveTool");
                error = "Không dùng trực tiếp thư mục gốc ổ đĩa. Hãy dùng một thư mục con (ví dụ " + example + ").";
                return false;
            }

            if (full.Length > MaxRecommendedPathLength)
                warnings.Add("Đường dẫn dài (" + full.Length + " > " + MaxRecommendedPathLength + " ký tự), có thể gần giới hạn MAX_PATH trên Windows 7.");

            try
            {
                if (!full.StartsWith("\\\\", StringComparison.Ordinal))
                {
                    var di = new DriveInfo(root);
                    if (!di.IsReady)
                    {
                        error = "Ổ đĩa " + root + " chưa sẵn sàng.";
                        return false;
                    }
                    if (!string.Equals(di.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase))
                        warnings.Add("Ổ " + root + " không phải NTFS (" + di.DriveFormat + "): sẽ sao chép video thay vì liên kết cứng.");
                    if (di.AvailableFreeSpace < LowSpaceThresholdBytes)
                        warnings.Add("Ổ đĩa " + root + " còn trống dưới 2 GB (" + ProcessUtil.FormatSize(di.AvailableFreeSpace) + ").");
                }

                warning = warnings.Count > 0 ? string.Join(" ", warnings.ToArray()) : null;
                if (!probeWrite) return true;

                // Kiểm tra quyền ghi thực tế:
                // - Nếu thư mục đích đã tồn tại: thử tạo/xoá file tạm trong thư mục đó.
                // - Nếu chưa tồn tại (ví dụ C:\YoutubeLiveTool với tài khoản chuẩn chỉ có quyền tạo thư mục AD ở C:\):
                //   tạo/xoá thư mục con tạm + file bên trong để phản ánh đúng quyền tạo thư mục dữ liệu.
                if (Directory.Exists(full))
                {
                    var probeFile = Path.Combine(full, ".ylt-write-test-" + Guid.NewGuid().ToString("N") + ".tmp");
                    try
                    {
                        using (var fs = new FileStream(probeFile, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                            fs.WriteByte(1);
                    }
                    finally
                    {
                        try { if (File.Exists(probeFile)) File.Delete(probeFile); } catch { }
                    }
                }
                else
                {
                    string probeDir = full;
                    while (!string.IsNullOrEmpty(probeDir) && !Directory.Exists(probeDir))
                    {
                        var parent = Path.GetDirectoryName(probeDir);
                        if (parent == probeDir) break;
                        probeDir = parent;
                    }
                    if (string.IsNullOrEmpty(probeDir) || !Directory.Exists(probeDir))
                    {
                        error = "Ổ đĩa hoặc thư mục gốc không tồn tại.";
                        return false;
                    }

                    var tmpSubDir = Path.Combine(probeDir, ".ylt-write-test-" + Guid.NewGuid().ToString("N"));
                    try
                    {
                        Directory.CreateDirectory(tmpSubDir);
                        var probeFile = Path.Combine(tmpSubDir, "probe.tmp");
                        using (var fs = new FileStream(probeFile, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                            fs.WriteByte(1);
                    }
                    finally
                    {
                        try { if (Directory.Exists(tmpSubDir)) Directory.Delete(tmpSubDir, true); } catch { }
                    }
                }
            }
            catch (Exception ex)
            {
                error = "Không có quyền ghi vào \"" + full + "\": " + ex.Message;
                return false;
            }
            return true;
        }
    }
}
