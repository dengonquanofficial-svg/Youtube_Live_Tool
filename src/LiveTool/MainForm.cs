using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using LiveTool.Core;
using LiveTool.Ui;

namespace LiveTool.Manager
{
    /// <summary>
    /// Màn chính hợp nhất v2.0:
    /// quản lý bảng luồng + tối đa 30 cửa sổ pop-up nhỏ (StreamPopupForm) trong cùng 1 tiến trình UI.
    /// Quét nền bất đồng bộ mỗi 2 giây; đóng hẳn UI không ảnh hưởng bất kỳ LiveEngine nào đang phát.
    /// </summary>
    public sealed class MainForm : Form
    {
        public const int MaxPopups = 30;

        readonly string _appDir;
        readonly string _dataDir;
        readonly StackPanel _page;
        readonly Label _summary, _clockLabel;
        readonly CardPanel _binBanner, _recoveryBanner;
        readonly WrapLabel _binText;
        readonly StreamTable _table;
        readonly System.Windows.Forms.Timer _timer;
        readonly System.Windows.Forms.Timer _clockTimer;
        readonly Dictionary<string, StreamPopupForm> _popups = new Dictionary<string, StreamPopupForm>(StringComparer.OrdinalIgnoreCase);
        List<StreamEntry> _lastEntries = new List<StreamEntry>();
        Icon _appIcon;
        EventWaitHandle _quitEvent;
        RegisteredWaitHandle _quitWait;
        EventWaitHandle _showEvent;
        RegisteredWaitHandle _showWait;
        int _scanning;
        bool _initialScanDone;
        int _minimizedTick;
        bool _closingConfirmed;
        bool _forceQuit;
        bool _mainHiddenByUser;
        bool _exiting;

        public event EventHandler ExitRequested;

        public MainForm(string appDir, string dataDir)
        {
            _appDir = appDir;
            _dataDir = dataDir;
            Theme.ApplyForm(this);
            Text = AppMode.IsPreview ? "Youtube Live Tool · Preview" : "Youtube Live Tool";
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(1040, 580);
            MinimumSize = new Size(920, 400);
            try { _appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); Icon = _appIcon; } catch { }

            Panel scroller;
            var host = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Window };
            Controls.Add(host);
            _page = UiKit.ScrollPage(host, out scroller);

            var head = new Panel { Height = 46, BackColor = Theme.Window };
            var title = new Label { Text = "Luồng live", Font = Theme.Title, AutoSize = true, Location = new Point(0, 0), BackColor = Theme.Window };
            _summary = new Label { Font = Theme.Small, ForeColor = Theme.SubText, AutoSize = true, Location = new Point(1, 26), BackColor = Theme.Window };
            _clockLabel = new Label { Font = Theme.Small, ForeColor = Theme.SubText, AutoSize = false, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, Location = new Point(112, 6), Size = new Size(260, 18), BackColor = Theme.Window, UseMnemonic = false };
            UpdateVnClock();

            var add = new FluentButton("+ Thêm luồng", ButtonKind.Primary);
            var openAll = new FluentButton("Mở tất cả pop-up", ButtonKind.Secondary);
            var tileAll = new FluentButton("Xếp lưới pop-up", ButtonKind.Secondary);
            var settings = new FluentButton("Cài đặt chung", ButtonKind.Secondary);
            add.Click += (s, e) => AddStream();
            openAll.Click += (s, e) => OpenAllPopups();
            tileAll.Click += (s, e) => TilePopups();
            settings.Click += (s, e) => OpenSettings();
            UiKit.Hint(title, "Màn chính để xem, thêm, xoá luồng và cài đặt. Đóng màn chính chỉ ẩn màn chính, toàn bộ pop-up luồng trên Taskbar vẫn giữ nguyên.");
            UiKit.Hint(_clockLabel, "Đồng hồ chuẩn Việt Nam (UTC+7 cố định), không phụ thuộc múi giờ Windows của VPS.");
            UiKit.Hint(openAll, "Mở cửa sổ pop-up nhỏ gọn cho toàn bộ luồng (tối đa " + MaxPopups + " pop-up cùng lúc).");
            UiKit.Hint(tileAll, "Sắp xếp gọn toàn bộ pop-up đang mở thành lưới trên màn hình.");

