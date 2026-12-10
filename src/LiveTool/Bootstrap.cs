using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using LiveTool.Core;

namespace LiveTool.Manager
{
    /// <summary>
    /// LiveTool.exe mang sẵn mọi thứ bên trong (LiveEngine, LiveView, ffmpeg, ffprobe, hướng dẫn).
    /// Chạy ở thư mục nào thì dựng đủ cấu trúc ở thư mục đó:
    ///   _bin\  streams\  logs\  settings.json  HUONG-DAN-VPS.txt
    /// </summary>
    static class Bootstrap
    {
        const string Prefix = "payload/";

        /// <summary>Bản preview: exe có chữ "preview" trong tên. Tự tạo 5 luồng mẫu, máy chủ mặc định "demo".</summary>
        public static bool IsPreview
        {
            get { return Path.GetFileNameWithoutExtension(System.Windows.Forms.Application.ExecutablePath).IndexOf("preview", StringComparison.OrdinalIgnoreCase) >= 0; }
        }

        sealed class Item
        {
            public string Resource;
            public string Target;
            public bool Gzip;
            public bool AlwaysSync; // file nhỏ: đồng bộ theo nội dung để bản mới thay bản cũ
        }

        static List<Item> Items(string root)
        {
            var bin = RootPaths.BinDirOf(root);
            return new List<Item>
            {
                new Item { Resource = Prefix + StreamPaths.EngineExeName, Target = Path.Combine(bin, StreamPaths.EngineExeName), AlwaysSync = true },
                new Item { Resource = Prefix + StreamPaths.ViewExeName, Target = Path.Combine(bin, StreamPaths.ViewExeName), AlwaysSync = true },
                new Item { Resource = Prefix + "ffmpeg.exe.gz", Target = Path.Combine(bin, "ffmpeg.exe"), Gzip = true },
                new Item { Resource = Prefix + "ffprobe.exe.gz", Target = Path.Combine(bin, "ffprobe.exe"), Gzip = true },
                new Item { Resource = Prefix + "HUONG-DAN-VPS.txt", Target = Path.Combine(root, "HUONG-DAN-VPS.txt"), AlwaysSync = true },
            };
        }

        static Stream Open(string resource)
        {
            return Assembly.GetExecutingAssembly().GetManifestResourceStream(resource);
        }

        static byte[] ReadAll(Stream s)
        {
            using (var ms = new MemoryStream()) { s.CopyTo(ms); return ms.ToArray(); }
        }

        static bool SameContent(byte[] data, string file)
        {
            try
            {
                if (!File.Exists(file) || new FileInfo(file).Length != data.Length) return false;
                using (var sha = SHA1.Create())
                {
                    var a = sha.ComputeHash(data);
                    byte[] b;
                    using (var fs = File.OpenRead(file)) b = sha.ComputeHash(fs);
                    for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
                    return true;
                }
            }
            catch { return false; }
        }

        /// <summary>Có việc cần làm không (để quyết định có hiện hộp thoại tiến độ).</summary>
        public static bool NeedsWork(string root)
        {
            foreach (var it in Items(root))
            {
                using (var s = Open(it.Resource))
                {
                    if (s == null) continue;
                    if (!File.Exists(it.Target)) return true;
                    if (it.AlwaysSync && !SameContent(ReadAll(s), it.Target)) return true;
                }
            }
            return !Directory.Exists(RootPaths.StreamsDirOf(root)) || !File.Exists(RootPaths.SettingsFileOf(root));
        }

