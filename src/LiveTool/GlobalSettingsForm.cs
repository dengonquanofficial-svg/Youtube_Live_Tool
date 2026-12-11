using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using LiveTool.Core;
using LiveTool.Ui;

namespace LiveTool.Manager
{
    /// <summary>Cài đặt chung: cài đặt phát dùng chung cho mọi luồng, hệ thống (tự phục hồi, shortcut), Google Drive.</summary>
    sealed class GlobalSettingsForm : Form
    {
        readonly string _root;
        readonly ToggleSwitch _recovery;
        readonly InputBox _server, _extra, _clientId, _clientSecret;
        readonly NumberBox _stall, _backoff, _stable, _keyframe, _minDur, _logDays, _logMb;
        readonly ToggleSwitch _warnAudio, _warnVfr, _warnMix;
        readonly SelectBox _import;
        readonly Label _driveState;
        bool _loading;

        public GlobalSettingsForm(string root)
        {
            _root = root;
            Theme.ApplyForm(this);
            Text = "Cài đặt chung · Youtube Live Tool";
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(720, 620);
            ShowIcon = false;
            MinimumSize = new Size(620, 400);
            ShowInTaskbar = false;
            MinimizeBox = false;
            var host = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Window };
            Controls.Add(host);
            Panel scroller;
            var page = UiKit.ScrollPage(host, out scroller);
            var s0 = RootSettings.Load(root);

            // ---- Phát (dùng chung cho mọi luồng) ----
            var out1 = page.Add(new CardPanel());
            out1.Add(UiKit.Heading("Phát", "Áp dụng cho mọi luồng. Luồng đang phát nhận thay đổi máy chủ ở lần kết nối lại tiếp theo; các ngưỡng tự phục hồi có hiệu lực ngay."));
            _server = UiKit.TextBox(s0.Server, 230);
            var def = new FluentButton("Mặc định", ButtonKind.Secondary) { Width = 74 };
            def.Click += (s, e) => _server.Text = StreamConfig.DefaultServer;
            var serverBox = new Panel { Width = 310, Height = _server.Height, BackColor = Theme.Card };
            _server.Location = new Point(0, 0);
            def.SetBounds(236, 0, 74, _server.Height);
            serverBox.Controls.Add(_server);
            serverBox.Controls.Add(def);
            out1.Add(new SettingRow("Máy chủ RTMP", "Mặc định: máy chủ chính của YouTube (rtmp://a.rtmp.youtube.com/live2). Nhập \"demo\" để phát thử không gửi đi đâu.", serverBox, 310));
            _stall = Num(10, 300, s0.StallTimeoutSec);
            out1.Add(new SettingRow("Phát hiện treo sau (giây)", "Không có dữ liệu mới quá thời gian này thì khởi động lại ffmpeg. Khuyến nghị 30.", _stall, 90));
            _backoff = Num(5, 600, s0.BackoffMaxSec);
            out1.Add(new SettingRow("Chờ kết nối lại tối đa (giây)", "Khi kết nối thất bại liên tục, thời gian chờ tăng dần 2 → 5 → 10 → 30 → 60 giây, không vượt mức này. Khuyến nghị 60.", _backoff, 90));
            _stable = Num(1, 120, s0.StableResetMin);
            out1.Add(new SettingRow("Coi là ổn định sau (phút)", "Phát liên tục đủ lâu thì thời gian chờ quay về 2 giây. Khuyến nghị 10.", _stable, 90));
            _extra = UiKit.TextBox(s0.ExtraOutputArgs, 310);
            out1.Add(new SettingRow("Tham số ffmpeg thêm", "Nâng cao. Để trống nếu không chắc. Được chèn trước địa chỉ RTMP.", _extra, 310));
            var save = new FluentButton("Lưu cho mọi luồng", ButtonKind.Primary);
            save.Click += (s, e) => SaveOutput();
            out1.Add(UiKit.ButtonRow(false, save));

