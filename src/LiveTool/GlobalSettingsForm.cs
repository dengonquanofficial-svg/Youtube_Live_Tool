using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using LiveTool.Core;
using LiveTool.Ui;

namespace LiveTool.Manager
{
    public sealed class GlobalSettingsForm : Form
    {
        readonly string _appDir;
        readonly string _dataDir;
        readonly ToggleSwitch _recovery, _service;
        readonly InputBox _server, _extra, _clientId, _clientSecret;
        readonly NumberBox _stall, _backoff, _stable, _keyframe, _minDur, _logDays, _logMb;
        readonly ToggleSwitch _warnAudio, _warnVfr, _warnMix;
        readonly SelectBox _import;
        readonly Label _driveState, _serviceState;
        bool _loading;

        public GlobalSettingsForm(string appDir, string dataDir)
        {
            _appDir = appDir;
            _dataDir = dataDir;
            Theme.ApplyForm(this);
            Text = "Cài đặt chung · Youtube Live Tool";
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(740, 680);
            ShowIcon = false;
            MinimumSize = new Size(640, 460);
            ShowInTaskbar = false;
            MinimizeBox = false;

            var footer = new Panel { Dock = DockStyle.Bottom, Height = 54, BackColor = Theme.Card, Padding = new Padding(18, 12, 18, 12) };
            footer.Paint += (s, e) => { using (var p = new Pen(Theme.CardBorder)) e.Graphics.DrawLine(p, 0, 0, footer.Width, 0); };
            var ver = new Label { Text = "Youtube Live Tool v" + Application.ProductVersion, Font = Theme.Small, ForeColor = Theme.SubText, AutoSize = true, UseMnemonic = false, BackColor = Theme.Card };
            var saveAll = new FluentButton("Lưu cài đặt", ButtonKind.Primary) { Width = 112 };
            saveAll.Click += (s, e) => SaveAll();
            var closeBtn = new FluentButton("Đóng", ButtonKind.Secondary) { DialogResult = DialogResult.Cancel };
            var footerBtns = UiKit.ButtonRow(true, saveAll, closeBtn);
            footerBtns.Dock = DockStyle.Right;
            footer.Controls.Add(footerBtns);
            footer.Controls.Add(ver);
            footer.Layout += (s, e) => ver.Location = new Point(18, Math.Max(0, (footer.Height - ver.Height) / 2));
            CancelButton = closeBtn;

            var host = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Window };
            Controls.Add(host);
            Controls.Add(footer);
            Panel scroller;
            var page = UiKit.ScrollPage(host, out scroller);
            var s0 = RootSettings.Load(dataDir);

