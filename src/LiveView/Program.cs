using System;
using System.IO;
using System.Windows.Forms;
using LiveTool.Core;
using LiveTool.Ui;

namespace LiveTool.View
{
    static class Program
    {
        /// <summary>LiveView.exe: cửa sổ riêng của luồng nằm cùng thư mục. Tham số tuỳ chọn: --dir "thư mục luồng".</summary>
        [STAThread]
        static int Main(string[] args)
        {
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            int page = -1;
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == "--dir") dir = args[i + 1];
                if (args[i] == "--page") int.TryParse(args[i + 1], out page);
            }
            var paths = new StreamPaths(dir);
            try { VideoRules.Current = RootSettings.Load(paths.RootDir).Rules; } catch { }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            using (var mutex = InstanceLock.TryAcquire(InstanceLock.ViewName(paths)))
            {
                if (mutex == null)
                {
                    // Cửa sổ của luồng này đã mở: đưa nó lên trước.
                    if (!ProcessUtil.ActivateExisting(Application.ExecutablePath))
                    {
                        // Cửa sổ đang ẩn dưới khay: báo cho nó hiện lại.
                        try { using (var ev = System.Threading.EventWaitHandle.OpenExisting(InstanceLock.ViewName(paths) + ".show")) ev.Set(); } catch { }
                    }
                    return 0;
                }
                var cfg = StreamConfig.Load(paths);
                if (cfg == null)
                {
                    FluentDialog.Error(null, "Không mở được luồng",
                        "Không đọc được config.json trong thư mục:\n" + paths.Dir + "\n\nHãy tạo luồng bằng YoutubeLiveTool.exe (màn chính).");
                    return 1;
                }
                Application.ThreadException += (s, e) =>
                {
                    try { new RotatingLog(paths.LogsDir, "view").Error(e.Exception.ToString()); } catch { }
                    FluentDialog.Error(null, "Lỗi", e.Exception.Message + "\n\nLuồng vẫn chạy nền bình thường. Chi tiết trong logs\\view-*.log.");
                };
                Application.Run(new ViewForm(paths, cfg, page));
                return 0;
            }
        }
    }
}
