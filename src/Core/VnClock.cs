using System;
using System.Diagnostics;
using System.Globalization;

namespace LiveTool.Core
{
    /// <summary>
    /// Đồng hồ chuẩn Việt Nam (UTC+7 cố định, không phụ thuộc múi giờ/DST của VPS)
    /// kết hợp đồng hồ đơn điệu (Stopwatch) miễn nhiễm hoàn toàn với việc nhảy giờ NTP.
    /// </summary>
    public static class VnClock
    {
        static readonly Stopwatch Mono = Stopwatch.StartNew();

        /// <summary>Số mili-giây tăng đơn điệu từ khi khởi động tiến trình.</summary>
        public static long MonoMs { get { return Mono.ElapsedMilliseconds; } }

        public static readonly TimeSpan Offset = TimeSpan.FromHours(7);

        public static DateTimeOffset Now
        {
            get { return DateTimeOffset.UtcNow.ToOffset(Offset); }
        }

        public static DateTime NowDateTime
        {
            get { return DateTime.UtcNow.AddHours(7); }
        }

        public static string FormatIso(DateTimeOffset dt)
        {
            return dt.ToOffset(Offset).ToString("yyyy-MM-ddTHH:mm:ss+07:00", CultureInfo.InvariantCulture);
        }

        public static string FormatDisplay(DateTimeOffset dt)
        {
            return dt.ToOffset(Offset).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);
        }

        public static string FormatLiveClock()
        {
            return Now.ToString("HH:mm:ss · dd/MM/yyyy", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Đọc chuỗi lịch: hỗ trợ ISO có offset (+07:00 / Z), định dạng v1 cũ ("yyyy-MM-dd HH:mm"),
        /// và định dạng hiển thị UI ("dd/MM/yyyy HH:mm"). Mọi chuỗi không có offset được coi là UTC+7.
        /// </summary>
        public static bool TryParseSchedule(string s, out DateTimeOffset dt)
        {
            dt = default(DateTimeOffset);
            if (string.IsNullOrWhiteSpace(s)) return false;
            s = s.Trim();

            int tIdx = s.IndexOf('T');
            bool hasExplicitOffset = s.EndsWith("Z", StringComparison.OrdinalIgnoreCase)
                || s.IndexOf('+') >= 0
                || (tIdx >= 0 && s.IndexOf('-', tIdx) >= 0);

            if (hasExplicitOffset)
            {
                DateTimeOffset parsed;
                if (DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out parsed))
                {
                    dt = parsed.ToOffset(Offset);
                    return true;
                }
            }

            DateTime d;
            string[] formats =
            {
                "yyyy-MM-ddTHH:mm:ss.FFFFFFF",
                "yyyy-MM-ddTHH:mm:ss",
                "yyyy-MM-ddTHH:mm",
                "yyyy-MM-dd HH:mm:ss",
                "yyyy-MM-dd HH:mm",
                "dd/MM/yyyy HH:mm"
            };
            if (DateTime.TryParseExact(s, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out d))
            {
                dt = new DateTimeOffset(DateTime.SpecifyKind(d, DateTimeKind.Unspecified), Offset);
                return true;
            }
            return false;
        }
    }
}
