using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using LiveTool.Core;
using LiveTool.Ui;

namespace LiveTool.Manager
{
    /// <summary>
    /// Màn chính: bảng trạng thái các luồng, thêm luồng, xoá luồng đã dừng, mở cửa sổ từng luồng.
    /// Không có thao tác hàng loạt, không có nút bắt đầu/dừng, không chạy ngầm ở khay.
    /// </summary>
    sealed class MainForm : Form
    {
        readonly string _root;
        readonly StackPanel _page;
        readonly Label _summary;
        readonly CardPanel _binBanner, _recoveryBanner;
        readonly WrapLabel _binText;
        readonly StreamTable _table;
        readonly Timer _timer;
        bool _closingConfirmed;

        public MainForm(string root)
        {
            _root = root;
            Theme.ApplyForm(this);
            Text = Bootstrap.IsPreview ? "Youtube Live Tool · Preview" : "Youtube Live Tool";
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(980, 560);
            MinimumSize = new Size(820, 360);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            Panel scroller;
            var host = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Window };
            Controls.Add(host);
            _page = UiKit.ScrollPage(host, out scroller);

            // ---- Tiêu đề + nút ----
            var head = new Panel { Height = 44, BackColor = Theme.Window };
            var title = new Label { Text = "Luồng live", Font = Theme.Title, AutoSize = true, Location = new Point(0, 0), BackColor = Theme.Window };
            _summary = new Label { Font = Theme.Small, ForeColor = Theme.SubText, AutoSize = true, Location = new Point(1, 25), BackColor = Theme.Window };
            var add = new FluentButton("+ Thêm luồng", ButtonKind.Primary);
            var settings = new FluentButton("Cài đặt chung", ButtonKind.Secondary);
            add.Click += (s, e) => AddStream();
            settings.Click += (s, e) => OpenSettings();
            UiKit.Hint(title, "Màn chính chỉ để xem, thêm và xoá luồng. Bắt đầu, dừng, lịch phát nằm trong cửa sổ riêng của từng luồng. Đóng màn chính không ảnh hưởng luồng đang chạy.");
            var buttons = UiKit.ButtonRow(true, add, settings);
            head.Controls.Add(title);
            head.Controls.Add(_summary);
            head.Controls.Add(buttons);
            head.Layout += (s, e) => buttons.Location = new Point(head.Width - buttons.Width, 6);
            _page.Add(head);

            if (Bootstrap.IsPreview)
            {
                var demo = _page.Add(new CardPanel { FillColor = Theme.Subtle });
                var lbl = demo.Add(UiKit.Desc("Bản preview: dữ liệu mẫu, máy chủ \"demo\" phát thật nhưng không gửi lên YouTube."));
                UiKit.Hint(lbl, "Thao tác giống bản chính. Đổi máy chủ trong Cài đặt chung để phát thật.");
            }

            _binBanner = _page.Add(new CardPanel { FillColor = Theme.ErrorBack, BorderColor = Theme.ErrorBorder });
            _binText = _binBanner.Add(UiKit.Body(""));
            _binText.ForeColor = Theme.Danger;
            _binBanner.Visible = false;

            _recoveryBanner = _page.Add(new CardPanel { FillColor = Theme.WarnBack, BorderColor = Theme.WarnBorder });
            var recRow = new Panel { Height = 28, BackColor = Theme.WarnBack };
            var recText = new Label { Text = "Tự phục hồi đang tắt: VPS khởi động lại thì luồng không tự chạy lại.", AutoSize = true, Location = new Point(0, 6), UseMnemonic = false };
            var enable = new FluentButton("Bật", ButtonKind.Primary);
            enable.Click += (s, e) => EnableRecovery();
            UiKit.Hint(recText, "Task Scheduler kiểm tra mỗi 2 phút và khi đăng nhập Windows: luồng đang Phát hoặc Theo lịch mà engine không chạy sẽ được bật lại. Luồng đã Dừng không bao giờ tự bật.");
            recRow.Controls.Add(recText);
            recRow.Controls.Add(enable);
            recRow.Layout += (s, e) => enable.Location = new Point(recRow.Width - enable.Width, 0);
            _recoveryBanner.Add(recRow);
            _recoveryBanner.Visible = false;

