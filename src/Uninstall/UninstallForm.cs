using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using LiveTool.Core;
using LiveTool.Ui;

namespace LiveTool.Uninstall
{
    public sealed class UninstallForm : Form
    {
        readonly UninstallSummary _sum;
        readonly FlatCheck _deleteData;
        public UninstallResult CompletedResult { get; private set; }

        public UninstallForm(UninstallSummary sum)
        {
            _sum = sum;
            Theme.ApplyForm(this);
            Text = "Gỡ cài đặt Youtube Live Tool";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(540, 340);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            var footer = new Panel { Dock = DockStyle.Bottom, Height = 56, BackColor = Theme.Card, Padding = new Padding(18, 12, 18, 12) };
            footer.Paint += (s, e) => { using (var p = new Pen(Theme.CardBorder)) e.Graphics.DrawLine(p, 0, 0, footer.Width, 0); };
            var uninstallBtn = new FluentButton("Gỡ cài đặt", ButtonKind.Danger) { Width = 120 };
            var cancelBtn = new FluentButton("Huỷ", ButtonKind.Secondary) { DialogResult = DialogResult.Cancel };
            uninstallBtn.Click += (s, e) => RunUninstall();
            var btns = UiKit.ButtonRow(true, uninstallBtn, cancelBtn);
            btns.Dock = DockStyle.Right;
            footer.Controls.Add(btns);
            CancelButton = cancelBtn;

            var host = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Window };
            Controls.Add(host);
            Controls.Add(footer);
            Panel scroller;
            var page = UiKit.ScrollPage(host, out scroller);

            page.Add(UiKit.Title("Gỡ cài đặt Youtube Live Tool"));
            page.Add(UiKit.Desc("Thao tác này sẽ dừng mọi luồng đang phát, gỡ tác vụ tự phục hồi/Service và xoá thư mục chương trình."));

            var card = page.Add(new CardPanel());
            card.Add(UiKit.Body("Thư mục chương trình sẽ bị xoá:"));
            card.Add(UiKit.Desc(_sum.AppDir));

            if (!string.IsNullOrEmpty(_sum.DataDir))
            {
                card.Add(new Panel { Height = 4, BackColor = Theme.Card });
                card.Add(UiKit.Body("Thư mục dữ liệu hiện có:"));
                card.Add(UiKit.Desc(_sum.DataDir));
                card.Add(UiKit.Desc(_sum.StreamCount + " luồng (" + _sum.RunningCount + " đang chạy), " +
                                    _sum.VideoCount + " video (" + ProcessUtil.FormatSize(_sum.TotalDataBytes) + ")."));
            }

            _deleteData = page.Add(new FlatCheck(
                string.IsNullOrEmpty(_sum.DataDir)
                    ? "Xoá toàn bộ thư mục dữ liệu đã tạo"
                    : "Xoá toàn bộ thư mục dữ liệu đã tạo (" + _sum.DataDir + ")")
            {
                Checked = false,
                Enabled = !string.IsNullOrEmpty(_sum.DataDir)
            });

            var warn = page.Add(UiKit.Desc("Nếu không tick, toàn bộ video, cấu hình luồng và log được giữ nguyên để dùng lại khi cài lại."));
            _deleteData.CheckedChanged += (s, e) =>
            {
                if (_deleteData.Checked)
                {
                    warn.Text = "CẢNH BÁO: Toàn bộ video, stream key, cấu hình và log trong thư mục dữ liệu sẽ bị xoá vĩnh viễn!";
                    warn.ForeColor = Theme.Danger;
                }
                else
                {
                    warn.Text = "Nếu không tick, toàn bộ video, cấu hình luồng và log được giữ nguyên để dùng lại khi cài lại.";
                    warn.ForeColor = Theme.SubText;
                }
            };

            Shown += (s, e) => cancelBtn.Focus();
        }

        void RunUninstall()
        {
            bool delData = _deleteData.Checked;
            string extra = delData ? "Thư mục dữ liệu (" + _sum.DataDir + ") CŨNG SẼ BỊ XOÁ VĨNH VIỄN!" : "Thư mục dữ liệu được giữ nguyên.";
            if (!FluentDialog.Confirm(this, "Xác nhận gỡ Youtube Live Tool?",
                _sum.RunningCount > 0 ? "Sẽ dừng " + _sum.RunningCount + " luồng đang chạy và gỡ chương trình." : "Gỡ bỏ Youtube Live Tool khỏi máy.",
                extra, "Gỡ ngay", true)) return;

            bool cancelled;
            UninstallResult res = null;
            var err = ProgressDialog.Run(this, "Đang gỡ cài đặt", (dlg, ct) =>
            {
                res = UninstallerEngine.Execute(_sum.AppDir, _sum.DataDir, delData, true, false, t => dlg.Report(t, -1));
            }, out cancelled, false);

            if (err != null)
            {
                FluentDialog.Error(this, "Gỡ cài đặt gặp lỗi", err.Message);
                return;
            }
            CompletedResult = res;
            if (res != null && res.LockedDataFiles.Count > 0)
            {
                FluentDialog.Error(this, "Đã gỡ chương trình (còn file dữ liệu bị khoá)",
                    "Chương trình đã được gỡ, nhưng còn " + res.LockedDataFiles.Count + " mục trong thư mục dữ liệu chưa xoá được (đang bị chương trình khác mở):\n" +
                    string.Join("\n", res.LockedDataFiles.Take(6).ToArray()) + (res.LockedDataFiles.Count > 6 ? "\n..." : "") +
                    "\n\nHãy đóng chương trình đang giữ file rồi xoá thủ công thư mục:\n" + _sum.DataDir);
            }
            else
            {
                FluentDialog.Info(this, "Đã gỡ cài đặt", "Youtube Live Tool đã được gỡ hoàn toàn.");
            }
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