            // ---- Phát ----
            var out1 = page.Add(new CardPanel());
            out1.Add(UiKit.Heading("Phát", "Áp dụng cho mọi luồng. Luồng đang phát nhận thay đổi máy chủ ở lần kết nối lại tiếp theo; các ngưỡng tự phục hồi có hiệu lực ngay."));
            _server = UiKit.TextBox(s0.Server, 230);
            var def = new FluentButton("Mặc định", ButtonKind.Secondary);
            def.Width = Math.Max(74, def.Width);
            def.Click += (s, e) => _server.Text = StreamConfig.DefaultServer;
            var serverBox = new Panel { Width = 310, Height = _server.Height, BackColor = Theme.Card };
            serverBox.Controls.Add(_server);
            serverBox.Controls.Add(def);
            serverBox.Layout += (s, e) =>
            {
                int gap = Theme.Scale(serverBox, 6);
                int btnW = def.Width;
                int boxW = Math.Max(Theme.Scale(serverBox, 80), serverBox.ClientSize.Width - btnW - gap);
                _server.SetBounds(0, 0, boxW, serverBox.ClientSize.Height);
                def.SetBounds(serverBox.ClientSize.Width - btnW, 0, btnW, serverBox.ClientSize.Height);
            };
            const string serverHint = "Giữ mặc định rtmp://a.rtmp.youtube.com/live2 (hoặc rtmps://a.rtmps.youtube.com/live2) để LiveEngine tự chuyển sang máy chủ dự phòng ?backup=1 khi lỗi 3 lần liên tiếp. Nhập \"demo\" để phát thử không gửi đi đâu.";
            UiKit.Hint(_server, serverHint);
            out1.Add(new SettingRow("Máy chủ RTMP", serverHint, serverBox, 310));
            _stall = Num(10, 300, s0.StallTimeoutSec);
            out1.Add(new SettingRow("Phát hiện treo sau (giây)", "Không có dữ liệu mới quá thời gian này thì khởi động lại ffmpeg. Khuyến nghị 30.", _stall, 90));
            _backoff = Num(5, 600, s0.BackoffMaxSec);
            out1.Add(new SettingRow("Chờ kết nối lại tối đa (giây)", "Khi kết nối thất bại liên tục, thời gian chờ tăng dần 2 → 5 → 10 → 30 → 60 giây, không vượt mức này.", _backoff, 90));
            _stable = Num(1, 120, s0.StableResetMin);
            out1.Add(new SettingRow("Coi là ổn định sau (phút)", "Phát liên tục đủ lâu thì thời gian chờ quay về 2 giây. Khuyến nghị 10.", _stable, 90));
            _extra = UiKit.TextBox(s0.ExtraOutputArgs, 310);
            out1.Add(new SettingRow("Tham số ffmpeg thêm", "Nâng cao (ví dụ -rtmp_buffer 100). Chặn các cờ nguy hiểm (-i, -f, -vf, ghi file...).", _extra, 310));

            // ---- Nhật ký ----
            var logs = page.Add(new CardPanel());
            logs.Add(UiKit.Heading("Nhật ký", "Log theo ngày giờ Việt Nam (UTC+7), tự xoá khi quá hạn để chạy nhiều năm không đầy ổ đĩa."));
            _logDays = Num(1, 365, s0.LogKeepDays);
            logs.Add(new SettingRow("Giữ log trong (ngày)", "Log cũ hơn số ngày này bị xoá. Khuyến nghị 7.", _logDays, 90));
            _logMb = Num(2, 2000, s0.LogMaxMB);
            logs.Add(new SettingRow("Dung lượng log mỗi luồng (MB)", "Vượt mức này thì xoá log cũ nhất trước. Khuyến nghị 20.", _logMb, 90));
            var pruneNow = new FluentButton("Dọn log ngay", ButtonKind.Secondary);
            pruneNow.Click += (s, e) => PruneLogsNow();
            logs.Add(UiKit.ButtonRow(false, pruneNow));

            // ---- Kiểm tra video ----
            var vr = page.Add(new CardPanel());
            vr.Add(UiKit.Heading("Video", "Kiểm tra bằng ffmpeg.exe. Quy tắc chỉ để cảnh báo, không bao giờ chặn phát."));
            _import = new SelectBox(230, "Sao chép", "Liên kết cứng (cùng ổ đĩa)", "Di chuyển");
            _import.SelectedIndex = s0.ImportMethod == "auto" ? 1 : s0.ImportMethod == "move" ? 2 : 0;
            vr.Add(new SettingRow("Cách đưa video vào luồng", "Sao chép (mặc định): tạo bản sao.\nLiên kết cứng: cùng ổ NTFS xong ngay, không tốn dung lượng.\nDi chuyển: chuyển hẳn file gốc vào thư mục luồng.", _import, 230));
            _keyframe = Num(0, 60, s0.Rules.MaxKeyframeSec);
            vr.Add(new SettingRow("Keyframe tối đa (giây)", "Cảnh báo khi khoảng cách keyframe lớn hơn mức này (YouTube Live yêu cầu ≤ 4). 0 = không kiểm tra (nhanh hơn khi thêm nhiều video).", _keyframe, 90));
            _minDur = Num(0, 3600, s0.Rules.MinDurationSec);
            vr.Add(new SettingRow("Thời lượng tối thiểu (giây)", "Cảnh báo video ngắn hơn mức này. 0 = không kiểm tra.", _minDur, 90));
            _warnAudio = new ToggleSwitch { Checked = s0.Rules.WarnNoAudio };
            vr.Add(new SettingRow("Cảnh báo video không có tiếng", null, _warnAudio, 44));
            _warnVfr = new ToggleSwitch { Checked = s0.Rules.WarnVariableFps };
            vr.Add(new SettingRow("Cảnh báo FPS không đều", "Video quay điện thoại thường có FPS thay đổi.", _warnVfr, 44));
            _warnMix = new ToggleSwitch { Checked = s0.Rules.WarnPlaylistMismatch };
            vr.Add(new SettingRow("Cảnh báo playlist khác thông số", "Khác độ phân giải/FPS/âm thanh dễ giật hoặc mất tiếng khi chuyển bài.", _warnMix, 44));

