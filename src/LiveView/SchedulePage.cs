using System;
using System.Collections.Generic;
using System.Windows.Forms;
using LiveTool.Core;
using LiveTool.Ui;

namespace LiveTool.View
{
    /// <summary>Trang Lịch phát (cửa sổ Chi tiết).</summary>
    sealed class SchedulePage : Panel
    {
        readonly ViewForm _f;
        readonly ScheduleEditor _editor;
        readonly WrapLabel _current;

        public SchedulePage(ViewForm f)
        {
            _f = f;
            BackColor = Theme.Window;
            Panel scroller;
            var page = UiKit.ScrollPage(this, out scroller);
            _current = page.Add(UiKit.Desc(""));
            _editor = page.Add(new ScheduleEditor(f.Cfg.Schedule));
            var save = new FluentButton("Lưu lịch", ButtonKind.Primary);
            UiKit.Hint(save, "Luồng đang chạy: áp dụng ngay (đổi sang Lên lịch với giờ chưa tới thì luồng tạm ngừng chờ giờ). Luồng đang dừng: có hiệu lực khi bấm Bắt đầu.");
            save.Click += (s, e) => Save();
            page.Add(UiKit.ButtonRow(false, save));
            VisibleChanged += (s, e) => { if (Visible) UpdateCurrent(); };
            UpdateCurrent();
        }

        void UpdateCurrent()
        {
            var c = _f.Cfg;
            _current.Text = c.RunMode == RunModes.Stopped
                ? "Luồng đang dừng. Lịch có hiệu lực khi bấm Bắt đầu."
                : "Đang áp dụng: " + c.Schedule.Describe() + ".";
        }

        void Save()
        {
            var errors = new List<string>();
            var s = _editor.Read(errors);
            if (errors.Count > 0) { FluentDialog.Error(FindForm(), "Lịch chưa hợp lệ", string.Join("\n", errors.ToArray())); return; }
            _f.Cfg.Schedule = s;
            // Đang chạy thì chuyển chế độ theo lịch mới; đang dừng thì giữ dừng.
            if (_f.Cfg.RunMode != RunModes.Stopped)
                _f.Cfg.RunMode = s.RunModeWhenStarted;
            _f.SaveConfig();
            UpdateCurrent();
            _f.RefreshStatus();
            FluentDialog.Info(FindForm(), "Đã lưu lịch", _f.Cfg.RunMode == RunModes.Stopped ? "Lịch có hiệu lực khi bấm Bắt đầu." : "Đã áp dụng.");
        }
    }
}
