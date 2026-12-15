using System;
using System.IO;
using System.Windows.Forms;
using LiveTool.Core;
using LiveTool.Ui;

namespace LiveTool.Uninstall
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            string appDir = Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/'));
            string dataArg = null;
            bool silent = false;
            bool deleteData = false;
            bool unregister = true;

            for (int i = 0; i < args.Length; i++)
            {
                var a = args[i];
                if (a == "--silent") silent = true;
                else if (a == "--delete-data") deleteData = true;
                else if (a == "--no-register") unregister = false;
                else if (a == "--app" && i + 1 < args.Length) appDir = NormalizeArgPath(args[++i]);
                else if (a == "--data" && i + 1 < args.Length) dataArg = args[++i];
            }

            if (silent)
            {
                try
                {
                    var sum = UninstallerEngine.Inspect(appDir, dataArg);
                    UninstallerEngine.Execute(sum.AppDir, sum.DataDir, deleteData, unregister, true, null);
                    return 0;
                }
                catch
                {
                    return 1;
                }
            }

            using (var m = InstanceLock.TryAcquire("LiveTool.Uninstall"))
            {
                if (m == null) { ProcessUtil.ActivateExisting(Application.ExecutablePath); return 0; }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                var summary = UninstallerEngine.Inspect(appDir, dataArg);
                using (var form = new UninstallForm(summary))
                {
                    Application.Run(form);
                    if (form.CompletedResult != null && form.CompletedResult.NeedsSelfDelete)
                        UninstallerEngine.ScheduleSelfDelete(form.CompletedResult.SelfDeleteExePath, form.CompletedResult.SelfDeleteAppDir);
                }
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
