using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using LiveTool.Core;

namespace LiveTool.Ui
{
    /// <summary>
    /// Quản lý danh sách video của một luồng: hỗ trợ hoãn thao tác xoá file gốc khi Di chuyển trong hộp thoại Thêm luồng (DeferMove),
    /// kiểm tra bằng ffmpeg.exe (không cần ffprobe), và chuẩn hoá an toàn.
    /// </summary>
    public class VideoListEditor : CardPanel
    {
        public static readonly string[] VideoExtensions = { ".mp4", ".mkv", ".mov", ".flv", ".ts", ".m4v", ".avi", ".webm" };

        struct DeferredMoveItem
        {
            public string SourcePath;
            public string DestFileName;
        }

        readonly StreamPaths _paths;
        readonly StreamConfig _cfg;
        readonly FlatCheck _shuffle;
        bool _loadingShuffle;
        bool _locked;
        readonly FlatListView _list;
        readonly Label _summary;
        readonly FluentButton _add, _drive, _up, _down, _remove, _recheck, _normalize;
        readonly List<DeferredMoveItem> _deferredMoves = new List<DeferredMoveItem>();

        public readonly List<string> PendingDeletes = new List<string>();
        public bool IsLocked { get { return _locked; } }
        /// <summary>Nếu bật (trong hộp thoại Thêm luồng), chế độ Di chuyển sẽ chỉ xoá file gốc khi bấm Tạo luồng thành công.</summary>
        public bool DeferMove { get; set; }
        public event EventHandler Changed;
        public event Action<bool> BusyChanged;

        public VideoListEditor(StreamPaths paths, StreamConfig cfg)
        {
            _paths = paths;
            _cfg = cfg;

            _shuffle = new FlatCheck("Xáo ngẫu nhiên") { Checked = cfg.Shuffle };
            UiKit.Hint(_shuffle, "Có từ 2 video: mỗi vòng phát theo thứ tự ngẫu nhiên khác nhau.\n1 video thì luôn lặp video đó; nhiều video thì phát hết lượt rồi lặp lại, không ngắt kết nối.");
            _shuffle.CheckedChanged += (s, e) => { if (_loadingShuffle || _locked) return; _cfg.Shuffle = _shuffle.Checked; RefreshList(); RaiseChanged(); };

            _add = new FluentButton("+ Thêm video", ButtonKind.Primary);
            _drive = new FluentButton("Google Drive", ButtonKind.Secondary);
            _add.Click += (s, e) => AddFromDialog();
            _drive.Click += (s, e) => AddFromDrive();
            UiKit.Hint(_add, "Chọn file ở bất kỳ thư mục nào, hoặc kéo thả file vào danh sách. Cách đưa file vào (sao chép / liên kết / di chuyển) chỉnh trong Cài đặt chung.");
            UiKit.Hint(_drive, "Dán link file hoặc thư mục Google Drive để tải về. Cần kết nối Drive trong Cài đặt chung.");

            var top = new Panel { Height = 28, BackColor = Theme.Card };
            var right = UiKit.ButtonRow(true, _add, _drive);
            top.Controls.Add(_shuffle);
            top.Controls.Add(right);
            top.Layout += (s, e) =>
            {
                _shuffle.Location = new Point(0, (top.Height - _shuffle.Height) / 2);
                right.Location = new Point(top.Width - right.Width, 0);
            };
            Add(top);

            _list = new FlatListView { MultiSelect = false, AllowDrop = true, ShowItemToolTips = true };
            _list.Columns.Add("#", 32);
            _list.Columns.Add("Tên file", 230);
            _list.Columns.Add("Thông số", 260);
            _list.Columns.Add("Kiểm tra", 200);
            _list.SelectedIndexChanged += (s, e) => UpdateButtons();
            _list.Resize += (s, e) => FitColumns();
            _list.DragEnter += OnDragEnter;
            _list.DragOver += OnDragOver;
            _list.DragDrop += OnDragDrop;
            _list.ItemDrag += (s, e) => { if (!_locked) _list.DoDragDrop(e.Item, DragDropEffects.Move); };
            Add(new Frame(_list, 200));

            _up = new FluentButton("Lên", ButtonKind.Secondary);
            _down = new FluentButton("Xuống", ButtonKind.Secondary);
            _remove = new FluentButton("Bỏ", ButtonKind.Secondary);
            _recheck = new FluentButton("Kiểm tra lại", ButtonKind.Secondary);
            _normalize = new FluentButton("Chuẩn hoá", ButtonKind.Secondary);
            UiKit.Hint(_up, "Đưa video lên trên (hoặc kéo thả trong danh sách).");
            UiKit.Hint(_down, "Đưa video xuống dưới.");
            UiKit.Hint(_remove, "Bỏ video khỏi luồng.");
            UiKit.Hint(_recheck, "Đọc lại thông số mọi video bằng ffmpeg.");
            UiKit.Hint(_normalize, "Chuyển mã một lần các video chưa đạt (H.264 High, keyframe 2 giây, bt709/tv, timescale 90k, AAC 192k cùng thông số). Sau đó luồng chỉ copy, CPU rất thấp.");
            _up.Click += (s, e) => MoveSelected(-1);
            _down.Click += (s, e) => MoveSelected(1);
            _remove.Click += (s, e) => RemoveSelected();
            _recheck.Click += (s, e) => ProbeAll(_cfg.Videos.ToList());
            _normalize.Click += (s, e) => NormalizeBad();
            _summary = UiKit.Text("", Theme.Small, Theme.SubText);
            UiKit.Hint(_summary, "Rê chuột lên từng video để xem chi tiết lưu ý.");
            var actionRow = UiKit.ButtonRow(false, _up, _down, _remove, _recheck, _normalize, _summary);
            actionRow.WrapContents = true;
            foreach (var b in new Control[] { _up, _down, _remove, _recheck, _normalize })
                b.Margin = new Padding(0, 0, 8, 4);
            _summary.Margin = new Padding(6, 7, 0, 4);
            Add(actionRow);

            RefreshList();
        }