            _table = _page.Add(new StreamTable());
            _table.OpenClicked += OpenView;
            _table.DeleteClicked += DeleteStream;

            _timer = new Timer { Interval = 2000 };
            _timer.Tick += (s, e) => RefreshAll();
            Shown += (s, e) => { RefreshAll(); CheckRecovery(); _timer.Start(); AskShortcutOnce(); };
        }

        public void RefreshAll()
        {
            if (!Visible || WindowState == FormWindowState.Minimized) return;
            var missing = StreamProvisioner.MissingBinaries(_root);
            _binBanner.Visible = missing.Count > 0;
            _binText.Text = "Thiếu file trong _bin: " + string.Join(", ", missing.ToArray()) + ". Mở lại Youtube Live Tool để giải nén lại.";

            var entries = StreamRepository.Scan(_root);
            _table.Update(entries);

            int live = 0, waiting = 0, stopped = 0, problem = 0;
            foreach (var e in entries)
            {
                if (e.Config == null) { problem++; continue; }
                var st = Theme.Resolve(e.Status, e.Config, e.EngineAlive).State;
                if (st == StreamStates.Live) live++;
                else if (st == StreamStates.Waiting) waiting++;
                else if (st == StreamStates.Stopped) stopped++;
                else problem++;
            }
            var parts = new List<string> { entries.Count + " luồng", live + " đang phát" };
            if (waiting > 0) parts.Add(waiting + " chờ lịch");
            if (problem > 0) parts.Add(problem + " cần chú ý");
            parts.Add(stopped + " đã dừng");
            _summary.Text = string.Join(" · ", parts.ToArray());
            _page.PerformLayout();
        }

