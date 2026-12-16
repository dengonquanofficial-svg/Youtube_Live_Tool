using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using LiveTool.Core;
using LiveTool.Ui;

namespace LiveTool.Manager
{
    public sealed class AddStreamDialog : Form
    {
        readonly string _appDir;
        readonly string _dataDir;
        readonly StreamPaths _staging;
        readonly StreamConfig _cfg;
        readonly InputBox _name, _key;
        readonly VideoListEditor _editor;
        readonly ScheduleEditor _schedule;
        bool _done;
        public StreamPaths CreatedStream { get; private set; }

        public AddStreamDialog(string appDir, string dataDir)
        {
            _appDir = appDir;
            _dataDir = dataDir;
            _staging = StreamProvisioner.CreateStaging(appDir, dataDir);
            _cfg = StreamConfig.Load(_staging);

            Theme.ApplyForm(this);
            Text = "Thêm luồng";
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(780, 700);
            MinimumSize = new Size(700, 480);
            ShowIcon = false;
            ShowInTaskbar = false;
            MinimizeBox = false;

            var footer = new Panel { Dock = DockStyle.Bottom, Height = 54, BackColor = Theme.Card, Padding = new Padding(18, 12, 18, 12) };
            footer.Paint += (s, e) => { using (var p = new Pen(Theme.CardBorder)) e.Graphics.DrawLine(p, 0, 0, footer.Width, 0); };
            var create = new FluentButton("Tạo luồng", ButtonKind.Primary) { Width = 110 };
            var cancel = new FluentButton("Huỷ", ButtonKind.Secondary);
            create.Click += (s, e) => Create();
            cancel.Click += (s, e) => Close();
            UiKit.Hint(create, "Tạo luồng và kích hoạt theo lịch (giờ VN UTC+7): Chạy ngay thì phát luôn, Lên lịch thì tự phát khi tới giờ.");
            var right = UiKit.ButtonRow(true, create, cancel);
            right.Dock = DockStyle.Right;
            footer.Controls.Add(right);

            var host = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Window };
            Controls.Add(host);
            Controls.Add(footer);
            Panel scroller;
            var page = UiKit.ScrollPage(host, out scroller);

            var info = page.Add(new CardPanel());
            _name = UiKit.TextBox("", 340);
            info.Add(new SettingRow("Tên luồng", "Dùng làm tên thư mục trong streams\\, ví dụ: Kenh-Nhac-1. Không dùng \\ / : * ? \" < > |", _name, 340));
            _key = UiKit.TextBox("", 270);
            _key.Password = true;
            var show = new FluentButton("Hiện", ButtonKind.Secondary);
            show.Width = Math.Max(62, show.Width);
            show.Click += (s, e) => { _key.Password = !_key.Password; show.Text = _key.Password ? "Hiện" : "Ẩn"; };
            var keyBox = new Panel { Width = 340, Height = _key.Height, BackColor = Theme.Card };
            keyBox.Controls.Add(_key);
            keyBox.Controls.Add(show);
            keyBox.Layout += (s, e) =>
            {
                int gap = Theme.Scale(keyBox, 8);
                int btnW = show.Width;
                int boxW = Math.Max(Theme.Scale(keyBox, 100), keyBox.ClientSize.Width - btnW - gap);
                _key.SetBounds(0, 0, boxW, keyBox.ClientSize.Height);
                show.SetBounds(keyBox.ClientSize.Width - btnW, 0, btnW, keyBox.ClientSize.Height);
            };
            const string keyHint = "Lấy trong YouTube Studio → Phát trực tiếp. Mỗi luồng chạy song song PHẢI dùng một Stream Key riêng trong YouTube Studio; dùng trùng key sẽ khiến 2 luồng đá nhau. Key được mã hoá khi lưu.";
            UiKit.Hint(_key, keyHint);
            info.Add(new SettingRow("Stream key", keyHint, keyBox, 340));

