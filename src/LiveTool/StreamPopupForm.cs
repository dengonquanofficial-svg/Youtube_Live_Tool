using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using LiveTool.Core;
using LiveTool.Ui;

namespace LiveTool.Manager
{
    /// <summary>
    /// Cửa sổ pop-up nhỏ của một luồng (300×178) chạy chung tiến trình UI với MainForm.
    /// Nhận snapshot từ quét nền của MainForm; bấm X khi đang phát giữ đúng 2 nút ("Dừng luồng và đóng" / "Huỷ");
    /// thu nhỏ (–) xuống khay hệ thống vẫn tiếp tục phát.
    /// </summary>
    public sealed class StreamPopupForm : Form
    {
        internal readonly StreamPaths P;
        internal StreamConfig Cfg;
        readonly Action _requestRefresh;
        readonly StatusDot _dot;
        readonly Label _name, _state, _mode, _line1, _line2;
        readonly FluentButton _start, _stop, _details;
        readonly Dictionary<string, Label> _m = new Dictionary<string, Label>();
        readonly NotifyIcon _tray;
        readonly ContextMenuStrip _trayMenu;
        Icon _baseIcon, _trayIcon;
        Color _trayColor = Color.Empty;
        string _trayText = "";
        DetailsForm _detailsForm;
        bool _closeConfirmed;
        bool _stopping;
        bool _runNowMode;
        bool _normalizing;
        DateTime _cfgStamp = DateTime.MinValue;

        /// <summary>Đặt true khi MainForm đóng sau khi người dùng xác nhận: đóng mọi pop-up mà không dừng luồng.</summary>
        public bool ForceCloseWithoutStopping { get; set; }

        public StreamPopupForm(StreamPaths p, StreamConfig cfg, int detailsPage, Action requestRefresh)
        {
            P = p;
            Cfg = cfg;
            _requestRefresh = requestRefresh;

            SuspendLayout();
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
            UiKit.Hint(_details, "Video, lịch phát (UTC+7), stream key, nhật ký.");
            _start.Click += (s, e) => StartStream();
            _stop.Click += (s, e) => { if (ConfirmStop(false)) StopStream(); };
            _details.Click += (s, e) => OpenDetails(0);
            Controls.AddRange(new Control[] { _start, _stop, _details });

            AutoScaleDimensions = new SizeF(96f, 96f);
            AutoScaleMode = AutoScaleMode.Dpi;
            ResumeLayout(false);
            PerformAutoScale();
            ResumeLayout(true);

            _trayMenu = new ContextMenuStrip { Renderer = new FlatMenuRenderer(), ShowImageMargin = false, Font = Theme.Body };
            _trayMenu.Items.Add("Mở cửa sổ", null, (s, e) => RestoreFromTray());
            _trayMenu.Items.Add("Chi tiết", null, (s, e) => { RestoreFromTray(); OpenDetails(0); });
            _tray = new NotifyIcon { Icon = _baseIcon ?? SystemIcons.Application, Text = Trim63(title), ContextMenuStrip = _trayMenu, Visible = false };
            _tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) RestoreFromTray(); };
            Resize += (s, e) => { if (WindowState == FormWindowState.Minimized) HideToTray(); };

