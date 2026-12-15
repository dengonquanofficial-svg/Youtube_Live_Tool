using System;
using System.IO;
using System.Threading;

namespace LiveTool.Core
{
    public enum ImportMethod
    {
        /// <summary>Cùng ổ NTFS → hardlink, khác ổ → sao chép.</summary>
        Auto,
        Copy,
        Move
    }

    /// <summary>Đưa video từ thư mục bất kỳ vào videos\ của luồng.</summary>
    public static class VideoImporter
    {
        public static bool SameNtfsVolume(string a, string b)
        {
            try
            {
                var ra = Path.GetPathRoot(Path.GetFullPath(a));
                var rb = Path.GetPathRoot(Path.GetFullPath(b));
                if (!string.Equals(ra, rb, StringComparison.OrdinalIgnoreCase)) return false;
                if (ra.StartsWith("\\\\")) return false; // ổ mạng
                return string.Equals(new DriveInfo(ra).DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        public static string SafeImportName(string videosDir, string sourceFileName)
        {
            var safe = GoogleDrive.SafeFileName(sourceFileName);
            int dirLen = string.IsNullOrEmpty(videosDir) ? 0 : Path.GetFullPath(videosDir).TrimEnd('\\', '/').Length;
            // Chừa khoảng 25 ký tự sau videosDir\ cho hậu tố tạm khi Chuẩn hoá (.chuanhoa.xxxxxx.tmp.mp4) và .part để tránh vượt MAX_PATH (260) trên Win 7.
            int maxNameLen = Math.Max(20, 235 - dirLen);
            if (safe.Length <= maxNameLen) return safe;

            var ext = Path.GetExtension(safe) ?? "";
            var baseName = Path.GetFileNameWithoutExtension(safe);
            int maxBase = Math.Max(4, maxNameLen - ext.Length);
            if (baseName.Length > maxBase)
                baseName = baseName.Substring(0, maxBase).TrimEnd('.', ' ');
            if (string.IsNullOrWhiteSpace(baseName)) baseName = "video";
            return baseName + ext;
        }

        public static string UniqueName(string dir, string fileName)
        {
            var safe = SafeImportName(dir, fileName);
            var baseName = Path.GetFileNameWithoutExtension(safe);
            var ext = Path.GetExtension(safe);
            int dirLen = string.IsNullOrEmpty(dir) ? 0 : Path.GetFullPath(dir).TrimEnd('\\', '/').Length;
            int maxNameLen = Math.Max(20, 235 - dirLen);

            var name = safe;
            int i = 2;
            while (File.Exists(Path.Combine(dir, name)) || (File.Exists(Path.Combine(dir, Path.GetFileNameWithoutExtension(name) + ".mp4")) && !string.Equals(ext, ".mp4", StringComparison.OrdinalIgnoreCase)))
            {
                var suffix = " (" + i + ")";
                int maxBase = Math.Max(4, maxNameLen - suffix.Length - ext.Length);
                var b = baseName.Length > maxBase ? baseName.Substring(0, maxBase).TrimEnd('.', ' ') : baseName;
                name = b + suffix + ext;
                i++;
            }
            return name;
        }

        /// <summary>Trả về tên file trong videosDir. progress: 0..100. methodUsed: mô tả cách đã dùng.</summary>
        public static string Import(string source, string videosDir, ImportMethod method, Action<int> progress, CancellationToken ct, out string methodUsed)
        {
            Directory.CreateDirectory(videosDir);
            var name = UniqueName(videosDir, SafeImportName(videosDir, Path.GetFileName(source)));
            var dest = Path.Combine(videosDir, name);
            bool same = SameNtfsVolume(source, videosDir);

            if (method == ImportMethod.Move)
            {
                if (same)
                {
                    File.Move(source, dest);
                    methodUsed = "Di chuyển";
                }
                else
                {
                    CopyWithProgress(source, dest, progress, ct);
                    File.Delete(source);
                    methodUsed = "Di chuyển (sao chép sang ổ khác rồi xoá gốc)";
                }
                if (progress != null) progress(100);
                return name;
            }

            if (method == ImportMethod.Auto && same)
            {
                if (Native.CreateHardLink(dest, source, IntPtr.Zero))
                {
                    methodUsed = "Liên kết cứng (không tốn thêm dung lượng)";
                    if (progress != null) progress(100);
                    return name;
                }
            }

            CopyWithProgress(source, dest, progress, ct);
            methodUsed = "Sao chép";
            return name;
        }

        public static void CopyWithProgress(string source, string dest, Action<int> progress, CancellationToken ct)
        {
            var part = dest + ".part";
            try
            {
                using (var src = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan))
                using (var dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
                {
                    var buf = new byte[4 << 20];
                    long total = src.Length, done = 0;
                    int lastPct = -1, n;
                    while ((n = src.Read(buf, 0, buf.Length)) > 0)
                    {
                        ct.ThrowIfCancellationRequested();
                        dst.Write(buf, 0, n);
                        done += n;
                        int pct = total > 0 ? (int)(done * 100 / total) : 100;
                        if (pct != lastPct && progress != null) { progress(pct); lastPct = pct; }
                    }
                }
                if (File.Exists(dest)) File.Delete(dest);
                File.Move(part, dest);
            }
            catch
            {
                try { if (File.Exists(part)) File.Delete(part); } catch { }
                throw;
            }
        }
    }
}
