using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using LiveTool.Core;

namespace LiveTool.Ui
{
    /// <summary>
    /// Chọn lịch phát: Chạy ngay / Lên lịch (thời điểm bắt đầu), và thời điểm dừng tuỳ chọn
    /// (bỏ trống = phát vĩnh viễn). Trong khoảng phát video luôn lặp liên tục.
    /// Dùng chung cho pop-up Thêm luồng và trang Lịch phát.
    /// </summary>
    public sealed class ScheduleEditor : CardPanel
    {
        readonly FlatRadio _now, _at;
        readonly FlowLayoutPanel _startRow;
        readonly DateTimeBox _start, _end;
        readonly FlatCheck _hasEnd;
        readonly WrapLabel _summary;
        bool _loading;
        public event EventHandler Changed;

        public ScheduleEditor(ScheduleConfig initial)
        {
            _now = new FlatRadio("Chạy ngay");
            _at = new FlatRadio("Lên lịch");
            UiKit.Hint(_now, "Bấm Bắt đầu (hoặc Tạo luồng) là phát ngay.");
            UiKit.Hint(_at, "Đến thời điểm bắt đầu thì luồng tự phát. Máy khởi động lại sau thời điểm đó thì phát ngay.");
            Add(UiKit.ButtonRow(false, _now, _at));
            _now.Margin = new Padding(0, 4, 20, 0);
            _at.Margin = new Padding(0, 4, 0, 0);

            _start = new DateTimeBox(DateTime.Now.Date.AddDays(1).AddHours(8), 170);
            var startLbl = Label("Bắt đầu lúc");
            _startRow = Add(UiKit.ButtonRow(false, startLbl, _start));

            _hasEnd = new FlatCheck("Dừng lúc") { Width = 96, AutoSize = false, Height = 28 };
            UiKit.Hint(_hasEnd, "Bỏ chọn: phát vĩnh viễn, chỉ dừng khi bấm Dừng.\nChọn: tới giờ này luồng dừng hẳn và ngắt kết nối.");
            _end = new DateTimeBox(DateTime.Now.Date.AddDays(1).AddHours(23), 170);
            Add(UiKit.ButtonRow(false, _hasEnd, _end));
            _hasEnd.Margin = new Padding(0, 0, 0, 0);
            startLbl.Margin = new Padding(0, 0, 0, 0);
            foreach (Control c in new Control[] { _start, _end }) c.Margin = new Padding(0);

            _summary = Add(UiKit.Desc(""));

            _now.CheckedChanged += (s, e) => { if (_now.Checked) OnChanged(); };
            _at.CheckedChanged += (s, e) => { if (_at.Checked) OnChanged(); };
            _start.TextChanged += (s, e) => OnChanged();
            _end.TextChanged += (s, e) => OnChanged();
            _hasEnd.CheckedChanged += (s, e) => { _end.Enabled = _hasEnd.Checked; OnChanged(); };
            LoadFrom(initial ?? new ScheduleConfig());
        }

        static Label Label(string text)
        {
            // Thụt 22px để chữ thẳng hàng với chữ của ô "Dừng lúc" bên dưới.
            return new Label { Text = text, Font = Theme.Body, ForeColor = Theme.Text, AutoSize = false, Size = new Size(96, 28), Padding = new Padding(21, 0, 0, 0), TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
        }

        public void LoadFrom(ScheduleConfig s)
        {
            _loading = true;
            _at.Checked = s.IsScheduled;
            _now.Checked = !s.IsScheduled;
            if (s.StartAt != null) _start.Value = s.StartAt;
            _hasEnd.Checked = s.StopAt != null;
            if (s.StopAt != null) _end.Value = s.StopAt;
            _end.Enabled = _hasEnd.Checked;
            _loading = false;
            OnChanged();
        }

        void OnChanged()
        {
            if (_loading) return;
            _startRow.Visible = _at.Checked;
            var errors = new List<string>();
            var s = Read(errors);
            if (errors.Count > 0)
            {
                _summary.Text = errors[0];
                _summary.ForeColor = Theme.Danger;
            }
            else
            {
                var now = DateTime.Now;
                string start = s.IsScheduled ? "Bắt đầu " + ScheduleConfig.FormatWhen(s.StartAt.Value, now) : "Phát ngay khi bấm Bắt đầu";
                string stop = s.StopAt == null ? "phát liên tục, không tự dừng." : "dừng hẳn lúc " + ScheduleConfig.FormatWhen(s.StopAt.Value, now)
                    + " (phát khoảng " + Span(s.StopAt.Value - (s.StartAt ?? now)) + ").";
                _summary.Text = start + ", " + stop;
                _summary.ForeColor = Theme.SubText;
            }
            PerformLayout();
            if (Parent != null) Parent.PerformLayout();
            var h = Changed;
            if (h != null) h(this, EventArgs.Empty);
        }

        static string Span(TimeSpan d)
        {
            if (d.TotalMinutes < 1) return "dưới 1 phút";
            var parts = new List<string>();
            if (d.Days > 0) parts.Add(d.Days + " ngày");
            if (d.Hours > 0) parts.Add(d.Hours + " giờ");
            if (d.Minutes > 0 && d.Days == 0) parts.Add(d.Minutes + " phút");
            return string.Join(" ", parts.ToArray());
        }

        /// <summary>Đọc lịch từ giao diện; lỗi (nếu có) được thêm vào errors.</summary>
        public ScheduleConfig Read(List<string> errors)
        {
            var s = new ScheduleConfig { Kind = _at.Checked ? ScheduleConfig.KindOnce : ScheduleConfig.KindAlways };
            if (_at.Checked)
            {
                if (_start.Value == null) errors.Add("Thời điểm bắt đầu chưa đúng dạng ngày/tháng/năm giờ:phút.");
                else s.OnceStart = ScheduleConfig.FormatDate(_start.Value.Value);
            }
            if (_hasEnd.Checked)
            {
                if (_end.Value == null) errors.Add("Thời điểm dừng chưa đúng dạng ngày/tháng/năm giờ:phút.");
                else s.OnceEnd = ScheduleConfig.FormatDate(_end.Value.Value);
            }
            if (errors.Count == 0) errors.AddRange(s.Validate(DateTime.Now));
            return s;
        }
    }
}
