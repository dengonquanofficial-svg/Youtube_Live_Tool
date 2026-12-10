using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.Serialization;

namespace LiveTool.Core
{
    [DataContract]
    public sealed class WeeklySlot
    {
        /// <summary>Bitmask ngày: bit0 = Thứ 2 ... bit6 = Chủ nhật.</summary>
        [DataMember(Order = 1)] public int Days { get; set; }
        /// <summary>Phút bắt đầu trong ngày, 0..1439.</summary>
        [DataMember(Order = 2)] public int Start { get; set; }
        /// <summary>Phút kết thúc, 1..1440. Nhỏ hơn hoặc bằng Start nghĩa là qua đêm (kết thúc ngày hôm sau).</summary>
        [DataMember(Order = 3)] public int End { get; set; }

        public bool HasDay(int monBasedIndex) { return (Days & (1 << monBasedIndex)) != 0; }
        public bool Overnight { get { return End <= Start; } }
    }

    public struct TimeRange
    {
        public DateTime Start;
        public DateTime End;
        public TimeRange(DateTime s, DateTime e) { Start = s; End = e; }
    }

    /// <summary>
    /// Lịch phát của một luồng, chỉ có 2 chế độ:
    ///  - Chạy ngay (Kind = always): bấm Bắt đầu là phát.
    ///  - Lên lịch (Kind = once): đến thời điểm OnceStart thì tự bắt đầu phát.
    /// Cả hai đều có thể đặt thời điểm dừng (OnceEnd); bỏ trống là phát vĩnh viễn.
    /// Trong khoảng phát, video luôn lặp liên tục, không ngắt.
    /// </summary>
    [DataContract]
    public sealed class ScheduleConfig
    {
        public const string KindAlways = "always";
        public const string KindOnce = "once";
        /// <summary>Kiểu cũ (hằng tuần), không còn dùng: đọc vào sẽ chuyển thành Chạy ngay.</summary>
        public const string KindWeekly = "weekly";
        public const string DateFormat = "yyyy-MM-dd HH:mm";

        [DataMember(Order = 1)] public string Kind { get; set; }
        [DataMember(Order = 2)] public List<WeeklySlot> Slots { get; set; }
        /// <summary>Thời điểm bắt đầu (chế độ Lên lịch). Giờ địa phương, yyyy-MM-dd HH:mm.</summary>
        [DataMember(Order = 3)] public string OnceStart { get; set; }
        /// <summary>Thời điểm dừng (cả 2 chế độ). Rỗng = phát vĩnh viễn.</summary>
        [DataMember(Order = 4)] public string OnceEnd { get; set; }

        public ScheduleConfig()
        {
            Kind = KindAlways;
            Slots = new List<WeeklySlot>();
            OnceStart = "";
            OnceEnd = "";
        }

        public static string[] DayShort = { "T2", "T3", "T4", "T5", "T6", "T7", "CN" };
        public static int MonIndex(DayOfWeek d) { return ((int)d + 6) % 7; }

        public static bool TryParseDate(string s, out DateTime dt)
        {
            return DateTime.TryParseExact((s ?? "").Trim(), DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt);
        }

        public static string FormatDate(DateTime dt) { return dt.ToString(DateFormat, CultureInfo.InvariantCulture); }

        public bool IsScheduled { get { return Kind == KindOnce; } }

        /// <summary>Chế độ chạy khi bấm Bắt đầu: có giờ bắt đầu hoặc giờ dừng thì "theo lịch", không thì "liên tục".</summary>
        public string RunModeWhenStarted { get { return IsScheduled || StopAt != null ? RunModes.Scheduled : RunModes.Running; } }

        public DateTime? StartAt { get { DateTime d; return IsScheduled && TryParseDate(OnceStart, out d) ? d : (DateTime?)null; } }
        public DateTime? StopAt { get { DateTime d; return TryParseDate(OnceEnd, out d) ? d : (DateTime?)null; } }

        /// <summary>Bù dữ liệu cũ: kiểu hằng tuần không còn hỗ trợ, chuyển thành Chạy ngay.</summary>
        public void Normalize()
        {
            if (Slots == null) Slots = new List<WeeklySlot>();
            if (OnceStart == null) OnceStart = "";
            if (OnceEnd == null) OnceEnd = "";
            if (Kind != KindOnce) Kind = KindAlways;
        }

        /// <summary>Có đang trong khoảng phát không (đã tới giờ bắt đầu và chưa tới giờ dừng).</summary>
        public bool IsActive(DateTime now)
        {
            if (IsScheduled)
            {
                var s = StartAt;
                if (s == null || now < s.Value) return false;
            }
            var e = StopAt;
            return e == null || now < e.Value;
        }

        /// <summary>Đã qua giờ dừng: luồng phải dừng hẳn.</summary>
        public bool IsFinished(DateTime now)
        {
            var e = StopAt;
            return e != null && now >= e.Value;
        }

        /// <summary>Thời điểm trạng thái thay đổi kế tiếp (bắt đầu hoặc dừng). null = không có.</summary>
        public DateTime? NextChange(DateTime now)
        {
            var s = StartAt;
            if (IsScheduled && s != null && now < s.Value) return s;
            var e = StopAt;
            if (e != null && now < e.Value) return e;
            return null;
        }

        public List<string> Validate(DateTime now)
        {
            var errors = new List<string>();
            DateTime s = DateTime.MinValue, e;
            if (IsScheduled && !TryParseDate(OnceStart, out s)) errors.Add("Thời điểm bắt đầu chưa hợp lệ.");
            if (!string.IsNullOrWhiteSpace(OnceEnd))
            {
                if (!TryParseDate(OnceEnd, out e)) errors.Add("Thời điểm dừng chưa hợp lệ.");
                else if (e <= now) errors.Add("Thời điểm dừng đã qua (" + FormatWhen(e, now) + ").");
                else if (IsScheduled && errors.Count == 0 && e <= s) errors.Add("Thời điểm dừng phải sau thời điểm bắt đầu.");
            }
            return errors;
        }

        public static string FormatWhen(DateTime dt, DateTime now)
        {
            var t = dt.ToString("HH:mm");
            if (dt.Date == now.Date) return t + " hôm nay";
            if (dt.Date == now.Date.AddDays(1)) return t + " ngày mai";
            return t + " " + dt.ToString("dd/MM/yyyy");
        }

        /// <summary>Mô tả ngắn, ví dụ "Bắt đầu 08:00 ngày mai · dừng 12:00 ngày mai".</summary>
        public string Describe()
        {
            var now = DateTime.Now;
            var e = StopAt;
            string stop = e == null ? "không dừng" : "dừng " + FormatWhen(e.Value, now);
            if (!IsScheduled) return "Chạy ngay · " + stop;
            var s = StartAt;
            return (s == null ? "Lên lịch" : "Bắt đầu " + FormatWhen(s.Value, now)) + " · " + stop;
        }

        public ScheduleConfig Clone()
        {
            return new ScheduleConfig { Kind = Kind, OnceStart = OnceStart, OnceEnd = OnceEnd, Slots = new List<WeeklySlot>() };
        }
    }
}
