using System;
using System.Collections.Generic;
using System.Globalization;

namespace LiveTool.Core
{
    public static class RunModes
    {
        public const string Stopped = "stopped";
        public const string Running = "running";
        public const string Scheduled = "scheduled";
    }

    public static class PlayModes
    {
        public const string Single = "single";
        public const string Playlist = "playlist";
    }

    public sealed class VideoItem
    {
        public string File { get; set; }
        public double DurationSec { get; set; }
        public string Info { get; set; }
        public bool Ok { get; set; }
        public string Issues { get; set; }
        public bool Critical { get; set; }

        public VideoItem()
        {
            File = "";
            Info = "";
            Issues = "";
        }

        public int IssueCount { get { return string.IsNullOrEmpty(Issues) ? 0 : Issues.Split('\n').Length; } }
        public string FirstIssue { get { return string.IsNullOrEmpty(Issues) ? "" : Issues.Split('\n')[0]; } }

        public Dictionary<string, object> ToDict()
        {
            return new Dictionary<string, object>
            {
                { "File", File ?? "" },
                { "DurationSec", DurationSec },
                { "Info", Info ?? "" },
                { "Ok", Ok },
                { "Issues", Issues ?? "" },
                { "Critical", Critical }
            };
        }

        public static VideoItem FromDict(Dictionary<string, object> d)
        {
            if (d == null) return null;
            return new VideoItem
            {
                File = MiniJson.GetStr(d, "File", ""),
                DurationSec = MiniJson.GetDouble(d, "DurationSec", 0),
                Info = MiniJson.GetStr(d, "Info", ""),
                Ok = MiniJson.GetBool(d, "Ok", false),
                Issues = MiniJson.GetStr(d, "Issues", ""),
                Critical = MiniJson.GetBool(d, "Critical", false)
            };
        }
    }

    /// <summary>config.json của một luồng. Đây là nguồn sự thật duy nhất về chế độ chạy.</summary>
    public sealed class StreamConfig
    {
        public const string DefaultServer = "rtmp://a.rtmp.youtube.com/live2";
        public const string DemoServer = "demo";
        public static bool IsDemoServer(string s) { return string.Equals((s ?? "").Trim(), DemoServer, StringComparison.OrdinalIgnoreCase); }

        static readonly HashSet<string> ForbiddenExtraFlags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "-i", "-y", "-n", "-f", "-filter_complex", "-filter_complex_script",
            "-vf", "-af", "-lavfi", "-filter", "-filter:v", "-filter:a",
            "-progress", "-report", "-sdp_file", "-vstats_file", "-dump_attachment",
            "-map", "-c", "-codec", "-vcodec", "-acodec"
        };

        static readonly string[] ForbiddenExtraPrefixes =
        {
            "-c:", "-codec:", "-filter:", "-vf:", "-af:", "-map:", "-dump_attachment:", "-f:"
        };