        /// <summary>X ở màn chính: luôn hỏi lại, nói rõ các luồng vẫn chạy.</summary>
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_closingConfirmed && (e.CloseReason == CloseReason.UserClosing || e.CloseReason == CloseReason.None))
            {
                int running = 0, scheduled = 0;
                foreach (var s in StreamRepository.Scan(_root))
                {
                    if (s.Config == null) continue;
                    if (s.Config.RunMode == RunModes.Running) running++;
                    else if (s.Config.RunMode == RunModes.Scheduled) scheduled++;
                }
                // Không còn luồng nào chạy hay chờ lịch: đóng hẳn, không hỏi.
                if (running + scheduled == 0) { _closingConfirmed = true; base.OnFormClosing(e); return; }
                string msg = (running > 0 ? running + " luồng đang phát" : "") + (running > 0 && scheduled > 0 ? " và " : "") +
                      (scheduled > 0 ? scheduled + " luồng theo lịch" : "") + " vẫn tiếp tục chạy.";
                if (!FluentDialog.Confirm(this, "Đóng màn chính?", msg,
                    "Muốn dừng luồng nào thì dừng trong cửa sổ của luồng đó.", "Đóng", false))
                {
                    e.Cancel = true;
                    return;
                }
                _closingConfirmed = true;
            }
            base.OnFormClosing(e);
        }

        void AskShortcutOnce()
        {
            var s = RootSettings.Load(_root);
            if (s.ShortcutAsked) return;
            s.ShortcutAsked = true;
            try { s.Save(_root); } catch { return; }
            var exe = Application.ExecutablePath;
            if (Shortcuts.PointsTo(Shortcuts.DesktopPath, exe)) return;
            if (!FluentDialog.Confirm(this, "Tạo shortcut trên Desktop?",
                "Để mở nhanh Youtube Live Tool. Đổi lại được trong Cài đặt chung.", null, "Tạo shortcut", false)) return;
            try { Shortcuts.Create(Shortcuts.DesktopPath, exe); }
            catch (Exception ex) { FluentDialog.Error(this, "Không tạo được shortcut", ex.Message); }
        }

        void CheckRecovery()
        {
            bool on;
            try { on = Recovery.IsEnabled(_root); } catch { on = false; }
            _recoveryBanner.Visible = !on;
            _page.PerformLayout();
        }

        void EnableRecovery()
        {
            try
            {
                Recovery.Enable(_root);
                CheckRecovery();
                FluentDialog.Info(this, "Đã bật tự phục hồi", "Kiểm tra mỗi 2 phút và khi đăng nhập Windows.");
            }
            catch (Exception ex) { FluentDialog.Error(this, "Không bật được tự phục hồi", ex.Message); }
        }

        void OpenView(StreamEntry e)
        {
            string err;
            if (!ProcessUtil.OpenView(e.Paths, out err)) FluentDialog.Error(this, "Không mở được cửa sổ luồng", err);
        }

        void AddStream()
        {
            var missing = StreamProvisioner.MissingBinaries(_root);
            if (missing.Count > 0) { FluentDialog.Error(this, "Thiếu file chương trình", "Thư mục _bin thiếu: " + string.Join(", ", missing.ToArray())); return; }
            StreamPaths created = null;
            try
            {
                using (var w = new AddStreamDialog(_root))
                    if (w.ShowDialog(this) == DialogResult.OK) created = w.CreatedStream;
            }
            catch (Exception ex) { FluentDialog.Error(this, "Không thêm được luồng", ex.Message); }
            if (created != null)
            {
                string err;
                if (!ProcessUtil.StartEngine(created, out err)) FluentDialog.Error(this, "Không khởi động được luồng", err);
                if (!ProcessUtil.OpenView(created, out err)) FluentDialog.Error(this, "Không mở được cửa sổ luồng", err);
            }
            RefreshAll();
        }

        void DeleteStream(StreamEntry e)
        {
            var fresh = StreamRepository.Load(e.Paths);
            if (fresh.Config != null && (fresh.Config.RunMode != RunModes.Stopped || fresh.EngineAlive))
            {
                FluentDialog.Info(this, "Chưa thể xoá", "Luồng vẫn đang chạy. Mở cửa sổ luồng và bấm Dừng trước.");
                return;
            }
            int count; long bytes;
            StreamRemover.Summarize(e.Paths, out count, out bytes);
            var name = fresh.Config != null && !string.IsNullOrEmpty(fresh.Config.Name) ? fresh.Config.Name : e.Paths.Name;
            if (!FluentDialog.Confirm(this, "Xoá luồng \"" + name + "\"?",
                "Xoá vĩnh viễn cả thư mục: " + count + " video (" + ProcessUtil.FormatSize(bytes) + "), stream key, cấu hình, lịch và log.",
                "Không thể khôi phục.", "Xoá vĩnh viễn", true)) return;
            try
            {
                List<string> left = null;
                bool cancelled;
                var err = ProgressDialog.Run(this, "Đang xoá luồng", (dlg, ct) =>
                {
                    dlg.Report("Đang xoá " + name + "...", -1);
                    left = StreamRemover.Delete(e.Paths);
                }, out cancelled);
                if (err != null) throw err;
                if (left != null && left.Count > 0)
                    FluentDialog.Error(this, "Xoá dở", "Không xoá được " + left.Count + " file (đang được chương trình khác mở):\n" +
                        string.Join("\n", left.Take(6).ToArray()) + (left.Count > 6 ? "\n..." : "") + "\n\nĐóng chương trình đó rồi bấm Xoá lần nữa.");
            }
            catch (Exception ex) { FluentDialog.Error(this, "Không xoá được luồng", ex.Message); }
            RefreshAll();
        }

        void OpenSettings()
        {
            using (var f = new GlobalSettingsForm(_root)) f.ShowDialog(this);
            CheckRecovery();
            RefreshAll();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _timer.Stop();
            base.OnFormClosed(e);
        }
    }
}
