using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using LiveTool.Core;
using LiveTool.Ui;

namespace LiveTool.View
{
    /// <summary>
    /// Cửa sổ NHỎ của một luồng (mặc định): tên, trạng thái, thông số chạy, Bắt đầu / Dừng / Chi tiết.
    /// Nhỏ để xếp được hàng chục cửa sổ trên màn hình. Bấm X khi luồng đang chạy: hỏi xác nhận,
    /// đồng ý thì luồng ngắt kết nối hoàn toàn rồi cửa sổ mới đóng. Thu nhỏ (–) thì luồng vẫn phát.
    /// </summary>
    public sealed class ViewForm : Form
    {
        internal readonly StreamPaths P;
        internal StreamConfig Cfg;
        readonly System.Windows.Forms.Timer _timer;
        readonly StatusDot _dot;
        readonly Label _name, _state, _mode, _line1, _line2;
        readonly FluentButton _start, _stop, _details;
        readonly Dictionary<string, Label> _m = new Dictionary<string, Label>();
        readonly NotifyIcon _tray;
        readonly EventWaitHandle _showSignal;
        RegisteredWaitHandle _showWait;
        Icon _baseIcon, _trayIcon;
        Color _trayColor = Color.Empty;
        DetailsForm _detailsForm;
        bool _closeConfirmed;
        bool _stopping;

        public ViewForm(StreamPaths p, StreamConfig cfg, int detailsPage)
        {
            P = p;
            Cfg = cfg;
            Theme.ApplyForm(this);
            var title = string.IsNullOrEmpty(cfg.Name) ? p.Name : cfg.Name;
            Text = title;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            ClientSize = new Size(300, 178);
            StartPosition = FormStartPosition.Manual;
            try { _baseIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); Icon = _baseIcon; } catch { }

            const int pad = 12, w = 276;
            _dot = new StatusDot(10) { Location = new Point(pad, 14), BackColor = Theme.Window };
            _name = new Label { Text = title, Font = Theme.Subtitle, AutoEllipsis = true, UseMnemonic = false, Location = new Point(pad + 16, 8), Size = new Size(w - 16, 20) };
            _mode = new Label { Font = Theme.Small, ForeColor = Theme.SubText, AutoEllipsis = true, UseMnemonic = false, TextAlign = ContentAlignment.MiddleRight, Location = new Point(pad + w - 80, 30), Size = new Size(80, 18) };
            _state = new Label { Font = Theme.BodyBold, AutoEllipsis = true, UseMnemonic = false, Location = new Point(pad + 16, 30), Size = new Size(w - 16 - 84, 18) };
            UiKit.Hint(_name, title + "\n" + p.Dir);
            Controls.AddRange(new Control[] { _dot, _name, _mode, _state });

            // Thông số: 4 cột trên một dải
            var strip = new Panel { Location = new Point(pad, 54), Size = new Size(w, 40), BackColor = Theme.Subtle };
            strip.Paint += (s, e) => { using (var pen = new Pen(Theme.CardBorder)) e.Graphics.DrawRectangle(pen, 0, 0, strip.Width - 1, strip.Height - 1); };
            var keys = new[] { "FPS", "Bitrate", "Tốc độ", "Đã phát" };
            var widths = new[] { 46, 78, 58, w - 46 - 78 - 58 };
            int x = 0;
            for (int i = 0; i < keys.Length; i++)
            {
                var kl = new Label { Text = keys[i], Font = Theme.Small, ForeColor = Theme.SubText, AutoSize = false, Location = new Point(x + 8, 3), Size = new Size(widths[i] - 8, 15), BackColor = Theme.Subtle };
                var vl = new Label { Text = "–", Font = Theme.BodyBold, AutoSize = false, AutoEllipsis = true, Location = new Point(x + 8, 18), Size = new Size(widths[i] - 8, 18), BackColor = Theme.Subtle, UseMnemonic = false };
                strip.Controls.Add(kl);
                strip.Controls.Add(vl);
                _m[keys[i]] = vl;
                x += widths[i];
            }
            UiKit.Hint(_m["Tốc độ"], "1.00x là chuẩn. Dưới 0.95x kéo dài: mạng hoặc ổ đĩa yếu.");
            UiKit.Hint(_m["Đã phát"], "ngày:giờ:phút:giây kể từ lần kết nối gần nhất.");
            Controls.Add(strip);

