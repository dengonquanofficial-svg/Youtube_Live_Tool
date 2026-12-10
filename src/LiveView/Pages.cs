using System;
using System.Drawing;
using System.Windows.Forms;
using LiveTool.Core;
using LiveTool.Ui;

namespace LiveTool.View
{
    /// <summary>Trang Stream key. Máy chủ và các ngưỡng tự phục hồi nằm trong Cài đặt chung (dùng chung mọi luồng).</summary>
    sealed class KeyPage : Panel
    {
        readonly ViewForm _f;
        readonly InputBox _key;
        readonly WrapLabel _keyWarn;

        public KeyPage(ViewForm f)
        {
            _f = f;
            BackColor = Theme.Window;
            Panel scroller;
            var page = UiKit.ScrollPage(this, out scroller);

            var card = page.Add(new CardPanel());
            var key = f.Cfg.GetStreamKey();
            _key = UiKit.TextBox(key ?? "", 270);
            _key.Password = true;
            var show = new FluentButton("Hiện", ButtonKind.Secondary) { Width = 62 };
            show.Click += (s, e) => { _key.Password = !_key.Password; show.Text = _key.Password ? "Hiện" : "Ẩn"; };
            var keyBox = new Panel { Height = _key.Height, Width = 340, BackColor = Theme.Card };
            _key.Location = new Point(0, 0);
            show.SetBounds(278, 0, 62, _key.Height);
            keyBox.Controls.Add(_key);
            keyBox.Controls.Add(show);
            card.Add(new SettingRow("Stream key", "Lấy trong YouTube Studio → Phát trực tiếp. Key được mã hoá trong config.json và luôn được che trong log.", keyBox, 340));
            _keyWarn = card.Add(UiKit.Desc("Không giải mã được key đã lưu (thư mục copy từ máy khác?). Hãy nhập lại."));
            _keyWarn.ForeColor = Theme.Danger;
            _keyWarn.Visible = key == null;
            var server = card.Add(UiKit.Desc("Máy chủ: " + (StreamConfig.IsDemoServer(f.Cfg.Server) ? "demo (phát thử)" : f.Cfg.Server)));
            UiKit.Hint(server, "Đổi máy chủ trong Youtube Live Tool → Cài đặt chung (dùng chung cho mọi luồng).");

            var save = new FluentButton("Lưu", ButtonKind.Primary);
            save.Click += (s, e) => Save();
            card.Add(UiKit.ButtonRow(false, save));
        }

        void Save()
        {
            var key = _key.Text.Trim();
            if (key.Length == 0) { FluentDialog.Error(FindForm(), "Thiếu stream key", "Hãy nhập stream key."); return; }
            if (key.IndexOfAny(new[] { ' ', '\t', '/', '\\', '"' }) >= 0) { FluentDialog.Error(FindForm(), "Stream key không hợp lệ", "Key không được chứa dấu cách, / hoặc \\."); return; }
            bool changed = key != (_f.Cfg.GetStreamKey() ?? "");
            _f.Cfg.SetStreamKey(key);
            _f.SaveConfig();
            _keyWarn.Visible = false;
            if (changed) _f.AskApplyNow();
            else FluentDialog.Info(FindForm(), "Đã lưu", "Không có thay đổi.");
        }
    }
}