            // ---- Hệ thống & Windows Service ----
            var sys = page.Add(new CardPanel());
            sys.Add(UiKit.Heading("Hệ thống & Tự phục hồi", "Tự phục hồi chạy bằng LiveWatchdog.exe (~70 KB). Chế độ Windows Service cần quyền Admin để bật VPS tự phát trước khi đăng nhập."));
            _recovery = new ToggleSwitch();
            sys.Add(new SettingRow("Tự phục hồi (Task Scheduler)", "Kiểm tra mỗi 2 phút và khi đăng nhập Windows (không giới hạn pin/72 giờ).", _recovery, 44));
            _service = new ToggleSwitch();
            _serviceState = new Label { Font = Theme.Small, ForeColor = Theme.SubText, BackColor = Theme.Card, AutoSize = false, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
            var svcBox = new Panel { Width = 310, Height = 28, BackColor = Theme.Card };
            svcBox.Controls.Add(_service);
            svcBox.Controls.Add(_serviceState);
            svcBox.Layout += (s, e) =>
            {
                int gap = Theme.Scale(svcBox, 10);
                _service.Location = new Point(0, Math.Max(0, (svcBox.ClientSize.Height - _service.Height) / 2));
                int sx = _service.Right + gap;
                _serviceState.SetBounds(sx, 0, Math.Max(40, svcBox.ClientSize.Width - sx), svcBox.ClientSize.Height);
            };
            sys.Add(new SettingRow("Windows Service (VPS 24/7)", "Chạy LiveWatchdog dạng dịch vụ hệ thống (Start=Auto, tự bật lại luồng ngay cả khi VPS reboot chưa đăng nhập và không chết khi RDP Log off). Tự khoá ACL thư mục dữ liệu chỉ cho bạn + SYSTEM + Admin.", svcBox, 310));

            var exe = Application.ExecutablePath;
            var desk = new ToggleSwitch();
            var start = new ToggleSwitch();
            sys.Add(new SettingRow("Shortcut trên Desktop", null, desk, 44));
            sys.Add(new SettingRow("Shortcut trong Start Menu", null, start, 44));

            _loading = true;
            bool svcOn = false;
            try { svcOn = ServiceManager.IsInstalled(dataDir); } catch { }
            _service.Checked = svcOn;
            try { _recovery.Checked = Recovery.IsEnabled(dataDir); } catch { }
            _recovery.Enabled = !svcOn;
            UpdateServiceLabel(svcOn);
            desk.Checked = Shortcuts.PointsTo(Shortcuts.DesktopPath, exe);
            start.Checked = Shortcuts.PointsTo(Shortcuts.StartMenuPath, exe) || Shortcuts.PointsTo(Shortcuts.LegacyStartMenuPath, exe);
            _loading = false;

            _recovery.CheckedChanged += (s, e) => Toggle(_recovery, () => { if (_recovery.Checked) Recovery.Enable(_appDir, _dataDir); else Recovery.Disable(_dataDir); });
            _service.CheckedChanged += (s, e) => ToggleService();
            desk.CheckedChanged += (s, e) => Toggle(desk, () => { if (desk.Checked) Shortcuts.Create(Shortcuts.DesktopPath, exe); else Shortcuts.Remove(Shortcuts.DesktopPath); });
            start.CheckedChanged += (s, e) => Toggle(start, () =>
            {
                if (start.Checked)
                {
                    Shortcuts.Create(Shortcuts.StartMenuPath, exe);
                    try { Shortcuts.Remove(Shortcuts.LegacyStartMenuPath); } catch { }
                }
                else
                {
                    Shortcuts.Remove(Shortcuts.StartMenuPath);
                    try { Shortcuts.Remove(Shortcuts.LegacyStartMenuPath); } catch { }
                    Shortcuts.RemoveStartMenuFolderIfEmpty();
                }
            });

            // ---- Google Drive ----
            var drive = page.Add(new CardPanel());
            drive.Add(UiKit.Heading("Google Drive (tuỳ chọn)",
                "Dùng OAuth client Desktop app của riêng bạn (chỉ xin quyền đọc)."));
            _clientId = UiKit.TextBox(s0.GoogleClientId, 310);
            drive.Add(new SettingRow("Client ID", null, _clientId, 310));
            _clientSecret = UiKit.TextBox(Secret.Unprotect(s0.GoogleClientSecretProtected) ?? "", 310);
            _clientSecret.Password = true;
            drive.Add(new SettingRow("Client secret", null, _clientSecret, 310));
            var connect = new FluentButton("Kết nối...", ButtonKind.Primary);
            var disconnect = new FluentButton("Ngắt", ButtonKind.Secondary);
            _driveState = UiKit.Text("", Theme.Body, Theme.SubText);
            connect.Click += (s, e) => Connect();
            disconnect.Click += (s, e) =>
            {
                var st = RootSettings.Load(_dataDir);
                st.GoogleRefreshTokenProtected = ""; st.GoogleConnectedAt = "";
                st.Save(_dataDir);
                UpdateDriveState();
            };
            drive.Add(UiKit.ButtonRow(false, connect, disconnect, _driveState));
            _driveState.Margin = new Padding(4, 7, 0, 0);
            UpdateDriveState();

            // ---- Thư mục ----
            var folders = page.Add(new CardPanel());
            folders.Add(UiKit.Heading("Thư mục", "Mở nhanh thư mục lưu video/cấu hình luồng hoặc thư mục cài đặt chương trình."));
            var openData = new FluentButton("Mở thư mục dữ liệu", ButtonKind.Secondary);
            openData.Click += (s, e) => StreamPopupForm.OpenFolder(_dataDir);
            UiKit.Hint(openData, _dataDir);
            var openApp = new FluentButton("Mở thư mục chương trình", ButtonKind.Secondary);
            openApp.Click += (s, e) => StreamPopupForm.OpenFolder(_appDir);
            UiKit.Hint(openApp, _appDir);
            folders.Add(UiKit.ButtonRow(false, openData, openApp));
        }

