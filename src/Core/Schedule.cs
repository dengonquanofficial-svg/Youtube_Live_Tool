using System;
using System.Collections.Generic;
using System.Globalization;

namespace LiveTool.Core
{
    /// <summary>
    /// Lịch phát của một luồng theo giờ Việt Nam (UTC+7 cố định, độc lập múi giờ VPS).
    /// Chỉ có 2 chế độ:
    ///  - Chạy ngay (Kind = always): bấm Bắt đầu là phát.
    ///  - Lên lịch (Kind = once): đến thời điểm OnceStart thì tự bắt đầu phát.
    /// Cả hai đều có thể đặt thời điểm dừng (OnceEnd); bỏ trống là phát vĩnh viễn.
    /// </summary>
    public sealed class ScheduleConfig
    {
        public const string KindAlways = "always";
        public const string KindOnce = "once";
        public const string KindWeekly = "weekly";

        public string Kind { get; set; }
        public string OnceStart { get; set; }
        public string OnceEnd { get; set; }

        public ScheduleConfig()
        {
            Kind = KindAlways;
            OnceStart = "";
            OnceEnd = "";
        }

        public Dictionary<string, object> ToDict()
        {
            return new Dictionary<string, object>
            {
                { "Kind", Kind ?? KindAlways },
                { "OnceStart", OnceStart ?? "" },
                { "OnceEnd", OnceEnd ?? "" }
            };
        }

        public static ScheduleConfig FromDict(Dictionary<string, object> d)
        {
            var s = new ScheduleConfig();
            if (d != null)
            {
                s.Kind = MiniJson.GetStr(d, "Kind", KindAlways);
                s.OnceStart = MiniJson.GetStr(d, "OnceStart", "");
                s.OnceEnd = MiniJson.GetStr(d, "OnceEnd", "");
            }
            s.Normalize();
            return s;
        }

        public static bool TryParseDate(string s, out DateTimeOffset dt)
        {
            return VnClock.TryParseSchedule(s, out dt);
        }

        public static string FormatDate(DateTimeOffset dt)
        {
            return VnClock.FormatIso(dt);
        }

        public bool IsScheduled { get { return Kind == KindOnce; } }

        /// <summary>Chế độ chạy khi bấm Bắt đầu: có giờ bắt đầu hoặc giờ dừng thì "scheduled", không thì "running".</summary>
        public string RunModeWhenStarted { get { return IsScheduled || StopAt != null ? RunModes.Scheduled : RunModes.Running; } }

        public DateTimeOffset? StartAt
        {
            get
            {
                DateTimeOffset d;
                return IsScheduled && TryParseDate(OnceStart, out d) ? d : (DateTimeOffset?)null;
            }
        }

        public DateTimeOffset? StopAt
        {
            get
            {
                DateTimeOffset d;
                return TryParseDate(OnceEnd, out d) ? d : (DateTimeOffset?)null;
            }
        }

        public void Normalize()
        {
            if (OnceStart == null) OnceStart = "";
            if (OnceEnd == null) OnceEnd = "";
            if (Kind != KindOnce) Kind = KindAlways;
        }

        /// <summary>Có đang trong khoảng phát không (đã tới giờ bắt đầu và chưa tới giờ dừng).</summary>
        public bool IsActive(DateTimeOffset now)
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
        public bool IsFinished(DateTimeOffset now)
        {
            var e = StopAt;
            return e != null && now >= e.Value;
        }

        /// <summary>Thời điểm trạng thái thay đổi kế tiếp (bắt đầu hoặc dừng). null = không có.</summary>
        public DateTimeOffset? NextChange(DateTimeOffset now)
        {
            var s = StartAt;
            if (IsScheduled && s != null && now < s.Value) return s;
            var e = StopAt;
            if (e != null && now < e.Value) return e;
            return null;
        }

        public List<string> Validate(DateTimeOffset now)
        {
            return Validate(now, false);
        }

        /// <summary>Kiểm tra khi tạo mới hoặc chỉnh sửa lịch: bắt buộc giờ bắt đầu ở tương lai nếu chọn Lên lịch.</summary>
        public List<string> ValidateForEdit(DateTimeOffset now)
        {
            return Validate(now, true);
        }

        public List<string> Validate(DateTimeOffset now, bool requireFutureStart)
        {
            var errors = new List<string>();
            DateTimeOffset s = default(DateTimeOffset), e;
            bool hasValidStart = false;
            if (IsScheduled)
            {
                if (!TryParseDate(OnceStart, out s))
                {
                    errors.Add("Thời điểm bắt đầu chưa hợp lệ.");
                }
                else
                {
                    hasValidStart = true;
                    if (requireFutureStart && s <= now)
                        errors.Add("Thời điểm bắt đầu đã qua (" + FormatWhen(s, now) + "). Hãy chọn thời điểm trong tương lai hoặc chọn Chạy ngay.");
                }
            }
            if (!string.IsNullOrWhiteSpace(OnceEnd))
            {
                if (!TryParseDate(OnceEnd, out e)) errors.Add("Thời điểm dừng chưa hợp lệ.");
                else if (e <= now) errors.Add("Thời điểm dừng đã qua (" + FormatWhen(e, now) + ").");
                else if (IsScheduled && hasValidStart && e <= s) errors.Add("Thời điểm dừng phải sau thời điểm bắt đầu.");
            }
            return errors;
        }

        public static string FormatWhen(DateTimeOffset dt, DateTimeOffset now)
        {
            var dVn = dt.ToOffset(VnClock.Offset);
            var nVn = now.ToOffset(VnClock.Offset);
            var t = dVn.ToString("HH:mm", CultureInfo.InvariantCulture);
            if (dVn.Date == nVn.Date) return t + " hôm nay";
            if (dVn.Date == nVn.Date.AddDays(1)) return t + " ngày mai";
            return t + " " + dVn.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        }

        /// <summary>Mô tả ngắn (giờ VN UTC+7), ví dụ "Bắt đầu 08:00 ngày mai · dừng 12:00 ngày mai (UTC+7)".</summary>
        public string Describe()
        {
            var now = VnClock.Now;
            var e = StopAt;
            string stop = e == null ? "không dừng" : "dừng " + FormatWhen(e.Value, now);
            if (!IsScheduled) return "Chạy ngay · " + stop + (e != null ? " (UTC+7)" : "");
            var s = StartAt;
            return (s == null ? "Lên lịch" : "Bắt đầu " + FormatWhen(s.Value, now)) + " · " + stop + " (UTC+7)";
        }

        public ScheduleConfig Clone()
        {
            return new ScheduleConfig { Kind = Kind, OnceStart = OnceStart, OnceEnd = OnceEnd };
        }
    }
}