            _line1 = new Label { Font = Theme.Small, ForeColor = Theme.SubText, AutoEllipsis = true, UseMnemonic = false, Location = new Point(pad, 99), Size = new Size(w, 16) };
            _line2 = new Label { Font = Theme.Small, ForeColor = Theme.SubText, AutoEllipsis = true, UseMnemonic = false, Location = new Point(pad, 116), Size = new Size(w, 16) };
            Controls.Add(_line1);
            Controls.Add(_line2);

            _start = new FluentButton("Bắt đầu", ButtonKind.Primary) { Width = 80 };
            _stop = new FluentButton("Dừng", ButtonKind.Secondary) { Width = 64 };
            _details = new FluentButton("Chi tiết", ButtonKind.Secondary) { Width = 72 };
            _start.Location = new Point(pad, 140);
            _stop.Location = new Point(pad + 86, 140);
            _details.Location = new Point(pad + w - 72, 140);
            UiKit.Hint(_start, "Bắt đầu theo lịch đã đặt: Chạy ngay hoặc chờ tới giờ bắt đầu.");
            UiKit.Hint(_stop, "Dừng luồng, ngắt kết nối hoàn toàn và không tự bật lại.");
            UiKit.Hint(_details, "Video, lịch phát, stream key, nhật ký.");
            _start.Click += (s, e) => StartStream();
            _stop.Click += (s, e) => { if (ConfirmStop(false)) StopStream(); };
            _details.Click += (s, e) => OpenDetails(0);
            Controls.AddRange(new Control[] { _start, _stop, _details });

