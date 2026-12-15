using System;
using System.ServiceProcess;
using System.Threading;
using LiveTool.Core;

namespace LiveTool.Watchdog
{
    sealed class WatchdogService : ServiceBase
    {
        readonly string _appDir;
        readonly string _dataDir;
        readonly ManualResetEventSlim _stopEvent = new ManualResetEventSlim(false);
        EventWaitHandle _wakeEvent;
        Thread _worker;

        public WatchdogService(string appDir, string dataDir)
        {
            _appDir = appDir;
            _dataDir = dataDir;
            ServiceName = RootPaths.ServiceNameOf(dataDir);
            CanStop = true;
            CanShutdown = true;
        }

        protected override void OnStart(string[] args)
        {
            _stopEvent.Reset();
            if (_wakeEvent == null)
                _wakeEvent = InstanceLock.CreateSharedWakeEvent(_dataDir);
            _worker = new Thread(Loop) { IsBackground = true };
            _worker.Start();
        }

        void Loop()
        {
            var log = new RotatingLog(RootPaths.LogsDirOf(_dataDir), "watchdog");
            log.Info("Windows Service khởi động (Service=" + ServiceName + ", DataDir=" + _dataDir + ").");
            var handles = _wakeEvent != null
                ? new[] { _stopEvent.WaitHandle, _wakeEvent }
                : new[] { _stopEvent.WaitHandle };

            long nextHousekeepingMs = 0;
            while (!_stopEvent.IsSet)
            {
                long nowMono = VnClock.MonoMs;
                bool housekeeping = nowMono >= nextHousekeepingMs;
                if (housekeeping) nextHousekeepingMs = nowMono + 10L * 60 * 1000;

                try { WatchdogCore.EnsureAll(_appDir, _dataDir, housekeeping); }
                catch (Exception ex) { log.Error("Service EnsureAll lỗi: " + ex.Message); }

                int signaled = WaitHandle.WaitAny(handles, 15000);
                if (signaled == 0 || _stopEvent.IsSet) break;
            }
            log.Info("Windows Service đã dừng (các luồng đang phát vẫn giữ nguyên).");
        }

        protected override void OnStop()
        {
            _stopEvent.Set();
            if (_worker != null && _worker.IsAlive)
                _worker.Join(5000);
        }

        protected override void OnShutdown()
        {
            OnStop();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _stopEvent.Dispose();
                if (_wakeEvent != null) { try { _wakeEvent.Dispose(); } catch { } _wakeEvent = null; }
            }
            base.Dispose(disposing);
        }
    }
}