            var buttons = UiKit.ButtonRow(true, add, openAll, tileAll, settings);
            head.Controls.Add(title);
            head.Controls.Add(_summary);
            head.Controls.Add(_clockLabel);
            head.Controls.Add(buttons);
            head.Layout += (s, e) =>
            {
                buttons.Location = new Point(Math.Max(0, head.Width - buttons.Width), 6);
                int cx = title.Right + Theme.Scale(head, 10);
                int cw = Math.Max(Theme.Scale(head, 60), buttons.Left - cx - Theme.Scale(head, 8));
                _clockLabel.SetBounds(cx, 6, cw, Theme.Scale(head, 18));
            };
            _page.Add(head);

            if (AppMode.IsPreview)
            {
                var demo = _page.Add(new CardPanel { FillColor = Theme.Subtle });
                var lbl = demo.Add(UiKit.Desc("Bản preview: dữ liệu mẫu, máy chủ \"demo\" phát thật nhưng không gửi lên YouTube."));
                UiKit.Hint(lbl, "Thao tác giống bản chính. Đổi máy chủ trong Cài đặt chung để phát thật.");
            }

            _binBanner = _page.Add(new CardPanel { FillColor = Theme.ErrorBack, BorderColor = Theme.ErrorBorder });
            _binText = _binBanner.Add(UiKit.Body(""));
            _binText.ForeColor = Theme.Danger;
            _binBanner.Visible = false;

            _recoveryBanner = _page.Add(new CardPanel { FillColor = Theme.WarnBack, BorderColor = Theme.WarnBorder });
            var recRow = new Panel { Height = 28, BackColor = Theme.WarnBack };
            var recText = new Label { Text = "Tự phục hồi đang tắt: VPS khởi động lại thì luồng không tự chạy lại.", AutoSize = true, Location = new Point(0, 6), UseMnemonic = false };
            var enable = new FluentButton("Bật", ButtonKind.Primary);
            enable.Click += (s, e) => EnableRecovery();
            UiKit.Hint(recText, "Task Scheduler (hoặc Windows Service trong Cài đặt chung) bật lại các luồng đang Phát hoặc Theo lịch khi VPS khởi động lại.");
            recRow.Controls.Add(recText);
            recRow.Controls.Add(enable);
            recRow.Layout += (s, e) => enable.Location = new Point(recRow.Width - enable.Width, 0);
            _recoveryBanner.Add(recRow);
            _recoveryBanner.Visible = false;

            _table = _page.Add(new StreamTable());
            _table.OpenClicked += e => OpenPopup(e.Paths);
            _table.DetailsClicked += e => OpenPopup(e.Paths, 0);
            _table.RenameClicked += RenameStreamFromMain;
            _table.DeleteClicked += DeleteStream;

            _timer = new System.Windows.Forms.Timer { Interval = 2000 };
            _timer.Tick += (s, e) => RefreshAllAsync();

            _clockTimer = new System.Windows.Forms.Timer { Interval = 1000 };
            _clockTimer.Tick += (s, e) => UpdateVnClock();

            Shown += (s, e) =>
            {
                RefreshAllAsync();
                CheckRecoveryAsync();
                _timer.Start();
                _clockTimer.Start();
                AskShortcutOnce();
            };

            try
            {
                bool created;
                _quitEvent = new EventWaitHandle(false, EventResetMode.ManualReset, InstanceLock.MainQuitEventName(_appDir), out created);
                if (!created) _quitEvent.Reset();
            }
            catch { }

