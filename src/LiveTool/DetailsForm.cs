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
        readonly Panel _pagesHost;
        readonly Panel _lockBanner;
        readonly Label _streamNameLabel;
        readonly FluentButton _renameBtn;
        readonly List<NavItem> _nav = new List<NavItem>();
        readonly List<Control> _pages = new List<Control>();
        readonly Timer _logTimer;
        readonly SchedulePage _schedulePage;
        readonly KeyPage _keyPage;
        VideoListEditor _videoEditor;
        TextBox _logBox;
        int _logPage;

        public bool IsLocked { get; private set; }

        public DetailsForm(StreamPopupForm f)
        {
            _f = f;
            Theme.ApplyForm(this);
            Text = (string.IsNullOrEmpty(f.Cfg.Name) ? f.P.Name : f.Cfg.Name) + " · Chi tiết";
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(860, 560);
            MinimumSize = new Size(720, 420);
            ShowIcon = false;
            ShowInTaskbar = false;

            var navHost = new Panel { Dock = DockStyle.Left, Width = 176, BackColor = Theme.Window };
            navHost.Paint += (s, e) => { using (var p = new Pen(Theme.CardBorder)) e.Graphics.DrawLine(p, navHost.Width - 1, 0, navHost.Width - 1, navHost.Height); };

            var nav = new StackPanel { Dock = DockStyle.Fill, Padding = new Padding(8, 12, 8, 8), Spacing = 2, BackColor = Theme.Window, AutoHeight = false };
            var navBottom = new Panel { Dock = DockStyle.Bottom, Height = 46, Padding = new Padding(10, 9, 10, 9), BackColor = Theme.Window };
            navBottom.Paint += (s, e) => { using (var p = new Pen(Theme.CardBorder)) e.Graphics.DrawLine(p, 0, 0, navBottom.Width - 1, 0); };
            var folderBtn = new FluentButton("Mở thư mục luồng", ButtonKind.Secondary) { Dock = DockStyle.Fill };
            folderBtn.Click += (s, e) => StreamPopupForm.OpenFolder(f.P.Dir);
            UiKit.Hint(folderBtn, f.P.Dir);
            navBottom.Controls.Add(folderBtn);
            navHost.Controls.Add(nav);
            navHost.Controls.Add(navBottom);

            var content = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Window };
            var headerBar = new Panel { Dock = DockStyle.Top, Height = 44, BackColor = Theme.Window };
            headerBar.Paint += (s, e) => { using (var p = new Pen(Theme.CardBorder)) e.Graphics.DrawLine(p, 0, headerBar.Height - 1, headerBar.Width, headerBar.Height - 1); };
            var initName = string.IsNullOrEmpty(f.Cfg.Name) ? f.P.Name : f.Cfg.Name;
            _streamNameLabel = new Label
            {
                Text = initName,
                Font = Theme.Subtitle,
                ForeColor = Theme.Text,
                BackColor = Theme.Window,
                AutoSize = false,
                AutoEllipsis = true,
                TextAlign = ContentAlignment.MiddleLeft,
                UseMnemonic = false
            };
            _renameBtn = new FluentButton("Đổi tên...", ButtonKind.Secondary);
            _renameBtn.Width = Math.Max(88, _renameBtn.Width);
            _renameBtn.Click += (s, e) => _f.PromptRename(this);
            UiKit.Hint(_renameBtn, "Đổi tên hiển thị của luồng bất kỳ lúc nào (kể cả khi đang phát, 0 ms gián đoạn).");
            headerBar.Controls.Add(_streamNameLabel);
            headerBar.Controls.Add(_renameBtn);
            headerBar.Layout += (s, e) =>
            {
                int leftPad = Theme.Scale(headerBar, 18);
                int rightPad = Theme.Scale(headerBar, 18);
                int gap = Theme.Scale(headerBar, 10);
                int rw = _renameBtn.Width;
                int rh = _renameBtn.Height;
                int rx = Math.Max(leftPad + Theme.Scale(headerBar, 60), headerBar.ClientSize.Width - rightPad - rw);
                int ry = Math.Max(0, (headerBar.ClientSize.Height - rh) / 2);
                _renameBtn.SetBounds(rx, ry, rw, rh);
                _streamNameLabel.SetBounds(leftPad, 0, Math.Max(Theme.Scale(headerBar, 60), rx - leftPad - gap), headerBar.ClientSize.Height);
            };

            _pagesHost = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Window };
            _lockBanner = new Panel { Dock = DockStyle.Top, Height = 36, BackColor = Theme.WarnBack, Padding = new Padding(18, 0, 18, 0), Visible = false };
            _lockBanner.Paint += (s, e) => { using (var p = new Pen(Theme.WarnBorder)) e.Graphics.DrawLine(p, 0, _lockBanner.Height - 1, _lockBanner.Width, _lockBanner.Height - 1); };
            var lockLbl = new Label
            {
                Text = "Luồng đang hoạt động — đã khoá chỉnh sửa Video, Lịch phát và Stream key (vẫn đổi tên luồng được). Bấm Dừng ở pop-up để sửa cấu hình phát.",
                Font = Theme.SmallBold,
                ForeColor = Theme.Text,
                BackColor = Theme.WarnBack,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true,
                UseMnemonic = false
            };
            _lockBanner.Controls.Add(lockLbl);
            content.Controls.Add(_pagesHost);
            content.Controls.Add(_lockBanner);
            content.Controls.Add(headerBar);

            Controls.Add(content);
            Controls.Add(navHost);

            AddPage(nav, "Video", BuildVideos());
            _schedulePage = new SchedulePage(f);
            AddPage(nav, "Lịch phát", _schedulePage);
            _keyPage = new KeyPage(f);
            AddPage(nav, "Stream key", _keyPage);
            _logPage = _pages.Count;
            AddPage(nav, "Nhật ký", BuildLogs());

            _logTimer = new Timer { Interval = 3000 };
            _logTimer.Tick += (s, e) => { if (_pages[_logPage].Visible) RefreshLogs(false); };
            _logTimer.Start();
            RetryPendingDeletes();
            RefreshStatus(ProcessUtil.IsEngineRunning(f.P));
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
            _pagesHost.Controls.Add(page);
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

        internal string HeaderNameText { get { return _streamNameLabel != null ? _streamNameLabel.Text : ""; } }

        public void RefreshStatus(bool alive)
        {
            var displayName = string.IsNullOrEmpty(_f.Cfg.Name) ? _f.P.Name : _f.Cfg.Name;
            var detTitle = displayName + " · Chi tiết";
            if (Text != detTitle) Text = detTitle;
            if (_streamNameLabel != null && _streamNameLabel.Text != displayName) _streamNameLabel.Text = displayName;

            bool locked = alive || _f.Cfg.RunMode != RunModes.Stopped;
            IsLocked = locked;
            if (_lockBanner != null && _lockBanner.Visible != locked) _lockBanner.Visible = locked;
            if (_videoEditor != null) _videoEditor.SetLocked(locked);
            if (_schedulePage != null)
            {
                _schedulePage.SetLocked(locked);
                if (_schedulePage.Visible) _schedulePage.UpdateCurrent();
            }
            if (_keyPage != null)
            {
                _keyPage.SetLocked(locked);
                if (_keyPage.Visible) _keyPage.RefreshServer();
            }
        }

        Control BuildVideos()
        {
            var host = new Panel { BackColor = Theme.Window };
            Panel scroller;
            var page = UiKit.ScrollPage(host, out scroller);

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
            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 38, Padding = new Padding(0, 10, 0, 0) };
            var open = new FluentButton("Mở thư mục log", ButtonKind.Secondary);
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
