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
        readonly FluentButton _save;
        bool _locked;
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
            _save = new FluentButton("Lưu lịch", ButtonKind.Primary);
            UiKit.Hint(_save, "Dừng luồng ở cửa sổ pop-up nếu muốn chỉnh sửa lịch.");
            _save.Click += (s, e) => Save();
            page.Add(UiKit.ButtonRow(false, _save));
            VisibleChanged += (s, e) => { if (Visible) SyncFromConfig(); };
            UpdateCurrent();
        }

        public void SetLocked(bool locked)
        {
            _locked = locked;
            _editor.SetLocked(locked);
            _save.Enabled = !locked;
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
            var txt = _locked
                ? "Luồng đang hoạt động — đã khoá chỉnh sửa lịch. Đang áp dụng: " + c.Schedule.Describe() + "."
                : c.RunMode == RunModes.Stopped
                    ? "Luồng đang dừng. Lịch theo giờ Việt Nam (UTC+7), có hiệu lực khi bấm Bắt đầu."
                    : "Đang áp dụng: " + c.Schedule.Describe() + ".";
            if (_current.Text != txt) _current.Text = txt;
        }

        void Save()
        {
            if (_locked || _f.IsStreamActive) return;
            var errors = new List<string>();
            var s = _editor.Read(errors);
            if (errors.Count > 0) { FluentDialog.Error(FindForm(), "Lịch chưa hợp lệ", string.Join("\n", errors.ToArray())); return; }
            _f.Cfg.Schedule = s;
            _f.SaveConfig(false);
            UpdateCurrent();
            _f.RefreshImmediate();
            FluentDialog.Info(FindForm(), "Đã lưu lịch", "Lịch có hiệu lực khi bấm Bắt đầu.");
        }
    }
}