            // ---- Nhật ký ----
            var logs = page.Add(new CardPanel());
            logs.Add(UiKit.Heading("Nhật ký", "Log cũ được tự xoá để chạy nhiều tháng không đầy ổ đĩa. Áp dụng cho mọi luồng trong vòng 10 phút, không cần khởi động lại luồng."));
            _logDays = Num(1, 365, s0.LogKeepDays);
            logs.Add(new SettingRow("Giữ log trong (ngày)", "Log cũ hơn số ngày này bị xoá. Khuyến nghị 7.", _logDays, 90));
            _logMb = Num(2, 2000, s0.LogMaxMB);
            logs.Add(new SettingRow("Dung lượng log mỗi luồng (MB)", "Vượt mức này thì xoá log cũ nhất trước. Khuyến nghị 20 (một luồng thường chỉ ghi vài MB mỗi tháng).", _logMb, 90));
            var saveLog = new FluentButton("Lưu", ButtonKind.Primary);
            saveLog.Click += (s, e) => SaveLogs();
            var pruneNow = new FluentButton("Dọn log ngay", ButtonKind.Secondary);
            pruneNow.Click += (s, e) => PruneLogsNow();
            logs.Add(UiKit.ButtonRow(false, saveLog, pruneNow));

            // ---- Kiểm tra video ----
            var vr = page.Add(new CardPanel());
            vr.Add(UiKit.Heading("Video", "Các quy tắc kiểm tra chỉ để cảnh báo, không bao giờ chặn phát. Mặc định chấp nhận mọi video. Định dạng RTMP không nhận (không phải H.264, tiếng không phải AAC/MP3) luôn được báo vì luồng sẽ không phát được."));
            _import = new SelectBox(230, "Sao chép", "Liên kết cứng (cùng ổ đĩa)", "Di chuyển");
            _import.SelectedIndex = s0.ImportMethod == "auto" ? 1 : s0.ImportMethod == "move" ? 2 : 0;
            vr.Add(new SettingRow("Cách đưa video vào luồng", "Sao chép (mặc định): tạo bản sao trong thư mục luồng, file gốc giữ nguyên.\nLiên kết cứng: cùng ổ đĩa thì xong ngay và không tốn thêm dung lượng (khác ổ thì tự sao chép).\nDi chuyển: chuyển hẳn file vào thư mục luồng.", _import, 230));
            _keyframe = Num(0, 60, s0.Rules.MaxKeyframeSec);
            vr.Add(new SettingRow("Keyframe tối đa (giây)", "Cảnh báo khi khoảng cách keyframe lớn hơn mức này. YouTube khuyến nghị 2–4 giây. 0 = không kiểm tra.", _keyframe, 90));
            _minDur = Num(0, 3600, s0.Rules.MinDurationSec);
            vr.Add(new SettingRow("Thời lượng tối thiểu (giây)", "Cảnh báo video ngắn hơn mức này. 0 = không kiểm tra.", _minDur, 90));
            _warnAudio = new ToggleSwitch { Checked = s0.Rules.WarnNoAudio };
            vr.Add(new SettingRow("Cảnh báo video không có tiếng", null, _warnAudio, 44));
            _warnVfr = new ToggleSwitch { Checked = s0.Rules.WarnVariableFps };
            vr.Add(new SettingRow("Cảnh báo FPS không đều", "Video quay điện thoại thường có FPS thay đổi; đa số vẫn phát bình thường.", _warnVfr, 44));
            _warnMix = new ToggleSwitch { Checked = s0.Rules.WarnPlaylistMismatch };
            vr.Add(new SettingRow("Cảnh báo playlist khác thông số", "Các video trong playlist khác độ phân giải/FPS/âm thanh dễ gây giật hoặc mất tiếng ở chỗ chuyển bài (vì chỉ copy, không chuyển mã).", _warnMix, 44));
            var saveRules = new FluentButton("Lưu", ButtonKind.Primary);
            saveRules.Click += (s, e) => SaveRules();
            UiKit.Hint(saveRules, "Áp dụng cho các lần kiểm tra sau (bấm Kiểm tra lại trong trang Video để xem kết quả mới).");
            vr.Add(UiKit.ButtonRow(false, saveRules));