        /// <summary>Tạo thư mục, giải nén file còn thiếu hoặc cũ. Trả về danh sách cảnh báo.</summary>
        public static List<string> Run(string root, Action<string> report)
        {
            var warnings = new List<string>();
            Directory.CreateDirectory(RootPaths.BinDirOf(root));
            Directory.CreateDirectory(RootPaths.StreamsDirOf(root));
            Directory.CreateDirectory(RootPaths.LogsDirOf(root));
            if (!File.Exists(RootPaths.SettingsFileOf(root)))
            {
                var rs = RootSettings.Load(root);
                if (IsPreview) rs.Server = StreamConfig.DemoServer;
                rs.Save(root);
            }
            StreamProvisioner.CleanStaging(root);

            foreach (var it in Items(root))
            {
                using (var s = Open(it.Resource))
                {
                    if (s == null) { if (!File.Exists(it.Target)) warnings.Add("Bản build không kèm " + Path.GetFileName(it.Target)); continue; }
                    if (it.Gzip)
                    {
                        if (File.Exists(it.Target) && new FileInfo(it.Target).Length > 0) continue;
                        if (report != null) report("Đang giải nén " + Path.GetFileName(it.Target) + "...");
                        var tmp = it.Target + ".tmp";
                        using (var gz = new GZipStream(s, CompressionMode.Decompress))
                        using (var outFs = File.Create(tmp)) gz.CopyTo(outFs);
                        Replace(tmp, it.Target);
                    }
                    else
                    {
                        var data = ReadAll(s);
                        if (SameContent(data, it.Target)) continue;
                        if (report != null) report("Đang cập nhật " + Path.GetFileName(it.Target) + "...");
                        var tmp = it.Target + ".tmp";
                        File.WriteAllBytes(tmp, data);
                        try { Replace(tmp, it.Target); }
                        catch (Exception ex) { warnings.Add("Không cập nhật được " + it.Target + ": " + ex.Message); try { File.Delete(tmp); } catch { } }
                    }
                }
            }

            // Cập nhật LiveEngine/LiveView bản mới cho MỌI luồng (bản chính và Preview như nhau).
            // Exe đang chạy không ghi đè được nhưng đổi tên được: đổi bản cũ thành <exe>.old-<giờ>, chép bản mới vào.
            // Tiến trình đang chạy vẫn chạy tiếp bằng bản cũ (luồng không bị gián đoạn); lần chạy sau dùng bản mới.
            try
            {
                foreach (var dir in Directory.GetDirectories(RootPaths.StreamsDirOf(root)))
                {
                    if (Path.GetFileName(dir).StartsWith(".") || !File.Exists(Path.Combine(dir, "config.json"))) continue;
                    foreach (var exe in new[] { StreamPaths.EngineExeName, StreamPaths.ViewExeName })
                    {
                        var src = Path.Combine(RootPaths.BinDirOf(root), exe);
                        var dst = Path.Combine(dir, exe);
                        try
                        {
                            if (!File.Exists(src) || SameContent(File.ReadAllBytes(src), dst)) continue;
                            try { File.Copy(src, dst, true); }
                            catch (IOException)
                            {
                                File.Move(dst, dst + ".old-" + DateTime.Now.ToString("yyyyMMddHHmmss"));
                                File.Copy(src, dst, false);
                                // Cửa sổ luồng bản cũ đang mở: thay bằng bản mới. Cửa sổ không giữ luồng
                                // (engine giữ), nên tắt nó không ảnh hưởng luồng đang phát.
                                if (exe == StreamPaths.ViewExeName)
                                {
                                    bool had = false;
                                    foreach (var proc in ProcessUtil.FindByExePath(dst))
                                        using (proc) { try { proc.Kill(); proc.WaitForExit(3000); had = true; } catch { } }
                                    if (had) try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dst) { WorkingDirectory = dir, UseShellExecute = false }); } catch { }
                                }
                            }
                        }
                        catch (Exception ex) { warnings.Add("Không cập nhật được " + dst + ": " + ex.Message); }
                    }
                    // Dọn các bản cũ đã thôi chạy.
                    foreach (var old in Directory.GetFiles(dir, "*.exe.old-*"))
                        try { File.Delete(old); } catch { }
                }
            }
            catch { }
            return warnings;
        }

        static void Replace(string tmp, string target)
        {
            for (int i = 0; i < 5; i++)
            {
                try
                {
                    if (File.Exists(target)) File.Delete(target);
                    File.Move(tmp, target);
                    return;
                }
                catch (IOException) { if (i == 4) throw; Thread.Sleep(300); }
                catch (UnauthorizedAccessException) { if (i == 4) throw; Thread.Sleep(300); }
            }
        }
    }

    /// <summary>Tạo/xoá shortcut (.lnk) qua WScript.Shell, có sẵn từ Windows 7.</summary>
    static class Shortcuts
    {
        /// <summary>Tên shortcut: "Youtube Live Tool.lnk" (bản Preview: "Youtube Live Tool Preview.lnk").</summary>
        public static string Name { get { return "Youtube Live Tool" + (Bootstrap.IsPreview ? " Preview" : "") + ".lnk"; } }

        public static string DesktopPath { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Name); } }
        public static string StartMenuPath { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Name); } }

        static object Shell()
        {
            var t = Type.GetTypeFromProgID("WScript.Shell");
            if (t == null) throw new Exception("Windows không hỗ trợ WScript.Shell.");
            return Activator.CreateInstance(t);
        }

        static object Call(object o, string method, params object[] args)
        {
            return o.GetType().InvokeMember(method, BindingFlags.InvokeMethod, null, o, args);
        }

        static void Set(object o, string prop, object value)
        {
            o.GetType().InvokeMember(prop, BindingFlags.SetProperty, null, o, new[] { value });
        }

        static object Get(object o, string prop)
        {
            return o.GetType().InvokeMember(prop, BindingFlags.GetProperty, null, o, null);
        }

        public static void Create(string lnkPath, string exe)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(lnkPath));
            var shell = Shell();
            var sc = Call(shell, "CreateShortcut", lnkPath);
            Set(sc, "TargetPath", exe);
            Set(sc, "WorkingDirectory", Path.GetDirectoryName(exe));
            Set(sc, "IconLocation", exe + ",0");
            Set(sc, "Description", "Youtube Live Tool - quản lý các luồng live YouTube");
            Call(sc, "Save");
        }

        /// <summary>Shortcut tồn tại và trỏ đúng tới exe này.</summary>
        public static bool PointsTo(string lnkPath, string exe)
        {
            try
            {
                if (!File.Exists(lnkPath)) return false;
                var sc = Call(Shell(), "CreateShortcut", lnkPath);
                return string.Equals(Path.GetFullPath((string)Get(sc, "TargetPath")), Path.GetFullPath(exe), StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        public static void Remove(string lnkPath)
        {
            if (File.Exists(lnkPath)) File.Delete(lnkPath);
        }
    }
}
