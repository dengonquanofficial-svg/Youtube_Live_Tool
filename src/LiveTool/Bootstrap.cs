using System;
using System.IO;
using System.Reflection;

namespace LiveTool.Manager
{
    static class AppMode
    {
        public static bool IsPreview
        {
            get
            {
                try
                {
                    var name = Path.GetFileNameWithoutExtension(System.Windows.Forms.Application.ExecutablePath);
                    if (name.IndexOf("preview", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                    foreach (var a in Environment.GetCommandLineArgs())
                        if (string.Equals(a, "--preview", StringComparison.OrdinalIgnoreCase)) return true;
                }
                catch { }
                return false;
            }
        }
    }

    /// <summary>Tạo/xoá shortcut (.lnk) qua WScript.Shell, có sẵn từ Windows 7.</summary>
    public static class Shortcuts
    {
        public static string AppTitle { get { return "Youtube Live Tool" + (AppMode.IsPreview ? " Preview" : ""); } }
        public static string Name { get { return AppTitle + ".lnk"; } }

        public static string DesktopPath { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Name); } }
        public static string StartMenuDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppTitle); } }
        public static string StartMenuPath { get { return Path.Combine(StartMenuDir, Name); } }
        public static string StartMenuUninstallPath { get { return Path.Combine(StartMenuDir, "Gỡ cài đặt " + AppTitle + ".lnk"); } }
        public static string LegacyStartMenuPath { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Name); } }
        public static string LegacyStartMenuUninstallPath { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Gỡ Youtube Live Tool.lnk"); } }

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

        public static void Create(string lnkPath, string exe, string args = null, string description = null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(lnkPath));
            var shell = Shell();
            var sc = Call(shell, "CreateShortcut", lnkPath);
            Set(sc, "TargetPath", exe);
            if (!string.IsNullOrEmpty(args)) Set(sc, "Arguments", args);
            Set(sc, "WorkingDirectory", Path.GetDirectoryName(exe));
            Set(sc, "IconLocation", exe + ",0");
            Set(sc, "Description", string.IsNullOrEmpty(description) ? "Youtube Live Tool - quản lý các luồng live YouTube" : description);
            Call(sc, "Save");
        }

        public static string GetTarget(string lnkPath)
        {
            try
            {
                if (string.IsNullOrEmpty(lnkPath) || !File.Exists(lnkPath)) return null;
                var sc = Call(Shell(), "CreateShortcut", lnkPath);
                var target = Get(sc, "TargetPath") as string;
                if (string.IsNullOrEmpty(target)) return null;
                return Path.GetFullPath(target);
            }
            catch { return null; }
        }

        public static bool PointsTo(string lnkPath, string exe)
        {
            var target = GetTarget(lnkPath);
            if (string.IsNullOrEmpty(target)) return false;
            try
            {
                return string.Equals(target, Path.GetFullPath(exe), StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        public static void Remove(string lnkPath)
        {
            if (File.Exists(lnkPath)) File.Delete(lnkPath);
        }

        public static void RemoveStartMenuFolderIfEmpty()
        {
            try
            {
                if (Directory.Exists(StartMenuDir) && Directory.GetFileSystemEntries(StartMenuDir).Length == 0)
                    Directory.Delete(StartMenuDir, false);
            }
            catch { }
        }
    }
}