        static readonly HashSet<string> KnownBoolFlags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "-re", "-nostats", "-hide_banner", "-nostdin", "-vn", "-an", "-sn", "-dn"
        };

        static readonly string[] ForbiddenFileExts =
        {
            ".mp4", ".flv", ".mkv", ".ts", ".avi", ".mov", ".webm", ".m4v",
            ".log", ".txt", ".exe", ".bat", ".cmd", ".ps1", ".json"
        };

        public int Version { get; set; }
        public string Name { get; set; }
        public string RunMode { get; set; }
        public string PlayMode { get; set; }
        public List<VideoItem> Videos { get; set; }
        public string Server { get; set; }
        public string StreamKeyProtected { get; set; }
        public ScheduleConfig Schedule { get; set; }
        public int StallTimeoutSec { get; set; }
        public int BackoffMaxSec { get; set; }
        public int StableResetMin { get; set; }
        public string ExtraOutputArgs { get; set; }
        public string CreatedAt { get; set; }
        public bool Shuffle { get; set; }
        public string KeyId { get; set; }

        public StreamConfig()
        {
            Version = 2;
            Name = "";
            RunMode = RunModes.Stopped;
            PlayMode = PlayModes.Single;
            Videos = new List<VideoItem>();
            Server = DefaultServer;
            StreamKeyProtected = "";
            Schedule = new ScheduleConfig();
            StallTimeoutSec = 30;
            BackoffMaxSec = 60;
            StableResetMin = 10;
            ExtraOutputArgs = "";
            CreatedAt = VnClock.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            KeyId = "";
        }

        public void Normalize()
        {
            if (Version < 2) Version = 2;
            if (Videos == null) Videos = new List<VideoItem>();
            if (Schedule == null) Schedule = new ScheduleConfig();
            Schedule.Normalize();
            if (string.IsNullOrEmpty(Server)) Server = DefaultServer;
            if (RunMode != RunModes.Running && RunMode != RunModes.Scheduled) RunMode = RunModes.Stopped;
            PlayMode = Videos.Count > 1 ? PlayModes.Playlist : PlayModes.Single;
            if (StallTimeoutSec < 10) StallTimeoutSec = 30;
            if (BackoffMaxSec < 5) BackoffMaxSec = 60;
            if (StableResetMin < 1) StableResetMin = 10;
            if (ExtraOutputArgs == null) ExtraOutputArgs = "";
            if (StreamKeyProtected == null) StreamKeyProtected = "";
            if (KeyId == null) KeyId = "";
            if (Name == null) Name = "";
            if (CreatedAt == null) CreatedAt = "";
        }

        public Dictionary<string, object> ToDict()
        {
            var vids = new List<object>(Videos.Count);
            foreach (var v in Videos) if (v != null) vids.Add(v.ToDict());
            return new Dictionary<string, object>
            {
                { "Version", Version },
                { "Name", Name ?? "" },
                { "RunMode", RunMode ?? RunModes.Stopped },
                { "PlayMode", PlayMode ?? PlayModes.Single },
                { "Videos", vids },
                { "Server", Server ?? DefaultServer },
                { "StreamKeyProtected", StreamKeyProtected ?? "" },
                { "Schedule", (Schedule ?? new ScheduleConfig()).ToDict() },
                { "StallTimeoutSec", StallTimeoutSec },
                { "BackoffMaxSec", BackoffMaxSec },
                { "StableResetMin", StableResetMin },
                { "ExtraOutputArgs", ExtraOutputArgs ?? "" },
                { "CreatedAt", CreatedAt ?? "" },
                { "Shuffle", Shuffle },
                { "KeyId", KeyId ?? "" }
            };
        }

        public static StreamConfig FromDict(Dictionary<string, object> d)
        {
            if (d == null) return null;
            var c = new StreamConfig
            {
                Version = MiniJson.GetInt(d, "Version", 1),
                Name = MiniJson.GetStr(d, "Name", ""),
                RunMode = MiniJson.GetStr(d, "RunMode", RunModes.Stopped),
                PlayMode = MiniJson.GetStr(d, "PlayMode", PlayModes.Single),
                Server = MiniJson.GetStr(d, "Server", DefaultServer),
                StreamKeyProtected = MiniJson.GetStr(d, "StreamKeyProtected", ""),
                Schedule = ScheduleConfig.FromDict(MiniJson.GetDict(d, "Schedule")),
                StallTimeoutSec = MiniJson.GetInt(d, "StallTimeoutSec", 30),
                BackoffMaxSec = MiniJson.GetInt(d, "BackoffMaxSec", 60),
                StableResetMin = MiniJson.GetInt(d, "StableResetMin", 10),
                ExtraOutputArgs = MiniJson.GetStr(d, "ExtraOutputArgs", ""),
                CreatedAt = MiniJson.GetStr(d, "CreatedAt", ""),
                Shuffle = MiniJson.GetBool(d, "Shuffle", false),
                KeyId = MiniJson.GetStr(d, "KeyId", "")
            };
            var list = MiniJson.GetList(d, "Videos");
            if (list != null)
            {
                foreach (var obj in list)
                {
                    var vd = obj as Dictionary<string, object>;
                    var item = VideoItem.FromDict(vd);
                    if (item != null && !string.IsNullOrWhiteSpace(item.File)) c.Videos.Add(item);
                }
            }
            c.Normalize();
            return c;
        }

        public string GetStreamKey() { return Secret.UnprotectFor(StreamKeyProtected, KeyId); }

        public void SetStreamKey(string key, bool machineScope = false)
        {
            if (string.IsNullOrEmpty(KeyId)) KeyId = Secret.NewKeyId();
            StreamKeyProtected = Secret.ProtectFor((key ?? "").Trim(), KeyId, machineScope);
        }

        /// <summary>Chuyển stream key sang định dạng hiện tại (v3u: hoặc v3m:). True nếu đã đổi (cần lưu).</summary>
        public bool MigrateStreamKey(bool machineScope = false)
        {
            if (string.IsNullOrEmpty(StreamKeyProtected) || Secret.IsScopeMatch(StreamKeyProtected, machineScope)) return false;
            var key = Secret.UnprotectFor(StreamKeyProtected, KeyId);
            if (string.IsNullOrEmpty(key)) return false;
            SetStreamKey(key, machineScope);
            return true;
        }

        public static StreamConfig Load(StreamPaths p)
        {
            var c = JsonFile.Read(p.ConfigFile, FromDict);
            if (c != null) c.Normalize();
            return c;
        }

        public void Save(StreamPaths p)
        {
            Normalize();
            JsonFile.WriteDict(p.ConfigFile, ToDict());
        }

        public List<VideoItem> ActiveVideos()
        {
            return Videos == null ? new List<VideoItem>() : new List<VideoItem>(Videos);
        }

        public bool ShuffleActive { get { return Shuffle && Videos != null && Videos.Count >= 2; } }

        /// <summary>Kiểm duyệt tham số ffmpeg thêm: chỉ cho phép cờ an toàn, chặn ghi đè file cục bộ hoặc tiêm output.</summary>
        public static bool ValidateExtraOutputArgs(string extra, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(extra)) return true;
            foreach (char ch in extra)
            {
                if (char.IsControl(ch))
                {
                    error = "Tham số ffmpeg thêm không được chứa ký tự điều khiển hoặc xuống dòng.";
                    return false;
                }
            }

            var tokens = new List<string>();
            var cur = new System.Text.StringBuilder();
            bool inQuotes = false;
            bool hasToken = false;
            for (int i = 0; i < extra.Length; i++)
            {
                char ch = extra[i];
                if (ch == '"')
                {
                    inQuotes = !inQuotes;
                    hasToken = true;
                    continue;
                }
                if (!inQuotes && char.IsWhiteSpace(ch))
                {
                    if (hasToken) { tokens.Add(cur.ToString()); cur.Clear(); hasToken = false; }
                    continue;
                }
                cur.Append(ch);
                hasToken = true;
            }
            if (inQuotes)
            {
                error = "Tham số ffmpeg thêm có dấu ngoặc kép chưa đóng.";
                return false;
            }
            if (hasToken) tokens.Add(cur.ToString());

            bool expectingValue = false;
            foreach (var raw in tokens)
            {
                if (raw.Length == 0) continue;
                var lower = raw.ToLowerInvariant();
                if (lower.Contains("file:") || lower.Contains("pipe:"))
                {
                    error = "Tham số ffmpeg thêm không được chứa \"file:\" hoặc \"pipe:\".";
                    return false;
                }
                if (raw.StartsWith("-"))
                {
                    bool forbidden = ForbiddenExtraFlags.Contains(raw);
                    if (!forbidden)
                    {
                        foreach (var pfx in ForbiddenExtraPrefixes)
                        {
                            if (raw.StartsWith(pfx, StringComparison.OrdinalIgnoreCase)) { forbidden = true; break; }
                        }
                    }
                    if (forbidden)
                    {
                        error = "Cờ \"" + raw + "\" không được phép dùng trong tham số thêm.";
                        return false;
                    }
                    expectingValue = !KnownBoolFlags.Contains(raw);
                    continue;
                }
                if (!expectingValue)
                {
                    error = "Tham số \"" + raw + "\" không hợp lệ (không được truyền đường dẫn/đầu ra riêng).";
                    return false;
                }
                if (raw.IndexOf(":\\", StringComparison.Ordinal) >= 0 || raw.StartsWith("\\\\", StringComparison.Ordinal))
                {
                    error = "Tham số \"" + raw + "\" không được chứa đường dẫn file cục bộ.";
                    return false;
                }
                foreach (var ext in ForbiddenFileExts)
                {
                    if (lower.EndsWith(ext, StringComparison.Ordinal))
                    {
                        error = "Tham số \"" + raw + "\" không được trỏ tới tên file.";
                        return false;
                    }
                }
                expectingValue = false;
            }
            return true;
        }
    }

    public static class StreamStates
    {
        public const string Live = "live";
        public const string Reconnecting = "reconnecting";
        public const string Preparing = "preparing";
        public const string Waiting = "waiting";
        public const string Error = "error";
        public const string Stopped = "stopped";
        public const string Lost = "lost";
    }

    /// <summary>state\status.json do LiveEngine ghi mỗi 2 giây.</summary>
    public sealed class StreamStatus
    {
        public string State { get; set; }
        public string Message { get; set; }
        public string LastError { get; set; }
        public string UpdatedUtc { get; set; }
        public string LiveSinceUtc { get; set; }
        public string EngineStartedUtc { get; set; }
        public double BitrateKbps { get; set; }
        public double Speed { get; set; }
        public double OutTimeSec { get; set; }
        public int RestartCount { get; set; }
        public string CurrentFile { get; set; }
        public string NextFile { get; set; }
        public string ScheduleText { get; set; }
        public int RetryInSec { get; set; }
        public int EnginePid { get; set; }
        public int FfmpegPid { get; set; }
        public string RunMode { get; set; }
        public double Fps { get; set; }
        public long FfmpegStartTicks { get; set; }
        public bool UsingBackupServer { get; set; }

        public StreamStatus()
        {
            State = StreamStates.Stopped;
            Message = "";
            LastError = "";
            UpdatedUtc = Iso(DateTime.UtcNow);
            LiveSinceUtc = "";
            EngineStartedUtc = "";
            CurrentFile = "";
            NextFile = "";
            ScheduleText = "";
            RunMode = RunModes.Stopped;
        }

        public Dictionary<string, object> ToDict()
        {
            return new Dictionary<string, object>
            {
                { "State", State ?? StreamStates.Stopped },
                { "Message", Message ?? "" },
                { "LastError", LastError ?? "" },
                { "UpdatedUtc", UpdatedUtc ?? "" },
                { "LiveSinceUtc", LiveSinceUtc ?? "" },
                { "EngineStartedUtc", EngineStartedUtc ?? "" },
                { "BitrateKbps", BitrateKbps },
                { "Speed", Speed },
                { "OutTimeSec", OutTimeSec },
                { "RestartCount", RestartCount },
                { "CurrentFile", CurrentFile ?? "" },
                { "NextFile", NextFile ?? "" },
                { "ScheduleText", ScheduleText ?? "" },
                { "RetryInSec", RetryInSec },
                { "EnginePid", EnginePid },
                { "FfmpegPid", FfmpegPid },
                { "RunMode", RunMode ?? RunModes.Stopped },
                { "Fps", Fps },
                { "FfmpegStartTicks", FfmpegStartTicks },
                { "UsingBackupServer", UsingBackupServer }
            };
        }

        public static StreamStatus FromDict(Dictionary<string, object> d)
        {
            if (d == null) return null;
            return new StreamStatus
            {
                State = MiniJson.GetStr(d, "State", StreamStates.Stopped),
                Message = MiniJson.GetStr(d, "Message", ""),
                LastError = MiniJson.GetStr(d, "LastError", ""),
                UpdatedUtc = MiniJson.GetStr(d, "UpdatedUtc", ""),
                LiveSinceUtc = MiniJson.GetStr(d, "LiveSinceUtc", ""),
                EngineStartedUtc = MiniJson.GetStr(d, "EngineStartedUtc", ""),
                BitrateKbps = MiniJson.GetDouble(d, "BitrateKbps", 0),
                Speed = MiniJson.GetDouble(d, "Speed", 0),
                OutTimeSec = MiniJson.GetDouble(d, "OutTimeSec", 0),
                RestartCount = MiniJson.GetInt(d, "RestartCount", 0),
                CurrentFile = MiniJson.GetStr(d, "CurrentFile", ""),
                NextFile = MiniJson.GetStr(d, "NextFile", ""),
                ScheduleText = MiniJson.GetStr(d, "ScheduleText", ""),
                RetryInSec = MiniJson.GetInt(d, "RetryInSec", 0),
                EnginePid = MiniJson.GetInt(d, "EnginePid", 0),
                FfmpegPid = MiniJson.GetInt(d, "FfmpegPid", 0),
                RunMode = MiniJson.GetStr(d, "RunMode", RunModes.Stopped),
                Fps = MiniJson.GetDouble(d, "Fps", 0),
                FfmpegStartTicks = MiniJson.GetLong(d, "FfmpegStartTicks", 0),
                UsingBackupServer = MiniJson.GetBool(d, "UsingBackupServer", false)
            };
        }

        public static string Iso(DateTime utc) { return utc.ToString("o", CultureInfo.InvariantCulture); }

        public static DateTime? ParseIso(string s)
        {
            DateTime d;
            if (string.IsNullOrEmpty(s)) return null;
            if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out d)) return d.ToUniversalTime();
            return null;
        }
    }

    public sealed class VideoRules
    {
        public int MaxKeyframeSec { get; set; }
        public int MinDurationSec { get; set; }
        public bool WarnNoAudio { get; set; }
        public bool WarnVariableFps { get; set; }
        public bool WarnPlaylistMismatch { get; set; }

        public VideoRules()
        {
            MaxKeyframeSec = 4;
            MinDurationSec = 0;
            WarnNoAudio = true;
            WarnVariableFps = true;
            WarnPlaylistMismatch = true;
        }

        public static VideoRules Current = new VideoRules();

        public Dictionary<string, object> ToDict()
        {
            return new Dictionary<string, object>
            {
                { "MaxKeyframeSec", MaxKeyframeSec },
                { "MinDurationSec", MinDurationSec },
                { "WarnNoAudio", WarnNoAudio },
                { "WarnVariableFps", WarnVariableFps },
                { "WarnPlaylistMismatch", WarnPlaylistMismatch }
            };
        }

        public static VideoRules FromDict(Dictionary<string, object> d)
        {
            var r = new VideoRules();
            if (d == null) return r;
            r.MaxKeyframeSec = MiniJson.GetInt(d, "MaxKeyframeSec", 4);
            r.MinDurationSec = MiniJson.GetInt(d, "MinDurationSec", 0);
            r.WarnNoAudio = MiniJson.GetBool(d, "WarnNoAudio", true);
            r.WarnVariableFps = MiniJson.GetBool(d, "WarnVariableFps", true);
            r.WarnPlaylistMismatch = MiniJson.GetBool(d, "WarnPlaylistMismatch", true);
            return r;
        }
    }

    /// <summary>settings.json ở thư mục dữ liệu (DataDir).</summary>
    public sealed class RootSettings
    {
        public string GoogleClientId { get; set; }
        public string GoogleClientSecretProtected { get; set; }
        public string GoogleRefreshTokenProtected { get; set; }
        public string GoogleConnectedAt { get; set; }
        public bool ShortcutAsked { get; set; }
        public string Server { get; set; }
        public string ExtraOutputArgs { get; set; }
        public int StallTimeoutSec { get; set; }
        public int BackoffMaxSec { get; set; }
        public int StableResetMin { get; set; }
        public bool DemoSeeded { get; set; }
        public VideoRules Rules { get; set; }
        public string ImportMethod { get; set; }
        public int LogKeepDays { get; set; }
        public int LogMaxMB { get; set; }
        public bool UseServiceMode { get; set; }

        public RootSettings()
        {
            GoogleClientId = "";
            GoogleClientSecretProtected = "";
            GoogleRefreshTokenProtected = "";
            GoogleConnectedAt = "";
            Server = StreamConfig.DefaultServer;
            ExtraOutputArgs = "";
            StallTimeoutSec = 30;
            BackoffMaxSec = 60;
            StableResetMin = 10;
            Rules = new VideoRules();
            ImportMethod = "copy";
            LogKeepDays = 7;
            LogMaxMB = 20;
        }

        public void ApplyLogLimits(RotatingLog log)
        {
            log.KeepDays = LogKeepDays;
            log.MaxTotalBytes = (long)LogMaxMB * 1024 * 1024;
        }

        public void ApplyTo(StreamConfig c)
        {
            c.Server = Server;
            c.ExtraOutputArgs = ExtraOutputArgs;
            c.StallTimeoutSec = StallTimeoutSec;
            c.BackoffMaxSec = BackoffMaxSec;
            c.StableResetMin = StableResetMin;
        }

        public Dictionary<string, object> ToDict()
        {
            return new Dictionary<string, object>
            {
                { "GoogleClientId", GoogleClientId ?? "" },
                { "GoogleClientSecretProtected", GoogleClientSecretProtected ?? "" },
                { "GoogleRefreshTokenProtected", GoogleRefreshTokenProtected ?? "" },
                { "GoogleConnectedAt", GoogleConnectedAt ?? "" },
                { "ShortcutAsked", ShortcutAsked },
                { "Server", Server ?? StreamConfig.DefaultServer },
                { "ExtraOutputArgs", ExtraOutputArgs ?? "" },
                { "StallTimeoutSec", StallTimeoutSec },
                { "BackoffMaxSec", BackoffMaxSec },
                { "StableResetMin", StableResetMin },
                { "DemoSeeded", DemoSeeded },
                { "Rules", (Rules ?? new VideoRules()).ToDict() },
                { "ImportMethod", ImportMethod ?? "copy" },
                { "LogKeepDays", LogKeepDays },
                { "LogMaxMB", LogMaxMB },
                { "UseServiceMode", UseServiceMode }
            };
        }

        public static RootSettings FromDict(Dictionary<string, object> d)
        {
            var s = new RootSettings();
            if (d == null) return s;
            s.GoogleClientId = MiniJson.GetStr(d, "GoogleClientId", "");
            s.GoogleClientSecretProtected = MiniJson.GetStr(d, "GoogleClientSecretProtected", "");
            s.GoogleRefreshTokenProtected = MiniJson.GetStr(d, "GoogleRefreshTokenProtected", "");
            s.GoogleConnectedAt = MiniJson.GetStr(d, "GoogleConnectedAt", "");
            s.ShortcutAsked = MiniJson.GetBool(d, "ShortcutAsked", false);
            s.Server = MiniJson.GetStr(d, "Server", StreamConfig.DefaultServer);
            s.ExtraOutputArgs = MiniJson.GetStr(d, "ExtraOutputArgs", "");
            s.StallTimeoutSec = MiniJson.GetInt(d, "StallTimeoutSec", 30);
            s.BackoffMaxSec = MiniJson.GetInt(d, "BackoffMaxSec", 60);
            s.StableResetMin = MiniJson.GetInt(d, "StableResetMin", 10);
            s.DemoSeeded = MiniJson.GetBool(d, "DemoSeeded", false);
            s.Rules = VideoRules.FromDict(MiniJson.GetDict(d, "Rules"));
            s.ImportMethod = MiniJson.GetStr(d, "ImportMethod", "copy");
            s.LogKeepDays = MiniJson.GetInt(d, "LogKeepDays", 7);
            s.LogMaxMB = MiniJson.GetInt(d, "LogMaxMB", 20);
            s.UseServiceMode = MiniJson.GetBool(d, "UseServiceMode", false);
            return s;
        }

        public static RootSettings Load(string dataDir)
        {
            var s = JsonFile.Read(RootPaths.SettingsFileOf(dataDir), FromDict) ?? new RootSettings();
            if (s.GoogleClientId == null) s.GoogleClientId = "";
            if (s.GoogleClientSecretProtected == null) s.GoogleClientSecretProtected = "";
            if (s.GoogleRefreshTokenProtected == null) s.GoogleRefreshTokenProtected = "";
            if (s.GoogleConnectedAt == null) s.GoogleConnectedAt = "";
            if (string.IsNullOrWhiteSpace(s.Server)) s.Server = StreamConfig.DefaultServer;
            if (s.ExtraOutputArgs == null) s.ExtraOutputArgs = "";
            if (s.StallTimeoutSec < 10) s.StallTimeoutSec = 30;
            if (s.BackoffMaxSec < 5) s.BackoffMaxSec = 60;
            if (s.StableResetMin < 1) s.StableResetMin = 10;
            if (s.Rules == null) s.Rules = new VideoRules();
            if (s.ImportMethod != "auto" && s.ImportMethod != "move") s.ImportMethod = "copy";
            if (s.LogKeepDays < 1 || s.LogKeepDays > 365) s.LogKeepDays = 7;
            if (s.LogMaxMB < 2 || s.LogMaxMB > 2000) s.LogMaxMB = 20;
            return s;
        }

        public void Save(string dataDir) { JsonFile.WriteDict(RootPaths.SettingsFileOf(dataDir), ToDict()); }

        public bool GoogleHasStoredToken
        {
            get { return !string.IsNullOrEmpty(GoogleRefreshTokenProtected) && !string.IsNullOrEmpty(GoogleClientId); }
        }

        public bool GoogleConnected
        {
            get
            {
                if (!GoogleHasStoredToken) return false;
                var refresh = Secret.Unprotect(GoogleRefreshTokenProtected);
                if (string.IsNullOrEmpty(refresh)) return false;
                if (!string.IsNullOrEmpty(GoogleClientSecretProtected) &&
                    string.IsNullOrEmpty(Secret.Unprotect(GoogleClientSecretProtected)))
                    return false;
                return true;
            }
        }

        public bool GoogleTokenCorrupted
        {
            get { return GoogleHasStoredToken && !GoogleConnected; }
        }
    }
}
