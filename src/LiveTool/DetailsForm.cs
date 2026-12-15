using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using LiveTool.Core;
using LiveTool.Ui;

namespace LiveTool.Manager
{
    /// <summary>Cửa sổ Chi tiết của luồng: Video, Lịch phát (UTC+7), Stream key, Nhật ký.</summary>
    public sealed class DetailsForm : Form
    {
        readonly StreamPopupForm _f;
        readonly Panel _content;
        readonly List<NavItem> _nav = new List<NavItem>();
        readonly List<Control> _pages = new List<Control>();
        readonly Timer _logTimer;
        readonly SchedulePage _schedulePage;
        readonly KeyPage _keyPage;
        VideoListEditor _videoEditor;
        CardPanel _applyBanner;
        TextBox _logBox;
        int _logPage;

        public DetailsForm(StreamPopupForm f)
        {
            _f = f;
            Theme.ApplyForm(this);
            Text = (string.IsNullOrEmpty(f.Cfg.Name) ? f.P.Name : f.Cfg.Name) + " · Chi tiết";
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(860, 560);
            MinimumSize = new Size(720, 420);
            ShowIcon = false;

            var nav = new StackPanel { Dock = DockStyle.Left, Width = 160, Padding = new Padding(8, 12, 8, 8), Spacing = 2, BackColor = Theme.Window, AutoHeight = false };
            nav.Paint += (s, e) => { using (var p = new Pen(Theme.CardBorder)) e.Graphics.DrawLine(p, nav.Width - 1, 0, nav.Width - 1, nav.Height); };
            _content = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Window };
            Controls.Add(_content);
            Controls.Add(nav);

            AddPage(nav, "Video", BuildVideos());
            _schedulePage = new SchedulePage(f);
            AddPage(nav, "Lịch phát", _schedulePage);
            _keyPage = new KeyPage(f);
            AddPage(nav, "Stream key", _keyPage);
            _logPage = _pages.Count;
            AddPage(nav, "Nhật ký", BuildLogs());

            var folder = new NavItem("Thư mục luồng ↗");
            folder.Click += (s, e) => StreamPopupForm.OpenFolder(f.P.Dir);
            UiKit.Hint(folder, f.P.Dir);
            nav.Add(new Panel { Height = 8, BackColor = Theme.Window });
            nav.Add(folder);

            _logTimer = new Timer { Interval = 3000 };
            _logTimer.Tick += (s, e) => { if (_pages[_logPage].Visible) RefreshLogs(false); };
            _logTimer.Start();
            RetryPendingDeletes();
        }

        void AddPage(StackPanel nav, string title, Control page)
        {
            int idx = _pages.Count;
            var item = new NavItem(title);
            item.Click += (s, e) => SelectPage(idx);
            nav.Add(item);
            _nav.Add(item);
            page.Dock = DockStyle.Fill;
            page.Visible = false;
            _content.Controls.Add(page);
            _pages.Add(page);
        }

        public void SelectPage(int idx)
        {
            if (idx < 0 || idx >= _pages.Count) idx = 0;
            for (int i = 0; i < _pages.Count; i++)
            {
                _nav[i].Selected = i == idx;
                _pages[i].Visible = i == idx;
            }
            if (idx == _logPage) RefreshLogs(true);
        }

        public void RefreshStatus(bool alive)
        {
            if (_applyBanner != null) _applyBanner.Visible = alive && _f.Cfg.RunMode != RunModes.Stopped;
            if (_schedulePage != null && _schedulePage.Visible) _schedulePage.UpdateCurrent();
            if (_keyPage != null && _keyPage.Visible) _keyPage.RefreshServer();
        }