            try
            {
                bool created;
                _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, InstanceLock.MainShowEventName(_dataDir), out created);
                if (!created) _showEvent.Reset();
            }
            catch { }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (_quitEvent != null && _quitWait == null)
            {
                try
                {
                    _quitWait = ThreadPool.RegisterWaitForSingleObject(_quitEvent, (state, timedOut) =>
                    {
                        if (!IsDisposed && IsHandleCreated)
                            try { BeginInvoke((Action)CloseSilently); } catch { }
                    }, null, -1, true);
                }
                catch { }
            }
            if (_showEvent != null && _showWait == null)
            {
                try
                {
                    _showWait = ThreadPool.RegisterWaitForSingleObject(_showEvent, (state, timedOut) =>
                    {
                        if (!IsDisposed && IsHandleCreated)
                            try { BeginInvoke((Action)ShowMainWindow); } catch { }
                    }, null, -1, false);
                }
                catch { }
            }
        }

        /// <summary>Đóng UI êm khi bộ cài hoặc bộ gỡ yêu cầu (không hiện hộp thoại hỏi, không dừng LiveEngine).</summary>
        public void CloseSilently()
        {
            if (IsDisposed) return;
            _forceQuit = true;
            _closingConfirmed = true;
            Close();
        }

        void HideMainWindow()
        {
            if (IsDisposed) return;
            _mainHiddenByUser = true;
            _clockTimer.Stop();
            Hide();
        }

        /// <summary>Hiện lại màn chính khi đã ẩn do còn pop-up mở.</summary>
        public void ShowMainWindow()
        {
            if (IsDisposed) return;
            _mainHiddenByUser = false;
            if (!Visible) Show();
            if (IsHandleCreated)
            {
                if (WindowState == FormWindowState.Minimized)
                    Native.ShowWindow(Handle, Native.SW_RESTORE);
                else
                    Native.ShowWindow(Handle, Native.SW_SHOW);
                Native.SetForegroundWindow(Handle);
            }
            Activate();
            UpdateVnClock();
            _clockTimer.Start();
            RefreshAllAsync();
        }

        void UpdateVnClock()
        {
            if (!Visible && IsHandleCreated) return;
            var txt = "Giờ VN (UTC+7): " + VnClock.FormatLiveClock();
            if (_clockLabel.Text != txt) _clockLabel.Text = txt;
        }

        public int OpenPopupCount
        {
            get { return _popups.Values.Count(f => f != null && !f.IsDisposed); }
        }

        public void RefreshAllAsync()
        {
            bool hasOpenPopups = OpenPopupCount > 0;
            bool mainVisible = Visible && WindowState != FormWindowState.Minimized;
            if (_initialScanDone && !mainVisible && !hasOpenPopups)
            {
                if ((++_minimizedTick % 3) != 0) return;
            }

            if (Interlocked.CompareExchange(ref _scanning, 1, 0) != 0) return;
            Task.Run(() =>
            {
                List<string> missing = null;
                List<StreamEntry> entries = null;
                try
                {
                    missing = StreamProvisioner.MissingBinaries(_appDir);
                    entries = StreamRepository.Scan(_appDir, _dataDir);
                }
                catch
                {
                    missing = new List<string>();
                    entries = new List<StreamEntry>();
                }
                finally
                {
                    Interlocked.Exchange(ref _scanning, 0);
                }

                try
                {
                    if (!IsDisposed && IsHandleCreated)
                        BeginInvoke((Action)(() => ApplyScanResult(missing, entries)));
                }
                catch { }
            });
        }

        void ApplyScanResult(List<string> missing, List<StreamEntry> entries)
        {
            if (IsDisposed) return;
            _initialScanDone = true;
            _lastEntries = entries;

            var byDir = new Dictionary<string, StreamEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in entries) byDir[e.Paths.Dir] = e;

            // Cập nhật mọi pop-up đang mở (kể cả khi thu nhỏ trên Taskbar để cập nhật tiêu đề và chấm màu icon).
            foreach (var kv in _popups.ToArray())
            {
                var pf = kv.Value;
                if (pf == null || pf.IsDisposed) { _popups.Remove(kv.Key); continue; }
                StreamEntry match;
                if (byDir.TryGetValue(kv.Key, out match))
                    pf.ApplySnapshot(match);
            }

            // Đảm bảo mọi luồng đang chạy/chờ lịch đều luôn có pop-up trên Taskbar (không bao giờ mất hút cả pop-up lẫn taskbar).
            EnsureActiveStreamPopups(entries);

            if (!Visible || WindowState == FormWindowState.Minimized) return;

            bool needLayout = false;
            bool binVis = missing.Count > 0;
            if (_binBanner.Visible != binVis) { _binBanner.Visible = binVis; needLayout = true; }
            if (binVis)
            {
                var bt = "Thiếu file trong thư mục chương trình: " + string.Join(", ", missing.ToArray()) + ". Hãy chạy lại bộ cài để sửa.";
                if (_binText.Text != bt) _binText.Text = bt;
            }

            int prevRows = _table.Height;
            _table.Update(entries);
            if (_table.Height != prevRows) needLayout = true;

            int live = 0, waiting = 0, stopped = 0, problem = 0;
            foreach (var e in entries)
            {
                if (e.Config == null) { problem++; continue; }
                var st = Theme.Resolve(e.Status, e.Config, e.EngineAlive).State;
                if (st == StreamStates.Live) live++;
                else if (st == StreamStates.Waiting) waiting++;
                else if (st == StreamStates.Stopped) stopped++;
                else problem++;
            }
            var parts = new List<string> { entries.Count + " luồng", live + " đang phát" };
            if (waiting > 0) parts.Add(waiting + " chờ lịch");
            if (problem > 0) parts.Add(problem + " cần chú ý");
            parts.Add(stopped + " đã dừng");
            var sumText = string.Join(" · ", parts.ToArray());
            if (_summary.Text != sumText) _summary.Text = sumText;
            if (needLayout) _page.PerformLayout();
        }

        static bool IsEntryActive(StreamEntry e)
        {
            return e != null && (e.EngineAlive || (e.Config != null && e.Config.RunMode != RunModes.Stopped));
        }

        void EnsureActiveStreamPopups(List<StreamEntry> entries)
        {
            if (IsDisposed || _exiting || entries == null) return;
            foreach (var e in entries)
            {
                if (!IsEntryActive(e) || e.Config == null) continue;
                StreamPopupForm existing;
                if (_popups.TryGetValue(e.Paths.Dir, out existing) && existing != null && !existing.IsDisposed)
                    continue;
                if (OpenPopupCount >= MaxPopups) break;
                var pf = CreateAndShowPopup(e.Paths, e.Config, -1, false, true);
                pf.ApplySnapshot(e);
            }
        }

        StreamPopupForm CreateAndShowPopup(StreamPaths p, StreamConfig cfg, int detailsPage, bool activate, bool honorSavedMinimized = false)
        {
            var pf = new StreamPopupForm(p, cfg, detailsPage, RefreshAllAsync, ShowMainWindow, activate, honorSavedMinimized);
            var key = p.Dir;
            pf.FormClosed += (s, e) => OnPopupClosed(key);
            _popups[key] = pf;
            pf.Show();
            if (activate) pf.Activate();
            return pf;
        }

        void OnPopupClosed(string key)
        {
            _popups.Remove(key);
            if (!_exiting && _mainHiddenByUser && OpenPopupCount == 0 && !IsDisposed)
            {
                var entries = StreamRepository.Scan(_appDir, _dataDir);
                EnsureActiveStreamPopups(entries);
                if (OpenPopupCount == 0)
                {
                    _forceQuit = true;
                    _closingConfirmed = true;
                    Close();
                }
            }
        }

        public StreamPopupForm OpenPopup(StreamPaths p, int detailsPage = -1)
        {
            StreamPopupForm existing;
            if (_popups.TryGetValue(p.Dir, out existing) && existing != null && !existing.IsDisposed)
            {
                existing.RestoreWindow();
                if (detailsPage >= 0) existing.OpenDetails(detailsPage);
                return existing;
            }

            if (OpenPopupCount >= MaxPopups)
            {
                FluentDialog.Info(this, "Đã mở tối đa " + MaxPopups + " pop-up",
                    "Để giữ giao diện nhẹ, mỗi lần chỉ mở tối đa " + MaxPopups + " cửa sổ pop-up nhỏ. Hãy đóng hoặc dùng bảng ở màn chính.");
                return null;
            }

            var cfg = StreamConfig.Load(p);
            if (cfg == null)
            {
                FluentDialog.Error(this, "Không mở được luồng", "Không đọc được config.json của luồng \"" + p.Name + "\".");
                return null;
            }

            return CreateAndShowPopup(p, cfg, detailsPage, true);
        }

        public void OpenAllPopups()
        {
            var entries = _lastEntries.Count > 0 ? _lastEntries : StreamRepository.Scan(_appDir, _dataDir);
            int opened = 0;
            bool hitLimit = false;
            foreach (var e in entries)
            {
                if (e.Config == null) continue;
                StreamPopupForm existing;
                if (_popups.TryGetValue(e.Paths.Dir, out existing) && existing != null && !existing.IsDisposed)
                {
                    existing.RestoreWindow();
                    opened++;
                    continue;
                }
                if (OpenPopupCount >= MaxPopups) { hitLimit = true; break; }
                CreateAndShowPopup(e.Paths, e.Config, -1, false);
                opened++;
            }
            if (opened == 0)
                FluentDialog.Info(this, "Chưa có luồng nào", "Bấm \"+ Thêm luồng\" để tạo luồng đầu tiên.");
            else if (hitLimit)
                FluentDialog.Info(this, "Đã mở tối đa " + MaxPopups + " pop-up", "Đã mở " + MaxPopups + " cửa sổ pop-up đầu tiên theo giới hạn.");
        }

        public void TilePopups()
        {
            var list = new List<StreamPopupForm>();
            foreach (var kv in _popups.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase))
            {
                var pf = kv.Value;
                if (pf == null || pf.IsDisposed) continue;
                if (!pf.Visible || pf.WindowState == FormWindowState.Minimized) pf.RestoreWindow();
                list.Add(pf);
            }
            if (list.Count == 0) return;

            var wa = Screen.FromControl(this).WorkingArea;
            int w = list[0].Width;
            int h = list[0].Height;
            int cols = Math.Max(1, wa.Width / (w + 6));
            int rows = Math.Max(1, wa.Height / (h + 6));
            for (int i = 0; i < list.Count; i++)
            {
                int slot = i % (cols * rows);
                int layer = i / (cols * rows);
                int x = wa.Left + (slot % cols) * (w + 6) + layer * 18;
                int y = wa.Top + (slot / cols) * (h + 6) + layer * 18;
                list[i].Location = new Point(x, y);
                list[i].SavePlacementNow();
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_forceQuit && !_closingConfirmed && (e.CloseReason == CloseReason.UserClosing || e.CloseReason == CloseReason.None))
            {
                var entries = _initialScanDone ? _lastEntries : StreamRepository.Scan(_appDir, _dataDir);
                EnsureActiveStreamPopups(entries);
                if (OpenPopupCount > 0)
                {
                    e.Cancel = true;
                    HideMainWindow();
                    return;
                }
                _closingConfirmed = true;
            }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _exiting = true;
            _timer.Stop();
            _clockTimer.Stop();
            foreach (var pf in _popups.Values.ToArray())
            {
                if (pf == null || pf.IsDisposed) continue;
                pf.ForceCloseWithoutStopping = true;
                try { pf.Close(); pf.Dispose(); } catch { }
            }
            _popups.Clear();
            base.OnFormClosed(e);
            var h = ExitRequested;
            if (h != null) h(this, EventArgs.Empty);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_quitWait != null) { try { _quitWait.Unregister(null); } catch { } _quitWait = null; }
                if (_quitEvent != null) { try { _quitEvent.Dispose(); } catch { } _quitEvent = null; }
                if (_showWait != null) { try { _showWait.Unregister(null); } catch { } _showWait = null; }
                if (_showEvent != null) { try { _showEvent.Dispose(); } catch { } _showEvent = null; }
                if (_appIcon != null) { try { _appIcon.Dispose(); } catch { } _appIcon = null; }
                _timer.Dispose();
                _clockTimer.Dispose();
            }
            base.Dispose(disposing);
        }

        void AskShortcutOnce()
        {
            var s = RootSettings.Load(_dataDir);
            if (s.ShortcutAsked) return;
            s.ShortcutAsked = true;
            try { s.Save(_dataDir); } catch { return; }
            var exe = Application.ExecutablePath;
            if (Shortcuts.PointsTo(Shortcuts.DesktopPath, exe)) return;
            if (!FluentDialog.Confirm(this, "Tạo shortcut trên Desktop?",
                "Để mở nhanh Youtube Live Tool. Đổi lại được trong Cài đặt chung.", null, "Tạo shortcut", false)) return;
            try { Shortcuts.Create(Shortcuts.DesktopPath, exe); }
            catch (Exception ex) { FluentDialog.Error(this, "Không tạo được shortcut", ex.Message); }
        }

        void CheckRecoveryAsync()
        {
            Task.Run(() =>
            {
                bool on = false;
                try { on = ServiceManager.IsInstalled(_dataDir) || Recovery.IsEnabled(_dataDir); } catch { }
                try
                {
                    if (!IsDisposed && IsHandleCreated)
                    {
                        BeginInvoke((Action)(() =>
                        {
                            if (!IsDisposed && _recoveryBanner.Visible != !on)
                            {
                                _recoveryBanner.Visible = !on;
                                _page.PerformLayout();
                            }
                        }));
                    }
                }
                catch { }
            });
        }

        void EnableRecovery()
        {
            try
            {
                Recovery.Enable(_appDir, _dataDir);
                CheckRecoveryAsync();
                FluentDialog.Info(this, "Đã bật tự phục hồi", "Kiểm tra mỗi 2 phút và khi đăng nhập Windows (qua LiveWatchdog).");
            }
            catch (Exception ex) { FluentDialog.Error(this, "Không bật được tự phục hồi", ex.Message); }
        }

        void AddStream()
        {
            var missing = StreamProvisioner.MissingBinaries(_appDir);
            if (missing.Count > 0)
            {
                FluentDialog.Error(this, "Thiếu file chương trình", "Thư mục app thiếu: " + string.Join(", ", missing.ToArray()));
                return;
            }
            StreamPaths created = null;
            try
            {
                using (var w = new AddStreamDialog(_appDir, _dataDir))
                    if (w.ShowDialog(this) == DialogResult.OK) created = w.CreatedStream;
            }
            catch (Exception ex) { FluentDialog.Error(this, "Không thêm được luồng", ex.Message); }
            if (created != null)
            {
                bool startedBySvc = false;
                if (ServiceManager.IsRunning(_dataDir) && InstanceLock.SignalWatchdogWake(_dataDir))
                {
                    for (int i = 0; i < 40; i++)
                    {
                        if (ProcessUtil.IsEngineRunning(created)) { startedBySvc = true; break; }
                        Thread.Sleep(100);
                    }
                }
                if (!startedBySvc)
                {
                    string err;
                    if (!ProcessUtil.StartEngine(created, out err)) FluentDialog.Error(this, "Không khởi động được luồng", err);
                }
                OpenPopup(created);
            }
            RefreshAllAsync();
        }

        void DeleteStream(StreamEntry e)
        {
            var fresh = StreamRepository.Load(e.Paths);
            if (fresh.Config != null && (fresh.Config.RunMode != RunModes.Stopped || fresh.EngineAlive))
            {
                FluentDialog.Info(this, "Chưa thể xoá", "Luồng vẫn đang chạy. Mở cửa sổ pop-up và bấm Dừng trước.");
                return;
            }
            int count; long bytes;
            StreamRemover.Summarize(e.Paths, out count, out bytes);
            var name = fresh.Config != null && !string.IsNullOrEmpty(fresh.Config.Name) ? fresh.Config.Name : e.Paths.Name;
            if (!FluentDialog.Confirm(this, "Xoá luồng \"" + name + "\"?",
                "Xoá vĩnh viễn cả thư mục: " + count + " video (" + ProcessUtil.FormatSize(bytes) + "), stream key, cấu hình, lịch và log.",
                "Không thể khôi phục.", "Xoá vĩnh viễn", true)) return;

            StreamPopupForm openPf;
            if (_popups.TryGetValue(e.Paths.Dir, out openPf) && openPf != null && !openPf.IsDisposed)
            {
                openPf.ForceCloseWithoutStopping = true;
                openPf.Close();
            }

            try
            {
                List<string> left = null;
                bool cancelled;
                var err = ProgressDialog.Run(this, "Đang xoá luồng", (dlg, ct) =>
                {
                    dlg.Report("Đang xoá " + name + "...", -1);
                    left = StreamRemover.Delete(e.Paths);
                }, out cancelled, false);
                if (err != null) throw err;
                if (left != null && left.Count > 0)
                    FluentDialog.Error(this, "Xoá dở", "Không xoá được " + left.Count + " file (đang được chương trình khác mở):\n" +
                        string.Join("\n", left.Take(6).ToArray()) + (left.Count > 6 ? "\n..." : "") + "\n\nĐóng chương trình đó rồi bấm Xoá lần nữa.");
            }
            catch (Exception ex) { FluentDialog.Error(this, "Không xoá được luồng", ex.Message); }
            RefreshAllAsync();
        }

        internal StreamTable TableControl { get { return _table; } }

        void RenameStreamFromMain(StreamEntry e)
        {
            if (e == null || e.Paths == null) return;
            StreamPopupForm openPf;
            if (_popups.TryGetValue(e.Paths.Dir, out openPf) && openPf != null && !openPf.IsDisposed)
            {
                openPf.PromptRename(this);
                return;
            }
            var cfg = StreamConfig.Load(e.Paths);
            var cur = cfg != null && !string.IsNullOrEmpty(cfg.Name) ? cfg.Name : e.Paths.Name;
            var next = FluentDialog.Prompt(this, "Đổi tên luồng",
                "Chỉ đổi tên hiển thị của luồng (giữ nguyên thư mục, không làm gián đoạn luồng đang phát).",
                cur,
                val => StreamProvisioner.ValidateDisplayName(_appDir, _dataDir, e.Paths.Dir, val),
                "Lưu tên");
            if (next == null || string.Equals(next, cur, StringComparison.Ordinal)) return;
            string err;
            if (!StreamProvisioner.RenameStreamDisplayName(e.Paths, next, out err))
                FluentDialog.Error(this, "Không đổi được tên luồng", err);
            RefreshAllAsync();
        }

        void OpenSettings()
        {
            using (var f = new GlobalSettingsForm(_appDir, _dataDir)) f.ShowDialog(this);
            CheckRecoveryAsync();
            RefreshAllAsync();
        }
    }

    /// <summary>
    /// Vòng đời ứng dụng tách biệt: không gắn base.MainForm để khi người dùng đóng/ẩn MainForm,
    /// các pop-up luồng vẫn chạy ổn định trên Taskbar và chỉ thoát tiến trình UI khi thực sự ExitRequested.
    /// </summary>
    public sealed class LiveToolAppContext : ApplicationContext
    {
        public MainForm MainFormWindow { get; private set; }

        public LiveToolAppContext(string appDir, string dataDir)
        {
            MainFormWindow = new MainForm(appDir, dataDir);
            MainFormWindow.ExitRequested += (s, e) => ExitThread();
            MainFormWindow.Show();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && MainFormWindow != null && !MainFormWindow.IsDisposed)
            {
                try { MainFormWindow.Dispose(); } catch { }
            }
            base.Dispose(disposing);
        }
    }
}
