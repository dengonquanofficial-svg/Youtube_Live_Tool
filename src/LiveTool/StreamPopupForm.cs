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
    /// Cửa sổ pop-up siêu gọn của một luồng (248×134) chạy chung tiến trình UI với MainForm:
    /// luôn hiện trên Taskbar riêng biệt (tách khỏi Màn chính), hỗ trợ thu nhỏ xuống Taskbar và chỉ đóng hẳn khi dừng.
    /// </summary>
    public sealed class StreamPopupForm : Form
    {
        const int SC_OPEN_MAIN = 0x1000;
        const int SC_RENAME_STREAM = 0x1010;

        internal readonly StreamPaths P;
        internal StreamConfig Cfg;
        readonly Action _requestRefresh;
        readonly Action _showMain;
        readonly Label _name;
        readonly StatusPill _statusPill;
        readonly FluentButton _start, _stop, _details;
        readonly Dictionary<string, Label> _m = new Dictionary<string, Label>();
        Icon _baseIcon, _statusIcon;
        Color _iconColor = Color.Empty;
        DetailsForm _detailsForm;
        Point _lastNormalLocation;
        bool _showWithoutActivation;
        bool _shown;
        bool _wasMinimized;
        bool _closeConfirmed;
        bool _stopping;
        bool _runNowMode;
        bool _normalizing;
        DateTime _cfgStamp = DateTime.MinValue;

        /// <summary>Đặt true khi thoát hẳn tiến trình UI: đóng mọi pop-up mà không dừng luồng.</summary>
        public bool ForceCloseWithoutStopping { get; set; }

        internal bool IsStreamActive { get { return Cfg.RunMode != RunModes.Stopped || ProcessUtil.IsEngineRunning(P); } }

        internal string GetMetricText(string key)
        {
            Label lbl;
            return _m.TryGetValue(key, out lbl) ? lbl.Text : "";
        }

        internal string DisplayNameText { get { return _name != null ? _name.Text : ""; } }
        internal string StatusTooltipText { get { return UiKit.GetHint(_statusPill); } }

        protected override bool ShowWithoutActivation
        {
            get { return _showWithoutActivation; }
        }

        public StreamPopupForm(StreamPaths p, StreamConfig cfg, int detailsPage, Action requestRefresh, Action showMain = null, bool activate = true, bool honorSavedMinimized = false)
        {
            P = p;
            Cfg = cfg;
            _requestRefresh = requestRefresh;
            _showMain = showMain;
            _showWithoutActivation = !activate;

            SuspendLayout();
            Theme.ApplyForm(this);
            var title = string.IsNullOrEmpty(cfg.Name) ? p.Name : cfg.Name;
            Text = title;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            ShowInTaskbar = true;
            ClientSize = new Size(248, 134);
            StartPosition = FormStartPosition.Manual;
            try { _baseIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); Icon = _baseIcon; } catch { }

            const int pad = 8, w = 232;
            _name = new Label
            {
                Text = title,
                Font = Theme.BodyBold,
                AutoEllipsis = true,
                UseMnemonic = false,
                TextAlign = ContentAlignment.MiddleLeft,
                Location = new Point(pad, 8),
                Size = new Size(126, 20)
            };
            _statusPill = new StatusPill
            {
                Text = "Đã dừng",
                StatusColor = Theme.Black,
                Height = 20,
                Location = new Point(pad + w - 76, 8)
            };
            UiKit.Hint(_name, title + "\n" + p.Dir);
            Controls.Add(_name);
            Controls.Add(_statusPill);

            var strip = new Panel { Location = new Point(pad, 34), Size = new Size(w, 58), BackColor = Theme.Subtle };
            strip.Paint += (s, e) =>
            {
                int midX = strip.Width / 2;
                int midY = strip.Height / 2;
                using (var pen = new Pen(Theme.CardBorder))
                {
                    e.Graphics.DrawRectangle(pen, 0, 0, strip.Width - 1, strip.Height - 1);
                    e.Graphics.DrawLine(pen, midX, 1, midX, strip.Height - 2);
                    e.Graphics.DrawLine(pen, 1, midY, strip.Width - 2, midY);
                }
            };
            var keys = new[] { "FPS", "Bitrate", "Tốc độ", "Đã phát" };
            int colW = w / 2, rowH = 29;
            for (int i = 0; i < keys.Length; i++)
            {
                int col = i % 2, row = i / 2;
                int cx = col * colW, cy = row * rowH;
                var kl = new Label
                {
                    Text = keys[i],
                    Font = Theme.Small,
                    ForeColor = Theme.SubText,
                    AutoSize = false,
                    Location = new Point(cx + 6, cy + 1),
                    Size = new Size(colW - 10, 13),
                    BackColor = Theme.Subtle,
                    UseMnemonic = false
                };
                var vl = new Label
                {
                    Text = "–",
                    Font = Theme.BodyBold,
                    AutoSize = false,
                    AutoEllipsis = true,
                    Location = new Point(cx + 6, cy + 13),
                    Size = new Size(colW - 10, 15),
                    BackColor = Theme.Subtle,
                    UseMnemonic = false
                };
                strip.Controls.Add(kl);
                strip.Controls.Add(vl);
                _m[keys[i]] = vl;
            }
            UiKit.Hint(_m["Tốc độ"], "1.00x là chuẩn. Dưới 0.95x kéo dài: mạng hoặc ổ đĩa yếu.");
            UiKit.Hint(_m["Đã phát"], "ngày:giờ:phút:giây kể từ lần kết nối gần nhất.");
            Controls.Add(strip);

            _start = new FluentButton("Bắt đầu", ButtonKind.Primary) { Width = 84, Height = 26 };
            _stop = new FluentButton("Dừng", ButtonKind.Secondary) { Width = 64, Height = 26 };
            _details = new FluentButton("Chi tiết", ButtonKind.Secondary) { Width = 72, Height = 26 };
            _start.Location = new Point(pad, 100);
            _stop.Location = new Point(pad + 90, 100);
            _details.Location = new Point(pad + w - 72, 100);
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
            LayoutHeader();

            PlaceWindow(honorSavedMinimized);
            Shown += (s, e) =>
            {
                _shown = true;
                _showWithoutActivation = false;
                RefreshImmediate();
                if (detailsPage >= 0) OpenDetails(detailsPage);
            };
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            TaskbarHelper.SetWindowAppId(Handle, TaskbarHelper.StreamGroupAppId(P.DataDir), true);
            try
            {
                IntPtr sysMenu = Native.GetSystemMenu(Handle, false);
                if (sysMenu != IntPtr.Zero)
                {
                    Native.AppendMenu(sysMenu, Native.MF_SEPARATOR, UIntPtr.Zero, null);
                    Native.AppendMenu(sysMenu, Native.MF_STRING, (UIntPtr)SC_RENAME_STREAM, "Đổi tên luồng...");
                    if (_showMain != null)
                        Native.AppendMenu(sysMenu, Native.MF_STRING, (UIntPtr)SC_OPEN_MAIN, "Mở màn chính");
                }
            }
            catch { }
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            TaskbarHelper.ClearWindowAppId(Handle);
            base.OnHandleDestroyed(e);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_SYSCOMMAND)
            {
                int cmd = unchecked((int)(long)m.WParam) & 0xFFF0;
                if (cmd == SC_RENAME_STREAM)
                {
                    PromptRename(this);
                    return;
                }
                if (_showMain != null && cmd == SC_OPEN_MAIN)
                {
                    _showMain();
                    return;
                }
            }
            base.WndProc(ref m);
        }

        public void RestoreWindow()
        {
            if (IsDisposed) return;
            ShowInTaskbar = true;
            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized)
            {
                if (IsHandleCreated) Native.ShowWindow(Handle, Native.SW_RESTORE);
                WindowState = FormWindowState.Normal;
            }
            if (Left > -10000 && Top > -10000) _lastNormalLocation = Location;
            SavePlacementNow();
            if (IsHandleCreated) Native.SetForegroundWindow(Handle);
            Activate();
            RefreshImmediate();
        }

        void UpdateWindowIcon(Color c)
        {
            if (c == _iconColor || _baseIcon == null) return;
            _iconColor = c;
            IntPtr h = IntPtr.Zero;
            try
            {
                using (var bmp = new Bitmap(32, 32))
                {
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                        using (var small = new Icon(_baseIcon, 32, 32)) g.DrawIcon(small, new Rectangle(0, 0, 32, 32));
                        using (var b = new SolidBrush(Color.White)) g.FillEllipse(b, 16, 16, 15, 15);
                        using (var b = new SolidBrush(c)) g.FillEllipse(b, 18, 18, 11, 11);
                    }
                    h = bmp.GetHicon();
                    Icon icon;
                    using (var tmp = Icon.FromHandle(h)) icon = (Icon)tmp.Clone();
                    var prev = _statusIcon;
                    _statusIcon = icon;
                    Icon = icon;
                    if (prev != null) prev.Dispose();
                }
            }
            catch { }
            finally
            {
                if (h != IntPtr.Zero) Native.DestroyIcon(h);
            }
        }

        // ======================= Vị trí cửa sổ =======================

        string PlacementFile { get { return Path.Combine(P.StateDir, "window.txt"); } }

        void PlaceWindow(bool honorSavedMinimized)
        {
            bool savedMin = false;
            bool loadedPos = false;
            try
            {
                if (File.Exists(PlacementFile))
                {
                    var parts = File.ReadAllText(PlacementFile).Trim().Split(',');
                    int x, y;
                    if (parts.Length >= 2 && int.TryParse(parts[0], out x) && int.TryParse(parts[1], out y) && x > -10000 && y > -10000)
                    {
                        var r = new Rectangle(x, y, Width, Height);
                        if (Screen.AllScreens.Any(sc => sc.WorkingArea.IntersectsWith(r)))
                        {
                            Location = new Point(x, y);
                            loadedPos = true;
                        }
                    }
                    if (parts.Length >= 3 && string.Equals(parts[2].Trim(), "min", StringComparison.OrdinalIgnoreCase))
                        savedMin = true;
                }
            }
            catch { }

            if (!loadedPos)
            {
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

            _lastNormalLocation = Location;
            if (honorSavedMinimized && savedMin)
            {
                WindowState = FormWindowState.Minimized;
                _wasMinimized = true;
            }
        }

        protected override void OnLocationChanged(EventArgs e)
        {
            base.OnLocationChanged(e);
            if (_shown && WindowState == FormWindowState.Normal && Visible && Left > -10000 && Top > -10000)
                _lastNormalLocation = Location;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (!_shown) return;
            if (WindowState == FormWindowState.Minimized)
            {
                if (!_wasMinimized)
                {
                    _wasMinimized = true;
                    SavePlacementNow();
                }
            }
            else if (_wasMinimized)
            {
                _wasMinimized = false;
                if (WindowState == FormWindowState.Normal && Left > -10000 && Top > -10000)
                    _lastNormalLocation = Location;
                SavePlacementNow();
                RefreshImmediate();
            }
        }

        protected override void OnResizeEnd(EventArgs e)
        {
            base.OnResizeEnd(e);
            SavePlacementNow();
        }

        public void SavePlacementNow()
        {
            if (!IsHandleCreated) return;
            try
            {
                if (WindowState == FormWindowState.Normal && Visible && Left > -10000 && Top > -10000)
                    _lastNormalLocation = Location;
                if (_lastNormalLocation.X <= -10000 || _lastNormalLocation.Y <= -10000) return;
                var content = _lastNormalLocation.X + "," + _lastNormalLocation.Y + (WindowState == FormWindowState.Minimized ? ",min" : "");
                JsonFile.WriteTextAtomic(PlacementFile, content);
            }
            catch { }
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

        void LayoutHeader()
        {
            if (_name == null || _statusPill == null || ClientSize.Width <= 0) return;
            int margin = Theme.Scale(this, 8);
            int gap = Theme.Scale(this, 6);
            int maxPillW = Math.Min(Theme.Scale(this, 122), Math.Max(48, ClientSize.Width / 2 + Theme.Scale(this, 12)));
            int pillW = _statusPill.GetPreferredWidth(maxPillW);
            int pillY = _name.Top + Math.Max(0, (_name.Height - _statusPill.Height) / 2);
            _statusPill.SetBounds(ClientSize.Width - margin - pillW, pillY, pillW, _statusPill.Height);
            _name.Width = Math.Max(Theme.Scale(this, 40), _statusPill.Left - _name.Left - gap);
        }

        protected override void OnLayout(LayoutEventArgs levent)
        {
            base.OnLayout(levent);
            LayoutHeader();
        }

        static string ShortPillLabel(Theme.StateInfo info, StreamStatus st, bool stopping)
        {
            if (stopping) return "Đang dừng...";
            switch (info.State)
            {
                case StreamStates.Live: return "Đang phát";
                case StreamStates.Reconnecting: return st != null && st.RetryInSec > 0 ? "Nối lại (" + st.RetryInSec + "s)" : "Đang nối lại";
                case StreamStates.Preparing: return "Chuẩn bị";
                case StreamStates.Waiting: return "Chờ lịch";
                case StreamStates.Error: return "Lỗi";
                case StreamStates.Lost: return "Mất liên lạc";
                default: return "Đã dừng";
            }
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
            var pillText = ShortPillLabel(info, st, _stopping);
            var formTitle = streamTitle + " · " + pillText;
            if (Text != formTitle) Text = formTitle;
            UpdateWindowIcon(color);

            if (!Visible || WindowState == FormWindowState.Minimized) return;

            if (_name.Text != streamTitle) _name.Text = streamTitle;
            bool headerChanged = _statusPill.Text != pillText;
            _statusPill.StatusColor = color;
            if (headerChanged) _statusPill.Text = pillText;
            LayoutHeader();

            bool live = info.State == StreamStates.Live && st != null && !_stopping;
            var since = st != null ? StreamStatus.ParseIso(st.LiveSinceUtc) : null;
            SetText(_m["FPS"], live && st.Fps > 0 ? st.Fps.ToString("0", CultureInfo.InvariantCulture) : "–");
            SetText(_m["Bitrate"], live ? ProcessUtil.FormatBitrate(st.BitrateKbps) : "–");
            SetText(_m["Tốc độ"], live && st.Speed > 0 ? st.Speed.ToString("0.00", CultureInfo.InvariantCulture) + "x" : "–");
            var spColor = live && st.Speed > 0 && st.Speed < 0.95 ? Theme.Danger : Theme.Text;
            if (_m["Tốc độ"].ForeColor != spColor) _m["Tốc độ"].ForeColor = spColor;
            SetText(_m["Đã phát"], live && since != null ? ProcessUtil.FormatUptime(DateTime.UtcNow - since.Value) : "–");

            var tipParts = new List<string> { stateText, Cfg.Schedule.Describe() };
            if (live && !string.IsNullOrEmpty(st.CurrentFile))
                tipParts.Add("Đang phát: " + st.CurrentFile + (string.IsNullOrEmpty(st.NextFile) ? "" : " → " + st.NextFile));
            else if (info.State == StreamStates.Lost)
                tipParts.Add("Engine không phản hồi; Tự phục hồi sẽ bật lại (nếu đã bật).");
            else if (st != null && alive && Cfg.RunMode != RunModes.Stopped && !string.IsNullOrEmpty(st.ScheduleText))
                tipParts.Add(st.ScheduleText);
            if (st != null && alive && Cfg.RunMode != RunModes.Stopped && st.UsingBackupServer)
                tipParts.Add("Đang dùng máy chủ dự phòng YouTube (?backup=1).");
            var err = st != null && alive && Cfg.RunMode != RunModes.Stopped ? (st.LastError ?? "") : "";
            if (string.IsNullOrEmpty(err) && Cfg.ActiveVideos().Any(v => v.Critical))
                err = "Có video RTMP không nhận: xem Chi tiết → Video.";
            if (!string.IsNullOrEmpty(err)) tipParts.Add(err);
            if (st != null && alive && st.RestartCount > 0) tipParts.Add("Kết nối lại: " + st.RestartCount + " lần");
            UiKit.Hint(_statusPill, string.Join("\n", tipParts.ToArray()));
            UiKit.Hint(_name, streamTitle + "\n" + P.Dir);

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
                if (!string.IsNullOrEmpty(disk.Name)) Cfg.Name = disk.Name;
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

        bool ConfirmDuplicateKeyBeforeStart()
        {
            var key = Cfg.GetStreamKey();
            if (string.IsNullOrEmpty(key)) return true;
            var dupStream = StreamRepository.FindDuplicateKeyStream(P.AppDir, P.DataDir, key, P.Dir);
            if (dupStream == null) return true;
            return FluentDialog.Confirm(DialogOwner, "Trùng Stream Key",
                "Stream key của luồng này trùng với luồng \"" + dupStream + "\".",
                "Mỗi luồng chạy song song phải dùng 1 Stream Key riêng; dùng trùng key sẽ khiến 2 luồng đá nhau ngắt sóng liên tục.",
                "Vẫn bắt đầu", false);
        }

        public bool RenameStream(string newName, out string error)
        {
            if (!StreamProvisioner.RenameStreamDisplayName(P, newName, out error))
                return false;
            var trimmed = newName.Trim();
            Cfg.Name = trimmed;
            try { if (File.Exists(P.ConfigFile)) _cfgStamp = File.GetLastWriteTimeUtc(P.ConfigFile); } catch { }
            RefreshImmediate();
            if (_detailsForm != null && !_detailsForm.IsDisposed)
                _detailsForm.RefreshStatus(ProcessUtil.IsEngineRunning(P));
            return true;
        }

        public bool PromptRename(IWin32Window owner = null)
        {
            var cur = string.IsNullOrEmpty(Cfg.Name) ? P.Name : Cfg.Name;
            var next = FluentDialog.Prompt(owner ?? DialogOwner, "Đổi tên luồng",
                "Chỉ đổi tên hiển thị của luồng (giữ nguyên thư mục, không làm gián đoạn luồng đang phát).",
                cur,
                val => StreamProvisioner.ValidateDisplayName(P.AppDir, P.DataDir, P.Dir, val),
                "Lưu tên");
            if (next == null) return false;
            if (string.Equals(next, cur, StringComparison.Ordinal)) return true;
            string err;
            if (!RenameStream(next, out err))
            {
                FluentDialog.Error(owner ?? DialogOwner, "Không đổi được tên luồng", err);
                return false;
            }
            return true;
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
            if (!ConfirmDuplicateKeyBeforeStart()) return;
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
            if (!ConfirmDuplicateKeyBeforeStart()) return;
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
                closing ? "Muốn thu gọn cửa sổ mà vẫn phát: bấm thu nhỏ (–) xuống thanh tác vụ (Taskbar)." : null,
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
                    if (WindowState == FormWindowState.Minimized) RestoreWindow();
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
            }
            base.Dispose(disposing);
            if (disposing)
            {
                if (_statusIcon != null) { _statusIcon.Dispose(); _statusIcon = null; }
                if (_baseIcon != null) { _baseIcon.Dispose(); _baseIcon = null; }
            }
        }
    }
}
