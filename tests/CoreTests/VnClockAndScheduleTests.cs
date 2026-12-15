using System;
using LiveTool.Core;

namespace LiveTool.Tests
{
    static class VnClockAndScheduleTests
    {
        public static void Fixed_UtcPlus7_Offset()
        {
            var now = VnClock.Now;
            Assert.Equal(TimeSpan.FromHours(7), now.Offset);
            var iso = VnClock.FormatIso(now);
            Assert.True(iso.EndsWith("+07:00", StringComparison.Ordinal), "ISO must carry +07:00");
        }

        public static void Schedule_Legacy_And_Iso_Parsing()
        {
            DateTimeOffset dt1, dt2, dt3;
            Assert.True(VnClock.TryParseSchedule("2027-05-01 08:15", out dt1));
            Assert.True(VnClock.TryParseSchedule("2027-05-01T08:15:00+07:00", out dt2));
            Assert.True(VnClock.TryParseSchedule("2027-05-01T01:15:00Z", out dt3));

            Assert.Equal(dt1, dt2, "Legacy yyyy-MM-dd HH:mm and ISO +07:00 must represent same UTC+7 instant");
            Assert.Equal(dt2, dt3, "UTC Z time must convert cleanly to +07:00");
            Assert.Equal(8, dt3.Hour);
            Assert.Equal(15, dt3.Minute);
        }

        public static void Schedule_Active_Finished_Validate()
        {
            var baseTime = new DateTimeOffset(2027, 6, 1, 10, 0, 0, VnClock.Offset);
            var sched = new ScheduleConfig
            {
                Kind = ScheduleConfig.KindOnce,
                OnceStart = ScheduleConfig.FormatDate(baseTime.AddHours(2)),
                OnceEnd = ScheduleConfig.FormatDate(baseTime.AddHours(5))
            };

            Assert.Equal(0, sched.Validate(baseTime).Count);
            Assert.False(sched.IsActive(baseTime), "Before start -> inactive");
            Assert.False(sched.IsFinished(baseTime));
            Assert.True(sched.IsActive(baseTime.AddHours(3)), "During window -> active");
            Assert.True(sched.IsFinished(baseTime.AddHours(5)), "At end -> finished");

            var badEnd = new ScheduleConfig
            {
                Kind = ScheduleConfig.KindOnce,
                OnceStart = ScheduleConfig.FormatDate(baseTime.AddHours(4)),
                OnceEnd = ScheduleConfig.FormatDate(baseTime.AddHours(2))
            };
            Assert.True(badEnd.Validate(baseTime).Count > 0, "End before start must fail validation");

            var pastEnd = new ScheduleConfig
            {
                Kind = ScheduleConfig.KindAlways,
                OnceEnd = ScheduleConfig.FormatDate(baseTime.AddMinutes(-1))
            };
            Assert.True(pastEnd.Validate(baseTime).Count > 0, "Past end must fail validation");
        }

        public static void Monotonic_NonDecreasing()
        {
            long a = VnClock.MonoMs;
            System.Threading.Thread.Sleep(20);
            long b = VnClock.MonoMs;
            Assert.True(b >= a + 10, "MonoMs must advance monotonically");
        }

        public static void IsoNoOffset_Always_UtcPlus7()
        {
            DateTimeOffset dt1, dt2;
            Assert.True(VnClock.TryParseSchedule("2026-12-15T20:00:00", out dt1));
            Assert.Equal(TimeSpan.FromHours(7), dt1.Offset);
            Assert.Equal(20, dt1.Hour);
            Assert.Equal(0, dt1.Minute);

            Assert.True(VnClock.TryParseSchedule("2026-12-15T20:00:00.500", out dt2));
            Assert.Equal(TimeSpan.FromHours(7), dt2.Offset);
            Assert.Equal(20, dt2.Hour);
        }
    }
}
