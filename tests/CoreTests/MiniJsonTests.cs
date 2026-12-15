using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LiveTool.Core;

namespace LiveTool.Tests
{
    static class MiniJsonTests
    {
        public static void UTF8_BOM_Read(TestContext ctx)
        {
            var path = Path.Combine(ctx.Root, "bom.json");
            var body = Encoding.UTF8.GetBytes("{\"Name\":\"Kênh Việt 1\",\"Version\":2}");
            var withBom = new byte[3 + body.Length];
            withBom[0] = 0xEF; withBom[1] = 0xBB; withBom[2] = 0xBF;
            Buffer.BlockCopy(body, 0, withBom, 3, body.Length);
            File.WriteAllBytes(path, withBom);

            var d = JsonFile.ReadDict(path);
            Assert.NotNull(d, "BOM JSON should parse cleanly");
            Assert.Equal("Kênh Việt 1", MiniJson.GetStr(d, "Name"));
            Assert.Equal(2, MiniJson.GetInt(d, "Version"));
        }

        public static void Escapes_And_Surrogates()
        {
            var obj = new Dictionary<string, object>
            {
                { "text", "line1\nline2\t\"quoted\"\\slash/ok 🎬 Nhạc" },
                { "num", 1234567890123L },
                { "dbl", 29.97 },
                { "flag", true },
                { "nil", null }
            };
            var json = MiniJson.Stringify(obj);
            var parsed = MiniJson.ParseObject(json);
            Assert.Equal("line1\nline2\t\"quoted\"\\slash/ok 🎬 Nhạc", MiniJson.GetStr(parsed, "text"));
            Assert.Equal(1234567890123L, MiniJson.GetLong(parsed, "num"));
            Assert.True(Math.Abs(MiniJson.GetDouble(parsed, "dbl") - 29.97) < 0.0001);
            Assert.True(MiniJson.GetBool(parsed, "flag"));
            Assert.Null(parsed["nil"]);

            // Escaped forward slash from DataContractJsonSerializer
            var v1Slash = MiniJson.ParseObject("{\"Server\":\"rtmp:\\/\\/a.rtmp.youtube.com\\/live2\"}");
            Assert.Equal("rtmp://a.rtmp.youtube.com/live2", MiniJson.GetStr(v1Slash, "Server"));
        }

        public static void Truncation_And_NullBytes(TestContext ctx)
        {
            string[] bad =
            {
                "",
                "{",
                "{\"Version\":1,\"Name\":\"abc\"",
                "{\"Version\":1,\"Name\":\"abc\"}extra",
                "{\"Version\":1,\"Name\":\"abc\"}\0\0\0"
            };
            for (int i = 0; i < bad.Length; i++)
            {
                var p = Path.Combine(ctx.Root, "bad_" + i + ".json");
                File.WriteAllBytes(p, Encoding.UTF8.GetBytes(bad[i]));
                Assert.Null(JsonFile.ReadDict(p), "Corrupt sample " + i + " must return null");
            }
        }

        public static void Concurrent_JsonFile_Write(TestContext ctx)
        {
            var path = Path.Combine(ctx.Root, "concurrent_status.json");
            int errors = 0;
            var tasks = new Task[8];
            for (int t = 0; t < tasks.Length; t++)
            {
                int tid = t;
                tasks[t] = Task.Run(() =>
                {
                    for (int k = 0; k < 40; k++)
                    {
                        try
                        {
                            var st = new StreamStatus { State = StreamStates.Live, Message = "t" + tid + "-" + k, Fps = 30 };
                            JsonFile.WriteDict(path, st.ToDict());
                        }
                        catch { Interlocked.Increment(ref errors); }
                    }
                });
            }
            Task.WaitAll(tasks);
            Assert.Equal(0, errors, "Concurrent JsonFile writes must produce 0 exceptions");
            var final = JsonFile.Read(path, StreamStatus.FromDict);
            Assert.NotNull(final);
            Assert.Equal(StreamStates.Live, final.State);
        }

        public static void Legacy_V1_Config_Roundtrip(TestContext ctx)
        {
            var streamDir = Path.Combine(ctx.Root, "legacy_data", "streams", "KenhV1");
            Directory.CreateDirectory(streamDir);
            var sp = new StreamPaths(streamDir, ctx.AppDir);
            sp.EnsureDirs();

            string v1Json = "{" +
                "\"Version\":1," +
                "\"Name\":\"Kenh V1\"," +
                "\"RunMode\":\"scheduled\"," +
                "\"PlayMode\":\"playlist\"," +
                "\"Videos\":[{\"File\":\"a.mp4\",\"DurationSec\":12.5,\"Info\":\"1280x720\",\"Ok\":true,\"Issues\":\"\",\"Critical\":false}]," +
                "\"Server\":\"rtmp:\\/\\/a.rtmp.youtube.com\\/live2\"," +
                "\"StreamKeyProtected\":\"\"," +
                "\"Schedule\":{\"Kind\":\"once\",\"Slots\":[],\"OnceStart\":\"2027-01-10 08:30\",\"OnceEnd\":\"2027-01-10 12:00\"}," +
                "\"StallTimeoutSec\":45," +
                "\"BackoffMaxSec\":90," +
                "\"StableResetMin\":15," +
                "\"ExtraOutputArgs\":\"\"," +
                "\"Shuffle\":true" +
                "}";
            File.WriteAllText(sp.ConfigFile, v1Json, Encoding.UTF8);

            var cfg = StreamConfig.Load(sp);
            Assert.NotNull(cfg);
            Assert.Equal(2, cfg.Version);
            Assert.Equal("Kenh V1", cfg.Name);
            Assert.Equal(RunModes.Scheduled, cfg.RunMode);
            Assert.Equal("rtmp://a.rtmp.youtube.com/live2", cfg.Server);
            Assert.True(cfg.Shuffle);
            Assert.Equal(1, cfg.Videos.Count);
            Assert.NotNull(cfg.Schedule.StartAt);
            Assert.Equal(8, cfg.Schedule.StartAt.Value.Hour);
            Assert.Equal(TimeSpan.FromHours(7), cfg.Schedule.StartAt.Value.Offset);

            // Legacy weekly -> always
            string weeklyJson = "{\"Kind\":\"weekly\",\"OnceStart\":\"\",\"OnceEnd\":\"\"}";
            var sched = ScheduleConfig.FromDict(MiniJson.ParseObject(weeklyJson));
            Assert.Equal(ScheduleConfig.KindAlways, sched.Kind);
        }

        public static void MaxDepth_Rejects_DeepNesting()
        {
            var deepJson = new string('[', 100) + "1" + new string(']', 100);
            bool threw = false;
            try { MiniJson.Parse(deepJson); }
            catch (FormatException) { threw = true; }
            Assert.True(threw, "Deeply nested JSON (>64 levels) must throw FormatException safely");
        }
    }
}