        void UpdateServiceLabel(bool installed)
        {
            if (!installed)
            {
                _serviceState.Text = "Tắt (dùng Task Scheduler theo tài khoản)";
                _serviceState.ForeColor = Theme.SubText;
                return;
            }
            bool running = ServiceManager.IsRunning(_dataDir);
            _serviceState.Text = running ? "✓ Đang chạy nền (System Service)" : "Đã cài (đang dừng)";
            _serviceState.ForeColor = running ? Theme.Green : Theme.Yellow;
        }

        void ToggleService()
        {
            if (_loading) return;
            bool enable = _service.Checked;
            if (enable)
            {
                if (!FluentDialog.Confirm(this, "Bật Windows Service?",
                    "Cài đặt dịch vụ hệ thống (cần quyền Administrator/UAC) và tự động khoá quyền NTFS thư mục dữ liệu chỉ cho bạn + SYSTEM + Admin.",
                    "Các luồng đang chạy không bị gián đoạn.", "Bật Service", false))
                {
                    _loading = true; _service.Checked = false; _loading = false;
                    return;
                }
                bool cancelled;
                var err = ProgressDialog.Run(this, "Đang bật Windows Service", (dlg, ct) =>
                {
                    ServiceManager.EnableService(this, _appDir, _dataDir, msg => dlg.Report(msg, -1));
                }, out cancelled, false);
                if (err != null)
                {
                    _loading = true; _service.Checked = false; _loading = false;
                    UpdateServiceLabel(false);
                    FluentDialog.Error(this, "Không bật được Windows Service", err.Message);
                    return;
                }
                _recovery.Enabled = false;
                _loading = true; _recovery.Checked = false; _loading = false;
                UpdateServiceLabel(true);
                FluentDialog.Info(this, "Đã bật Windows Service", "Các luồng sẽ tự bật lại khi VPS khởi động lại mà không cần đăng nhập.");
            }
            else
            {
                if (!FluentDialog.Confirm(this, "Tắt Windows Service?",
                    "Gỡ dịch vụ hệ thống (cần quyền Administrator/UAC) và chuyển về chế độ Task Scheduler theo tài khoản hiện tại.",
                    "Các luồng đang chạy vẫn giữ nguyên.", "Tắt Service", false))
                {
                    _loading = true; _service.Checked = true; _loading = false;
                    return;
                }
                bool cancelled;
                var err = ProgressDialog.Run(this, "Đang tắt Windows Service", (dlg, ct) =>
                {
                    ServiceManager.DisableService(this, _appDir, _dataDir, true, msg => dlg.Report(msg, -1));
                }, out cancelled, false);
                if (err != null)
                {
                    _loading = true; _service.Checked = true; _loading = false;
                    UpdateServiceLabel(true);
                    FluentDialog.Error(this, "Không tắt được Windows Service", err.Message);
                    return;
                }
                _recovery.Enabled = true;
                _loading = true; try { _recovery.Checked = Recovery.IsEnabled(_dataDir); } catch { } _loading = false;
                UpdateServiceLabel(false);
                FluentDialog.Info(this, "Đã tắt Windows Service", "Đã chuyển lại sang chế độ người dùng (CurrentUser DPAPI + Task Scheduler).");
            }
        }

