using System;
using System.Drawing;
using System.Windows.Forms;
using LiveTool.Core;
using LiveTool.Ui;

namespace LiveTool.Manager
{
    sealed class KeyPage : Panel
    {
        readonly StreamPopupForm _f;
        readonly InputBox _key;
        readonly WrapLabel _keyWarn;
        readonly WrapLabel _serverLabel;
        readonly FluentButton _save;
        bool _locked;

        public KeyPage(StreamPopupForm f)
        {
            _f = f;
            BackColor = Theme.Window;
            Panel scroller;
            var page = UiKit.ScrollPage(this, out scroller);

            var card = page.Add(new CardPanel());
            var key = f.Cfg.GetStreamKey();
            _key = UiKit.TextBox(key ?? "", 270);
            _key.Password = true;
            var show = new FluentButton("Hiện", ButtonKind.Secondary);
            show.Width = Math.Max(62, show.Width);
            show.Click += (s, e) => { _key.Password = !_key.Password; show.Text = _key.Password ? "Hiện" : "Ẩn"; };
            var keyBox = new Panel { Height = _key.Height, Width = 340, BackColor = Theme.Card };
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
            const string keyHint = "Lấy trong YouTube Studio → Phát trực tiếp. Mỗi luồng chạy song song PHẢI dùng một Stream Key riêng trong YouTube Studio; dùng trùng key sẽ khiến 2 luồng đá nhau. Key được mã hoá trong config.json và luôn được che trong log.";
            UiKit.Hint(_key, keyHint);
            card.Add(new SettingRow("Stream key", keyHint, keyBox, 340));
            _keyWarn = card.Add(UiKit.Desc("Không giải mã được key đã lưu (khác tài khoản/máy?). Hãy nhập lại."));
            _keyWarn.ForeColor = Theme.Danger;
            _keyWarn.Visible = key == null;
            _serverLabel = card.Add(UiKit.Desc(""));
            UiKit.Hint(_serverLabel, "Đổi máy chủ trong Cài đặt chung. Giữ mặc định rtmp://a.rtmp.youtube.com/live2 (hoặc rtmps://a.rtmps.youtube.com/live2) để LiveEngine tự chuyển sang máy chủ dự phòng ?backup=1 khi lỗi 3 lần liên tiếp.");
            RefreshServer();
            VisibleChanged += (s, e) => { if (Visible) RefreshServer(); };

            _save = new FluentButton("Lưu", ButtonKind.Primary);
            _save.Click += (s, e) => Save();
            card.Add(UiKit.ButtonRow(false, _save));
        }

        public void SetLocked(bool locked)
        {
            _locked = locked;
            _key.ReadOnly = locked;
            _save.Enabled = !locked;
        }

        public void RefreshServer()
        {
            var txt = "Máy chủ: " + (StreamConfig.IsDemoServer(_f.Cfg.Server) ? "demo (phát thử)" : _f.Cfg.Server);
            if (_serverLabel.Text != txt) _serverLabel.Text = txt;
        }

        void Save()
        {
            if (_locked || _f.IsStreamActive) return;
            var key = _key.Text.Trim();
            if (key.Length == 0) { FluentDialog.Error(FindForm(), "Thiếu stream key", "Hãy nhập stream key."); return; }
            if (key.IndexOfAny(new[] { ' ', '\t', '/', '\\', '"' }) >= 0) { FluentDialog.Error(FindForm(), "Stream key không hợp lệ", "Key không được chứa dấu cách, / hoặc \\."); return; }
            var dupStream = StreamRepository.FindDuplicateKeyStream(_f.P.AppDir, _f.P.DataDir, key, _f.P.Dir);
            if (dupStream != null && !FluentDialog.Confirm(FindForm(), "Trùng Stream Key",
                "Stream key này đang được dùng bởi luồng \"" + dupStream + "\".",
                "Mỗi luồng chạy song song phải dùng 1 Stream Key riêng; dùng trùng key sẽ khiến 2 luồng đá nhau ngắt sóng liên tục.",
                "Vẫn lưu", false))
                return;
            bool changed = key != (_f.Cfg.GetStreamKey() ?? "");
            bool machineScope = false;
            try { machineScope = RootSettings.Load(_f.P.DataDir).UseServiceMode; } catch { }
            _f.Cfg.SetStreamKey(key, machineScope);
            _f.SaveConfig(true);
            _keyWarn.Visible = false;
            _f.RefreshImmediate();
            FluentDialog.Info(FindForm(), "Đã lưu", changed ? "Đã mã hoá và lưu Stream Key mới." : "Không có thay đổi.");
        }
    }
}
