using System;
using System.ServiceProcess;
using LiveTool.Core;

namespace LiveTool.Watchdog
{
    static class Program
    {
        static int Main(string[] args)
        {
            var appDir = AppDomain.CurrentDomain.BaseDirectory;
            string dataArg = null;
            string ownerArg = null;
            bool modeService = false;
            bool modeInstallSvc = false;
            bool modeUninstallSvc = false;

            for (int i = 0; i < args.Length; i++)
            {
                var a = args[i];
                if (a == "--service") modeService = true;
                else if (a == "--install-service") modeInstallSvc = true;
                else if (a == "--uninstall-service") modeUninstallSvc = true;
                else if (a == "--data" && i + 1 < args.Length) dataArg = args[++i];
                else if (a == "--owner" && i + 1 < args.Length) ownerArg = args[++i];
            }

            var dataDir = WatchdogCore.ResolveDataDir(appDir, dataArg);

            try
            {
                if (modeService)
                {
                    ServiceBase.Run(new WatchdogService(appDir, dataDir));
                    return 0;
                }
                if (modeInstallSvc)
                {
                    WatchdogCore.InstallService(appDir, dataDir, ownerArg);
                    return 0;
                }
                if (modeUninstallSvc)
                {
                    WatchdogCore.UninstallService(dataDir);
                    return 0;
                }

                // Mặc định: --ensure-all
                WatchdogCore.EnsureAll(appDir, dataDir);
                return 0;
            }
            catch (Exception ex)
            {
                try { new RotatingLog(RootPaths.LogsDirOf(dataDir), "watchdog").Error(ex.ToString()); } catch { }
                return 1;
            }
        }
    }
}
