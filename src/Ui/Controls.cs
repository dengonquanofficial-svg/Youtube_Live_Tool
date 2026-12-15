using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.CompilerServices;
using System.Windows.Forms;

namespace LiveTool.Ui
{
    public class StackPanel : Panel
    {
        public int Spacing = 8;
        public bool AutoHeight = true;

        public StackPanel()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            int x = Padding.Left, y = Padding.Top;
            int w = Math.Max(10, ClientSize.Width - Padding.Horizontal);
            bool first = true;
            foreach (Control c in Controls)
            {
                if (!c.Visible) continue;
                if (!first) y += Spacing;
                first = false;
                int h = c.AutoSize || c is WrapLabel || c is StackPanel || c is SettingRow ? c.GetPreferredSize(new Size(w, 0)).Height : c.Height;
                c.SetBounds(x + c.Margin.Left, y, w - c.Margin.Horizontal, h);
                y += h;
            }
            y += Padding.Bottom;
            if (AutoHeight && Height != y && Dock != DockStyle.Fill) Height = y;
            base.OnLayout(e);
        }

        public override Size GetPreferredSize(Size proposed)
        {
            int w = proposed.Width > 0 ? proposed.Width : Width;
            int inner = Math.Max(10, w - Padding.Horizontal);
            int y = Padding.Top;
            bool first = true;
            foreach (Control c in Controls)
            {
                if (!c.Visible) continue;
                if (!first) y += Spacing;
                first = false;
                y += c.AutoSize || c is WrapLabel || c is StackPanel || c is SettingRow ? c.GetPreferredSize(new Size(inner, 0)).Height : c.Height;
            }
            return new Size(w, y + Padding.Bottom);
        }

