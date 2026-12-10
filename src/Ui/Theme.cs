using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using LiveTool.Core;

namespace LiveTool.Ui
{
    /// <summary>Bảng màu và font theo phong cách Windows 11 (sáng), chạy được trên Win7.</summary>
    public static class Theme
    {
        // Bảng màu trung tính kiểu shadcn/ui (zinc). Xem docs/DESIGN.md.
        public static readonly Color Window = Color.White;                         // background
        public static readonly Color Card = Color.White;                           // card
        public static readonly Color CardBorder = Color.FromArgb(228, 228, 231);   // border  zinc-200
        public static readonly Color Muted = Color.FromArgb(244, 244, 245);        // muted   zinc-100
        public static readonly Color Subtle = Color.FromArgb(250, 250, 250);       // zinc-50
        public static readonly Color Text = Color.FromArgb(9, 9, 11);              // foreground zinc-950
        public static readonly Color SubText = Color.FromArgb(113, 113, 122);      // muted-foreground zinc-500
        public static readonly Color Accent = Color.FromArgb(24, 24, 27);          // primary zinc-900
        public static readonly Color AccentHover = Color.FromArgb(39, 39, 42);     // zinc-800
        public static readonly Color AccentPressed = Color.FromArgb(63, 63, 70);   // zinc-700
        public static readonly Color Danger = Color.FromArgb(220, 38, 38);         // red-600
        public static readonly Color DangerHover = Color.FromArgb(185, 28, 28);    // red-700
        public static readonly Color Neutral = Color.White;                        // nút phụ
        public static readonly Color NeutralHover = Color.FromArgb(244, 244, 245);
        public static readonly Color NeutralBorder = Color.FromArgb(228, 228, 231);
        public static readonly Color NavSelected = Color.FromArgb(244, 244, 245);
        public static readonly Color Disabled = Color.FromArgb(161, 161, 170);     // zinc-400
        public static readonly Color Ring = Color.FromArgb(161, 161, 170);

        public static readonly Color Green = Color.FromArgb(22, 163, 74);          // green-600
        public static readonly Color Yellow = Color.FromArgb(202, 138, 4);         // yellow-600
        public static readonly Color Blue = Color.FromArgb(37, 99, 235);           // blue-600
        public static readonly Color Purple = Color.FromArgb(124, 58, 237);        // violet-600
        public static readonly Color Red = Color.FromArgb(220, 38, 38);
        public static readonly Color Black = Color.FromArgb(113, 113, 122);        // đã dừng
        public static readonly Color Gray = Color.FromArgb(212, 212, 216);         // mất liên lạc

        // Nền nhạt cho thông báo
        public static readonly Color WarnBack = Color.FromArgb(254, 252, 232);
        public static readonly Color WarnBorder = Color.FromArgb(253, 230, 138);
        public static readonly Color ErrorBack = Color.FromArgb(254, 242, 242);
        public static readonly Color ErrorBorder = Color.FromArgb(254, 202, 202);

        static string _family;
        public static string Family
        {
            get
            {
                if (_family == null)
                {
                    _family = "Segoe UI";
                    try { using (var f = new FontFamily("Segoe UI Variable Text")) _family = f.Name; } catch { }
                }
                return _family;
            }
        }

        public static readonly Font Body = new Font("Segoe UI", 9f);
        public static readonly Font BodyBold = new Font("Segoe UI Semibold", 9f);
        public static readonly Font Small = new Font("Segoe UI", 8.25f);
        public static readonly Font Subtitle = new Font("Segoe UI Semibold", 10f);
        public static readonly Font Title = new Font("Segoe UI Semibold", 13f);
        public static readonly Font StatusBig = new Font("Segoe UI Semibold", 11f);
        public static readonly Font Mono = new Font("Consolas", 9f);

