using System;
using System.Collections.Generic;
using System.Runtime.Serialization;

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

    [DataContract]
    public sealed class VideoItem
    {
        /// <summary>Tên file trong thư mục videos\ của luồng.</summary>
        [DataMember(Order = 1)] public string File { get; set; }
        [DataMember(Order = 2)] public double DurationSec { get; set; }
        /// <summary>Tóm tắt thông số, ví dụ "1920x1080 30fps H.264 / AAC 44.1kHz".</summary>
        [DataMember(Order = 3)] public string Info { get; set; }
        /// <summary>Đạt chuẩn phát copy hay chưa.</summary>
        [DataMember(Order = 4)] public bool Ok { get; set; }
        /// <summary>Các lưu ý, mỗi dòng một ý (chỉ để cảnh báo, không chặn phát).</summary>
        [DataMember(Order = 5)] public string Issues { get; set; }
        /// <summary>Có lưu ý nghiêm trọng (định dạng RTMP không nhận được, sẽ không phát được).</summary>
        [DataMember(Order = 6)] public bool Critical { get; set; }

        public int IssueCount { get { return string.IsNullOrEmpty(Issues) ? 0 : Issues.Split('\n').Length; } }
        public string FirstIssue { get { return string.IsNullOrEmpty(Issues) ? "" : Issues.Split('\n')[0]; } }
    }

    /// <summary>config.json của một luồng. Đây là nguồn sự thật duy nhất về chế độ chạy.</summary>
    [DataContract]
    public sealed class StreamConfig
    {
        public const string DefaultServer = "rtmp://a.rtmp.youtube.com/live2";
        /// <summary>Máy chủ "demo" (bản preview): ffmpeg vẫn phát thật theo thời gian thực nhưng ghi vào NUL, không gửi đi đâu.</summary>
        public const string DemoServer = "demo";
        public static bool IsDemoServer(string s) { return string.Equals((s ?? "").Trim(), DemoServer, StringComparison.OrdinalIgnoreCase); }

        [DataMember(Order = 1)] public int Version { get; set; }
        [DataMember(Order = 2)] public string Name { get; set; }
        [DataMember(Order = 3)] public string RunMode { get; set; }
        [DataMember(Order = 4)] public string PlayMode { get; set; }
        [DataMember(Order = 5)] public List<VideoItem> Videos { get; set; }
        [DataMember(Order = 6)] public string Server { get; set; }
        [DataMember(Order = 7)] public string StreamKeyProtected { get; set; }
        [DataMember(Order = 8)] public ScheduleConfig Schedule { get; set; }
        [DataMember(Order = 9)] public int StallTimeoutSec { get; set; }
        [DataMember(Order = 10)] public int BackoffMaxSec { get; set; }
        [DataMember(Order = 11)] public int StableResetMin { get; set; }
        [DataMember(Order = 12)] public string ExtraOutputArgs { get; set; }
        [DataMember(Order = 13)] public string CreatedAt { get; set; }
        /// <summary>Xáo thứ tự video ngẫu nhiên mỗi vòng (cần từ 2 video).</summary>
        [DataMember(Order = 14)] public bool Shuffle { get; set; }
        /// <summary>Mã ngẫu nhiên riêng của luồng, dùng làm chìa mã hoá stream key của luồng này.</summary>
        [DataMember(Order = 15)] public string KeyId { get; set; }

        public StreamConfig()
        {
            Version = 1;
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
            CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
        }

        /// <summary>Bù giá trị thiếu khi đọc file cũ/sửa tay.</summary>
        public void Normalize()
        {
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
        }

        public string GetStreamKey() { return Secret.UnprotectFor(StreamKeyProtected, KeyId); }
        public void SetStreamKey(string key)
        {
            if (string.IsNullOrEmpty(KeyId)) KeyId = Secret.NewKeyId();
            StreamKeyProtected = Secret.ProtectFor((key ?? "").Trim(), KeyId);
        }

        /// <summary>Key mã hoá kiểu cũ (chìa chung): mã hoá lại bằng chìa riêng của luồng. True nếu đã đổi (cần lưu).</summary>
        public bool MigrateStreamKey()
        {
            if (string.IsNullOrEmpty(StreamKeyProtected) || Secret.IsPerStream(StreamKeyProtected)) return false;
            var key = Secret.Unprotect(StreamKeyProtected);
            if (string.IsNullOrEmpty(key)) return false;
            SetStreamKey(key);
            return true;
        }

        public static StreamConfig Load(StreamPaths p)
        {
            var c = JsonFile.Read<StreamConfig>(p.ConfigFile);
            if (c != null) c.Normalize();
            return c;
        }

        public void Save(StreamPaths p)
        {
            Normalize();
            JsonFile.Write(p.ConfigFile, this);
        }

        /// <summary>Các video sẽ phát theo chế độ hiện tại.</summary>
        /// <summary>Mọi video đều được phát: 1 video thì lặp video đó, nhiều video thì phát hết lượt rồi lặp lại.</summary>
        public List<VideoItem> ActiveVideos()
        {
            return Videos == null ? new List<VideoItem>() : new List<VideoItem>(Videos);
        }

        /// <summary>Xáo ngẫu nhiên chỉ có tác dụng khi có từ 2 video.</summary>
        public bool ShuffleActive { get { return Shuffle && Videos != null && Videos.Count >= 2; } }
    }

    public static class StreamStates
    {
        public const string Live = "live";
        public const string Reconnecting = "reconnecting";
        public const string Preparing = "preparing";
        public const string Waiting = "waiting";       // chờ lịch
        public const string Error = "error";
        public const string Stopped = "stopped";
        public const string Lost = "lost";             // suy ra phía giao diện: status.json không cập nhật
    }

    /// <summary>state\status.json do LiveEngine ghi mỗi 2 giây.</summary>
    [DataContract]
    public sealed class StreamStatus
    {
        [DataMember(Order = 1)] public string State { get; set; }
        [DataMember(Order = 2)] public string Message { get; set; }
        [DataMember(Order = 3)] public string LastError { get; set; }
        [DataMember(Order = 4)] public string UpdatedUtc { get; set; }
        [DataMember(Order = 5)] public string LiveSinceUtc { get; set; }
        [DataMember(Order = 6)] public string EngineStartedUtc { get; set; }
        [DataMember(Order = 7)] public double BitrateKbps { get; set; }
        [DataMember(Order = 8)] public double Speed { get; set; }
        [DataMember(Order = 9)] public double OutTimeSec { get; set; }
        [DataMember(Order = 10)] public int RestartCount { get; set; }
        [DataMember(Order = 11)] public string CurrentFile { get; set; }
        [DataMember(Order = 12)] public string NextFile { get; set; }
        [DataMember(Order = 13)] public string ScheduleText { get; set; }
        [DataMember(Order = 14)] public int RetryInSec { get; set; }
        [DataMember(Order = 15)] public int EnginePid { get; set; }
        [DataMember(Order = 16)] public int FfmpegPid { get; set; }
        [DataMember(Order = 17)] public string RunMode { get; set; }
        [DataMember(Order = 18)] public double Fps { get; set; }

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

        public static string Iso(DateTime utc) { return utc.ToString("o"); }

        public static DateTime? ParseIso(string s)
        {
            DateTime d;
            if (string.IsNullOrEmpty(s)) return null;
            if (DateTime.TryParse(s, null, System.Globalization.DateTimeStyles.RoundtripKind, out d)) return d.ToUniversalTime();
            return null;
        }
    }

    /// <summary>
    /// Quy tắc kiểm tra video (Cài đặt chung). Mặc định chấp nhận mọi video phát được qua RTMP;
    /// các quy tắc chỉ sinh lưu ý, không bao giờ chặn phát.
    /// </summary>
    [DataContract]
    public sealed class VideoRules
    {
        /// <summary>Cảnh báo khi khoảng cách keyframe lớn hơn (giây). 0 = không kiểm tra.</summary>
        [DataMember(Order = 1)] public int MaxKeyframeSec { get; set; }
        /// <summary>Cảnh báo video ngắn hơn (giây). 0 = không kiểm tra.</summary>
        [DataMember(Order = 2)] public int MinDurationSec { get; set; }
        [DataMember(Order = 3)] public bool WarnNoAudio { get; set; }
        [DataMember(Order = 4)] public bool WarnVariableFps { get; set; }
        [DataMember(Order = 5)] public bool WarnPlaylistMismatch { get; set; }

        public VideoRules()
        {
            MaxKeyframeSec = 0;
            MinDurationSec = 0;
            WarnNoAudio = false;
            WarnVariableFps = false;
            WarnPlaylistMismatch = true;
        }

        /// <summary>Quy tắc đang dùng trong tiến trình (nạp từ settings.json khi khởi động).</summary>
        public static VideoRules Current = new VideoRules();
    }

    /// <summary>settings.json ở thư mục gốc (dùng chung): Google Drive.</summary>
    [DataContract]
    public sealed class RootSettings
    {
        [DataMember(Order = 1)] public string GoogleClientId { get; set; }
        [DataMember(Order = 2)] public string GoogleClientSecretProtected { get; set; }
        [DataMember(Order = 3)] public string GoogleRefreshTokenProtected { get; set; }
        [DataMember(Order = 4)] public string GoogleConnectedAt { get; set; }
        /// <summary>Đã hỏi tạo shortcut Desktop ở lần chạy đầu chưa.</summary>
        [DataMember(Order = 5)] public bool ShortcutAsked { get; set; }
        // Cài đặt phát dùng chung cho mọi luồng (được ghi xuống config.json của từng luồng khi lưu).
        [DataMember(Order = 6)] public string Server { get; set; }
        [DataMember(Order = 7)] public string ExtraOutputArgs { get; set; }
        [DataMember(Order = 8)] public int StallTimeoutSec { get; set; }
        [DataMember(Order = 9)] public int BackoffMaxSec { get; set; }
        [DataMember(Order = 10)] public int StableResetMin { get; set; }
        [DataMember(Order = 11)] public bool DemoSeeded { get; set; }
        [DataMember(Order = 12)] public VideoRules Rules { get; set; }
        /// <summary>Cách đưa video vào thư mục luồng: copy (mặc định), auto (liên kết cứng nếu cùng ổ), move.</summary>
        [DataMember(Order = 13)] public string ImportMethod { get; set; }
        /// <summary>Giữ log bao nhiêu ngày (mặc định 7).</summary>
        [DataMember(Order = 14)] public int LogKeepDays { get; set; }
        /// <summary>Dung lượng log tối đa cho mỗi luồng, MB (mặc định 20).</summary>
        [DataMember(Order = 15)] public int LogMaxMB { get; set; }

        /// <summary>Áp giới hạn log vào một RotatingLog.</summary>
        public void ApplyLogLimits(RotatingLog log)
        {
            log.KeepDays = LogKeepDays;
            log.MaxTotalBytes = (long)LogMaxMB * 1024 * 1024;
        }

        /// <summary>Chép cài đặt phát dùng chung vào config một luồng.</summary>
        public void ApplyTo(StreamConfig c)
        {
            c.Server = Server;
            c.ExtraOutputArgs = ExtraOutputArgs;
            c.StallTimeoutSec = StallTimeoutSec;
            c.BackoffMaxSec = BackoffMaxSec;
            c.StableResetMin = StableResetMin;
        }

        public RootSettings()
        {
            GoogleClientId = "";
            GoogleClientSecretProtected = "";
            GoogleRefreshTokenProtected = "";
            GoogleConnectedAt = "";
        }

        public static RootSettings Load(string root)
        {
            var s = JsonFile.Read<RootSettings>(RootPaths.SettingsFileOf(root)) ?? new RootSettings();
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

        public void Save(string root) { JsonFile.Write(RootPaths.SettingsFileOf(root), this); }

        public bool GoogleConnected { get { return !string.IsNullOrEmpty(GoogleRefreshTokenProtected) && !string.IsNullOrEmpty(GoogleClientId); } }
    }
}
