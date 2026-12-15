using System;
using System.Collections.Generic;
using System.Windows.Forms;
using LiveTool.Core;
using LiveTool.Ui;

namespace LiveTool.Manager
{
    sealed class SchedulePage : Panel
    {
        readonly StreamPopupForm _f;
        readonly ScheduleEditor _editor;
        readonly WrapLabel _current;
        string _lastRunMode;
        string _lastStart;
        string _lastEnd;

        public SchedulePage(StreamPopupForm f)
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
            VisibleChanged += (s, e) => { if (Visible) SyncFromConfig(); };
            UpdateCurrent();
        }

        public void SyncFromConfig()
        {
            var c = _f.Cfg;
            if (c.RunMode != _lastRunMode || c.Schedule.OnceStart != _lastStart || c.Schedule.OnceEnd != _lastEnd)
            {
                _editor.LoadFrom(c.Schedule);
                UpdateCurrent();
            }
        }

        public void UpdateCurrent()
        {
            var c = _f.Cfg;
            _lastRunMode = c.RunMode;
            _lastStart = c.Schedule.OnceStart;
            _lastEnd = c.Schedule.OnceEnd;
            var txt = c.RunMode == RunModes.Stopped
                ? "Luồng đang dừng. Lịch theo giờ Việt Nam (UTC+7), có hiệu lực khi bấm Bắt đầu."
                : "Đang áp dụng: " + c.Schedule.Describe() + ".";
            if (_current.Text != txt) _current.Text = txt;
        }

        void Save()
        {
            var errors = new List<string>();
            var s = _editor.Read(errors);
            if (errors.Count > 0) { FluentDialog.Error(FindForm(), "Lịch chưa hợp lệ", string.Join("\n", errors.ToArray())); return; }
            _f.Cfg.Schedule = s;
            if (_f.Cfg.RunMode != RunModes.Stopped)
                _f.Cfg.RunMode = s.RunModeWhenStarted;
            _f.SaveConfig(false);
            UpdateCurrent();
            _f.RefreshImmediate();
            FluentDialog.Info(FindForm(), "Đã lưu lịch", _f.Cfg.RunMode == RunModes.Stopped ? "Lịch có hiệu lực khi bấm Bắt đầu." : "Đã áp dụng.");
        }
    }
}
