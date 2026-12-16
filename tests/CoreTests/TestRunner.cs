using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Windows.Forms;

namespace LiveTool.Tests
{
    static class Assert
    {
        public static void True(bool cond, string msg = "Expected true")
        {
            if (!cond) throw new Exception("Assertion failed: " + msg);
        }

        public static void False(bool cond, string msg = "Expected false")
        {
            if (cond) throw new Exception("Assertion failed: " + msg);
        }

        public static void Equal<T>(T expected, T actual, string msg = null)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
                throw new Exception((msg ?? "Not equal") + ": expected=[" + expected + "] actual=[" + actual + "]");
        }

        public static void NotNull(object obj, string msg = "Expected non-null")
        {
            if (obj == null) throw new Exception("Assertion failed: " + msg);
        }

        public static void Null(object obj, string msg = "Expected null")
        {
            if (obj != null) throw new Exception("Assertion failed: " + msg + " (got " + obj + ")");
        }

        public static void Contains(string haystack, string needle, string msg = null)
        {
            if (haystack == null || haystack.IndexOf(needle, StringComparison.Ordinal) < 0)
                throw new Exception((msg ?? "Substring missing") + ": expected to contain [" + needle + "] in [" + haystack + "]");
        }
    }

    sealed class TestContext : IDisposable
    {
        public readonly string Root;
        public readonly string RepoRoot;
        public readonly string AppDir;
        public readonly string FfmpegExe;
        public readonly string LiveEngineExe;
        public readonly string LiveWatchdogExe;

        public TestContext()
        {
            Root = Path.Combine(Path.GetTempPath(), "ylt-coretests-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(Root);
            AppDir = Path.Combine(Root, "app");
            Directory.CreateDirectory(AppDir);

            RepoRoot = FindRepoRoot();
            LiveEngineExe = Path.Combine(RepoRoot, "src", "LiveEngine", "bin", "Release", "LiveEngine.exe");
            LiveWatchdogExe = Path.Combine(RepoRoot, "src", "LiveWatchdog", "bin", "Release", "LiveWatchdog.exe");
            Assert.True(File.Exists(LiveEngineExe), "Missing built LiveEngine.exe at " + LiveEngineExe);
            Assert.True(File.Exists(LiveWatchdogExe), "Missing built LiveWatchdog.exe at " + LiveWatchdogExe);

            File.Copy(LiveEngineExe, Path.Combine(AppDir, "LiveEngine.exe"), true);
            File.Copy(LiveWatchdogExe, Path.Combine(AppDir, "LiveWatchdog.exe"), true);

            FfmpegExe = Path.Combine(AppDir, "ffmpeg.exe");
            var gz = Path.Combine(RepoRoot, "src", "Setup", "payload", "ffmpeg.exe.gz");
            Assert.True(File.Exists(gz), "Missing ffmpeg.exe.gz at " + gz);
            using (var sIn = File.OpenRead(gz))
            using (var ds = new GZipStream(sIn, CompressionMode.Decompress))
            using (var sOut = File.Create(FfmpegExe))
                ds.CopyTo(sOut);
        }

        static string FindRepoRoot()
        {
            var dir = AppDomain.CurrentDomain.BaseDirectory;
            for (int i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++)
            {
                if (File.Exists(Path.Combine(dir, "build.ps1"))) return dir;
                dir = Path.GetDirectoryName(dir.TrimEnd('\\'));
            }
            throw new Exception("Could not locate LiveTool repository root.");
        }

        public void Dispose()
        {
            try { if (Directory.Exists(Root)) Directory.Delete(Root, true); } catch { }
        }
    }

    static class Program
    {
        [STAThread]
        static int Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            int passed = 0, failed = 0;
            var totalSw = Stopwatch.StartNew();

            using (var ctx = new TestContext())
            {
                var tests = new List<Tuple<string, Action>>
                {
                    // MiniJson & JsonFile
                    Tuple.Create("MiniJson.UTF8_BOM_Read", (Action)(() => MiniJsonTests.UTF8_BOM_Read(ctx))),
                    Tuple.Create("MiniJson.Escapes_And_Surrogates", (Action)MiniJsonTests.Escapes_And_Surrogates),
                    Tuple.Create("MiniJson.Truncation_And_NullBytes", (Action)(() => MiniJsonTests.Truncation_And_NullBytes(ctx))),
                    Tuple.Create("MiniJson.Concurrent_JsonFile_Write", (Action)(() => MiniJsonTests.Concurrent_JsonFile_Write(ctx))),
                    Tuple.Create("MiniJson.Legacy_V1_Config_Roundtrip", (Action)(() => MiniJsonTests.Legacy_V1_Config_Roundtrip(ctx))),
                    Tuple.Create("MiniJson.MaxDepth_Rejects_DeepNesting", (Action)MiniJsonTests.MaxDepth_Rejects_DeepNesting),

                    // VnClock & Schedule
                    Tuple.Create("VnClock.Fixed_UtcPlus7_Offset", (Action)VnClockAndScheduleTests.Fixed_UtcPlus7_Offset),
                    Tuple.Create("VnClock.Schedule_Legacy_And_Iso_Parsing", (Action)VnClockAndScheduleTests.Schedule_Legacy_And_Iso_Parsing),
                    Tuple.Create("VnClock.IsoNoOffset_Always_UtcPlus7", (Action)VnClockAndScheduleTests.IsoNoOffset_Always_UtcPlus7),
                    Tuple.Create("VnClock.Schedule_Active_Finished_Validate", (Action)VnClockAndScheduleTests.Schedule_Active_Finished_Validate),
                    Tuple.Create("VnClock.Monotonic_NonDecreasing", (Action)VnClockAndScheduleTests.Monotonic_NonDecreasing),

                    // Secret & AclUtil
                    Tuple.Create("Secret.DPAPI_V3U_V3M_V2_V1_Roundtrip", (Action)SecretAndAclTests.DPAPI_V3U_V3M_V2_V1_Roundtrip),
                    Tuple.Create("Secret.MigrateAllSecrets_V3U_V3M_Roundtrip", (Action)(() => SecretAndAclTests.MigrateAllSecrets_V3U_V3M_Roundtrip(ctx))),
                    Tuple.Create("AclUtil.LockDataDirForService", (Action)(() => SecretAndAclTests.LockDataDirForService(ctx))),
                    Tuple.Create("AclUtil.LockDataDirForService_Strips_Child_Explicit_ACE", (Action)(() => SecretAndAclTests.LockDataDirForService_Strips_Child_Explicit_ACE(ctx))),

                    // MediaProbe & Normalizer
                    Tuple.Create("Media.Probe_Valid_AudioLess_AttachedPic_UnflaggedMjpeg", (Action)(() => MediaProbeAndNormalizerTests.Probe_AllVariants(ctx))),
                    Tuple.Create("Media.Probe_Keyframe_Only_When_Enabled", (Action)(() => MediaProbeAndNormalizerTests.Probe_Keyframe_Only_When_Enabled(ctx))),
                    Tuple.Create("Media.Normalizer_Mkv_Avi_NoOverwrite_And_AttachedPic", (Action)(() => MediaProbeAndNormalizerTests.Normalizer_Mkv_Avi_And_AttachedPic(ctx))),
                    Tuple.Create("Media.YouTube_Rules_Defaults_And_EdgeCases", (Action)(() => MediaProbeAndNormalizerTests.YouTube_Rules_Defaults_And_EdgeCases(ctx))),
                    Tuple.Create("Media.Normalizer_AudioAligned_Zero_NonMonotonicDts_In_Concat", (Action)(() => MediaProbeAndNormalizerTests.Normalizer_AudioAligned_Zero_NonMonotonicDts_In_Concat(ctx))),
                    Tuple.Create("Media.Probe_Detects_AvMismatch_And_Normalizer_Seamless_Loop", (Action)(() => MediaProbeAndNormalizerTests.Probe_Detects_AvMismatch_And_Normalizer_Seamless_Loop(ctx))),
                    Tuple.Create("Media.Normalizer_ColorMatrix_Timescale90k_And_48kHz_Match", (Action)(() => MediaProbeAndNormalizerTests.Normalizer_ColorMatrix_Timescale90k_And_48kHz_Match(ctx))),
                    Tuple.Create("Media.Probe_Detects_TbnMismatch_OddRes_HighFps_And_FullRange", (Action)(() => MediaProbeAndNormalizerTests.Probe_Detects_TbnMismatch_OddRes_HighFps_And_FullRange(ctx))),
                    Tuple.Create("Media.Normalizer_Playlist3Videos_SinglePass_CollectsAllTargets", (Action)(() => MediaProbeAndNormalizerTests.Normalizer_Playlist3Videos_SinglePass_CollectsAllTargets(ctx))),
                    Tuple.Create("Media.Portrait_1080x1920_And_720x1280_Bitrate_Level_And_Threshold", (Action)MediaProbeAndNormalizerTests.Portrait_1080x1920_And_720x1280_Bitrate_Level_And_Threshold),

                    // Engine & Race & Security
                    Tuple.Create("Engine.BuildSequence_Shuffle_Cap_3000", (Action)EngineAndRaceTests.BuildSequence_Shuffle_Cap_3000),
                    Tuple.Create("Engine.ExtraOutputArgs_Sanitizer", (Action)EngineAndRaceTests.ExtraOutputArgs_Sanitizer),
                    Tuple.Create("Engine.Hint_Classifies_Recent_Errors", (Action)EngineAndRaceTests.Hint_Classifies_Recent_Errors),
                    Tuple.Create("Engine.Stop_Immediate_Start_Race_RealEngine", (Action)(() => EngineAndRaceTests.Stop_Immediate_Start_Race_RealEngine(ctx))),
                    Tuple.Create("Engine.Locked_Playlist_No_Crash_RealEngine", (Action)(() => EngineAndRaceTests.Locked_Playlist_No_Crash_RealEngine(ctx))),
                    Tuple.Create("Engine.X86_Memory_And_Zero_SystemXml", (Action)(() => EngineAndRaceTests.X86_Memory_And_Zero_SystemXml(ctx))),
                    Tuple.Create("Engine.Ffmpeg_Ram_Guard_Restarts_Cleanly", (Action)(() => EngineAndRaceTests.Ffmpeg_Ram_Guard_Restarts_Cleanly(ctx))),
                    Tuple.Create("Engine.Zero_Handle_And_Ram_Leak_Across_25_Restarts", (Action)(() => EngineAndRaceTests.Zero_Handle_And_Ram_Leak_Across_25_Restarts(ctx))),
                    Tuple.Create("Engine.Flv_Rollover_Periodic_Refresh_RealEngine", (Action)(() => EngineAndRaceTests.Flv_Rollover_Periodic_Refresh_RealEngine(ctx))),
                    Tuple.Create("Engine.Backup_Server_Failover_And_ClassifyError_138", (Action)EngineAndRaceTests.Backup_Server_Failover_And_ClassifyError_138),
                    Tuple.Create("Engine.Live_Copy_Reports_Accurate_Fps", (Action)(() => EngineAndRaceTests.Live_Copy_Reports_Accurate_Fps(ctx))),
                    Tuple.Create("Engine.Fps_Fallback_On_AlreadyRunning_Old_Engine_Status", (Action)(() => EngineAndRaceTests.Fps_Fallback_On_AlreadyRunning_Old_Engine_Status(ctx))),
                    Tuple.Create("Engine.BackupFailover_Sets_UsingBackupServer_In_Status", (Action)(() => EngineAndRaceTests.BackupFailover_Sets_UsingBackupServer_In_Status(ctx))),

                    // UI Leaks, Data Safety, Naming, DriveSelector, RotatingLog, Watchdog
                    Tuple.Create("UI.Hint_Zero_Control_And_Form_Leak", (Action)(() => UiLeakAndDataSafetyTests.Hint_Zero_Control_And_Form_Leak(ctx))),
                    Tuple.Create("UI.Hint_Empty_Clears_Old_Tooltip", (Action)UiLeakAndDataSafetyTests.Hint_Empty_Clears_Old_Tooltip),
                    Tuple.Create("UI.AddStream_DeferMove_Cancel_Preserves_Original", (Action)(() => UiLeakAndDataSafetyTests.AddStream_DeferMove_Cancel_Preserves_Original(ctx))),
                    Tuple.Create("Data.ValidateName_ReservedDot_And_MaxPath", (Action)(() => UiLeakAndDataSafetyTests.ValidateName_ReservedDot_And_MaxPath(ctx))),
                    Tuple.Create("Data.ValidateName_Blocks_Duplicate_Renamed_DisplayName", (Action)(() => UiLeakAndDataSafetyTests.ValidateName_Blocks_Duplicate_Renamed_DisplayName(ctx))),
                    Tuple.Create("Data.VideoImporter_LongFilename_Safe_For_Win7_MaxPath", (Action)(() => UiLeakAndDataSafetyTests.VideoImporter_LongFilename_Safe_For_Win7_MaxPath(ctx))),
                    Tuple.Create("Data.GoogleDrive_SafeFileName_And_ParseId", (Action)UiLeakAndDataSafetyTests.GoogleDrive_SafeFileName_And_ParseId),
                    Tuple.Create("Data.DuplicateStreamKey_Detected_And_DPAPI_InvalidToken_Reported", (Action)(() => UiLeakAndDataSafetyTests.DuplicateStreamKey_Detected_And_DPAPI_InvalidToken_Reported(ctx))),
                    Tuple.Create("Data.RotatingLog_Concurrent_Tail_And_PartGap", (Action)(() => UiLeakAndDataSafetyTests.RotatingLog_Concurrent_Tail_And_PartGap(ctx))),
                    Tuple.Create("UI.Popup_ApplySnapshot_Syncs_Server_And_ExtraArgs", (Action)(() => UiLeakAndDataSafetyTests.Popup_ApplySnapshot_Syncs_Server_And_ExtraArgs(ctx))),
                    Tuple.Create("UI.MainForm_Close_Keeps_Popups_And_ShowEvent_Restores", (Action)(() => UiLeakAndDataSafetyTests.MainForm_Close_Keeps_Popups_And_ShowEvent_Restores(ctx))),
                    Tuple.Create("UI.Taskbar_Separation_NoTrayHide_And_AutoOpen_Active_Streams", (Action)(() => UiLeakAndDataSafetyTests.Taskbar_Separation_NoTrayHide_And_AutoOpen_Active_Streams(ctx))),
                    Tuple.Create("UI.LiveRename_UpdatesAllViews_Without_Stopping_Engine", (Action)(() => UiLeakAndDataSafetyTests.LiveRename_UpdatesAllViews_Without_Stopping_Engine(ctx))),
                    Tuple.Create("UI.Schedule_YoutubeGuidance_Dynamic_And_Rejects_Past_Start", (Action)(() => UiLeakAndDataSafetyTests.Schedule_YoutubeGuidance_Dynamic_And_Rejects_Past_Start(ctx))),
                    Tuple.Create("UI.DetailsLock_CompactPopup_UnifiedSettings_And_TimePicker", (Action)(() => UiLeakAndDataSafetyTests.DetailsLock_CompactPopup_UnifiedSettings_And_TimePicker(ctx))),
                    Tuple.Create("UI.Audit_All_Forms_No_Button_Clipping", (Action)(() => UiLeakAndDataSafetyTests.Audit_All_Forms_No_Button_Clipping(ctx))),
                    Tuple.Create("Install.DriveSelector_Prefers_NonC_Ntfs", (Action)UiLeakAndDataSafetyTests.DriveSelector_Prefers_NonC_Ntfs),
                    Tuple.Create("Install.ValidateDataDir_DriveRoot_Relative_And_SubdirProbe", (Action)(() => UiLeakAndDataSafetyTests.ValidateDataDir_DriveRoot_Relative_And_SubdirProbe(ctx))),
                    Tuple.Create("Install.Uninstall_ScheduleSelfDelete_AfterLockedDelay", (Action)(() => UiLeakAndDataSafetyTests.Uninstall_ScheduleSelfDelete_AfterLockedDelay(ctx))),
                    Tuple.Create("Install.MainForm_QuitEvent_GracefulExit", (Action)(() => UiLeakAndDataSafetyTests.MainForm_QuitEvent_GracefulExit(ctx))),
                    Tuple.Create("Install.ReplaceZeroDowntime_Locked_DifferentSha256", (Action)(() => UiLeakAndDataSafetyTests.Installer_ReplaceZeroDowntime_Locked_DifferentSha256(ctx))),
                    Tuple.Create("Install.DetectLegacyV1_And_ExtractCommand", (Action)(() => UiLeakAndDataSafetyTests.DetectLegacyV1_And_ExtractCommand(ctx))),
                    Tuple.Create("Install.SetupExe_Silent_Fresh_And_Upgrade_EndToEnd", (Action)(() => UiLeakAndDataSafetyTests.SetupExe_Silent_Fresh_And_Upgrade_EndToEnd(ctx))),
                    Tuple.Create("Install.Upgrade_ZeroDowntime_CleansLegacy_And_Preserves_Running_Stream", (Action)(() => UiLeakAndDataSafetyTests.Upgrade_ZeroDowntime_CleansLegacy_And_Preserves_Running_Stream(ctx))),
                    Tuple.Create("Watchdog.TaskXml_ServicePath_Consistency", (Action)(() => UiLeakAndDataSafetyTests.Watchdog_TaskXml_ServicePath(ctx))),
                    Tuple.Create("Watchdog.WakeEvent_And_ForceStop_File", (Action)(() => UiLeakAndDataSafetyTests.Watchdog_WakeEvent_And_ForceStop_File(ctx))),
                    Tuple.Create("Watchdog.IsEngineRunning_CrossSessionPidFallback", (Action)(() => UiLeakAndDataSafetyTests.IsEngineRunning_CrossSessionPidFallback(ctx)))
                };

                foreach (var t in tests)
                {
                    var sw = Stopwatch.StartNew();
                    try
                    {
                        t.Item2();
                        sw.Stop();
                        Console.WriteLine("[PASS] {0,-52} ({1} ms)", t.Item1, sw.ElapsedMilliseconds);
                        passed++;
                    }
                    catch (Exception ex)
                    {
                        sw.Stop();
                        Console.WriteLine("[FAIL] {0,-52} ({1} ms)\n       {2}", t.Item1, sw.ElapsedMilliseconds, ex.Message);
                        failed++;
                    }
                }
            }

            totalSw.Stop();
            Console.WriteLine("----------------------------------------------------------------");
            Console.WriteLine("CoreTests Summary: {0} passed, {1} failed in {2:0.0}s", passed, failed, totalSw.Elapsed.TotalSeconds);
            return failed == 0 ? 0 : 1;
        }
    }
}
