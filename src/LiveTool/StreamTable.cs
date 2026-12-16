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
    static class Cols
    {
        public const int Pad = 12, Dot = 26, Fps = 54, Bitrate = 84, Speed = 60, Uptime = 92, Actions = 126;
        public static readonly string[] Titles = { "", "Tên luồng", "FPS", "Bitrate", "Tốc độ", "Đã phát", "Tình trạng", "" };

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

    sealed class StreamTable : Panel
    {
        readonly Dictionary<string, StreamRow> _rows = new Dictionary<string, StreamRow>(StringComparer.OrdinalIgnoreCase);
        readonly List<StreamRow> _order = new List<StreamRow>();
        readonly ContextMenuStrip _rowMenu;
        readonly ToolStripMenuItem _miOpen, _miDetails, _miRename;
        StreamEntry _menuEntry;

        public event Action<StreamEntry> OpenClicked;
        public event Action<StreamEntry> DetailsClicked;
        public event Action<StreamEntry> RenameClicked;
        public event Action<StreamEntry> DeleteClicked;
        public string EmptyText = "Chưa có luồng nào. Bấm \"+ Thêm luồng\" để bắt đầu.";

        public StreamTable()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Window;
            Height = 80;

            _rowMenu = new ContextMenuStrip { Renderer = new FlatMenuRenderer(), ShowImageMargin = false, Font = Theme.Body };
            _miOpen = new ToolStripMenuItem("Mở pop-up", null, (s, e) => { var h = OpenClicked; if (h != null && _menuEntry != null) h(_menuEntry); });
            _miDetails = new ToolStripMenuItem("Chi tiết", null, (s, e) => { var h = DetailsClicked; if (h != null && _menuEntry != null) h(_menuEntry); });
            _miRename = new ToolStripMenuItem("Đổi tên luồng...", null, (s, e) => { var h = RenameClicked; if (h != null && _menuEntry != null) h(_menuEntry); });
            _rowMenu.Items.AddRange(new ToolStripItem[] { _miOpen, _miDetails, new ToolStripSeparator(), _miRename });
        }

        internal string GetRowDisplayName(string streamDir)
        {
            StreamRow r;
            return _rows.TryGetValue(streamDir, out r) ? r.DisplayNameText : "";
        }

        internal string GetRowTooltip(string streamDir)
        {
            StreamRow r;
            return _rows.TryGetValue(streamDir, out r) ? UiKit.GetHint(r) : "";
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _rowMenu != null) _rowMenu.Dispose();
            base.Dispose(disposing);
        }

        public void Update(List<StreamEntry> entries)
        {
            var prevOrder = new List<string>(_order.Count);
            foreach (var r in _order) prevOrder.Add(r.Entry.Paths.Dir);

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool structureChanged = entries.Count != _order.Count;

            SuspendLayout();
            _order.Clear();
            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                seen.Add(e.Paths.Dir);
                StreamRow row;
                if (!_rows.TryGetValue(e.Paths.Dir, out row))
                {
                    row = new StreamRow();
                    row.OpenClicked += r => { var h = OpenClicked; if (h != null) h(r.Entry); };
                    row.DeleteClicked += r => { var h = DeleteClicked; if (h != null) h(r.Entry); };
                    row.ContextMenuRequested += (r, pt) =>
                    {
                        _menuEntry = r.Entry;
                        bool validCfg = r.Entry != null && r.Entry.Config != null;
                        _miOpen.Enabled = validCfg;
                        _miDetails.Enabled = validCfg;
                        _miRename.Enabled = validCfg;
                        _rowMenu.Show(r, pt);
                    };
                    _rows[e.Paths.Dir] = row;
                    Controls.Add(row);
                    structureChanged = true;
                }
                else if (!structureChanged && i < prevOrder.Count && !string.Equals(prevOrder[i], e.Paths.Dir, StringComparison.OrdinalIgnoreCase))
                {
                    structureChanged = true;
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
                structureChanged = true;
            }
            ResumeLayout(false);
            if (structureChanged)
            {
                PerformLayout();
                Invalidate();
            }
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
                TextRenderer.DrawText(g, Cols.Titles[i], Theme.Small, new Rectangle(x[i], 0, w[i] - (i >= 2 && i <= 5 ? 12 : 0), HeaderH), Theme.SubText, flags);
            }
            if (_order.Count == 0)
                TextRenderer.DrawText(g, EmptyText, Theme.Body, new Rectangle(Cols.Pad, HeaderH, Width - 2 * Cols.Pad, RowH), Theme.SubText,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
    }

    sealed class StreamRow : Control
    {
        public StreamEntry Entry { get; private set; }
        readonly FluentButton _open, _delete;
        public event Action<StreamRow> OpenClicked;
        public event Action<StreamRow> DeleteClicked;
        public event Action<StreamRow, Point> ContextMenuRequested;
        internal string DisplayNameText { get { return _name; } }
        bool _hover;
        Color _dot = Theme.Gray, _stateColor = Theme.Text;
        string _name = "", _fps = "", _bitrate = "", _speed = "", _uptime = "", _state = "", _detail = "";
        string _tipText;
        string _lastKey;

        public StreamRow()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            _open = new FluentButton("Mở", ButtonKind.Secondary) { Width = 54, Height = 26 };
            _delete = new FluentButton("Xoá", ButtonKind.Secondary) { Width = 54, Height = 26 };
            _open.Click += (s, e) => { var h = OpenClicked; if (h != null) h(this); };
            _delete.Click += (s, e) => { var h = DeleteClicked; if (h != null) h(this); };
            UiKit.Hint(_open, "Mở cửa sổ pop-up luồng: bắt đầu, dừng, xem chi tiết. (Hoặc nhấp đúp vào hàng.)");
            Controls.Add(_open);
            Controls.Add(_delete);
            DoubleClick += (s, e) => { var h = OpenClicked; if (h != null && _open.Enabled) h(this); };
        }

        public void SetEntry(StreamEntry e)
        {
            Entry = e;
            var cfg = e.Config;
            string name = cfg != null && !string.IsNullOrEmpty(cfg.Name) ? cfg.Name : e.Paths.Name;
            string fps = "–", bitrate = "–", speed = "–", uptime = "–", state = "", detail = "", tip;
            Color dot, stateColor;
            bool openEnabled, deleteEnabled;

            if (cfg == null)
            {
                dot = Theme.Red; stateColor = Theme.Danger;
                state = "Thư mục hỏng"; detail = "không đọc được config.json";
                openEnabled = false; deleteEnabled = true;
                tip = e.Paths.Dir;
            }
            else
            {
                var info = Theme.Resolve(e.Status, cfg, e.EngineAlive);
                var st = e.Status;
                dot = info.Color;
                state = info.Label;
                stateColor = info.State == StreamStates.Error ? Theme.Danger : Theme.Text;
                bool live = info.State == StreamStates.Live && st != null;
                if (live)
                {
                    fps = st.Fps > 0 ? st.Fps.ToString("0", CultureInfo.InvariantCulture) : "–";
                    bitrate = ProcessUtil.FormatBitrate(st.BitrateKbps);
                    speed = st.Speed > 0 ? st.Speed.ToString("0.00", CultureInfo.InvariantCulture) + "x" : "–";
                    var since = StreamStatus.ParseIso(st.LiveSinceUtc);
                    uptime = since != null ? ProcessUtil.FormatUptime(DateTime.UtcNow - since.Value) : "–";
                }
                bool backupActive = st != null && e.EngineAlive && cfg.RunMode != RunModes.Stopped && st.UsingBackupServer;
                if (info.State == StreamStates.Waiting && st != null) detail = st.ScheduleText;
                else if ((info.State == StreamStates.Error || info.State == StreamStates.Reconnecting) && st != null) detail = st.LastError;
                else if (live && cfg.Schedule.StopAt != null && st != null) detail = st.ScheduleText;
                else if (info.State == StreamStates.Stopped) detail = cfg.Videos.Count + " video";
                else detail = "";
                bool backupFallbackDetail = backupActive && string.IsNullOrEmpty(detail);
                if (backupFallbackDetail) detail = "Máy chủ dự phòng (?backup=1)";
                openEnabled = true;
                deleteEnabled = cfg.RunMode == RunModes.Stopped && !e.EngineAlive;
                tip = name + "\n" + state +
                      (string.IsNullOrEmpty(detail) || backupFallbackDetail ? "" : "\n" + detail) +
                      (backupActive ? "\nĐang dùng máy chủ dự phòng YouTube (?backup=1)" : "") +
                      (live && !string.IsNullOrEmpty(st.CurrentFile) ? "\nĐang phát: " + st.CurrentFile : "") +
                      (deleteEnabled ? "" : "\nMuốn xoá: dừng luồng trong cửa sổ luồng trước.");
            }

            var renderKey = string.Join("|", name, dot.ToArgb().ToString(), state, detail, fps, bitrate, speed, uptime, openEnabled ? "1" : "0", deleteEnabled ? "1" : "0");
            if (renderKey == _lastKey) return;
            _lastKey = renderKey;

            _name = name; _dot = dot; _stateColor = stateColor;
            _state = state; _detail = detail;
            _fps = fps; _bitrate = bitrate; _speed = speed; _uptime = uptime;
            if (_open.Enabled != openEnabled) _open.Enabled = openEnabled;
            if (_delete.Enabled != deleteEnabled) _delete.Enabled = deleteEnabled;
            SetTip(tip);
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
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Right)
            {
                var h = ContextMenuRequested;
                if (h != null) h(this, e.Location);
            }
        }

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