            PlaceWindow();
            Shown += (s, e) =>
            {
                RefreshImmediate();
                if (detailsPage >= 0) OpenDetails(detailsPage);
            };
        }

        static string Trim63(string s) { return s.Length > 63 ? s.Substring(0, 62) + "…" : s; }

        void HideToTray()
        {
            _tray.Visible = true;
            ShowInTaskbar = false;
            Hide();
            if (_detailsForm != null && _detailsForm.Visible) _detailsForm.Hide();
        }

        public void RestoreFromTray()
        {
            if (IsDisposed) return;
            ShowInTaskbar = true;
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            _tray.Visible = false;
            Activate();
            RefreshImmediate();
        }

        void UpdateTray(Color c, string text)
        {
            var trimmed = Trim63(text ?? "");
            if (trimmed != _trayText)
            {
                _trayText = trimmed;
                _tray.Text = trimmed;
            }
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
                var dirs = Directory.GetDirectories(Path.GetDirectoryName(P.Dir))
                    .Where(d => !Path.GetFileName(d).StartsWith("."))
                    .OrderBy(d => d, StringComparer.OrdinalIgnoreCase).ToList();
                index = Math.Max(0, dirs.FindIndex(d => string.Equals(d, P.Dir, StringComparison.OrdinalIgnoreCase)));
            }
            catch { }
            var wa = Screen.PrimaryScreen.WorkingArea;
            int cols = Math.Max(1, wa.Width / (Width + 6));
            int rows = Math.Max(1, wa.Height / (Height + 6));
            int slot = index % (cols * rows);
            Location = new Point(wa.Left + (slot % cols) * (Width + 6), wa.Top + (slot / cols) * (Height + 6));
        }

        protected override void OnResizeEnd(EventArgs e)
        {
            base.OnResizeEnd(e);
            SavePlacementNow();
        }

        public void SavePlacementNow()
        {
            if (!IsHandleCreated || WindowState != FormWindowState.Normal || !Visible) return;
            try { JsonFile.WriteTextAtomic(PlacementFile, Left + "," + Top); } catch { }
        }

        // ======================= Cập nhật trạng thái =======================

        static void CopyDynamicConfigFields(StreamConfig src, StreamConfig dst)
        {
            if (src == null || dst == null) return;
            dst.RunMode = src.RunMode;
            dst.Schedule = src.Schedule;
            dst.KeyId = src.KeyId;
            dst.StreamKeyProtected = src.StreamKeyProtected;
            dst.Server = src.Server;
            dst.ExtraOutputArgs = src.ExtraOutputArgs;
            dst.StallTimeoutSec = src.StallTimeoutSec;
            dst.BackoffMaxSec = src.BackoffMaxSec;
            dst.StableResetMin = src.StableResetMin;
            if (!string.IsNullOrEmpty(src.Name)) dst.Name = src.Name;
        }

        void SyncConfigFromDisk()
        {
            try
            {
                if (!File.Exists(P.ConfigFile)) return;
                var stamp = File.GetLastWriteTimeUtc(P.ConfigFile);
                if (stamp == _cfgStamp) return;
                var disk = StreamConfig.Load(P);
                if (disk == null) return;
                _cfgStamp = stamp;
                CopyDynamicConfigFields(disk, Cfg);
            }
            catch { }
        }

        internal void RefreshImmediate()
        {
            if (IsDisposed) return;
            var entry = StreamRepository.Load(P);
            ApplySnapshot(entry);
            if (_requestRefresh != null) _requestRefresh();
        }

        public void ApplySnapshot(StreamEntry entry)
        {
            if (IsDisposed || entry == null) return;
            if (entry.Config != null)
            {
                if (entry.ConfigLastWriteUtc == DateTime.MinValue || entry.ConfigLastWriteUtc != _cfgStamp)
                {
                    if (entry.ConfigLastWriteUtc != DateTime.MinValue) _cfgStamp = entry.ConfigLastWriteUtc;
                    CopyDynamicConfigFields(entry.Config, Cfg);
                }
            }
            else
            {
                SyncConfigFromDisk();
            }
            var st = entry.Status;
            bool alive = entry.EngineAlive;
            var info = Theme.Resolve(st, Cfg, alive);
            if (_stopping && !alive) _stopping = false;
            var color = _stopping ? Theme.Yellow : info.Color;
            var stateText = _stopping ? "Đang ngắt kết nối..." : info.Label;
            var streamTitle = string.IsNullOrEmpty(Cfg.Name) ? P.Name : Cfg.Name;
            UpdateTray(color, streamTitle + " · " + stateText);

            if (!Visible) return;

            _dot.DotColor = color;
            if (_state.Text != stateText) _state.Text = stateText;
            var scColor = info.State == StreamStates.Error ? Theme.Danger : Theme.Text;
            if (_state.ForeColor != scColor) _state.ForeColor = scColor;

            var modeText = Cfg.Schedule.IsScheduled ? "Lên lịch" : "Chạy ngay";
            if (_mode.Text != modeText) _mode.Text = modeText;
            UiKit.Hint(_mode, Cfg.Schedule.Describe());

            string sched = "";
            if (st != null && alive && Cfg.RunMode != RunModes.Stopped) sched = st.ScheduleText ?? "";
            else if (Cfg.RunMode == RunModes.Stopped && Cfg.Schedule.StopAt != null)
                sched = "Dừng " + ScheduleConfig.FormatWhen(Cfg.Schedule.StopAt.Value, VnClock.Now);

            bool live = info.State == StreamStates.Live && st != null && !_stopping;
            var since = st != null ? StreamStatus.ParseIso(st.LiveSinceUtc) : null;
            SetText(_m["FPS"], live && st.Fps > 0 ? st.Fps.ToString("0", CultureInfo.InvariantCulture) : "–");
            SetText(_m["Bitrate"], live && st.BitrateKbps > 0 ? st.BitrateKbps.ToString("0", CultureInfo.InvariantCulture) + " kbps" : "–");
            SetText(_m["Tốc độ"], live && st.Speed > 0 ? st.Speed.ToString("0.00", CultureInfo.InvariantCulture) + "x" : "–");
            var spColor = live && st.Speed > 0 && st.Speed < 0.95 ? Theme.Danger : Theme.Text;
            if (_m["Tốc độ"].ForeColor != spColor) _m["Tốc độ"].ForeColor = spColor;
            SetText(_m["Đã phát"], live && since != null ? ProcessUtil.FormatUptime(DateTime.UtcNow - since.Value) : "–");

            string l1;
            if (live && !string.IsNullOrEmpty(st.CurrentFile))
                l1 = "▶ " + st.CurrentFile + (string.IsNullOrEmpty(st.NextFile) ? "" : "  →  " + st.NextFile);
            else if (info.State == StreamStates.Lost)
                l1 = "Engine không phản hồi; Tự phục hồi sẽ bật lại (nếu đã bật).";
            else
                l1 = Cfg.Videos.Count + " video · " + (Cfg.Videos.Count <= 1 ? "lặp liên tục" : Cfg.ShuffleActive ? "xáo ngẫu nhiên" : "phát hết lượt rồi lặp lại");
            SetText(_line1, l1);
            UiKit.Hint(_line1, l1);

            var err = st != null && alive && Cfg.RunMode != RunModes.Stopped ? (st.LastError ?? "") : "";
            if (string.IsNullOrEmpty(err) && Cfg.ActiveVideos().Any(v => v.Critical))
                err = "Có video RTMP không nhận: xem Chi tiết → Video.";
            if (!string.IsNullOrEmpty(err))
            {
                SetText(_line2, err);
                if (_line2.ForeColor != Theme.Danger) _line2.ForeColor = Theme.Danger;
            }
            else
            {
                if (_line2.ForeColor != Theme.SubText) _line2.ForeColor = Theme.SubText;
                var parts = new List<string>();
                if (sched.Length > 0) parts.Add(sched);
                if (st != null && alive && st.RestartCount > 0) parts.Add("kết nối lại " + st.RestartCount + " lần");
                SetText(_line2, string.Join(" · ", parts.ToArray()));
            }
            UiKit.Hint(_line2, _line2.Text);

            bool running = Cfg.RunMode != RunModes.Stopped;
            _runNowMode = running && !_stopping && Cfg.Schedule.IsScheduled && Cfg.Schedule.StartAt != null && VnClock.Now < Cfg.Schedule.StartAt.Value;
            SetText(_start, _runNowMode ? "Chạy ngay" : "Bắt đầu");
            UiKit.Hint(_start, _runNowMode
                ? "Phát ngay bây giờ, không chờ tới giờ bắt đầu. Giờ dừng (nếu có) giữ nguyên."
                : "Bắt đầu theo lịch đã đặt: Chạy ngay hoặc chờ tới giờ bắt đầu.");
            _start.Enabled = !_normalizing && (_runNowMode || (!running && !_stopping && !alive));
            _stop.Enabled = (running || alive) && !_stopping;
            if (_detailsForm != null && _detailsForm.Visible) _detailsForm.RefreshStatus(alive);
        }

        internal void SetNormalizing(bool busy)
        {
            _normalizing = busy;
            if (!IsDisposed && IsHandleCreated)
                _start.Enabled = !busy && (_runNowMode || (Cfg.RunMode == RunModes.Stopped && !_stopping && !ProcessUtil.IsEngineRunning(P)));
        }

        static void SetText(Control c, string text)
        {
            if (c.Text != text) c.Text = text;
        }

        // ======================= Bắt đầu / Dừng =======================

        internal void SaveConfig(bool preserveRunModeFromDisk = true)
        {
            var disk = StreamConfig.Load(P);
            if (disk != null)
            {
                Cfg.Server = disk.Server;
                Cfg.ExtraOutputArgs = disk.ExtraOutputArgs;
                Cfg.StallTimeoutSec = disk.StallTimeoutSec;
                Cfg.BackoffMaxSec = disk.BackoffMaxSec;
                Cfg.StableResetMin = disk.StableResetMin;
                if (preserveRunModeFromDisk) Cfg.RunMode = disk.RunMode;
            }
            Cfg.Save(P);
            _cfgStamp = File.GetLastWriteTimeUtc(P.ConfigFile);
        }

        internal IWin32Window DialogOwner { get { return Form.ActiveForm ?? (IWin32Window)this; } }

        internal string ReadinessProblem()
        {
            var key = Cfg.GetStreamKey();
            if (key == null) return "Không giải mã được stream key (thư mục copy từ máy khác hoặc khác tài khoản?). Nhập lại ở Chi tiết → Stream key.";
            if (key.Length == 0) return "Chưa có stream key. Nhập ở Chi tiết → Stream key.";
            if (Cfg.Videos.Count == 0) return "Chưa có video. Thêm ở Chi tiết → Video.";
            foreach (var v in Cfg.ActiveVideos())
                if (!File.Exists(P.VideoPath(v.File))) return "Thiếu file video \"" + v.File + "\".";
            var errors = Cfg.Schedule.Validate(VnClock.Now);
            if (errors.Count > 0) return "Lịch phát chưa hợp lệ: " + errors[0] + " Sửa ở Chi tiết → Lịch phát.";
            return null;
        }

        internal bool ConfirmBadVideos()
        {
            var bad = Cfg.ActiveVideos().Where(v => v.Critical).ToList();
            if (bad.Count == 0) return true;
            return FluentDialog.Confirm(DialogOwner, "Có video RTMP không nhận",
                string.Join(", ", bad.Select(b => b.File).Take(3).ToArray()) + (bad.Count > 3 ? "..." : "") + ": " + bad[0].FirstIssue,
                "Nên bấm Chuẩn hoá ở Chi tiết → Video trước.", "Vẫn bắt đầu", false);
        }

        void RunNow()
        {
            var name = string.IsNullOrEmpty(Cfg.Name) ? P.Name : Cfg.Name;
            var at = Cfg.Schedule.StartAt;
            var nowVn = VnClock.Now;
            if (!FluentDialog.Confirm(DialogOwner, "Chạy \"" + name + "\" ngay bây giờ?",
                "Luồng phát ngay thay vì chờ tới " + (at == null ? "giờ bắt đầu" : ScheduleConfig.FormatWhen(at.Value, nowVn)) + " (UTC+7).",
                Cfg.Schedule.StopAt == null ? "Không có giờ dừng: phát liên tục." : "Giờ dừng giữ nguyên: " + ScheduleConfig.FormatWhen(Cfg.Schedule.StopAt.Value, nowVn) + ".",
                "Chạy ngay", false)) return;
            var problem = ReadinessProblem();
            if (problem != null) { FluentDialog.Error(DialogOwner, "Chưa thể chạy", problem); return; }
            Cfg.Schedule.Kind = ScheduleConfig.KindAlways;
            Cfg.Schedule.OnceStart = "";
            Cfg.RunMode = Cfg.Schedule.RunModeWhenStarted;
            SaveConfig(false);
            EnsureEngine();
            RefreshImmediate();
        }

        void StartStream()
        {
            if (_normalizing) { FluentDialog.Info(DialogOwner, "Đang chuẩn hoá video", "Hãy đợi quá trình chuẩn hoá hoàn tất trước khi bắt đầu phát."); return; }
            if (_runNowMode) { RunNow(); return; }
            var problem = ReadinessProblem();
            if (problem != null) { FluentDialog.Error(DialogOwner, "Chưa thể bắt đầu", problem); return; }
            if (!ConfirmBadVideos()) return;
            Cfg.RunMode = Cfg.Schedule.RunModeWhenStarted;
            SaveConfig(false);
            EnsureEngine();
            RefreshImmediate();
        }

        internal void EnsureEngine()
        {
            if (ServiceManager.IsRunning(P.DataDir) && InstanceLock.SignalWatchdogWake(P.DataDir))
            {
                for (int i = 0; i < 40; i++)
                {
                    if (ProcessUtil.IsEngineRunning(P)) return;
                    System.Threading.Thread.Sleep(100);
                }
            }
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
                closing ? "Dừng luồng và đóng" : "Dừng luồng", true);
        }

        void StopStream()
        {
            Cfg.RunMode = RunModes.Stopped;
            SaveConfig(false);
            _stopping = ProcessUtil.IsEngineRunning(P);
            RefreshImmediate();
        }

        /// <summary>Chờ engine thoát hẳn (tính bằng đồng hồ đơn điệu); quá hạn thì buộc dừng cả EnginePid và FfmpegPid.</summary>
        void WaitEngineExit()
        {
            bool cancelled;
            ProgressDialog.Run(this, "Đang ngắt kết nối", (dlg, ct) =>
            {
                dlg.Report("Đang dừng ffmpeg và đóng kết nối...", -1);
                long deadlineMono = VnClock.MonoMs + 15000;
                while (ProcessUtil.IsEngineRunning(P) && VnClock.MonoMs < deadlineMono && !ct.IsCancellationRequested)
                    System.Threading.Thread.Sleep(250);

                if (ProcessUtil.IsEngineRunning(P))
                {
                    var st = JsonFile.Read(P.StatusFile, StreamStatus.FromDict);
                    if (st != null && st.EnginePid > 0)
                    {
                        ProcessUtil.KillProcessIfMatch(st.EnginePid, 0, Path.GetFileNameWithoutExtension(StreamPaths.EngineExeName));
                    }
                    if (st != null && st.FfmpegPid > 0)
                    {
                        ProcessUtil.KillProcessIfMatch(st.FfmpegPid, st.FfmpegStartTicks, "ffmpeg");
                    }
                    // Dự phòng thêm từ file state\ffmpeg.pid trên Win 7 nếu Job Object không dùng được.
                    try
                    {
                        if (File.Exists(P.FfmpegPidFile))
                        {
                            var parts = File.ReadAllText(P.FfmpegPidFile).Trim().Split(';');
                            int fpid; long fticks;
                            if (parts.Length == 2 && int.TryParse(parts[0], out fpid) && long.TryParse(parts[1], out fticks))
                                ProcessUtil.KillProcessIfMatch(fpid, fticks, "ffmpeg");
                        }
                    }
                    catch { }

                    // Nếu luồng đang chạy trong Session 0 (Windows Service), nhờ Service dừng hộ khi UI thiếu quyền.
                    if (ProcessUtil.IsEngineRunning(P) && ServiceManager.IsRunning(P.DataDir))
                    {
                        try { JsonFile.WriteTextAtomic(P.ForceStopFile, "stop", false); } catch { }
                        if (InstanceLock.SignalWatchdogWake(P.DataDir))
                        {
                            long svcDeadline = VnClock.MonoMs + 5000;
                            while (ProcessUtil.IsEngineRunning(P) && VnClock.MonoMs < svcDeadline && !ct.IsCancellationRequested)
                                System.Threading.Thread.Sleep(150);
                        }
                    }
                }
            }, out cancelled);
        }

        internal void AskApplyNow()
        {
            if (Cfg.RunMode == RunModes.Stopped || !ProcessUtil.IsEngineRunning(P)) return;
            if (FluentDialog.Confirm(DialogOwner, "Áp dụng ngay?",
                "Luồng gián đoạn khoảng 5 giây. Chọn Huỷ để áp dụng ở lần chạy lại sau.", null, "Áp dụng ngay", false))
                RequestRestart();
        }

        internal void RequestRestart()
        {
            try { JsonFile.WriteTextAtomic(P.CommandFile, "restart"); } catch { }
        }

        // ======================= Chi tiết =======================

        public void OpenDetails(int page)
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
            try { Directory.CreateDirectory(dir); using (Process.Start("explorer.exe", ProcessUtil.Quote(dir))) { } } catch { }
        }

        // ======================= Đóng cửa sổ =======================

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!ForceCloseWithoutStopping && !_closeConfirmed && (e.CloseReason == CloseReason.UserClosing || e.CloseReason == CloseReason.None))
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

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_detailsForm != null && !_detailsForm.IsDisposed) { _detailsForm.Dispose(); _detailsForm = null; }
                if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
                if (_trayMenu != null) _trayMenu.Dispose();
                if (_trayIcon != null) { _trayIcon.Dispose(); _trayIcon = null; }
                if (_baseIcon != null) { _baseIcon.Dispose(); _baseIcon = null; }
            }
            base.Dispose(disposing);
        }
    }
}