        public void SetLocked(bool locked)
        {
            _locked = locked;
            UpdateButtons();
        }

        void FitColumns()
        {
            int w = _list.ClientSize.Width - _list.Columns[0].Width - 4;
            if (w < 300) return;
            _list.Columns[1].Width = (int)(w * 0.30);
            _list.Columns[2].Width = (int)(w * 0.38);
            _list.Columns[3].Width = w - _list.Columns[1].Width - _list.Columns[2].Width;
        }

        void RaiseChanged()
        {
            var h = Changed;
            if (h != null) h(this, EventArgs.Empty);
        }

        public void RefreshList()
        {
            _list.BeginUpdate();
            _list.Items.Clear();
            for (int i = 0; i < _cfg.Videos.Count; i++)
            {
                var v = _cfg.Videos[i];
                var it = new ListViewItem(new[] {
                    (i + 1).ToString(),
                    v.File,
                    string.IsNullOrEmpty(v.Info) ? "(chưa kiểm tra)" : v.Info,
                    string.IsNullOrEmpty(v.Info) ? "" : v.IssueCount == 0 ? "✓ Tốt" : (v.Critical ? "✕ " : "⚠ ") + (v.IssueCount > 1 ? v.IssueCount + " lưu ý: " : "") + v.FirstIssue });
                it.ForeColor = v.Critical ? Theme.Danger : v.IssueCount > 0 ? Theme.Yellow : Theme.Text;
                it.Tag = v;
                if (!string.IsNullOrEmpty(v.Issues)) it.ToolTipText = "• " + v.Issues.Replace("\n", "\n• ");
                _list.Items.Add(it);
            }
            _list.EndUpdate();
            UpdateButtons();
            int bad = _cfg.ActiveVideos().Count(v => !v.Ok);
            double total = _cfg.ActiveVideos().Sum(v => v.DurationSec);
            var parts = new List<string> { _cfg.Videos.Count + " video" };
            if (total > 0) parts.Add(ProcessUtil.FormatDuration(TimeSpan.FromSeconds(total)) + "/vòng");

            _loadingShuffle = true;
            _shuffle.Enabled = !_locked && _cfg.Videos.Count >= 2;
            _shuffle.Checked = _cfg.Shuffle && _cfg.Videos.Count >= 2;
            _loadingShuffle = false;
            if (bad > 0) parts.Add(bad + " có lưu ý");
            _summary.Text = string.Join(" · ", parts.ToArray());
            _normalize.Text = bad > 0 ? "Chuẩn hoá (" + bad + ")" : "Chuẩn hoá";
            _normalize.Width = Math.Max(90, TextRenderer.MeasureText(_normalize.Text, _normalize.Font).Width + 22);
            _summary.ForeColor = _cfg.ActiveVideos().Any(x => x.Critical) ? Theme.Danger : bad > 0 ? Theme.Yellow : Theme.SubText;
        }

