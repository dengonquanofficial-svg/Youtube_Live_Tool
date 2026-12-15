using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using LiveTool.Core;

namespace LiveTool.Ui
{
    public class InputBox : Control
    {
        public readonly TextBox Box;
        protected int RightPad;
        bool _invalid;
        string _placeholder;

        public InputBox(string text, int width)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Box = new TextBox { BorderStyle = BorderStyle.None, Font = Theme.Body, Text = text ?? "", BackColor = Color.White, ForeColor = Theme.Text };
            Controls.Add(Box);
            Size = new Size(width, 28);
            Cursor = Cursors.IBeam;
            Box.GotFocus += (s, e) => Invalidate();
            Box.LostFocus += (s, e) => Invalidate();
            Box.TextChanged += (s, e) => OnTextChanged(e);
            Box.KeyDown += (s, e) => OnKeyDown(e);
            Box.HandleCreated += (s, e) => ApplyPlaceholder();
        }

        public override string Text
        {
            get { return Box == null ? base.Text : Box.Text; }
            set { if (Box == null) base.Text = value; else Box.Text = value ?? ""; }
        }

        public string Placeholder { get { return _placeholder; } set { _placeholder = value; ApplyPlaceholder(); } }
        public bool Password { get { return Box.UseSystemPasswordChar; } set { Box.UseSystemPasswordChar = value; } }
        public bool ReadOnly
        {
            get { return Box.ReadOnly; }
            set { Box.ReadOnly = value; Box.BackColor = value ? Theme.Subtle : Color.White; Invalidate(); }
        }
        public bool Invalid { get { return _invalid; } set { if (_invalid != value) { _invalid = value; Invalidate(); } } }
        public HorizontalAlignment TextAlign { get { return Box.TextAlign; } set { Box.TextAlign = value; } }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, string l);

        void ApplyPlaceholder()
        {
            if (Box.IsHandleCreated && _placeholder != null)
                try { SendMessage(Box.Handle, 0x1501, (IntPtr)1, _placeholder); } catch { }
        }

        public new void Focus() { Box.Focus(); }
        public void SelectAll() { Box.SelectAll(); }

        protected override void OnEnabledChanged(EventArgs e)
        {
            Box.BackColor = Enabled && !ReadOnly ? Color.White : Theme.Subtle;
            Invalidate();
            base.OnEnabledChanged(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.X < Width - RightPad) Box.Focus();
            base.OnMouseDown(e);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            int h = Box.PreferredHeight;
            Box.SetBounds(9, Math.Max(1, (Height - h) / 2), Math.Max(10, Width - 18 - RightPad), h);
            base.OnLayout(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.EffectiveBack(this));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            Color border = _invalid ? Theme.Danger : Box.Focused ? Theme.Ring : Theme.CardBorder;
            using (var path = Theme.RoundRect(r, 5))
            using (var b = new SolidBrush(Box.BackColor))
            using (var p = new Pen(border))
            {
                g.FillPath(b, path);
                g.DrawPath(p, path);
            }
            PaintExtra(g);
        }

        protected virtual void PaintExtra(Graphics g) { }
    }

    public class NumberBox : InputBox
    {
        public int Minimum, Maximum;

        public NumberBox(int min, int max, int value, int width) : base("", width)
        {
            Minimum = min;
            Maximum = max;
            Value = value;
            TextAlign = HorizontalAlignment.Right;
            Box.KeyPress += (s, e) => { if (!char.IsDigit(e.KeyChar) && !char.IsControl(e.KeyChar)) e.Handled = true; };
            Box.Leave += (s, e) => Value = Value;
        }

        public int Value
        {
            get
            {
                int v;
                if (!int.TryParse(Box.Text.Trim(), out v)) v = Minimum;
                return Math.Max(Minimum, Math.Min(Maximum, v));
            }
            set { Box.Text = Math.Max(Minimum, Math.Min(Maximum, value)).ToString(CultureInfo.InvariantCulture); }
        }
    }

    /// <summary>Ô chọn 2 chữ số (Giờ 00–23 hoặc Phút 00–59): hỗ trợ nhập số, phím lên/xuống, cuộn chuột và danh sách chọn.</summary>
    public class TimePartBox : InputBox
    {
        readonly int _max;
        ToolStripDropDown _listDrop;

        public TimePartBox(int max, int value, int width) : base("", width)
        {
            _max = max;
            RightPad = 16;
            TextAlign = HorizontalAlignment.Center;
            Box.MaxLength = 2;
            Value = value;
            Box.KeyPress += (s, e) => { if (!char.IsDigit(e.KeyChar) && !char.IsControl(e.KeyChar)) e.Handled = true; };
            Box.KeyDown += OnBoxKeyDown;
            Box.MouseWheel += (s, e) => { if (Enabled && !ReadOnly) Step(e.Delta > 0 ? 1 : -1); };
            Box.Leave += (s, e) => { int v; Box.Text = (TryGetValue(out v) ? v : Value).ToString("00", CultureInfo.InvariantCulture); Invalid = false; };
        }

        public bool TryGetValue(out int value)
        {
            int v;
            if (int.TryParse(Box.Text.Trim(), out v) && v >= 0 && v <= _max)
            {
                value = v;
                return true;
            }
            value = 0;
            return false;
        }

        public int Value
        {
            get
            {
                int v;
                if (!int.TryParse(Box.Text.Trim(), out v)) v = 0;
                return Math.Max(0, Math.Min(_max, v));
            }
            set
            {
                int clamped = Math.Max(0, Math.Min(_max, value));
                var text = clamped.ToString("00", CultureInfo.InvariantCulture);
                if (Box.Text != text) Box.Text = text;
                Invalid = false;
            }
        }

        void Step(int delta)
        {
            int mod = _max + 1;
            int cur = Value;
            Value = ((cur + delta) % mod + mod) % mod;
        }

        void OnBoxKeyDown(object sender, KeyEventArgs e)
        {
            if (!Enabled || ReadOnly) return;
            if (e.KeyCode == Keys.Up) { Step(1); e.Handled = true; e.SuppressKeyPress = true; }
            else if (e.KeyCode == Keys.Down) { Step(-1); e.Handled = true; e.SuppressKeyPress = true; }
            else if (e.KeyCode == Keys.F4) { ShowPicker(); e.Handled = true; }
        }

        protected override void PaintExtra(Graphics g)
        {
            int cx = Width - 10, cy = Height / 2;
            using (var p = new Pen(Enabled ? Theme.SubText : Theme.Disabled, 1.3f))
                g.DrawLines(p, new[] { new PointF(cx - 3, cy - 1.5f), new PointF(cx, cy + 2f), new PointF(cx + 3, cy - 1.5f) });
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.X >= Width - RightPad - 2 && Enabled && !ReadOnly) ShowPicker();
        }

        void ShowPicker()
        {
            if (_listDrop != null && _listDrop.Visible) { _listDrop.Close(); return; }
            var lb = new ListBox
            {
                BorderStyle = BorderStyle.None,
                Font = Theme.Body,
                IntegralHeight = false,
                Width = Math.Max(Width + 6, 56),
                Height = 180
            };
            for (int i = 0; i <= _max; i++)
                lb.Items.Add(i.ToString("00", CultureInfo.InvariantCulture));
            int cur = Value;
            lb.SelectedIndex = cur;
            lb.TopIndex = Math.Max(0, Math.Min(_max, cur - 2));
            lb.MouseClick += (s, e) =>
            {
                int idx = lb.IndexFromPoint(e.Location);
                if (idx >= 0 && idx <= _max)
                {
                    Value = idx;
                    if (_listDrop != null) _listDrop.Close();
                    Box.Focus();
                }
            };
            lb.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter && lb.SelectedIndex >= 0)
                {
                    Value = lb.SelectedIndex;
                    if (_listDrop != null) _listDrop.Close();
                    Box.Focus();
                }
                else if (e.KeyCode == Keys.Escape && _listDrop != null)
                {
                    _listDrop.Close();
                    Box.Focus();
                }
            };
            if (_listDrop != null) { _listDrop.Dispose(); _listDrop = null; }
            var host = new ToolStripControlHost(lb) { Margin = Padding.Empty, Padding = Padding.Empty, AutoSize = false, Size = lb.Size };
            _listDrop = new ToolStripDropDown { Padding = new Padding(1), Renderer = new FlatMenuRenderer() };
            _listDrop.Items.Add(host);
            _listDrop.Show(this, new Point(0, Height + 2));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _listDrop != null)
            {
                _listDrop.Dispose();
                _listDrop = null;
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>Ô nhập ngày giờ Việt Nam (UTC+7): ô ngày dd/MM/yyyy + ô chọn Giờ (00–23) + Phút (00–59) + lịch kèm bộ chọn giờ.</summary>
    public class DateTimeBox : Panel
    {
        public const string Format = "dd/MM/yyyy HH:mm";
        const string DateOnlyFormat = "dd/MM/yyyy";

        sealed class DateInputBox : InputBox
        {
            public event EventHandler CalendarClicked;

            public DateInputBox(int width) : base("", width)
            {
                RightPad = 22;
                Placeholder = "dd/mm/yyyy";
            }

            protected override void PaintExtra(Graphics g)
            {
                int x = Width - 20, y = (Height - 12) / 2;
                using (var p = new Pen(Enabled ? Theme.SubText : Theme.Disabled))
                {
                    g.SmoothingMode = SmoothingMode.None;
                    g.DrawRectangle(p, x, y + 1, 12, 11);
                    g.DrawLine(p, x, y + 4, x + 12, y + 4);
                    g.DrawLine(p, x + 3, y - 1, x + 3, y + 2);
                    g.DrawLine(p, x + 9, y - 1, x + 9, y + 2);
                }
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.X >= Width - RightPad - 4 && Enabled)
                {
                    var h = CalendarClicked;
                    if (h != null) h(this, EventArgs.Empty);
                }
            }
        }

        readonly DateInputBox _dateBox;
        readonly TimePartBox _hourBox;
        readonly Label _colon;
        readonly TimePartBox _minBox;
        ToolStripDropDown _drop;
        bool _syncing;

        public DateTimeBox(DateTime value, int width = 248)
        {
            BackColor = Color.Transparent;

            _dateBox = new DateInputBox(126);
            _hourBox = new TimePartBox(23, value.Hour, 54);
            _colon = new Label
            {
                Text = ":",
                Font = Theme.BodyBold,
                ForeColor = Theme.Text,
                TextAlign = ContentAlignment.MiddleCenter,
                BackColor = Color.Transparent,
                AutoSize = false
            };
            _minBox = new TimePartBox(59, value.Minute, 54);

            UiKit.Hint(_dateBox.Box, "Ngày Việt Nam (UTC+7) dạng ngày/tháng/năm. Bấm biểu tượng lịch để chọn ngày và giờ.");
            UiKit.Hint(_hourBox.Box, "Giờ Việt Nam (00–23): nhập số, cuộn chuột hoặc bấm mũi tên để chọn.");
            UiKit.Hint(_minBox.Box, "Phút (00–59): nhập số, cuộn chuột hoặc bấm mũi tên để chọn.");

            Controls.AddRange(new Control[] { _dateBox, _hourBox, _colon, _minBox });
            Size = new Size(width, 28);

            _dateBox.CalendarClicked += (s, e) => ShowCalendar();
            _dateBox.TextChanged += (s, e) => HandlePartChanged();
            _hourBox.TextChanged += (s, e) => HandlePartChanged();
            _minBox.TextChanged += (s, e) => HandlePartChanged();

            Value = value;
        }

        DateTime? ParsedDate
        {
            get
            {
                DateTime d;
                return DateTime.TryParseExact(_dateBox.Text.Trim(), DateOnlyFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out d)
                    ? d.Date
                    : (DateTime?)null;
            }
        }

        public int Hour
        {
            get { return _hourBox.Value; }
            set { _hourBox.Value = value; }
        }

        public int Minute
        {
            get { return _minBox.Value; }
            set { _minBox.Value = value; }
        }

        public DateTime? Value
        {
            get
            {
                var d = ParsedDate;
                int h, m;
                if (d == null || !_hourBox.TryGetValue(out h) || !_minBox.TryGetValue(out m)) return null;
                return d.Value + new TimeSpan(h, m, 0);
            }
            set
            {
                _syncing = true;
                try
                {
                    if (value == null)
                    {
                        _dateBox.Text = "";
                    }
                    else
                    {
                        _dateBox.Text = value.Value.ToString(DateOnlyFormat, CultureInfo.InvariantCulture);
                        _hourBox.Value = value.Value.Hour;
                        _minBox.Value = value.Value.Minute;
                    }
                }
                finally
                {
                    _syncing = false;
                }
                ValidateParts();
                OnTextChanged(EventArgs.Empty);
            }
        }

        public override string Text
        {
            get
            {
                var v = Value;
                if (v != null) return v.Value.ToString(Format, CultureInfo.InvariantCulture);
                return _dateBox.Text.Trim() + " " + _hourBox.Text.Trim() + ":" + _minBox.Text.Trim();
            }
            set
            {
                DateTime dt;
                if (DateTime.TryParseExact((value ?? "").Trim(), Format, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
                {
                    Value = dt;
                    return;
                }
                _syncing = true;
                try { _dateBox.Text = value ?? ""; }
                finally { _syncing = false; }
                ValidateParts();
                OnTextChanged(EventArgs.Empty);
            }
        }

        void ValidateParts()
        {
            _dateBox.Invalid = ParsedDate == null;
            int tmp;
            _hourBox.Invalid = !_hourBox.TryGetValue(out tmp);
            _minBox.Invalid = !_minBox.TryGetValue(out tmp);
        }

        void HandlePartChanged()
        {
            if (_syncing) return;
            ValidateParts();
            OnTextChanged(EventArgs.Empty);
        }

        protected override void OnLayout(LayoutEventArgs levent)
        {
            base.OnLayout(levent);
            if (_dateBox == null || _hourBox == null || _colon == null || _minBox == null) return;
            int gap = Theme.Scale(this, 4);
            int partW = Theme.Scale(this, 54);
            int colonW = Theme.Scale(this, 10);
            int timeTotal = partW * 2 + colonW + gap;
            int dateW = Math.Max(Theme.Scale(this, 88), Width - timeTotal);
            int h = Height;
            _dateBox.SetBounds(0, 0, dateW, h);
            int hx = dateW + gap;
            _hourBox.SetBounds(hx, 0, partW, h);
            _colon.SetBounds(hx + partW, 0, colonW, h);
            _minBox.SetBounds(hx + partW + colonW, 0, Math.Max(36, Width - (hx + partW + colonW)), h);
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            if (_dateBox == null || _hourBox == null || _colon == null || _minBox == null) return;
            _dateBox.Enabled = Enabled;
            _hourBox.Enabled = Enabled;
            _minBox.Enabled = Enabled;
            _colon.ForeColor = Enabled ? Theme.Text : Theme.Disabled;
        }

        void ShowCalendar()
        {
            var cur = Value ?? VnClock.NowDateTime;
            var container = new Panel { BackColor = Color.White };
            var cal = new MonthCalendar
            {
                MaxSelectionCount = 1,
                SelectionStart = cur.Date,
                TodayDate = VnClock.NowDateTime.Date,
                ShowTodayCircle = true,
                Font = Theme.Body,
                Location = new Point(6, 6)
            };
            container.Controls.Add(cal);

            int barY = cal.Bottom + 6;
            int barW = Math.Max(cal.Width, 210);
            var bar = new Panel { Location = new Point(6, barY), Size = new Size(barW, 28), BackColor = Color.White };
            var lbl = new Label { Text = "Giờ (VN):", Font = Theme.Body, ForeColor = Theme.Text, Location = new Point(0, 0), Size = new Size(54, 28), TextAlign = ContentAlignment.MiddleLeft };
            var hNum = new NumericUpDown { Minimum = 0, Maximum = 23, Value = cur.Hour, Location = new Point(56, 3), Size = new Size(44, 22), Font = Theme.Body, TextAlign = HorizontalAlignment.Center };
            var col = new Label { Text = ":", Font = Theme.BodyBold, ForeColor = Theme.Text, Location = new Point(100, 0), Size = new Size(10, 28), TextAlign = ContentAlignment.MiddleCenter };
            var mNum = new NumericUpDown { Minimum = 0, Maximum = 59, Value = cur.Minute, Location = new Point(110, 3), Size = new Size(44, 22), Font = Theme.Body, TextAlign = HorizontalAlignment.Center };
            var done = new FluentButton("Xong", ButtonKind.Primary) { Size = new Size(54, 26), Location = new Point(barW - 54, 1) };
            bar.Controls.AddRange(new Control[] { lbl, hNum, col, mNum, done });
            container.Controls.Add(bar);
            container.Size = new Size(barW + 12, bar.Bottom + 6);

            bool popupSync = false;
            Action applyCalendarTime = () =>
            {
                if (popupSync) return;
                Value = cal.SelectionStart.Date + new TimeSpan((int)hNum.Value, (int)mNum.Value, 0);
            };
            cal.DateChanged += (s, e) => applyCalendarTime();
            cal.DateSelected += (s, e) => applyCalendarTime();
            hNum.ValueChanged += (s, e) => applyCalendarTime();
            mNum.ValueChanged += (s, e) => applyCalendarTime();
            done.Click += (s, e) =>
            {
                applyCalendarTime();
                if (_drop != null) _drop.Close();
                _dateBox.Focus();
            };

            var host = new ToolStripControlHost(container) { Margin = Padding.Empty, Padding = Padding.Empty, AutoSize = false, Size = container.Size };
            if (_drop != null) { _drop.Dispose(); _drop = null; }
            _drop = new ToolStripDropDown { Padding = new Padding(1), Renderer = new FlatMenuRenderer() };
            _drop.Items.Add(host);
            _drop.Show(this, new Point(0, Height + 2));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _drop != null)
            {
                _drop.Dispose();
                _drop = null;
            }
            base.Dispose(disposing);
        }
    }

    public class SelectBox : Control
    {
        readonly List<string> _items = new List<string>();
        int _index = -1;
        bool _hover;
        public event EventHandler SelectedIndexChanged;

        public SelectBox(int width, params string[] items)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            Size = new Size(width, 28);
            Font = Theme.Body;
            Cursor = Cursors.Hand;
            TabStop = true;
            _items.AddRange(items);
            if (_items.Count > 0) _index = 0;
        }

        public int SelectedIndex
        {
            get { return _index; }
            set
            {
                if (value < -1 || value >= _items.Count || value == _index) return;
                _index = value;
                Invalidate();
                var h = SelectedIndexChanged;
                if (h != null) h(this, EventArgs.Empty);
            }
        }

        public string SelectedText { get { return _index >= 0 ? _items[_index] : ""; } }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            if (e.Button == MouseButtons.Left) ShowMenu();
            base.OnMouseDown(e);
        }

        protected override bool IsInputKey(Keys keyData)
        {
            return keyData == Keys.Up || keyData == Keys.Down || base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Down) SelectedIndex = Math.Min(_items.Count - 1, _index + 1);
            else if (e.KeyCode == Keys.Up) SelectedIndex = Math.Max(0, _index - 1);
            else if (e.KeyCode == Keys.Space || e.KeyCode == Keys.F4) ShowMenu();
            base.OnKeyDown(e);
        }

        void ShowMenu()
        {
            var menu = new ContextMenuStrip { Renderer = new FlatMenuRenderer(), ShowImageMargin = false, ShowCheckMargin = false, Font = Theme.Body };
            for (int i = 0; i < _items.Count; i++)
            {
                int idx = i;
                var it = new ToolStripMenuItem(_items[i]) { Font = i == _index ? Theme.BodyBold : Theme.Body, AutoSize = false, Size = new Size(Math.Max(Width - 2, 80), 26) };
                it.Click += (s, e) => SelectedIndex = idx;
                menu.Items.Add(it);
            }
            menu.Closed += (s, e) =>
            {
                if (!IsDisposed && IsHandleCreated) BeginInvoke((Action)menu.Dispose);
                else menu.Dispose();
            };
            menu.Show(this, new Point(0, Height + 2));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.EffectiveBack(this));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = Theme.RoundRect(r, 5))
            using (var b = new SolidBrush(!Enabled ? Theme.Subtle : _hover ? Theme.Subtle : Color.White))
            using (var p = new Pen(Focused ? Theme.Ring : Theme.CardBorder))
            {
                g.FillPath(b, path);
                g.DrawPath(p, path);
            }
            TextRenderer.DrawText(g, SelectedText, Font, new Rectangle(9, 0, Width - 34, Height), Enabled ? Theme.Text : Theme.Disabled,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            int cx = Width - 16, cy = Height / 2;
            using (var p = new Pen(Theme.SubText, 1.4f))
                g.DrawLines(p, new[] { new PointF(cx - 4, cy - 2), new PointF(cx, cy + 2), new PointF(cx + 4, cy - 2) });
        }
    }

    public class FlatMenuRenderer : ToolStripProfessionalRenderer
    {
        public FlatMenuRenderer() { RoundedEdges = false; }

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) { e.Graphics.Clear(Color.White); }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            using (var p = new Pen(Theme.CardBorder))
                e.Graphics.DrawRectangle(p, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected || !e.Item.Enabled) return;
            var r = new Rectangle(3, 1, e.Item.Width - 6, e.Item.Height - 2);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Theme.RoundRect(r, 4))
            using (var b = new SolidBrush(Theme.Muted))
                e.Graphics.FillPath(b, path);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Theme.Text : Theme.Disabled;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using (var p = new Pen(Theme.CardBorder)) e.Graphics.DrawLine(p, 4, y, e.Item.Width - 4, y);
        }
    }

    public class FlatCheck : CheckBox
    {
        bool _hover;

        public FlatCheck(string text)
        {
            Text = text;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Font = Theme.Body;
            AutoSize = true;
            Cursor = Cursors.Hand;
            Margin = new Padding(0, 4, 12, 0);
        }

        public override Size GetPreferredSize(Size proposedSize)
        {
            var sz = TextRenderer.MeasureText(string.IsNullOrEmpty(Text) ? " " : Text, Font);
            return new Size(22 + (string.IsNullOrEmpty(Text) ? 0 : sz.Width), Math.Max(20, sz.Height + 2));
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnCheckedChanged(EventArgs e) { Invalidate(); base.OnCheckedChanged(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.EffectiveBack(this));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var box = new Rectangle(1, (Height - 16) / 2, 15, 15);
            PaintMark(g, box, Checked, _hover, Enabled, false);
            if (Focused && ShowFocusCues)
                using (var path = Theme.RoundRect(new Rectangle(box.X - 1, box.Y - 1, box.Width + 2, box.Height + 2), 5))
                using (var p = new Pen(Theme.Ring)) g.DrawPath(p, path);
            TextRenderer.DrawText(g, Text, Font, new Rectangle(22, 0, Width - 22, Height), Enabled ? ForeColor : Theme.Disabled,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }

        internal static void PaintMark(Graphics g, Rectangle box, bool on, bool hover, bool enabled, bool radio)
        {
            var accent = enabled ? Theme.Accent : Theme.Disabled;
            if (radio)
            {
                using (var b = new SolidBrush(Color.White)) g.FillEllipse(b, box);
                using (var p = new Pen(on ? accent : hover ? Theme.SubText : Theme.Ring)) g.DrawEllipse(p, box);
                if (on) using (var b = new SolidBrush(accent)) g.FillEllipse(b, box.X + 4, box.Y + 4, box.Width - 8, box.Height - 8);
                return;
            }
            using (var path = Theme.RoundRect(box, 4))
            {
                using (var b = new SolidBrush(on ? accent : Color.White)) g.FillPath(b, path);
                using (var p = new Pen(on ? accent : hover ? Theme.SubText : Theme.Ring)) g.DrawPath(p, path);
            }
            if (on)
                using (var p = new Pen(Color.White, 1.8f))
                    g.DrawLines(p, new[] { new PointF(box.X + 3.5f, box.Y + 7.5f), new PointF(box.X + 6.5f, box.Y + 10.5f), new PointF(box.X + 11.5f, box.Y + 4.5f) });
        }
    }

    public class FlatRadio : RadioButton
    {
        bool _hover;

        public FlatRadio(string text)
        {
            Text = text;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Font = Theme.Body;
            AutoSize = true;
            Cursor = Cursors.Hand;
            Margin = new Padding(0, 4, 16, 0);
        }

        public override Size GetPreferredSize(Size proposedSize)
        {
            var sz = TextRenderer.MeasureText(string.IsNullOrEmpty(Text) ? " " : Text, Font);
            return new Size(22 + sz.Width, Math.Max(20, sz.Height + 2));
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnCheckedChanged(EventArgs e) { Invalidate(); base.OnCheckedChanged(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.EffectiveBack(this));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var box = new Rectangle(1, (Height - 16) / 2, 15, 15);
            FlatCheck.PaintMark(g, box, Checked, _hover, Enabled, true);
            if (Focused && ShowFocusCues)
                using (var p = new Pen(Theme.Ring)) g.DrawEllipse(p, box.X - 1, box.Y - 1, box.Width + 2, box.Height + 2);
            TextRenderer.DrawText(g, Text, Font, new Rectangle(22, 0, Width - 22, Height), Enabled ? ForeColor : Theme.Disabled,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }
    }

    public class FlatProgress : Control
    {
        int _value;
        bool _marquee;
        int _pos;
        readonly Timer _timer = new Timer { Interval = 30 };

        public FlatProgress()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Height = 6;
            _timer.Tick += (s, e) => { _pos = (_pos + 4) % Math.Max(1, Width + Width / 3); Invalidate(); };
        }

        public int Value { get { return _value; } set { _value = Math.Max(0, Math.Min(100, value)); Invalidate(); } }

        public bool Marquee
        {
            get { return _marquee; }
            set { _marquee = value; _timer.Enabled = value; Invalidate(); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.EffectiveBack(this));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int rad = Height / 2;
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = Theme.RoundRect(r, rad))
            using (var b = new SolidBrush(Theme.Muted)) g.FillPath(b, path);
            Rectangle fill;
            if (_marquee)
            {
                int w = Math.Max(20, Width / 3);
                fill = new Rectangle(_pos - w, 0, w, Height - 1);
                fill.Intersect(r);
            }
            else fill = new Rectangle(0, 0, (int)((Width - 1) * _value / 100.0), Height - 1);
            if (fill.Width > Height)
                using (var path = Theme.RoundRect(fill, rad))
                using (var b = new SolidBrush(Theme.Accent)) g.FillPath(b, path);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _timer.Dispose();
            base.Dispose(disposing);
        }
    }

    public class Frame : Panel
    {
        public Frame(Control inner, int height)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Padding = new Padding(1, 1, 1, 2);
            Height = height;
            BackColor = Color.White;
            inner.Dock = DockStyle.Fill;
            Controls.Add(inner);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.EffectiveBack(this));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Theme.RoundRect(new Rectangle(0, 0, Width - 1, Height - 1), 6))
            using (var b = new SolidBrush(Color.White))
            using (var p = new Pen(Theme.CardBorder))
            {
                g.FillPath(b, path);
                g.DrawPath(p, path);
            }
        }
    }

    public class FlatListView : ListView
    {
        public FlatListView()
        {
            View = System.Windows.Forms.View.Details;
            OwnerDraw = true;
            FullRowSelect = true;
            HideSelection = false;
            BorderStyle = BorderStyle.None;
            Font = Theme.Body;
            HeaderStyle = ColumnHeaderStyle.Nonclickable;
            SmallImageList = new ImageList { ImageSize = new Size(1, 32) };
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
        }

        protected override void OnDrawColumnHeader(DrawListViewColumnHeaderEventArgs e)
        {
            var g = e.Graphics;
            using (var b = new SolidBrush(Theme.Subtle)) g.FillRectangle(b, e.Bounds);
            using (var p = new Pen(Theme.CardBorder)) g.DrawLine(p, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
            TextRenderer.DrawText(g, e.Header.Text, Theme.Small, new Rectangle(e.Bounds.X + 8, e.Bounds.Y, e.Bounds.Width - 10, e.Bounds.Height), Theme.SubText,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }

        protected override void OnDrawItem(DrawListViewItemEventArgs e) { e.DrawDefault = false; }

        protected override void OnDrawSubItem(DrawListViewSubItemEventArgs e)
        {
            var g = e.Graphics;
            bool sel = e.Item.Selected;
            using (var b = new SolidBrush(sel ? Theme.Muted : Color.White)) g.FillRectangle(b, e.Bounds);
            using (var p = new Pen(Theme.Muted)) g.DrawLine(p, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
            var color = e.ColumnIndex == 0 ? Theme.SubText : e.Item.ForeColor;
            var font = e.ColumnIndex == 1 ? Theme.BodyBold : Theme.Body;
            if (e.ColumnIndex == 1 && e.Item.ForeColor == Theme.Disabled) font = Theme.Body;
            if (e.ColumnIndex == 2) color = e.Item.ForeColor == Theme.Disabled ? Theme.Disabled : Theme.SubText;
            TextRenderer.DrawText(g, e.SubItem.Text, font, new Rectangle(e.Bounds.X + 8, e.Bounds.Y, e.Bounds.Width - 10, e.Bounds.Height), color,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }

        protected override void OnSelectedIndexChanged(EventArgs e) { Invalidate(); base.OnSelectedIndexChanged(e); }

        protected override void Dispose(bool disposing)
        {
            if (disposing && SmallImageList != null)
            {
                var il = SmallImageList;
                SmallImageList = null;
                il.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
