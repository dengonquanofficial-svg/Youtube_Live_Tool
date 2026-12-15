using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace LiveTool.Core
{
    /// <summary>Đường dẫn chuẩn của một thư mục luồng: &lt;DataDir&gt;\streams\&lt;tên&gt;\</summary>
    public sealed class StreamPaths
    {
        public const string EngineExeName = "LiveEngine.exe";
        public const string WatchdogExeName = "LiveWatchdog.exe";
        public const string ToolExeName = "YoutubeLiveTool.exe";
        public const string UninstallExeName = "Uninstall.exe";

        public string Dir { get; private set; }
        public string AppDir { get; private set; }

        public StreamPaths(string dir, string appDir = null)
        {
            Dir = Path.GetFullPath(dir.TrimEnd('\\', '/'));
            if (!string.IsNullOrWhiteSpace(appDir))
                AppDir = Path.GetFullPath(appDir.TrimEnd('\\', '/'));
            else
                AppDir = Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/'));
        }

        public string Name { get { return Path.GetFileName(Dir); } }
        public string ConfigFile { get { return Path.Combine(Dir, "config.json"); } }
        public string VideosDir { get { return Path.Combine(Dir, "videos"); } }
        public string LogsDir { get { return Path.Combine(Dir, "logs"); } }
        public string StateDir { get { return Path.Combine(Dir, "state"); } }
        public string StatusFile { get { return Path.Combine(StateDir, "status.json"); } }
        public string CommandFile { get { return Path.Combine(StateDir, "command"); } }
        public string FfmpegPidFile { get { return Path.Combine(StateDir, "ffmpeg.pid"); } }
        public string PlaylistFile { get { return Path.Combine(StateDir, "playlist.ffconcat"); } }
        public string ForceStopFile { get { return Path.Combine(StateDir, "force-stop"); } }

        /// <summary>Thư mục dữ liệu gốc (&lt;DataDir&gt; = ..\..).</summary>
        public string RootDir
        {
            get
            {
                var streams = Path.GetDirectoryName(Dir);
                return streams == null ? Dir : (Path.GetDirectoryName(streams) ?? streams);
            }
        }

        public string DataDir { get { return RootDir; } }

        public string EngineExe
        {
            get
            {
                var shared = Path.Combine(AppDir, EngineExeName);
                if (File.Exists(shared)) return shared;
                var local = Path.Combine(Dir, EngineExeName);
                return File.Exists(local) ? local : shared;
            }
        }

        public string FfmpegExe
        {
            get
            {
                var shared = Path.Combine(AppDir, "ffmpeg.exe");
                if (File.Exists(shared)) return shared;
                var legacyBin = Path.Combine(RootPaths.BinDirOf(DataDir), "ffmpeg.exe");
                if (File.Exists(legacyBin)) return legacyBin;
                var local = Path.Combine(Dir, "ffmpeg.exe");
                return File.Exists(local) ? local : shared;
            }
        }

        public string VideoPath(string fileName)
        {
            return Path.Combine(VideosDir, fileName);
        }

        public void EnsureDirs()
        {
            Directory.CreateDirectory(VideosDir);
            Directory.CreateDirectory(LogsDir);
            Directory.CreateDirectory(StateDir);
        }

        /// <summary>Khoá định danh duy nhất cho thư mục (dùng đặt tên mutex).</summary>
        public string Key { get { return HashOf(Dir); } }

        public static string HashOf(string path)
        {
            using (var sha = SHA1.Create())
            {
                var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes((path ?? "").ToLowerInvariant()));
                var sb = new StringBuilder();
                for (int i = 0; i < 8; i++) sb.Append(bytes[i].ToString("x2"));
                return sb.ToString();
            }
        }
    }

    /// <summary>Đường dẫn ở thư mục dữ liệu (DataDir) và thư mục chương trình (AppDir).</summary>
    public static class RootPaths
    {
        public static string BinDirOf(string root) { return Path.Combine(root, "_bin"); }
        public static string StreamsDirOf(string dataDir) { return Path.Combine(dataDir, "streams"); }
        public static string SettingsFileOf(string dataDir) { return Path.Combine(dataDir, "settings.json"); }
        public static string LogsDirOf(string dataDir) { return Path.Combine(dataDir, "logs"); }
        public static string InstallFileOf(string appDir) { return Path.Combine(appDir, "install.json"); }
        public static string ServiceNameOf(string dataDir) { return "YoutubeLiveTool-" + StreamPaths.HashOf(Path.GetFullPath((dataDir ?? "").TrimEnd('\\', '/'))); }
    }
}
