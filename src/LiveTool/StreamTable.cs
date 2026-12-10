using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;
using LiveTool.Core;
using LiveTool.Ui;

namespace LiveTool.Manager
{
    /// <summary>Vị trí các cột của bảng luồng: ● | Tên | FPS | Bitrate | Tốc độ | Thời gian phát | Tình trạng | Thao tác.</summary>
    static class Cols
    {
        public const int Pad = 12, Dot = 26, Fps = 54, Bitrate = 84, Speed = 60, Uptime = 92, Actions = 126;
        public static readonly string[] Titles = { "", "Tên luồng", "FPS", "Bitrate", "Tốc độ", "Đã phát", "Tình trạng", "" };

        /// <summary>Trả về toạ độ x bắt đầu của 8 cột và độ rộng từng cột.</summary>
        public static void Layout(int width, out int[] x, out int[] w)
        {
            int fixedW = Dot + Fps + Bitrate + Speed + Uptime + Actions;
            int flex = Math.Max(200, width - 2 * Pad - fixedW);
            int name = flex * 2 / 5, status = flex - name;
            w = new[] { Dot, name, Fps, Bitrate, Speed, Uptime, status, Actions };
            x = new int[8];
            int cur = Pad;
            for (int i = 0; i < 8; i++) { x[i] = cur; cur += w[i]; }
        }
    }

    /// <summary>Bảng luồng: khung viền + hàng tiêu đề + mỗi luồng một hàng.</summary>
    sealed class StreamTable : Panel
    {
        readonly Dictionary<string, StreamRow> _rows = new Dictionary<string, StreamRow>(StringComparer.OrdinalIgnoreCase);
        readonly List<StreamRow> _order = new List<StreamRow>();
        public event Action<StreamEntry> OpenClicked;
        public event Action<StreamEntry> DeleteClicked;
        public string EmptyText = "Chưa có luồng nào. Bấm \"+ Thêm luồng\" để bắt đầu.";

        public StreamTable()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Window;
            Height = 80;
        }

