using System;
using System.IO;
using System.Windows.Forms;
using LiveTool.Core;
using LiveTool.Ui;

namespace LiveTool.Setup
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            bool silent = false;
            string appDir = InstallConfig.DefaultAppDir;
            string dataDir = null;
            bool launch = true;
            bool shortcuts = true;
            bool register = true;

            for (int i = 0; i < args.Length; i++)
            {
                var a = args[i];
                if (a == "--silent") silent = true;
                else if (a == "--no-launch") launch = false;
                else if (a == "--no-shortcuts") shortcuts = false;
                else if (a == "--no-register") register = false;
                else if (a == "--app" && i + 1 < args.Length) appDir = NormalizeArgPath(args[++i]);
                else if (a == "--data" && i + 1 < args.Length) dataDir = NormalizeArgPath(args[++i]);
            }

            if (silent)
            {
                try
                {
                    var existing = InstallerEngine.DetectExisting(appDir);
                    if (string.IsNullOrWhiteSpace(dataDir))
                    {
                        if (existing != null && !string.IsNullOrWhiteSpace(existing.DataDir))
                            dataDir = existing.DataDir;
                        else
                        {
                            var legacy = InstallerEngine.DetectLegacyV1(AppDomain.CurrentDomain.BaseDirectory, appDir);
                            if (legacy != null && !string.IsNullOrWhiteSpace(legacy.DataDir))
                                dataDir = legacy.DataDir;
                            else
                            {
                                string w;
                                dataDir = DriveSelector.SuggestDataDir(out w);
                            }
                        }
                    }
                    InstallerEngine.InstallOrUpgrade(new InstallOptions
                    {
                        AppDir = appDir,
                        DataDir = dataDir,
                        LaunchAfter = launch,
                        CreateDesktopShortcut = shortcuts,
                        CreateStartMenuShortcut = shortcuts,
                        RegisterWindows = register,
                        EnableWatchdog = register
                    }, null);
                    return 0;
                }
                catch
                {
                    return 1;
                }
            }

            using (var m = InstanceLock.TryAcquire("LiveTool.Setup"))
            {
                if (m == null) { ProcessUtil.ActivateExisting(Application.ExecutablePath); return 0; }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new SetupForm());
            }
            return 0;
        }

        static string NormalizeArgPath(string raw)
        {
            var p = (raw ?? "").Trim();
            if (p.Length == 0) return "";
            var t = p.TrimEnd('\\', '/');
            if (t.Length == 2 && char.IsLetter(t[0]) && t[1] == ':') return t + "\\";
            return Path.GetFullPath(t.Length > 0 ? t : p).TrimEnd('\\', '/');
        }
    }
}