        public static void ApplyForm(Form f)
        {
            f.Font = Body;
            f.BackColor = Window;
            f.ForeColor = Text;
            f.AutoScaleMode = AutoScaleMode.Dpi;
            f.AutoScaleDimensions = new SizeF(96f, 96f);
            f.HandleCreated += (s, e) =>
            {
                try
                {
                    // Bo góc cửa sổ trên Windows 11; Win7/10 bỏ qua.
                    if (Environment.OSVersion.Version.Major >= 10 && Environment.OSVersion.Version.Build >= 22000)
                    {
                        int pref = Native.DWMWCP_ROUND;
                        Native.DwmSetWindowAttribute(f.Handle, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));
                        // Thanh tiêu đề trắng, chữ đen, viền #E4E4E7 (không lấy màu nhấn của Windows).
                        int caption = 0x00FFFFFF, text = 0x000B0909, border = 0x00E7E4E4; // COLORREF = 0x00BBGGRR
                        Native.DwmSetWindowAttribute(f.Handle, 35, ref caption, sizeof(int));
                        Native.DwmSetWindowAttribute(f.Handle, 36, ref text, sizeof(int));
                        Native.DwmSetWindowAttribute(f.Handle, 34, ref border, sizeof(int));
                    }
                }
                catch { }
            };
        }

        /// <summary>Màu nền thực tế phía sau control (bỏ qua các cha có nền trong suốt).</summary>
        public static Color EffectiveBack(Control c)
        {
            var p = c.Parent;
            while (p != null)
            {
                var card = p as CardPanel;
                if (card != null) return card.FillColor;
                if (p.BackColor.A == 255) return p.BackColor;
                p = p.Parent;
            }
            return Window;
        }

        public static GraphicsPath RoundRect(Rectangle r, int radius)
        {
            var p = new GraphicsPath();
            int d = radius * 2;
            if (d <= 0) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static int Scale(Control c, int px)
        {
            try
            {
                using (var g = c.CreateGraphics()) return (int)Math.Round(px * g.DpiX / 96f);
            }
            catch { return px; }
        }

        // ---------- Trạng thái ----------

        public sealed class StateInfo
        {
            public string State;
            public string Label;
            public Color Color;
            public bool Running; // engine đang chạy (không phải Đã dừng)
        }

        /// <summary>Suy ra trạng thái hiển thị từ status.json + config + việc engine còn sống hay không.</summary>
        public static StateInfo Resolve(StreamStatus st, StreamConfig cfg, bool engineAlive)
        {
            var info = new StateInfo();
            string mode = cfg != null ? cfg.RunMode : RunModes.Stopped;
            bool fresh = false;
            if (st != null)
            {
                var upd = StreamStatus.ParseIso(st.UpdatedUtc);
                fresh = upd != null && (DateTime.UtcNow - upd.Value).TotalSeconds <= 10;
            }

            if (mode == RunModes.Stopped && !engineAlive)
            {
                info.State = StreamStates.Stopped;
            }
            else if (!engineAlive || st == null || !fresh)
            {
                info.State = mode == RunModes.Stopped ? StreamStates.Stopped : StreamStates.Lost;
            }
            else info.State = st.State;

            info.Running = mode != RunModes.Stopped;
            switch (info.State)
            {
                case StreamStates.Live: info.Label = "Đang phát"; info.Color = Green; break;
                case StreamStates.Reconnecting:
                    info.Label = "Đang kết nối lại" + (st != null && st.RetryInSec > 0 ? " (" + st.RetryInSec + "s)" : "");
                    info.Color = Yellow; break;
                case StreamStates.Preparing: info.Label = st != null && !string.IsNullOrEmpty(st.Message) ? st.Message : "Đang chuẩn bị"; info.Color = Blue; break;
                case StreamStates.Waiting: info.Label = st != null && !string.IsNullOrEmpty(st.Message) ? st.Message : "Chờ lịch"; info.Color = Purple; break;
                case StreamStates.Error: info.Label = "Lỗi"; info.Color = Red; break;
                case StreamStates.Lost: info.Label = "Mất liên lạc"; info.Color = Gray; break;
                default: info.Label = "Đã dừng"; info.Color = Black; break;
            }
            return info;
        }
    }
}