        static NumberBox Num(int min, int max, int value) { return new NumberBox(min, max, value, 90); }

        void Toggle(ToggleSwitch t, Action act)
        {
            if (_loading) return;
            try { act(); }
            catch (Exception ex)
            {
                FluentDialog.Error(this, "Không đổi được cài đặt", ex.Message);
                _loading = true; t.Checked = !t.Checked; _loading = false;
            }
        }

        void SaveAll()
        {
            var server = _server.Text.Trim();
            if (!server.StartsWith("rtmp://", StringComparison.OrdinalIgnoreCase) && !server.StartsWith("rtmps://", StringComparison.OrdinalIgnoreCase) && !StreamConfig.IsDemoServer(server))
            { FluentDialog.Error(this, "Máy chủ không hợp lệ", "Phải bắt đầu bằng rtmp:// hoặc rtmps://"); _server.Focus(); return; }

            var extra = _extra.Text.Trim();
            string extraErr;
            if (!StreamConfig.ValidateExtraOutputArgs(extra, out extraErr))
            { FluentDialog.Error(this, "Tham số ffmpeg thêm không hợp lệ", extraErr); _extra.Focus(); return; }

            var s = RootSettings.Load(_dataDir);
            s.Server = server;
            s.ExtraOutputArgs = extra;
            s.StallTimeoutSec = (int)_stall.Value;
            s.BackoffMaxSec = (int)_backoff.Value;
            s.StableResetMin = (int)_stable.Value;
            s.LogKeepDays = (int)_logDays.Value;
            s.LogMaxMB = (int)_logMb.Value;
            s.ImportMethod = _import.SelectedIndex == 1 ? "auto" : _import.SelectedIndex == 2 ? "move" : "copy";
            s.Rules.MaxKeyframeSec = (int)_keyframe.Value;
            s.Rules.MinDurationSec = (int)_minDur.Value;
            s.Rules.WarnNoAudio = _warnAudio.Checked;
            s.Rules.WarnVariableFps = _warnVfr.Checked;
            s.Rules.WarnPlaylistMismatch = _warnMix.Checked;
            s.Save(_dataDir);
            VideoRules.Current = s.Rules;

            int synced = 0, failed = 0;
            foreach (var e in StreamRepository.Scan(_appDir, _dataDir))
            {
                if (e.Config == null) continue;
                try
                {
                    // Đọc mới lại ngay trước khi lưu để tránh ghi đè RunMode / Videos / StreamKey vừa sửa.
                    var fresh = StreamConfig.Load(e.Paths);
                    if (fresh == null) continue;
                    bool changed = fresh.Server != s.Server
                        || fresh.ExtraOutputArgs != s.ExtraOutputArgs
                        || fresh.StallTimeoutSec != s.StallTimeoutSec
                        || fresh.BackoffMaxSec != s.BackoffMaxSec
                        || fresh.StableResetMin != s.StableResetMin;
                    if (!changed) continue;
                    s.ApplyTo(fresh);
                    fresh.Save(e.Paths);
                    synced++;
                }
                catch { failed++; }
            }
            if (failed > 0) FluentDialog.Error(this, "Lưu chưa đủ", "Đã lưu cài đặt chung và đồng bộ " + synced + " luồng, lỗi " + failed + " luồng.");
            else
            {
                var extraMsg = synced > 0 ? " Đã đồng bộ thông số phát cho " + synced + " luồng." : "";
                FluentDialog.Info(this, "Đã lưu cài đặt", "Toàn bộ cài đặt chung (Phát, Nhật ký, Video) đã được lưu." + extraMsg);
            }
        }