            // Khay hệ thống: thu nhỏ (–) thì cửa sổ ẩn xuống khay, luồng vẫn phát.
            var menu = new ContextMenuStrip { Renderer = new FlatMenuRenderer(), ShowImageMargin = false, Font = Theme.Body };
            menu.Items.Add("Mở cửa sổ", null, (s, e) => RestoreFromTray());
            menu.Items.Add("Chi tiết", null, (s, e) => { RestoreFromTray(); OpenDetails(0); });
            _tray = new NotifyIcon { Icon = _baseIcon ?? SystemIcons.Application, Text = Trim63(title), ContextMenuStrip = menu, Visible = false };
            _tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) RestoreFromTray(); };
            Resize += (s, e) => { if (WindowState == FormWindowState.Minimized) HideToTray(); };

            // Mở LiveView.exe lần nữa khi cửa sổ đang ở khay: tiến trình mới báo qua sự kiện này để hiện lại.
            bool created;
            _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, InstanceLock.ViewName(p) + ".show", out created);
            _showWait = ThreadPool.RegisterWaitForSingleObject(_showSignal, (st, to) =>
            {
                try { BeginInvoke((Action)RestoreFromTray); } catch { }
            }, null, -1, false);

            PlaceWindow();
            _timer = new System.Windows.Forms.Timer { Interval = 2000 };
            _timer.Tick += (s, e) => RefreshStatus();
            _timer.Start();
            Shown += (s, e) =>
            {
                RefreshStatus();
                if (detailsPage >= 0) OpenDetails(detailsPage);
            };
            LocationChanged += (s, e) => SavePlacement();
        }

        static string Trim63(string s) { return s.Length > 63 ? s.Substring(0, 62) + "…" : s; }

        void HideToTray()
        {
            _tray.Visible = true;
            ShowInTaskbar = false;
            Hide();
            if (_detailsForm != null && _detailsForm.Visible) _detailsForm.Hide();
        }

        void RestoreFromTray()
        {
            if (IsDisposed) return;
            ShowInTaskbar = true;
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            _tray.Visible = false;
            Activate();
            RefreshStatus();
        }

        /// <summary>Biểu tượng khay = biểu tượng app + chấm màu trạng thái; chỉ vẽ lại khi màu đổi (không rò handle).</summary>
        void UpdateTray(Color c, string text)
        {
            _tray.Text = Trim63(text);
            if (c == _trayColor || _baseIcon == null) return;
            _trayColor = c;
            try
            {
                using (var bmp = new Bitmap(16, 16))
                {
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                        using (var small = new Icon(_baseIcon, 16, 16)) g.DrawIcon(small, new Rectangle(0, 0, 16, 16));
                        using (var b = new SolidBrush(Color.White)) g.FillEllipse(b, 7, 7, 9, 9);
                        using (var b = new SolidBrush(c)) g.FillEllipse(b, 8, 8, 7, 7);
                    }
                    var h = bmp.GetHicon();
                    Icon icon;
                    using (var tmp = Icon.FromHandle(h)) icon = (Icon)tmp.Clone();
                    Native.DestroyIcon(h);
                    _tray.Icon = icon;
                    if (_trayIcon != null) _trayIcon.Dispose();
                    _trayIcon = icon;
                }
            }
            catch { }
        }

        // ======================= Vị trí cửa sổ =======================

        string PlacementFile { get { return Path.Combine(P.StateDir, "window.txt"); } }

        /// <summary>Mở lại đúng chỗ cũ; lần đầu thì xếp lưới theo thứ tự luồng để không chồng lên nhau.</summary>
        void PlaceWindow()
        {
            try
            {
                if (File.Exists(PlacementFile))
                {
                    var parts = File.ReadAllText(PlacementFile).Split(',');
                    int x, y;
                    if (parts.Length == 2 && int.TryParse(parts[0], out x) && int.TryParse(parts[1], out y))
                    {
                        var r = new Rectangle(x, y, Width, Height);
                        if (Screen.AllScreens.Any(sc => sc.WorkingArea.IntersectsWith(r))) { Location = new Point(x, y); return; }
                    }
                }
            }
            catch { }
            int index = 0;
            try
            {
                var dirs = Directory.GetDirectories(Path.GetDirectoryName(P.Dir)).Where(d => !Path.GetFileName(d).StartsWith(".")).OrderBy(d => d, StringComparer.OrdinalIgnoreCase).ToList();
                index = Math.Max(0, dirs.FindIndex(d => string.Equals(d, P.Dir, StringComparison.OrdinalIgnoreCase)));
            }
            catch { }
            var wa = Screen.PrimaryScreen.WorkingArea;
            int cols = Math.Max(1, wa.Width / (Width + 6));
            int rows = Math.Max(1, wa.Height / (Height + 6));
            int slot = index % (cols * rows);
            Location = new Point(wa.Left + (slot % cols) * (Width + 6), wa.Top + (slot / cols) * (Height + 6));
        }

        void SavePlacement()
        {
            if (!IsHandleCreated || WindowState != FormWindowState.Normal) return;
            try { Directory.CreateDirectory(P.StateDir); File.WriteAllText(PlacementFile, Left + "," + Top); } catch { }
        }

        // ======================= Trạng thái =======================

        DateTime _cfgStamp = DateTime.MinValue;

        /// <summary>Engine (tới giờ dừng) hoặc nơi khác có thể ghi config.json: đồng bộ chế độ chạy và lịch vào Cfg đang dùng.</summary>
        void SyncConfigFromDisk()
        {
            try
            {
                var stamp = File.GetLastWriteTimeUtc(P.ConfigFile);
                if (stamp == _cfgStamp) return;
                var disk = StreamConfig.Load(P);
                if (disk == null) return; // hỏng/cắt cụt: giữ bản trong bộ nhớ, thử lại lần sau
                _cfgStamp = stamp;
                Cfg.RunMode = disk.RunMode;
                Cfg.Schedule = disk.Schedule;
                Cfg.KeyId = disk.KeyId; // engine có thể vừa chuyển key sang mã hoá riêng
                Cfg.StreamKeyProtected = disk.StreamKeyProtected;
                if (!string.IsNullOrEmpty(disk.Name)) Cfg.Name = disk.Name;
            }
            catch { }
        }

        internal void RefreshStatus()
        {
            SyncConfigFromDisk();
            var st = JsonFile.Read<StreamStatus>(P.StatusFile);
            bool alive = ProcessUtil.IsEngineRunning(P);
            var info = Theme.Resolve(st, Cfg, alive);
            if (_stopping && !alive) _stopping = false;
            var color = _stopping ? Theme.Yellow : info.Color;
            var stateText = _stopping ? "Đang ngắt kết nối..." : info.Label;
            UpdateTray(color, (string.IsNullOrEmpty(Cfg.Name) ? P.Name : Cfg.Name) + " · " + stateText);
            if (!Visible) return; // đang ở khay: không cập nhật giao diện

            _dot.DotColor = color;
            _state.Text = stateText;
            _state.ForeColor = info.State == StreamStates.Error ? Theme.Danger : Theme.Text;
            _mode.Text = Cfg.Schedule.IsScheduled ? "Lên lịch" : "Chạy ngay";
            UiKit.Hint(_mode, Cfg.Schedule.Describe());
            string sched = "";
            if (st != null && alive && Cfg.RunMode != RunModes.Stopped) sched = st.ScheduleText ?? "";
            else if (Cfg.RunMode == RunModes.Stopped && Cfg.Schedule.StopAt != null) sched = "Dừng " + ScheduleConfig.FormatWhen(Cfg.Schedule.StopAt.Value, DateTime.Now);

            bool live = info.State == StreamStates.Live && st != null && !_stopping;
            var since = st != null ? StreamStatus.ParseIso(st.LiveSinceUtc) : null;
            _m["FPS"].Text = live && st.Fps > 0 ? st.Fps.ToString("0", CultureInfo.InvariantCulture) : "–";
            _m["Bitrate"].Text = live && st.BitrateKbps > 0 ? st.BitrateKbps.ToString("0", CultureInfo.InvariantCulture) + " kbps" : "–";
            _m["Tốc độ"].Text = live && st.Speed > 0 ? st.Speed.ToString("0.00", CultureInfo.InvariantCulture) + "x" : "–";
            _m["Tốc độ"].ForeColor = live && st.Speed > 0 && st.Speed < 0.95 ? Theme.Danger : Theme.Text;
            _m["Đã phát"].Text = live && since != null ? ProcessUtil.FormatUptime(DateTime.UtcNow - since.Value) : "–";

            string l1;
            if (live && !string.IsNullOrEmpty(st.CurrentFile)) l1 = "▶ " + st.CurrentFile + (string.IsNullOrEmpty(st.NextFile) ? "" : "  →  " + st.NextFile);
            else if (info.State == StreamStates.Lost) l1 = "Engine không phản hồi; Tự phục hồi sẽ bật lại (nếu đã bật).";
            else l1 = Cfg.Videos.Count + " video · " + (Cfg.Videos.Count <= 1 ? "lặp liên tục" : Cfg.ShuffleActive ? "xáo ngẫu nhiên" : "phát hết lượt rồi lặp lại");
            _line1.Text = l1;
            UiKit.Hint(_line1, l1);

            var err = st != null && alive && Cfg.RunMode != RunModes.Stopped ? (st.LastError ?? "") : "";
            if (string.IsNullOrEmpty(err) && Cfg.ActiveVideos().Any(v => v.Critical)) err = "Có video RTMP không nhận: xem Chi tiết → Video.";
            if (!string.IsNullOrEmpty(err)) { _line2.Text = err; _line2.ForeColor = Theme.Danger; }
            else
            {
                _line2.ForeColor = Theme.SubText;
                var parts = new List<string>();
                if (sched.Length > 0) parts.Add(sched);
                if (st != null && alive && st.RestartCount > 0) parts.Add("kết nối lại " + st.RestartCount + " lần");
                _line2.Text = string.Join(" · ", parts.ToArray());
            }
            UiKit.Hint(_line2, _line2.Text);

            bool running = Cfg.RunMode != RunModes.Stopped;
            // Luồng Lên lịch đang chờ giờ bắt đầu: nút đổi thành "Chạy ngay".
            _runNowMode = running && !_stopping && Cfg.Schedule.IsScheduled && Cfg.Schedule.StartAt != null && DateTime.Now < Cfg.Schedule.StartAt.Value;
            _start.Text = _runNowMode ? "Chạy ngay" : "Bắt đầu";
            UiKit.Hint(_start, _runNowMode ? "Phát ngay bây giờ, không chờ tới giờ bắt đầu. Giờ dừng (nếu có) giữ nguyên." : "Bắt đầu theo lịch đã đặt: Chạy ngay hoặc chờ tới giờ bắt đầu.");
            _start.Enabled = _runNowMode || (!running && !_stopping && !alive);
            _stop.Enabled = (running || alive) && !_stopping;
            if (_detailsForm != null && _detailsForm.Visible) _detailsForm.RefreshStatus(alive);
        }

        // ======================= Bắt đầu / Dừng =======================

        /// <summary>Lưu config; giữ nguyên các cài đặt dùng chung mà Cài đặt chung có thể vừa đổi.</summary>
        internal void SaveConfig()
        {
            var disk = StreamConfig.Load(P);
            if (disk != null)
            {
                Cfg.Server = disk.Server;
                Cfg.ExtraOutputArgs = disk.ExtraOutputArgs;
                Cfg.StallTimeoutSec = disk.StallTimeoutSec;
                Cfg.BackoffMaxSec = disk.BackoffMaxSec;
                Cfg.StableResetMin = disk.StableResetMin;
            }
            Cfg.Save(P);
        }

        internal IWin32Window DialogOwner { get { return Form.ActiveForm ?? (IWin32Window)this; } }

        internal string ReadinessProblem()
        {
            var key = Cfg.GetStreamKey();
            if (key == null) return "Không giải mã được stream key (thư mục copy từ máy khác?). Nhập lại ở Chi tiết → Stream key.";
            if (key.Length == 0) return "Chưa có stream key. Nhập ở Chi tiết → Stream key.";
            if (Cfg.Videos.Count == 0) return "Chưa có video. Thêm ở Chi tiết → Video.";
            foreach (var v in Cfg.ActiveVideos())
                if (!File.Exists(P.VideoPath(v.File))) return "Thiếu file video \"" + v.File + "\".";
            var errors = Cfg.Schedule.Validate(DateTime.Now);
            if (errors.Count > 0) return "Lịch phát chưa hợp lệ: " + errors[0] + " Sửa ở Chi tiết → Lịch phát.";
            return null;
        }

        /// <summary>Chỉ hỏi khi có video chắc chắn không phát được (định dạng RTMP không nhận). Lưu ý khác chỉ hiển thị.</summary>
        internal bool ConfirmBadVideos()
        {
            var bad = Cfg.ActiveVideos().Where(v => v.Critical).ToList();
            if (bad.Count == 0) return true;
            return FluentDialog.Confirm(DialogOwner, "Có video RTMP không nhận",
                string.Join(", ", bad.Select(b => b.File).Take(3).ToArray()) + (bad.Count > 3 ? "..." : "") + ": " + bad[0].FirstIssue,
                "Nên bấm Chuẩn hoá ở Chi tiết → Video trước.", "Vẫn bắt đầu", false);
        }

        bool _runNowMode;

        void RunNow()
        {
            var name = string.IsNullOrEmpty(Cfg.Name) ? P.Name : Cfg.Name;
            var at = Cfg.Schedule.StartAt;
            if (!FluentDialog.Confirm(DialogOwner, "Chạy \"" + name + "\" ngay bây giờ?",
                "Luồng phát ngay thay vì chờ tới " + (at == null ? "giờ bắt đầu" : ScheduleConfig.FormatWhen(at.Value, DateTime.Now)) + ".",
                Cfg.Schedule.StopAt == null ? "Không có giờ dừng: phát liên tục." : "Giờ dừng giữ nguyên: " + ScheduleConfig.FormatWhen(Cfg.Schedule.StopAt.Value, DateTime.Now) + ".",
                "Chạy ngay", false)) return;
            var problem = ReadinessProblem();
            if (problem != null) { FluentDialog.Error(DialogOwner, "Chưa thể chạy", problem); return; }
            Cfg.Schedule.Kind = ScheduleConfig.KindAlways;
            Cfg.Schedule.OnceStart = "";
            Cfg.RunMode = Cfg.Schedule.RunModeWhenStarted;
            SaveConfig();
            EnsureEngine();
            RefreshStatus();
        }

        void StartStream()
        {
            if (_runNowMode) { RunNow(); return; }
            var problem = ReadinessProblem();
            if (problem != null) { FluentDialog.Error(DialogOwner, "Chưa thể bắt đầu", problem); return; }
            if (!ConfirmBadVideos()) return;
            Cfg.RunMode = Cfg.Schedule.RunModeWhenStarted;
            SaveConfig();
            EnsureEngine();
            RefreshStatus();
        }

        internal void EnsureEngine()
        {
            string err;
            if (!ProcessUtil.StartEngine(P, out err)) FluentDialog.Error(DialogOwner, "Không khởi động được luồng", err);
        }

        bool ConfirmStop(bool closing)
        {
            var name = string.IsNullOrEmpty(Cfg.Name) ? P.Name : Cfg.Name;
            return FluentDialog.Confirm(DialogOwner,
                closing ? "Dừng luồng \"" + name + "\" và đóng?" : "Dừng luồng \"" + name + "\"?",
                "Luồng ngắt kết nối hoàn toàn và không tự bật lại." + (Cfg.Schedule.IsScheduled ? " Lịch bắt đầu cũng bị huỷ." : ""),
                closing ? "Muốn ẩn cửa sổ mà vẫn phát: bấm thu nhỏ (–), cửa sổ xuống khay." : null,
                closing ? "Dừng và đóng" : "Dừng luồng", true);
        }

        void StopStream()
        {
            Cfg.RunMode = RunModes.Stopped;
            SaveConfig();
            _stopping = ProcessUtil.IsEngineRunning(P);
            RefreshStatus();
        }

        /// <summary>Chờ engine thoát hẳn (ffmpeg đóng kết nối bằng 'q'); quá lâu thì buộc dừng.</summary>
        void WaitEngineExit()
        {
            bool cancelled;
            ProgressDialog.Run(this, "Đang ngắt kết nối", (dlg, ct) =>
            {
                dlg.Report("Đang dừng ffmpeg và đóng kết nối...", -1);
                var until = DateTime.UtcNow.AddSeconds(15);
                while (ProcessUtil.IsEngineRunning(P) && DateTime.UtcNow < until && !ct.IsCancellationRequested) System.Threading.Thread.Sleep(250);
                if (ProcessUtil.IsEngineRunning(P))
                {
                    // Buộc dừng engine: Job Object kéo ffmpeg chết theo.
                    var st = JsonFile.Read<StreamStatus>(P.StatusFile);
                    if (st != null && st.EnginePid > 0)
                        try { var pr = Process.GetProcessById(st.EnginePid); if (pr.MainModule.FileName.StartsWith(P.EngineExe, StringComparison.OrdinalIgnoreCase)) pr.Kill(); } catch { }
                }
            }, out cancelled);
        }

        /// <summary>Hỏi có áp dụng ngay thay đổi (khởi động lại ffmpeg) khi luồng đang chạy không.</summary>
        internal void AskApplyNow()
        {
            if (Cfg.RunMode == RunModes.Stopped || !ProcessUtil.IsEngineRunning(P)) return;
            if (FluentDialog.Confirm(DialogOwner, "Áp dụng ngay?",
                "Luồng gián đoạn khoảng 5 giây. Chọn Huỷ để áp dụng ở lần chạy lại sau.", null, "Áp dụng ngay", false))
                RequestRestart();
        }

        internal void RequestRestart()
        {
            try { Directory.CreateDirectory(P.StateDir); File.WriteAllText(P.CommandFile, "restart"); } catch { }
        }

        // ======================= Chi tiết =======================

        void OpenDetails(int page)
        {
            if (_detailsForm == null || _detailsForm.IsDisposed)
            {
                _detailsForm = new DetailsForm(this);
                _detailsForm.FormClosed += (s, e) => _detailsForm = null;
            }
            _detailsForm.SelectPage(page);
            if (!_detailsForm.Visible) _detailsForm.Show(this);
            _detailsForm.Activate();
        }

        internal static void OpenFolder(string dir)
        {
            try { Directory.CreateDirectory(dir); Process.Start("explorer.exe", ProcessUtil.Quote(dir)); } catch { }
        }

        // ======================= Đóng cửa sổ =======================

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_closeConfirmed && (e.CloseReason == CloseReason.UserClosing || e.CloseReason == CloseReason.None))
            {
                bool active = Cfg.RunMode != RunModes.Stopped || ProcessUtil.IsEngineRunning(P);
                if (active)
                {
                    if (!ConfirmStop(true)) { e.Cancel = true; return; }
                    StopStream();
                    WaitEngineExit();
                }
                _closeConfirmed = true;
            }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _timer.Stop();
            _tray.Visible = false;
            _tray.Dispose();
            if (_trayIcon != null) _trayIcon.Dispose();
            try { if (_showWait != null) _showWait.Unregister(null); _showSignal.Dispose(); } catch { }
            base.OnFormClosed(e);
        }
    }
}