        public void Update(List<StreamEntry> entries)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            SuspendLayout();
            _order.Clear();
            foreach (var e in entries)
            {
                seen.Add(e.Paths.Dir);
                StreamRow row;
                if (!_rows.TryGetValue(e.Paths.Dir, out row))
                {
                    row = new StreamRow();
                    row.OpenClicked += r => { var h = OpenClicked; if (h != null) h(r.Entry); };
                    row.DeleteClicked += r => { var h = DeleteClicked; if (h != null) h(r.Entry); };
                    _rows[e.Paths.Dir] = row;
                    Controls.Add(row);
                }
                row.SetEntry(e);
                _order.Add(row);
            }
            foreach (var key in new List<string>(_rows.Keys))
            {
                if (seen.Contains(key)) continue;
                var r = _rows[key];
                Controls.Remove(r);
                r.Dispose();
                _rows.Remove(key);
            }
            ResumeLayout(false);
            PerformLayout();
            Invalidate();
        }

        const int HeaderH = 30, RowH = 38;

        public override Size GetPreferredSize(Size proposed)
        {
            return new Size(proposed.Width > 0 ? proposed.Width : Width, HeaderH + Math.Max(1, _order.Count) * RowH + 2);
        }

        protected override void OnLayout(LayoutEventArgs levent)
        {
            int y = HeaderH;
            foreach (var r in _order) { r.SetBounds(1, y, Width - 2, RowH); y += RowH; }
            int h = HeaderH + Math.Max(1, _order.Count) * RowH + 2;
            if (Height != h) Height = h;
            base.OnLayout(levent);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.EffectiveBack(this));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = Theme.RoundRect(r, 6))
            using (var b = new SolidBrush(Theme.Card))
            using (var p = new Pen(Theme.CardBorder))
            {
                g.FillPath(b, path);
                g.SmoothingMode = SmoothingMode.None;
                using (var hb = new SolidBrush(Theme.Subtle)) g.FillRectangle(hb, 1, 1, Width - 3, HeaderH - 1);
                g.DrawLine(p, 1, HeaderH - 1, Width - 2, HeaderH - 1);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.DrawPath(p, path);
            }
            int[] x, w;
            Cols.Layout(Width, out x, out w);
            for (int i = 0; i < Cols.Titles.Length; i++)
            {
                var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
                if (i >= 2 && i <= 5) flags |= TextFormatFlags.Right;
                TextRenderer.DrawText(g, Cols.Titles[i], Theme.Small, new Rectangle(x[i] + (i >= 2 && i <= 5 ? 0 : 0), 0, w[i] - (i >= 2 && i <= 5 ? 12 : 0), HeaderH), Theme.SubText, flags);
            }
            if (_order.Count == 0)
                TextRenderer.DrawText(g, EmptyText, Theme.Body, new Rectangle(Cols.Pad, HeaderH, Width - 2 * Cols.Pad, RowH), Theme.SubText,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
    }

    /// <summary>Một hàng của bảng: chỉ để xem, kèm nút Mở và Xoá (Xoá chỉ bật khi luồng đã dừng hẳn).</summary>
    sealed class StreamRow : Control
    {
        public StreamEntry Entry { get; private set; }
        readonly FluentButton _open, _delete;
        public event Action<StreamRow> OpenClicked;
        public event Action<StreamRow> DeleteClicked;
        bool _hover;
        Color _dot = Theme.Gray, _stateColor = Theme.Text;
        string _name = "", _fps = "", _bitrate = "", _speed = "", _uptime = "", _state = "", _detail = "";
        string _tipText;

        public StreamRow()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            _open = new FluentButton("Mở", ButtonKind.Secondary) { Width = 54, Height = 26 };
            _delete = new FluentButton("Xoá", ButtonKind.Subtle) { Width = 54, Height = 26 };
            _open.Click += (s, e) => { var h = OpenClicked; if (h != null) h(this); };
            _delete.Click += (s, e) => { var h = DeleteClicked; if (h != null) h(this); };
            UiKit.Hint(_open, "Mở cửa sổ luồng: bắt đầu, dừng, xem chi tiết. (Hoặc nhấp đúp vào hàng.)");
            Controls.Add(_open);
            Controls.Add(_delete);
            DoubleClick += (s, e) => { var h = OpenClicked; if (h != null && _open.Enabled) h(this); };
        }

        public void SetEntry(StreamEntry e)
        {
            Entry = e;
            var cfg = e.Config;
            _name = cfg != null && !string.IsNullOrEmpty(cfg.Name) ? cfg.Name : e.Paths.Name;
            _fps = _bitrate = _speed = _uptime = "–";
            if (cfg == null)
            {
                _dot = Theme.Red; _stateColor = Theme.Danger;
                _state = "Thư mục hỏng"; _detail = "không đọc được config.json";
                _open.Enabled = false; _delete.Enabled = true;
                SetTip(e.Paths.Dir);
                Invalidate();
                return;
            }
            var info = Theme.Resolve(e.Status, cfg, e.EngineAlive);
            var st = e.Status;
            _dot = info.Color;
            _state = info.Label;
            _stateColor = info.State == StreamStates.Error ? Theme.Danger : Theme.Text;
            bool live = info.State == StreamStates.Live && st != null;
            if (live)
            {
                _fps = st.Fps > 0 ? st.Fps.ToString("0", CultureInfo.InvariantCulture) : "–";
                _bitrate = st.BitrateKbps > 0 ? st.BitrateKbps.ToString("0", CultureInfo.InvariantCulture) + " kbps" : "–";
                _speed = st.Speed > 0 ? st.Speed.ToString("0.00", CultureInfo.InvariantCulture) + "x" : "–";
                var since = StreamStatus.ParseIso(st.LiveSinceUtc);
                _uptime = since != null ? ProcessUtil.FormatUptime(DateTime.UtcNow - since.Value) : "–";
            }
            if (info.State == StreamStates.Waiting && st != null) _detail = st.ScheduleText;
            else if ((info.State == StreamStates.Error || info.State == StreamStates.Reconnecting) && st != null) _detail = st.LastError;
            else if (live && cfg.Schedule.StopAt != null && st != null) _detail = st.ScheduleText;
            else if (info.State == StreamStates.Stopped) _detail = cfg.Videos.Count + " video";
            else _detail = "";
            _open.Enabled = true;
            _delete.Enabled = cfg.RunMode == RunModes.Stopped && !e.EngineAlive;
            SetTip(_name + "\n" + _state + (string.IsNullOrEmpty(_detail) ? "" : "\n" + _detail) +
                   (live && !string.IsNullOrEmpty(st.CurrentFile) ? "\nĐang phát: " + st.CurrentFile : "") +
                   (_delete.Enabled ? "" : "\nMuốn xoá: dừng luồng trong cửa sổ luồng trước."));
            Invalidate();
        }

        void SetTip(string t)
        {
            if (t == _tipText) return;
            _tipText = t;
            UiKit.Hint(this, t);
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnLayout(LayoutEventArgs levent)
        {
            if (_open == null) return;
            int[] x, w;
            Cols.Layout(Width + 2, out x, out w);
            int top = (Height - _open.Height) / 2;
            _open.SetBounds(x[7] - 1 + 4, top, 54, 26);
            _delete.SetBounds(x[7] - 1 + 4 + 58, top, 54, 26);
            base.OnLayout(levent);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(_hover ? Theme.Subtle : Theme.Card);
            using (var p = new Pen(Theme.Muted)) g.DrawLine(p, 0, Height - 1, Width, Height - 1);
            int[] x, w;
            Cols.Layout(Width + 2, out x, out w);
            for (int i = 0; i < 8; i++) x[i] -= 1;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var b = new SolidBrush(_dot)) g.FillEllipse(b, x[0] + 2, Height / 2 - 5, 10, 10);
            var vc = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
            TextRenderer.DrawText(g, _name, Theme.BodyBold, new Rectangle(x[1], 0, w[1] - 8, Height), Theme.Text, vc);
            var nums = new[] { _fps, _bitrate, _speed, _uptime };
            for (int i = 0; i < 4; i++)
                TextRenderer.DrawText(g, nums[i], Theme.Body, new Rectangle(x[2 + i], 0, w[2 + i] - 12, Height), nums[i] == "–" ? Theme.Disabled : Theme.Text, vc | TextFormatFlags.Right);
            var stateW = TextRenderer.MeasureText(g, _state, Theme.Body, new Size(w[6], Height), vc).Width;
            stateW = Math.Min(stateW, w[6] - 8);
            TextRenderer.DrawText(g, _state, Theme.Body, new Rectangle(x[6], 0, stateW, Height), _stateColor, vc);
            if (!string.IsNullOrEmpty(_detail) && stateW < w[6] - 40)
                TextRenderer.DrawText(g, _detail, Theme.Small, new Rectangle(x[6] + stateW + 4, 0, w[6] - stateW - 12, Height), Theme.SubText, vc);
        }
    }
}
