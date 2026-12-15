using System;
using System.IO;
using System.Windows.Forms;
using LiveTool.Core;
using LiveTool.Ui;

namespace LiveTool.Manager
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            var appDir = Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/'));
            string dataArg = null;
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i] == "--data") dataArg = args[i + 1];

            string dataDir = dataArg;
            if (string.IsNullOrWhiteSpace(dataDir))
            {
                var ic = InstallConfig.Load(appDir);
                if (ic != null && !string.IsNullOrWhiteSpace(ic.DataDir)) dataDir = ic.DataDir;
            }
            if (string.IsNullOrWhiteSpace(dataDir)) dataDir = appDir;
            dataDir = Path.GetFullPath(dataDir.TrimEnd('\\', '/'));

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            ProcessUtil.CleanOldBinaries(appDir);

            using (var m = InstanceLock.TryAcquire(InstanceLock.ToolName + StreamPaths.HashOf(dataDir)))
            {
                if (m == null)
                {
                    if (!InstanceLock.SignalMainShow(dataDir))
                        ProcessUtil.ActivateExisting(Application.ExecutablePath);
                    return 0;
                }

                try
                {
                    Directory.CreateDirectory(RootPaths.StreamsDirOf(dataDir));
                    Directory.CreateDirectory(RootPaths.LogsDirOf(dataDir));
                    if (!File.Exists(RootPaths.SettingsFileOf(dataDir)))
                    {
                        var rs = RootSettings.Load(dataDir);
                        if (AppMode.IsPreview) rs.Server = StreamConfig.DemoServer;
                        rs.Save(dataDir);
                    }
                    VideoRules.Current = RootSettings.Load(dataDir).Rules;
                }
                catch (Exception ex)
                {
                    FluentDialog.Error(null, "Không mở được thư mục dữ liệu", ex.Message + "\n\nThư mục dữ liệu: " + dataDir);
                    return 1;
                }

                StreamProvisioner.CleanStaging(dataDir);
                Recovery.RefreshIfMoved(appDir, dataDir);
                if (AppMode.IsPreview) DemoData.SeedIfNeeded(appDir, dataDir);

                Application.ThreadException += (s, e) =>
                {
                    try { new RotatingLog(RootPaths.LogsDirOf(dataDir), "ui").Error(e.Exception.ToString()); } catch { }
                    FluentDialog.Error(null, "Lỗi", e.Exception.Message + "\n\nCác luồng vẫn chạy bình thường. Chi tiết trong logs\\ui-*.log.");
                };
                using (var appCtx = new LiveToolAppContext(appDir, dataDir))
                    Application.Run(appCtx);
            }
            return 0;
        }
    }
}
