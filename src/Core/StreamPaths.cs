using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace LiveTool.Core
{
    /// <summary>Đường dẫn chuẩn của một thư mục luồng: root\streams\&lt;tên&gt;\</summary>
    public sealed class StreamPaths
    {
        public const string EngineExeName = "LiveEngine.exe";
        public const string ViewExeName = "LiveView.exe";
        public const string ToolExeName = "YoutubeLiveTool.exe";

        public string Dir { get; private set; }

        public StreamPaths(string dir)
        {
            Dir = Path.GetFullPath(dir.TrimEnd('\\', '/'));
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
        public string EngineExe { get { return Path.Combine(Dir, EngineExeName); } }
        public string ViewExe { get { return Path.Combine(Dir, ViewExeName); } }

        /// <summary>Thư mục gốc chứa LiveTool.exe (= ..\..).</summary>
        public string RootDir
        {
            get
            {
                var streams = Path.GetDirectoryName(Dir);
                return streams == null ? Dir : (Path.GetDirectoryName(streams) ?? streams);
            }
        }

        public string FfmpegExe { get { return ResolveTool("ffmpeg.exe"); } }
        public string FfprobeExe { get { return ResolveTool("ffprobe.exe"); } }

        string ResolveTool(string exe)
        {
            var local = Path.Combine(Dir, exe);
            if (File.Exists(local)) return local;
            var shared = Path.Combine(RootPaths.BinDirOf(RootDir), exe);
            return shared;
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
                var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(path.ToLowerInvariant()));
                var sb = new StringBuilder();
                for (int i = 0; i < 8; i++) sb.Append(bytes[i].ToString("x2"));
                return sb.ToString();
            }
        }
    }

    /// <summary>Đường dẫn ở thư mục gốc (nơi đặt LiveTool.exe).</summary>
    public static class RootPaths
    {
        public static string BinDirOf(string root) { return Path.Combine(root, "_bin"); }
        public static string StreamsDirOf(string root) { return Path.Combine(root, "streams"); }
        public static string SettingsFileOf(string root) { return Path.Combine(root, "settings.json"); }
        public static string LogsDirOf(string root) { return Path.Combine(root, "logs"); }
    }
}