        public T Add<T>(T c) where T : Control
        {
            Controls.Add(c);
            return c;
        }
    }

    public class CardPanel : StackPanel
    {
        public Color FillColor = Theme.Card;
        public Color BorderColor = Theme.CardBorder;

        public CardPanel()
        {
            Padding = new Padding(14, 10, 14, 10);
            BackColor = Theme.Window;
            Spacing = 6;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = Theme.RoundRect(r, 6))
            using (var b = new SolidBrush(FillColor))
            using (var p = new Pen(BorderColor))
            {
                e.Graphics.FillPath(b, path);
                e.Graphics.DrawPath(p, path);
            }
        }

        protected override void OnControlAdded(ControlEventArgs e)
        {
            base.OnControlAdded(e);
            if (e.Control.BackColor == Theme.Window || e.Control is Label || e.Control is SettingRow || e.Control is CheckBox || e.Control is RadioButton)
                e.Control.BackColor = FillColor;
        }
    }

    public class WrapLabel : Label
    {
        public WrapLabel(string text, Font font, Color color)
        {
            Text = text;
            Font = font;
            ForeColor = color;
            AutoSize = false;
            UseMnemonic = false;
        }

        public override Size GetPreferredSize(Size proposed)
        {
            int w = proposed.Width > 0 ? proposed.Width : Math.Max(Width, 100);
            var sz = TextRenderer.MeasureText(string.IsNullOrEmpty(Text) ? " " : Text, Font, new Size(Math.Max(20, w - 6), int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl);
            return new Size(w, sz.Height + 2);
        }

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            if (Parent != null) Parent.PerformLayout();
        }
    }

    public class SettingRow : Control
    {
        public readonly Label TitleLabel;
        public readonly InfoTip Info;
        public Control Editor { get; private set; }
        public int EditorWidth;

        public SettingRow(string title, string desc, Control editor, int editorWidth)
        {
            SetStyle(ControlStyles.SupportsTransparentBackColor, true);
            TitleLabel = new Label { Text = title ?? "", Font = Theme.Body, ForeColor = Theme.Text, AutoSize = false, UseMnemonic = false, AutoEllipsis = true };
            Controls.Add(TitleLabel);
            if (!string.IsNullOrEmpty(desc))
            {
                Info = new InfoTip(desc);
                Controls.Add(Info);
                UiKit.Hint(TitleLabel, desc);
            }
            Editor = editor;
            EditorWidth = editorWidth;
            if (editor != null) Controls.Add(editor);
        }

        protected override void OnBackColorChanged(EventArgs e)
        {
            base.OnBackColorChanged(e);
            TitleLabel.BackColor = BackColor;
            if (Info != null) Info.BackColor = BackColor;
        }

        public static int LabelWidth = 210;
        int LabelW { get { return Theme.Scale(this, LabelWidth); } }
        int EditorW { get { return Editor == null ? 0 : Math.Min(Theme.Scale(this, EditorWidth), Math.Max(60, Width - LabelW)); } }

        public override Size GetPreferredSize(Size proposed)
        {
            int w = proposed.Width > 0 ? proposed.Width : Width;
            int h = TextRenderer.MeasureText("Ag", Theme.Body).Height + 6;
            if (Editor != null) h = Math.Max(h, Editor.Height);
            return new Size(w, h);
        }

        protected override void OnLayout(LayoutEventArgs levent)
        {
            int ew = EditorW;
            int textW = Math.Max(60, (Editor == null ? Width : LabelW - 8) - (Info != null ? 22 : 0));
            int th = TextRenderer.MeasureText("Ag", Theme.Body).Height + 2;
            int tw = Math.Min(textW, TextRenderer.MeasureText(TitleLabel.Text.Length == 0 ? " " : TitleLabel.Text, Theme.Body).Width + 4);
            TitleLabel.SetBounds(0, Math.Max(0, (Height - th) / 2), tw, th);
            if (Info != null) Info.SetBounds(tw + 2, (Height - Info.Height) / 2, Info.Width, Info.Height);
            if (Editor != null)
                Editor.SetBounds(LabelW, Math.Max(0, (Height - Editor.Height) / 2), ew, Editor.Height);
            base.OnLayout(levent);
        }
    }

    public class InfoTip : Control
    {
        public InfoTip(string text)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            Size = new Size(18, 18);
            Cursor = Cursors.Help;
            UiKit.Hint(this, text);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor.A == 255 ? BackColor : Theme.EffectiveBack(this));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new Rectangle(2, 2, Width - 5, Height - 5);
            using (var p = new Pen(Theme.SubText)) g.DrawEllipse(p, r);
            TextRenderer.DrawText(g, "i", Theme.Small, new Rectangle(0, 0, Width - 1, Height - 1), Theme.SubText,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    public enum ButtonKind { Secondary, Primary, Danger, Subtle }

    public class FluentButton : Button
    {
        public ButtonKind Kind;
        bool _hover, _down;

        public FluentButton(string text, ButtonKind kind)
        {
            Text = text;
            Kind = kind;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FlatStyle = FlatStyle.Flat;
            Font = Theme.BodyBold;
            Cursor = Cursors.Hand;
            Height = 28;
            AutoSize = false;
            var sz = TextRenderer.MeasureText(text, Font);
            Width = Math.Max(56, sz.Width + 22);
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { _down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var parentBack = Theme.EffectiveBack(this);
            g.Clear(parentBack);
            Color fill, border, text;
            switch (Kind)
            {
                case ButtonKind.Primary:
                    fill = _down ? Theme.AccentPressed : _hover ? Theme.AccentHover : Theme.Accent;
                    border = fill; text = Color.White; break;
                case ButtonKind.Danger:
                    fill = _down ? Theme.Danger : _hover ? Theme.DangerHover : Theme.Danger;
                    border = fill; text = Color.White; break;
                case ButtonKind.Subtle:
                    fill = _down ? Theme.NavSelected : _hover ? Theme.NeutralHover : parentBack;
                    border = fill; text = Theme.Text; break;
                default:
                    fill = _down ? Theme.NavSelected : _hover ? Theme.NeutralHover : Theme.Neutral;
                    border = Theme.NeutralBorder; text = Theme.Text; break;
            }
            if (!Enabled)
            {
                fill = Kind == ButtonKind.Subtle ? parentBack : Color.FromArgb(245, 245, 245);
                border = Kind == ButtonKind.Subtle ? parentBack : Theme.CardBorder;
                text = Theme.Disabled;
            }
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = Theme.RoundRect(r, 5))
            using (var b = new SolidBrush(fill))
            using (var p = new Pen(border))
            {
                g.FillPath(b, path);
                g.DrawPath(p, path);
            }
            if (Focused && ShowFocusCues)
            {
                var fr = new Rectangle(2, 2, Width - 5, Height - 5);
                using (var path = Theme.RoundRect(fr, 3))
                using (var p = new Pen(Kind == ButtonKind.Secondary || Kind == ButtonKind.Subtle ? Theme.Ring : Color.FromArgb(120, 255, 255, 255)))
                    g.DrawPath(p, path);
            }
            TextRenderer.DrawText(g, Text, Font, r, text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }
    }

    public class StatusDot : Control
    {
        Color _color = Theme.Gray;
        public Color DotColor { get { return _color; } set { if (_color != value) { _color = value; Invalidate(); } } }

        public StatusDot(int size)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            Size = new Size(size, size);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var d = Math.Min(Width, Height) - 2;
            using (var b = new SolidBrush(_color))
                e.Graphics.FillEllipse(b, (Width - d) / 2f, (Height - d) / 2f, d, d);
        }
    }

    public class StatusPill : Control
    {
        Color _statusColor = Theme.Gray;

        public StatusPill()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor | ControlStyles.ResizeRedraw, true);
            Font = Theme.SmallBold;
            Height = 20;
            Width = 76;
        }

        public Color StatusColor
        {
            get { return _statusColor; }
            set { if (_statusColor != value) { _statusColor = value; Invalidate(); } }
        }

        protected override void OnTextChanged(EventArgs e)
        {
            Invalidate();
            base.OnTextChanged(e);
        }

        public int GetPreferredWidth(int maxWidth)
        {
            var t = string.IsNullOrEmpty(Text) ? " " : Text;
            var sz = TextRenderer.MeasureText(t, Theme.SmallBold, new Size(Math.Max(20, maxWidth), Height),
                TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            int w = 7 + 7 + 5 + sz.Width + 6;
            return Math.Max(46, Math.Min(maxWidth, w));
        }

        static Color BlendOnWhite(Color c, double ratio)
        {
            int r = (int)Math.Round(255 * (1.0 - ratio) + c.R * ratio);
            int g = (int)Math.Round(255 * (1.0 - ratio) + c.G * ratio);
            int b = (int)Math.Round(255 * (1.0 - ratio) + c.B * ratio);
            return Color.FromArgb(r, g, b);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.EffectiveBack(this));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            int rad = Math.Max(4, r.Height / 2);
            var fill = BlendOnWhite(_statusColor, 0.13);
            var border = BlendOnWhite(_statusColor, 0.35);
            using (var path = Theme.RoundRect(r, rad))
            using (var b = new SolidBrush(fill))
            using (var p = new Pen(border))
            {
                g.FillPath(b, path);
                g.DrawPath(p, path);
            }
            const int dot = 7;
            using (var db = new SolidBrush(_statusColor))
                g.FillEllipse(db, 7, (Height - dot) / 2f, dot, dot);

            var tc = _statusColor == Theme.Gray ? Theme.SubText : _statusColor;
            TextRenderer.DrawText(g, Text ?? "", Theme.SmallBold, new Rectangle(18, 0, Math.Max(10, Width - 24), Height), tc,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
        }
    }

    public class ToggleSwitch : CheckBox
    {
        public ToggleSwitch()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            AutoSize = false;
            Size = new Size(44, 22);
            Cursor = Cursors.Hand;
        }

        protected override void OnCheckedChanged(EventArgs e) { Invalidate(); base.OnCheckedChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.EffectiveBack(this));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int h = Height - 4, w = (int)(h * 2.0);
            var r = new Rectangle(Width - w - 1, 2, w, h);
            using (var path = Theme.RoundRect(r, h / 2))
            {
                if (Checked)
                {
                    using (var b = new SolidBrush(Enabled ? Theme.Accent : Theme.Disabled)) g.FillPath(b, path);
                }
                else
                {
                    using (var b = new SolidBrush(Color.FromArgb(228, 228, 231))) g.FillPath(b, path);
                }
            }
            int knob = h - 4;
            int kx = Checked ? r.Right - knob - 2 : r.X + 2;
            using (var b = new SolidBrush(Color.White))
                g.FillEllipse(b, kx, r.Y + 2, knob, knob);
        }
    }

    public class NavItem : Control
    {
        bool _selected, _hover;
        public bool Selected { get { return _selected; } set { if (_selected != value) { _selected = value; Invalidate(); } } }

        public NavItem(string text)
        {
            Text = text;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            Height = 30;
            Cursor = Cursors.Hand;
            Font = Theme.Body;
            TabStop = true;
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) OnClick(EventArgs.Empty);
            base.OnKeyDown(e);
        }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.EffectiveBack(this));
            var r = new Rectangle(4, 2, Width - 9, Height - 5);
            if (_selected || _hover)
            {
                using (var path = Theme.RoundRect(r, 5))
                using (var b = new SolidBrush(_selected ? Theme.NavSelected : Theme.Subtle))
                    g.FillPath(b, path);
            }
            if (Focused)
            {
                using (var path = Theme.RoundRect(r, 5))
                using (var p = new Pen(Theme.Ring)) g.DrawPath(p, path);
            }
            TextRenderer.DrawText(g, Text, _selected ? Theme.BodyBold : Font, new Rectangle(r.X + 10, r.Y, r.Width - 14, r.Height), _selected ? Theme.Text : Theme.SubText,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }
    }

    public static class UiKit
    {
        sealed class HintState
        {
            public string Text;
            public bool Hooked;
            public ToolTip AttachedTip;
        }

        static readonly ConditionalWeakTable<Control, HintState> Hints = new ConditionalWeakTable<Control, HintState>();
        static readonly Dictionary<Form, ToolTip> FormTips = new Dictionary<Form, ToolTip>();

        static ToolTip GetOrCreateTip(Form form)
        {
            ToolTip tip;
            if (FormTips.TryGetValue(form, out tip)) return tip;
            tip = new ToolTip { AutoPopDelay = 20000, InitialDelay = 400, ReshowDelay = 100, UseFading = false, OwnerDraw = true };
            tip.Popup += (s, e) =>
            {
                var txt = tip.GetToolTip(e.AssociatedControl);
                var sz = TextRenderer.MeasureText(txt, Theme.Small, new Size(460, 2000), TextFormatFlags.NoPrefix);
                e.ToolTipSize = new Size(sz.Width + 18, sz.Height + 12);
            };
            tip.Draw += (s, e) =>
            {
                using (var b = new SolidBrush(Theme.Accent)) e.Graphics.FillRectangle(b, e.Bounds);
                TextRenderer.DrawText(e.Graphics, e.ToolTipText, Theme.Small, new Rectangle(9, 6, e.Bounds.Width - 12, e.Bounds.Height - 8), Color.White, TextFormatFlags.NoPrefix);
            };
            FormTips[form] = tip;
            form.Disposed += (s, e) =>
            {
                FormTips.Remove(form);
                try { tip.RemoveAll(); tip.Dispose(); } catch { }
            };
            return tip;
        }

        static void SyncHint(Control c)
        {
            if (c == null || c.IsDisposed) return;
            HintState state;
            if (!Hints.TryGetValue(c, out state)) return;
            var form = c.FindForm();
            if (form == null || form.IsDisposed) return;
            var tip = GetOrCreateTip(form);
            if (state.AttachedTip != null && state.AttachedTip != tip)
            {
                try { state.AttachedTip.SetToolTip(c, null); } catch { }
            }
            state.AttachedTip = tip;
            tip.SetToolTip(c, string.IsNullOrEmpty(state.Text) ? null : state.Text);
        }

        /// <summary>
        /// Tooltip theo vòng đời từng Form (không giữ tham chiếu tĩnh gây rò rỉ bộ nhớ).
        /// Truyền chuỗi rỗng/null sẽ xoá tooltip cũ; nếu nội dung không đổi thì bỏ qua.
        /// </summary>
        public static void Hint(Control c, string text)
        {
            if (c == null || c.IsDisposed) return;
            var wrapped = string.IsNullOrEmpty(text) ? "" : WrapText(text, 70);
            var state = Hints.GetOrCreateValue(c);
            if (state.Text == wrapped && state.Hooked)
            {
                if (state.AttachedTip == null && !string.IsNullOrEmpty(wrapped)) SyncHint(c);
                return;
            }
            state.Text = wrapped;
            if (!state.Hooked)
            {
                state.Hooked = true;
                c.ParentChanged += (s, e) => SyncHint((Control)s);
                c.HandleCreated += (s, e) => SyncHint((Control)s);
                c.Disposed += (s, e) =>
                {
                    var ctrl = (Control)s;
                    HintState hs;
                    if (Hints.TryGetValue(ctrl, out hs))
                    {
                        if (hs.AttachedTip != null)
                        {
                            try { hs.AttachedTip.SetToolTip(ctrl, null); } catch { }
                            hs.AttachedTip = null;
                        }
                        Hints.Remove(ctrl);
                    }
                };
            }
            SyncHint(c);
        }

        /// <summary>Đọc nội dung tooltip hiện tại của một control (phục vụ kiểm thử).</summary>
        public static string GetHint(Control c)
        {
            if (c == null || c.IsDisposed) return "";
            HintState st;
            if (Hints.TryGetValue(c, out st))
            {
                if (st.AttachedTip != null)
                {
                    try { return st.AttachedTip.GetToolTip(c) ?? ""; } catch { }
                }
                return st.Text ?? "";
            }
            return "";
        }

        static string WrapText(string text, int max)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var para in text.Split('\n'))
            {
                int col = 0;
                foreach (var word in para.Split(' '))
                {
                    if (col > 0 && col + word.Length + 1 > max) { sb.Append('\n'); col = 0; }
                    else if (col > 0) { sb.Append(' '); col++; }
                    sb.Append(word); col += word.Length;
                }
                sb.Append('\n');
            }
            return sb.ToString().TrimEnd('\n');
        }

        public static Control Heading(string text, string hint)
        {
            var p = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = new Padding(0), Padding = new Padding(0), BackColor = Color.Transparent };
            var l = new Label { Text = text, Font = Theme.Subtitle, AutoSize = true, Margin = new Padding(0), UseMnemonic = false };
            p.Controls.Add(l);
            if (!string.IsNullOrEmpty(hint))
            {
                var i = new InfoTip(hint) { Margin = new Padding(4, 3, 0, 0) };
                p.Controls.Add(i);
                Hint(l, hint);
            }
            return p;
        }

        public static Label Text(string text, Font font, Color color)
        {
            return new Label { Text = text, Font = font, ForeColor = color, AutoSize = true, UseMnemonic = false, Margin = new Padding(0, 6, 6, 0), BackColor = Color.Transparent };
        }
        public static WrapLabel Title(string text) { return new WrapLabel(text, Theme.Title, Theme.Text); }
        public static WrapLabel Subtitle(string text) { return new WrapLabel(text, Theme.Subtitle, Theme.Text); }
        public static WrapLabel Body(string text) { return new WrapLabel(text, Theme.Body, Theme.Text); }
        public static WrapLabel Desc(string text) { return new WrapLabel(text, Theme.Small, Theme.SubText); }

        public static InputBox TextBox(string text, int width)
        {
            return new InputBox(text, width);
        }

        public static FlowLayoutPanel ButtonRow(bool rightAlign, params Control[] buttons)
        {
            var f = new FlowLayoutPanel
            {
                FlowDirection = rightAlign ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(0),
                Margin = new Padding(0),
                BackColor = Color.Transparent
            };
            foreach (var b in buttons)
            {
                b.Margin = rightAlign ? new Padding(8, 0, 0, 0) : new Padding(0, 0, 8, 0);
                f.Controls.Add(b);
            }
            return f;
        }

        public static StackPanel ScrollPage(Control host, out Panel scroller)
        {
            scroller = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Window, Padding = new Padding(0) };
            var stack = new StackPanel { Padding = new Padding(18, 12, 18, 14), Spacing = 8, BackColor = Theme.Window, Location = new Point(0, 0) };
            scroller.Controls.Add(stack);
            var sc = scroller;
            EventHandler fit = (s, e) =>
            {
                int w = sc.ClientSize.Width;
                if (stack.Width != w) stack.Width = w;
            };
            scroller.Resize += fit;
            scroller.Layout += (s, e) => fit(s, EventArgs.Empty);
            host.Controls.Add(scroller);
            return stack;
        }
    }
}