        void UpdateButtons()
        {
            bool canEdit = !_locked;
            int idx = _list.SelectedIndices.Count > 0 ? _list.SelectedIndices[0] : -1;
            _add.Enabled = canEdit;
            _drive.Enabled = canEdit;
            _recheck.Enabled = canEdit;
            _up.Enabled = canEdit && idx > 0;
            _down.Enabled = canEdit && idx >= 0 && idx < _cfg.Videos.Count - 1;
            _remove.Enabled = canEdit && idx >= 0;
            _normalize.Enabled = canEdit && _cfg.Videos.Any(v => !string.IsNullOrEmpty(v.Info) && !v.Ok);
            _shuffle.Enabled = canEdit && _cfg.Videos.Count >= 2;
            _list.AllowDrop = canEdit;
        }

        void MoveSelected(int delta)
        {
            if (_locked || _list.SelectedIndices.Count == 0) return;
            int i = _list.SelectedIndices[0], j = i + delta;
            if (j < 0 || j >= _cfg.Videos.Count) return;
            var tmp = _cfg.Videos[i]; _cfg.Videos[i] = _cfg.Videos[j]; _cfg.Videos[j] = tmp;
            RefreshList();
            _list.Items[j].Selected = true;
            _list.Items[j].EnsureVisible();
            RaiseChanged();
        }

        void RemoveSelected()
        {
            if (_locked || _list.SelectedIndices.Count == 0) return;
            var v = _cfg.Videos[_list.SelectedIndices[0]];
            string im = RootSettings.Load(_paths.DataDir).ImportMethod;
            string note = (im == "move" && !DeferMove)
                ? "Bản trong thư mục luồng sẽ bị xoá vĩnh viễn (nếu thêm bằng chế độ Di chuyển, không còn bản gốc bên ngoài)."
                : "Bản trong thư mục luồng sẽ bị xoá; file gốc ở thư mục khác (nếu thêm bằng Sao chép / Liên kết cứng) vẫn còn.";
            if (!FluentDialog.Confirm(FindForm(), "Bỏ video khỏi luồng?",
                "Bỏ \"" + v.File + "\" khỏi danh sách phát.",
                note,
                "Bỏ khỏi luồng", true)) return;
            _cfg.Videos.Remove(v);
            _deferredMoves.RemoveAll(m => string.Equals(m.DestFileName, v.File, StringComparison.OrdinalIgnoreCase));
            PendingDeletes.Add(v.File);
            RefreshList();
            RaiseChanged();
        }

        public void CommitDeletes()
        {
            foreach (var f in PendingDeletes.ToArray())
            {
                if (_cfg.Videos.Any(v => string.Equals(v.File, f, StringComparison.OrdinalIgnoreCase))) { PendingDeletes.Remove(f); continue; }
                try { var p = _paths.VideoPath(f); if (File.Exists(p)) File.Delete(p); PendingDeletes.Remove(f); }
                catch { }
            }
        }

