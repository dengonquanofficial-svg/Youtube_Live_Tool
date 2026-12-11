using System;
using System.IO;
using System.Windows.Forms;
using LiveTool.Core;
using LiveTool.Ui;

namespace LiveTool.Manager
{
    static class Program
    {
        /// <summary>LiveTool.exe: exe tổng. Tham số --ensure-all: chế độ watchdog không giao diện.</summary>
        [STAThread]
        static int Main(string[] args)
        {
            var root = Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\'));
            try { VideoRules.Current = RootSettings.Load(root).Rules; } catch { }
            if (Array.IndexOf(args, "--ensure-all") >= 0)
            {
                // Chế độ watchdog: chỉ bật lại engine đã chết, không giải nén gì, chạy xong thoát.
                try { EnsureAll.Run(root); return 0; } catch { return 1; }
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var m = InstanceLock.TryAcquire(InstanceLock.ToolName + StreamPaths.HashOf(root)))
            {
                if (m == null) { ProcessUtil.ActivateExisting(Application.ExecutablePath); return 0; }

                // Lần đầu (hoặc khi thiếu/cũ): dựng đủ cấu trúc thư mục và giải nén chương trình đi kèm.
                try
                {
                    if (Bootstrap.NeedsWork(root))
                    {
                        System.Collections.Generic.List<string> warnings = null;
                        bool cancelled;
                        var err = ProgressDialog.Run(null, "Chuẩn bị Youtube Live Tool", (dlg, ct) =>
                        {
                            dlg.Report("Đang tạo thư mục tại " + root + "...", -1);
                            warnings = Bootstrap.Run(root, t => dlg.Report(t, -1));
                        }, out cancelled);
                        if (err != null) { FluentDialog.Error(null, "Không chuẩn bị được thư mục", err.Message + "\n\nHãy đặt YoutubeLiveTool.exe ở thư mục có quyền ghi (ví dụ D:\\Live)."); return 1; }
                        else if (warnings != null && warnings.Count > 0) FluentDialog.Error(null, "Cảnh báo", string.Join("\n", warnings.ToArray()));
                    }
                }
                catch (Exception ex)
                {
                    FluentDialog.Error(null, "Không chuẩn bị được thư mục", ex.Message);
                    return 1;
                }
                StreamProvisioner.CleanStaging(root);
                Recovery.RefreshIfMoved(root);
                if (Bootstrap.IsPreview) DemoData.SeedIfNeeded(root);
                Application.ThreadException += (s, e) =>
                {
                    try { new RotatingLog(RootPaths.LogsDirOf(root), "ui").Error(e.Exception.ToString()); } catch { }
                    FluentDialog.Error(null, "Lỗi", e.Exception.Message + "\n\nCác luồng vẫn chạy bình thường. Chi tiết trong logs\\ui-*.log.");
                };
                Application.Run(new MainForm(root));
            }
            return 0;
        }
    }
}