        void PruneLogsNow()
        {
            var s = RootSettings.Load(_dataDir);
            s.LogKeepDays = (int)_logDays.Value;
            s.LogMaxMB = (int)_logMb.Value;
            s.Save(_dataDir);
            int n = 0;
            var dirs = new List<string> { RootPaths.LogsDirOf(_dataDir) };
            foreach (var e in StreamRepository.Scan(_appDir, _dataDir)) dirs.Add(e.Paths.LogsDir);
            foreach (var d in dirs)
            {
                try { var l = new RotatingLog(d, "_"); s.ApplyLogLimits(l); l.Prune(); n++; } catch { }
            }
            FluentDialog.Info(this, "Đã dọn log", "Đã dọn " + n + " thư mục log theo giới hạn hiện tại.");
        }

        internal string DriveStateText { get { return _driveState.Text; } }

        void UpdateDriveState()
        {
            var s = RootSettings.Load(_dataDir);
            if (s.GoogleConnected)
            {
                _driveState.Text = "✓ Đã kết nối " + s.GoogleConnectedAt;
                _driveState.ForeColor = Theme.Green;
            }
            else if (s.GoogleTokenCorrupted)
            {
                _driveState.Text = "Không giải mã được (hãy kết nối lại)";
                _driveState.ForeColor = Theme.Danger;
            }
            else
            {
                _driveState.Text = "Chưa kết nối";
                _driveState.ForeColor = Theme.SubText;
            }
        }

        void Connect()
        {
            var id = _clientId.Text.Trim();
            var secret = _clientSecret.Text.Trim();
            if (id.Length == 0 || secret.Length == 0) { FluentDialog.Error(this, "Thiếu thông tin", "Hãy nhập Client ID và Client secret."); return; }
            string refresh = null;
            bool cancelled;
            var err = ProgressDialog.Run(this, "Kết nối Google Drive", (dlg, ct) =>
            {
                dlg.Report("Đăng nhập trong trình duyệt (tối đa 5 phút)...", -1);
                refresh = GoogleDrive.SignIn(id, secret, ct);
            }, out cancelled);
            if (err != null && !(err is OperationCanceledException)) { FluentDialog.Error(this, "Kết nối thất bại", err.Message); return; }
            if (refresh == null) return;
            var s = RootSettings.Load(_dataDir);
            s.GoogleClientId = id;
            s.GoogleClientSecretProtected = Secret.Protect(secret, s.UseServiceMode);
            s.GoogleRefreshTokenProtected = Secret.Protect(refresh, s.UseServiceMode);
            s.GoogleConnectedAt = VnClock.FormatDisplay(VnClock.Now);
            s.Save(_dataDir);
            UpdateDriveState();
        }
    }
}