        /// <summary>Xoá file gốc cho các video nhập bằng chế độ Di chuyển sau khi Tạo luồng thành công.</summary>
        public void CommitDeferredMoves()
        {
            foreach (var m in _deferredMoves)
            {
                if (!_cfg.Videos.Any(v => string.Equals(v.File, m.DestFileName, StringComparison.OrdinalIgnoreCase))) continue;
                try { if (File.Exists(m.SourcePath)) File.Delete(m.SourcePath); } catch { }
            }
            _deferredMoves.Clear();
        }

        public int DeferredMoveCount { get { return _deferredMoves.Count; } }

        void AddFromDialog()
        {
            if (_locked) return;
            using (var ofd = new OpenFileDialog
            {
                Title = "Chọn video để đưa vào luồng",
                Multiselect = true,
                Filter = "Video (*.mp4;*.mkv;*.mov;*.flv;*.ts;*.m4v;*.avi;*.webm)|*.mp4;*.mkv;*.mov;*.flv;*.ts;*.m4v;*.avi;*.webm|Tất cả (*.*)|*.*"
            })
            {
                if (ofd.ShowDialog(FindForm()) != DialogResult.OK) return;
                ImportFiles(ofd.FileNames);
            }
        }

        public void ImportFiles(string[] files)
        {
            if (_locked) return;
            var im = RootSettings.Load(_paths.DataDir).ImportMethod;
            var method = im == "auto" ? ImportMethod.Auto : im == "move" ? ImportMethod.Move : ImportMethod.Copy;
            if (method == ImportMethod.Move && !FluentDialog.Confirm(FindForm(), "Di chuyển file?",
                DeferMove
                    ? "Các file đã chọn sẽ được chuyển vào thư mục luồng sau khi bạn bấm Tạo luồng (Huỷ thì file gốc vẫn còn)."
                    : "Các file đã chọn sẽ được chuyển hẳn vào thư mục của luồng và không còn ở vị trí cũ.",
                null, "Di chuyển", false)) return;

            var importMethod = (DeferMove && method == ImportMethod.Move) ? ImportMethod.Auto : method;
            var added = new List<VideoItem>();
            bool cancelled;
            var err = ProgressDialog.Run(FindForm(), "Đưa video vào luồng", (dlg, ct) =>
            {
                for (int i = 0; i < files.Length; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var src = files[i];
                    var label = "(" + (i + 1) + "/" + files.Length + ") " + Path.GetFileName(src);
                    dlg.Report(label, 0);
                    string used;
                    var name = VideoImporter.Import(src, _paths.VideosDir, importMethod, pct => dlg.Report(null, pct), ct, out used);
                    if (DeferMove && method == ImportMethod.Move)
                        _deferredMoves.Add(new DeferredMoveItem { SourcePath = src, DestFileName = name });
                    added.Add(new VideoItem { File = name });
                }
                ProbeItems(dlg, added, ct);
            }, out cancelled);
            foreach (var v in added) _cfg.Videos.Add(v);
            RefreshList();
            if (added.Count > 0) RaiseChanged();
            if (err != null && !(err is OperationCanceledException))
                FluentDialog.Error(FindForm(), "Không đưa được video vào luồng", err.Message);
        }

        void ProbeItems(ProgressDialog dlg, List<VideoItem> items, CancellationToken ct)
        {
            bool playlist = true;
            var first = _cfg.Videos.Count > 0 ? _cfg.Videos[0] : (items.Count > 0 ? items[0] : null);
            ProbeResult reference = null;
            if (playlist && first != null)
            {
                dlg.Report("Kiểm tra " + first.File + "...", -1);
                reference = MediaProbe.Probe(_paths.FfmpegExe, _paths.VideoPath(first.File), null);
                if (items.Contains(first)) Apply(first, reference);
            }
            foreach (var v in items)
            {
                ct.ThrowIfCancellationRequested();
                if (reference != null && v == first) continue;
                dlg.Report("Kiểm tra " + v.File + "...", -1);
                Apply(v, MediaProbe.Probe(_paths.FfmpegExe, _paths.VideoPath(v.File), playlist ? reference : null));
            }
        }