        Control BuildVideos()
        {
            var host = new Panel { BackColor = Theme.Window };
            Panel scroller;
            var page = UiKit.ScrollPage(host, out scroller);
            _applyBanner = page.Add(new CardPanel { FillColor = Theme.Subtle });
            var row = new Panel { Height = 28, BackColor = Theme.Subtle };
            var text = new Label { Text = "Luồng đang chạy: thay đổi có hiệu lực ở lần chạy lại ffmpeg.", AutoSize = true, Location = new Point(0, 6), UseMnemonic = false };
            var apply = new FluentButton("Áp dụng ngay", ButtonKind.Primary);
            UiKit.Hint(apply, "Khởi động lại ffmpeg với danh sách mới. Luồng gián đoạn khoảng 5 giây.");
            apply.Click += (s, e) =>
            {
                var problem = _f.ReadinessProblem();
                if (problem != null) { FluentDialog.Error(this, "Chưa thể áp dụng", problem); return; }
                if (!_f.ConfirmBadVideos()) return;
                _f.RequestRestart();
                FluentDialog.Info(this, "Đã gửi yêu cầu", "ffmpeg sẽ khởi động lại trong vài giây.");
            };
            row.Controls.Add(text);
            row.Controls.Add(apply);
            row.Layout += (s, e) => apply.Location = new Point(row.Width - apply.Width, 0);
            _applyBanner.Add(row);
            _applyBanner.Visible = false;

            _videoEditor = page.Add(new VideoListEditor(_f.P, _f.Cfg));
            _videoEditor.BusyChanged += busy => _f.SetNormalizing(busy);
            _videoEditor.Changed += (s, e) =>
            {
                _f.SaveConfig(true);
                _videoEditor.CommitDeletes();
                SavePendingDeletes();
                _f.RefreshImmediate();
            };
            return host;
        }

        string PendingDeleteFile { get { return Path.Combine(_f.P.StateDir, "pending-delete.txt"); } }

        void SavePendingDeletes()
        {
            try
            {
                if (_videoEditor.PendingDeletes.Count == 0) { if (File.Exists(PendingDeleteFile)) File.Delete(PendingDeleteFile); return; }
                File.WriteAllLines(PendingDeleteFile, _videoEditor.PendingDeletes.ToArray());
            }
            catch { }
        }

        void RetryPendingDeletes()
        {
            try
            {
                if (!File.Exists(PendingDeleteFile)) return;
                foreach (var f in File.ReadAllLines(PendingDeleteFile))
                    if (!string.IsNullOrWhiteSpace(f) && !_videoEditor.PendingDeletes.Contains(f)) _videoEditor.PendingDeletes.Add(f.Trim());
                _videoEditor.CommitDeletes();
                SavePendingDeletes();
            }
            catch { }
        }

        Control BuildLogs()
        {
            var host = new Panel { BackColor = Theme.Window, Padding = new Padding(18, 12, 18, 12) };
            _logBox = new TextBox
            {
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false,
                Font = Theme.Mono, BackColor = Color.White, BorderStyle = BorderStyle.None
            };
            var frame = new Frame(_logBox, 100) { Dock = DockStyle.Fill, Padding = new Padding(8, 6, 2, 2) };
            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 38, Padding = new Padding(0, 8, 0, 0) };
            var open = new FluentButton("Thư mục log", ButtonKind.Secondary);
            open.Click += (s, e) => StreamPopupForm.OpenFolder(_f.P.LogsDir);
            int keepDays = 7;
            try { keepDays = RootSettings.Load(_f.P.DataDir).LogKeepDays; } catch { }
            UiKit.Hint(open, "500 dòng gần nhất (giờ VN UTC+7). Log lưu theo ngày, giữ " + keepDays + " ngày. Stream key luôn được che.");
            var copy = new FluentButton("Sao chép", ButtonKind.Secondary);
            copy.Click += (s, e) => { try { if (_logBox.TextLength > 0) Clipboard.SetText(_logBox.Text); } catch { } };
            var row = UiKit.ButtonRow(false, open, copy);
            row.Dock = DockStyle.Left;
            bottom.Controls.Add(row);
            host.Controls.Add(frame);
            host.Controls.Add(bottom);
            return host;
        }

        void RefreshLogs(bool force)
        {
            var lines = RotatingLog.Tail(_f.P.LogsDir, "engine", 500);
            var text = string.Join("\r\n", lines.ToArray());
            if (text == _logBox.Text) return;
            bool atEnd = force || _logBox.SelectionStart >= _logBox.TextLength - 2;
            _logBox.Text = text;
            if (atEnd) { _logBox.SelectionStart = _logBox.TextLength; _logBox.ScrollToCaret(); }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _logTimer.Stop();
            base.OnFormClosed(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _logTimer.Dispose();
            base.Dispose(disposing);
        }
    }
}