            page.Add(UiKit.Heading("Lịch phát (Giờ Việt Nam UTC+7)", null));
            _schedule = page.Add(new ScheduleEditor(_cfg.Schedule));
            page.Add(UiKit.Heading("Video", null));
            _editor = page.Add(new VideoListEditor(_staging, _cfg));
            _editor.DeferMove = true;
            _editor.Changed += (s, e) => { _cfg.Save(_staging); _editor.CommitDeletes(); };

            AcceptButton = null;
            Shown += (s, e) => _name.Focus();
        }

        void Create()
        {
            var name = _name.Text.Trim();
            var key = _key.Text.Trim();
            var err = StreamProvisioner.ValidateName(_dataDir, name)
                ?? StreamProvisioner.ValidateDisplayName(_appDir, _dataDir, null, name);
            if (err != null) { FluentDialog.Error(this, "Tên luồng chưa hợp lệ", err); _name.Focus(); return; }
            if (key.Length == 0) { FluentDialog.Error(this, "Thiếu stream key", "Hãy nhập stream key."); _key.Focus(); return; }
            if (key.IndexOfAny(new[] { ' ', '\t', '/', '\\', '"' }) >= 0) { FluentDialog.Error(this, "Stream key không hợp lệ", "Key không được chứa dấu cách, / hoặc \\."); return; }
            var dupStream = StreamRepository.FindDuplicateKeyStream(_appDir, _dataDir, key, null);
            if (dupStream != null && !FluentDialog.Confirm(this, "Trùng Stream Key",
                "Stream key này đang được dùng bởi luồng \"" + dupStream + "\".",
                "Mỗi luồng chạy song song phải dùng 1 Stream Key riêng; dùng trùng key sẽ khiến 2 luồng đá nhau ngắt sóng liên tục.",
                "Vẫn tạo", false))
            {
                _key.Focus();
                return;
            }
            if (_cfg.Videos.Count == 0) { FluentDialog.Error(this, "Chưa có video", "Bấm \"+ Thêm video\" hoặc kéo thả file vào danh sách."); return; }
            var missing = _cfg.Videos.FirstOrDefault(v => !File.Exists(_staging.VideoPath(v.File)));
            if (missing != null) { FluentDialog.Error(this, "Thiếu file", "Không thấy " + missing.File + "."); return; }
            var schedErrors = new List<string>();
            var sched = _schedule.Read(schedErrors);
            if (schedErrors.Count > 0) { FluentDialog.Error(this, "Lịch phát chưa hợp lệ", string.Join("\n", schedErrors.ToArray())); return; }
            var bad = _cfg.ActiveVideos().Where(v => v.Critical).ToList();
            if (bad.Count > 0 && !FluentDialog.Confirm(this, "Có video RTMP không nhận",
                bad[0].File + ": " + bad[0].FirstIssue, "Nên bấm Chuẩn hoá trước khi tạo.", "Vẫn tạo", false)) return;
            try
            {
                bool machineScope = false;
                try { machineScope = RootSettings.Load(_dataDir).UseServiceMode; } catch { }
                _cfg.Name = name;
                _cfg.SetStreamKey(key, machineScope);
                _cfg.Schedule = sched;
                _cfg.RunMode = sched.RunModeWhenStarted;
                _cfg.Save(_staging);
                CreatedStream = StreamProvisioner.Promote(_appDir, _dataDir, _staging, name);
                // Chỉ xoá file gốc (nếu nhập theo chế độ Di chuyển) SAU KHI tạo luồng thành công.
                _editor.CommitDeferredMoves();
                _done = true;
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception ex)
            {
                _cfg.RunMode = RunModes.Stopped;
                try { _cfg.Save(_staging); } catch { }
                FluentDialog.Error(this, "Không tạo được luồng", ex.Message);
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_done && _cfg.Videos.Count > 0 && !FluentDialog.Confirm(this, "Bỏ luồng đang tạo?",
                "Các video trong nháp sẽ bị bỏ. File gốc bên ngoài vẫn còn nguyên.", null, "Bỏ luồng này", true))
            {
                e.Cancel = true;
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (!_done) try { Directory.Delete(_staging.Dir, true); } catch { }
            base.OnFormClosed(e);
        }
    }
}