            // ---- Hệ thống ----
            var sys = page.Add(new CardPanel());
            sys.Add(UiKit.Heading("Hệ thống", null));
            _recovery = new ToggleSwitch();
            sys.Add(new SettingRow("Tự phục hồi", "Task Scheduler kiểm tra mỗi 2 phút và khi đăng nhập Windows: luồng đang Phát hoặc Theo lịch mà engine không chạy sẽ được bật lại. Luồng đã Dừng không bao giờ tự bật.", _recovery, 44));
            var exe = Application.ExecutablePath;
            var desk = new ToggleSwitch();
            var start = new ToggleSwitch();
            sys.Add(new SettingRow("Shortcut trên Desktop", "Di chuyển thư mục Youtube Live Tool thì tắt rồi bật lại để shortcut trỏ đúng chỗ mới.", desk, 44));
            sys.Add(new SettingRow("Shortcut trong Start Menu", null, start, 44));
            _loading = true;
            try { _recovery.Checked = Recovery.IsEnabled(root); } catch { }
            desk.Checked = Shortcuts.PointsTo(Shortcuts.DesktopPath, exe);
            start.Checked = Shortcuts.PointsTo(Shortcuts.StartMenuPath, exe);
            _loading = false;
            _recovery.CheckedChanged += (s, e) => Toggle(_recovery, () => { if (_recovery.Checked) Recovery.Enable(_root); else Recovery.Disable(_root); });
            desk.CheckedChanged += (s, e) => Toggle(desk, () => { if (desk.Checked) Shortcuts.Create(Shortcuts.DesktopPath, exe); else Shortcuts.Remove(Shortcuts.DesktopPath); });
            start.CheckedChanged += (s, e) => Toggle(start, () => { if (start.Checked) Shortcuts.Create(Shortcuts.StartMenuPath, exe); else Shortcuts.Remove(Shortcuts.StartMenuPath); });

            // ---- Google Drive ----
            var drive = page.Add(new CardPanel());
            drive.Add(UiKit.Heading("Google Drive (tuỳ chọn)",
                "Dùng OAuth client của riêng bạn: Google Cloud Console → bật Google Drive API → Credentials → Create OAuth client ID → loại Desktop app. Ở OAuth consent screen, thêm tài khoản của bạn vào Test users. Tool chỉ xin quyền đọc."));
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
                var st = RootSettings.Load(_root);
                st.GoogleRefreshTokenProtected = ""; st.GoogleConnectedAt = "";
                st.Save(_root);
                UpdateDriveState();
            };
            drive.Add(UiKit.ButtonRow(false, connect, disconnect, _driveState));
            _driveState.Margin = new Padding(4, 7, 0, 0);
            UpdateDriveState();