        static void Apply(VideoItem v, ProbeResult r)
        {
            v.Info = r.Summary;
            v.DurationSec = r.DurationSec;
            v.Ok = r.Ok;
            v.Critical = r.Critical || !r.Readable;
            v.Issues = r.Readable ? string.Join("\n", r.Issues.ToArray()) : "Không đọc được file: " + r.Error;
        }

        public void ProbeAll(List<VideoItem> items)
        {
            if (_locked || items.Count == 0) return;
            bool cancelled;
            var err = ProgressDialog.Run(FindForm(), "Kiểm tra video", (dlg, ct) =>
            {
                ProbeResult reference = null;
                bool playlist = true;
                for (int i = 0; i < items.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    dlg.Report("(" + (i + 1) + "/" + items.Count + ") " + items[i].File, (i * 100) / items.Count);
                    var r = MediaProbe.Probe(_paths.FfmpegExe, _paths.VideoPath(items[i].File), playlist && i > 0 ? reference : null);
                    if (i == 0) reference = r;
                    Apply(items[i], r);
                }
            }, out cancelled);
            RefreshList();
            RaiseChanged();
            if (err != null && !(err is OperationCanceledException)) FluentDialog.Error(FindForm(), "Kiểm tra lỗi", err.Message);
        }

        void NormalizeBad()
        {
            if (_locked) return;
            if (ProcessUtil.IsEngineRunning(_paths))
            {
                FluentDialog.Info(FindForm(), "Luồng đang chạy", "Hãy dừng luồng trước khi chuẩn hoá video để tránh xung đột file đang phát.");
                return;
            }
            int w, h, sampleRate;
            double fps;
            List<VideoItem> targets;
            var prevCursor = Cursor;
            Cursor = Cursors.WaitCursor;
            try
            {
                targets = Normalizer.SelectPlaylistTargets(
                    _cfg.Videos,
                    v => MediaProbe.Probe(_paths.FfmpegExe, _paths.VideoPath(v.File), null),
                    out w, out h, out fps, out sampleRate);
            }
            finally
            {
                Cursor = prevCursor;
            }
            if (targets.Count == 0) return;

            if (!FluentDialog.Confirm(FindForm(), "Chuẩn hoá " + targets.Count + " video?",
                "Chuyển mã một lần (ưu tiên thấp, H.264 High + AAC " + (sampleRate / 1000.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " kHz 192k), có thể mất vài phút mỗi video.",
                null,
                "Chuẩn hoá", false)) return;

            var errors = new List<string>();
            bool cancelled = false;
            Exception err = null;
            var bc = BusyChanged;
            if (bc != null) bc(true);
            try
            {
                err = ProgressDialog.Run(FindForm(), "Chuẩn hoá video", (dlg, ct) =>
                {
                    for (int i = 0; i < targets.Count; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        var v = targets[i];
                        var label = "(" + (i + 1) + "/" + targets.Count + ") " + v.File;
                        dlg.Report(label, 0);
                        string e1;
                        var outPath = Normalizer.Run(_paths.FfmpegExe, _paths.VideoPath(v.File), w, h, fps, sampleRate, pct => dlg.Report(label + " · " + pct + "%", pct), ct, out e1);
                        if (outPath == null) { if (!ct.IsCancellationRequested) errors.Add(v.File + ": " + e1); continue; }
                        v.File = Path.GetFileName(outPath);
                        var r = MediaProbe.Probe(_paths.FfmpegExe, outPath, null);
                        Apply(v, r);
                    }
                }, out cancelled);
            }
            finally
            {
                if (bc != null) bc(false);
            }
            RefreshList();
            RaiseChanged();
            if (errors.Count > 0) FluentDialog.Error(FindForm(), "Một số video chưa chuẩn hoá được", string.Join("\n", errors.ToArray()));
            else if (err != null && !(err is OperationCanceledException)) FluentDialog.Error(FindForm(), "Chuẩn hoá lỗi", err.Message);
            if (!cancelled && errors.Count == 0) ProbeAll(_cfg.Videos.ToList());
        }

        void AddFromDrive()
        {
            if (_locked) return;
            var settings = RootSettings.Load(_paths.DataDir);
            if (!settings.GoogleConnected)
            {
                FluentDialog.Info(FindForm(), "Chưa kết nối Google Drive",
                    "Mở Youtube Live Tool (màn chính) → Cài đặt chung → Google Drive để kết nối tài khoản trước, rồi quay lại đây.");
                return;
            }
            string link = null;
            using (var d = new FluentDialog("Thêm từ Google Drive", 520))
            {
                d.Body.Add(UiKit.Subtitle("Thêm từ Google Drive"));
                d.Body.Add(UiKit.Desc("Link file hoặc thư mục (tải mọi video theo thứ tự tên)."));
                var tb = d.Body.Add(UiKit.TextBox("", 460));
                var ok = new FluentButton("Tải về", ButtonKind.Primary) { DialogResult = DialogResult.OK };
                var cancel = new FluentButton("Huỷ", ButtonKind.Secondary) { DialogResult = DialogResult.Cancel };
                d.SetButtons(cancel, ok);
                d.CancelButton = cancel;
                if (d.ShowDialog(FindForm()) != DialogResult.OK) return;
                link = tb.Text.Trim();
            }
            if (string.IsNullOrEmpty(link)) return;

            var added = new List<VideoItem>();
            bool cancelled;
            var err = ProgressDialog.Run(FindForm(), "Tải video từ Google Drive", (dlg, ct) =>
            {
                dlg.Report("Đang đọc link...", -1);
                var drive = new GoogleDrive(settings);
                var files = drive.Resolve(link);
                if (files.Count == 0) throw new Exception("Không tìm thấy file video nào ở link này.");
                for (int i = 0; i < files.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var f = files[i];
                    var name = VideoImporter.UniqueName(_paths.VideosDir, GoogleDrive.SafeFileName(f.Name));
                    var label = "(" + (i + 1) + "/" + files.Count + ") " + f.Name;
                    drive.Download(f, _paths.VideoPath(name), (done, total) =>
                        dlg.Report(label + " · " + ProcessUtil.FormatSize(done) + (total > 0 ? " / " + ProcessUtil.FormatSize(total) : ""),
                                   total > 0 ? (int)(done * 100 / total) : -1), ct);
                    added.Add(new VideoItem { File = name });
                }
                ProbeItems(dlg, added, ct);
            }, out cancelled);
            foreach (var v in added) _cfg.Videos.Add(v);
            RefreshList();
            if (added.Count > 0) RaiseChanged();
            if (err != null && !(err is OperationCanceledException))
                FluentDialog.Error(FindForm(), "Tải từ Google Drive lỗi", err.Message);
        }

        void OnDragEnter(object sender, DragEventArgs e)
        {
            if (_locked) { e.Effect = DragDropEffects.None; return; }
            if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy;
            else if (e.Data.GetDataPresent(typeof(ListViewItem))) e.Effect = DragDropEffects.Move;
        }

        void OnDragOver(object sender, DragEventArgs e)
        {
            OnDragEnter(sender, e);
        }

        void OnDragDrop(object sender, DragEventArgs e)
        {
            if (_locked) return;
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                var files = ((string[])e.Data.GetData(DataFormats.FileDrop))
                    .Where(f => File.Exists(f) && VideoExtensions.Contains(Path.GetExtension(f).ToLowerInvariant())).ToArray();
                if (files.Length > 0) BeginInvoke((Action)(() => ImportFiles(files)));
                return;
            }
            var item = e.Data.GetData(typeof(ListViewItem)) as ListViewItem;
            if (item == null) return;
            var pt = _list.PointToClient(new Point(e.X, e.Y));
            var target = _list.GetItemAt(pt.X, pt.Y);
            int from = item.Index;
            int to = target == null ? _cfg.Videos.Count - 1 : target.Index;
            if (from == to || from < 0) return;
            var v = _cfg.Videos[from];
            _cfg.Videos.RemoveAt(from);
            _cfg.Videos.Insert(to, v);
            RefreshList();
            _list.Items[to].Selected = true;
            RaiseChanged();
        }
    }
}
