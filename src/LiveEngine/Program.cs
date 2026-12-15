using System;
using System.Diagnostics;
using System.IO;
using LiveTool.Core;

namespace LiveTool.Engine
{
    static class Program
    {
        /// <summary>
        /// LiveEngine.exe (x86 siêu nhẹ) chạy ẩn, giám sát ffmpeg cho một thư mục luồng.
        /// Tham số: --dir "đường dẫn thư mục luồng".
        /// </summary>
        [STAThread]
        static int Main(string[] args)
        {
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i] == "--dir") dir = args[i + 1];

            var paths = new StreamPaths(dir, AppDomain.CurrentDomain.BaseDirectory);
            try { paths.EnsureDirs(); } catch { }
            var log = new RotatingLog(paths.LogsDir, "engine");

            using (var mutex = InstanceLock.TryAcquire(InstanceLock.EngineName(paths)))
            {
                if (mutex == null) return 0;
                try
                {
                    Directory.SetCurrentDirectory(paths.Dir);
                    try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.AboveNormal; } catch { }
                    AppDomain.CurrentDomain.UnhandledException += (s, e) =>
                        log.Error("Lỗi không xử lý: " + e.ExceptionObject);
                    new Engine(paths, log).Run();
                    return 0;
                }
                catch (Exception ex)
                {
                    log.Error("Engine dừng vì lỗi: " + ex);
                    return 1;
                }
                finally
                {
                    try { mutex.ReleaseMutex(); } catch { }
                }
            }
        }
    }
}