            // ---- Thư mục ----
            var open = new FluentButton("Mở thư mục Youtube Live Tool", ButtonKind.Subtle);
            open.Click += (s, e) => { try { Process.Start("explorer.exe", ProcessUtil.Quote(_root)); } catch { } };
            UiKit.Hint(open, _root);
            var ver = UiKit.Text("Youtube Live Tool " + Application.ProductVersion, Theme.Small, Theme.SubText);
            ver.Margin = new Padding(8, 8, 0, 0);
            page.Add(UiKit.ButtonRow(false, open, ver));
        }

        static NumberBox Num(int min, int max, int value)
        {
            return new NumberBox(min, max, value, 90);
        }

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

        void SaveOutput()
        {
            var server = _server.Text.Trim();
            if (!server.StartsWith("rtmp://", StringComparison.OrdinalIgnoreCase) && !server.StartsWith("rtmps://", StringComparison.OrdinalIgnoreCase) && !StreamConfig.IsDemoServer(server))
            { FluentDialog.Error(this, "Máy chủ không hợp lệ", "Phải bắt đầu bằng rtmp:// hoặc rtmps://"); return; }
            var s = RootSettings.Load(_root);
            s.Server = server;
            s.ExtraOutputArgs = _extra.Text.Trim();
            s.StallTimeoutSec = (int)_stall.Value;
            s.BackoffMaxSec = (int)_backoff.Value;
            s.StableResetMin = (int)_stable.Value;
            s.Save(_root);
            int n = 0, failed = 0;
            foreach (var e in StreamRepository.Scan(_root))
            {
                if (e.Config == null) continue;
                try { s.ApplyTo(e.Config); e.Config.Save(e.Paths); n++; } catch { failed++; }
            }
            if (failed > 0) FluentDialog.Error(this, "Lưu chưa đủ", "Đã áp dụng cho " + n + " luồng, lỗi " + failed + " luồng.");
            else FluentDialog.Info(this, "Đã lưu", "Đã áp dụng cho " + n + " luồng.");
        }

        void SaveLogs()
        {
            var s = RootSettings.Load(_root);
            s.LogKeepDays = (int)_logDays.Value;
            s.LogMaxMB = (int)_logMb.Value;
            s.Save(_root);
            FluentDialog.Info(this, "Đã lưu", "Các luồng áp dụng giới hạn log mới trong vòng 10 phút.");
        }

        void PruneLogsNow()
        {
            var s = RootSettings.Load(_root);
            s.LogKeepDays = (int)_logDays.Value;
            s.LogMaxMB = (int)_logMb.Value;
            s.Save(_root);
            int n = 0;
            var dirs = new System.Collections.Generic.List<string> { RootPaths.LogsDirOf(_root) };
            foreach (var e in StreamRepository.Scan(_root)) dirs.Add(e.Paths.LogsDir);
            foreach (var d in dirs)
            {
                try { var l = new RotatingLog(d, "_"); s.ApplyLogLimits(l); l.Prune(); n++; } catch { }
            }
            FluentDialog.Info(this, "Đã dọn log", "Đã dọn " + n + " thư mục log theo giới hạn hiện tại.");
        }

        void SaveRules()
        {
            var s = RootSettings.Load(_root);
            s.ImportMethod = _import.SelectedIndex == 1 ? "auto" : _import.SelectedIndex == 2 ? "move" : "copy";
            s.Rules.MaxKeyframeSec = (int)_keyframe.Value;
            s.Rules.MinDurationSec = (int)_minDur.Value;
            s.Rules.WarnNoAudio = _warnAudio.Checked;
            s.Rules.WarnVariableFps = _warnVfr.Checked;
            s.Rules.WarnPlaylistMismatch = _warnMix.Checked;
            s.Save(_root);
            VideoRules.Current = s.Rules;
            FluentDialog.Info(this, "Đã lưu", "Áp dụng cho các lần thêm và kiểm tra video sau.");
        }

        void UpdateDriveState()
        {
            var s = RootSettings.Load(_root);
            _driveState.Text = s.GoogleConnected ? "✓ Đã kết nối " + s.GoogleConnectedAt : "Chưa kết nối";
            _driveState.ForeColor = s.GoogleConnected ? Theme.Green : Theme.SubText;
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
            var s = RootSettings.Load(_root);
            s.GoogleClientId = id;
            s.GoogleClientSecretProtected = Secret.Protect(secret);
            s.GoogleRefreshTokenProtected = Secret.Protect(refresh);
            s.GoogleConnectedAt = DateTime.Now.ToString("dd/MM/yyyy HH:mm");
            s.Save(_root);
            UpdateDriveState();
        }
    }
}
