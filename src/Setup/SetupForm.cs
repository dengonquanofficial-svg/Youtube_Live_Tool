using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using LiveTool.Core;
using LiveTool.Manager;
using LiveTool.Ui;

namespace LiveTool.Setup
{
    public sealed class SetupForm : Form
    {
        readonly string _appDir;
        readonly InstallConfig _existing;
        readonly LegacyV1Install _legacyV1;
        readonly List<DriveCandidate> _drives;
        readonly List<FlatRadio> _driveRadios = new List<FlatRadio>();
        readonly InputBox _dataDirBox;
        readonly WrapLabel _statusLabel;
        readonly FluentButton _installBtn;
        readonly FlatCheck _chkDesktop, _chkStartMenu, _chkRecovery;
        bool _updatingFromRadio;

        public SetupForm()
        {
            _appDir = InstallConfig.DefaultAppDir;
            _existing = InstallerEngine.DetectExisting(_appDir);
            _legacyV1 = _existing == null ? InstallerEngine.DetectLegacyV1(AppDomain.CurrentDomain.BaseDirectory, _appDir) : null;
            _drives = DriveSelector.GetFixedDrives();

            bool sameVersion = _existing != null &&
                string.Equals(_existing.Version, InstallerEngine.CurrentVersion, StringComparison.OrdinalIgnoreCase);

            Theme.ApplyForm(this);
            if (_existing != null)
                Text = sameVersion ? "Youtube Live Tool " + InstallerEngine.CurrentVersion : "Nâng cấp Youtube Live Tool " + InstallerEngine.CurrentVersion;
            else if (_legacyV1 != null)
                Text = "Nâng cấp Youtube Live Tool " + InstallerEngine.CurrentVersion;
            else
                Text = "Cài đặt Youtube Live Tool " + InstallerEngine.CurrentVersion;

            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(560, 505);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            var footer = new Panel { Dock = DockStyle.Bottom, Height = 56, BackColor = Theme.Card, Padding = new Padding(18, 12, 18, 12) };
            footer.Paint += (s, e) => { using (var p = new Pen(Theme.CardBorder)) e.Graphics.DrawLine(p, 0, 0, footer.Width, 0); };
            string btnText = _existing != null
                ? (sameVersion ? "Cập nhật & mở ngay" : "Nâng cấp ngay")
                : (_legacyV1 != null ? "Nâng cấp ngay" : "Cài đặt và mở ngay");
            _installBtn = new FluentButton(btnText, ButtonKind.Primary);
            _installBtn.Width = Math.Max(175, _installBtn.Width);
            var cancelBtn = new FluentButton("Đóng", ButtonKind.Secondary) { DialogResult = DialogResult.Cancel };
            _installBtn.Click += (s, e) => DoInstall();
            var btns = UiKit.ButtonRow(true, _installBtn, cancelBtn);
            btns.Dock = DockStyle.Right;
            footer.Controls.Add(btns);
            AcceptButton = _installBtn;
            CancelButton = cancelBtn;

            var host = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Window };
            Controls.Add(host);
            Controls.Add(footer);
            Panel scroller;
            var page = UiKit.ScrollPage(host, out scroller);

            if (_existing != null)
            {
                if (sameVersion)
                {
                    page.Add(UiKit.Title("Đã cài sẵn Youtube Live Tool v" + InstallerEngine.CurrentVersion));
                    page.Add(UiKit.Desc("Bộ cài sẽ kiểm tra/cập nhật tệp chương trình và mở ứng dụng ngay. Toàn bộ dữ liệu và các luồng đang phát giữ nguyên 100%, không bị gián đoạn."));
                }
                else
                {
                    page.Add(UiKit.Title("Nâng cấp Youtube Live Tool (v" + _existing.Version + " → v" + InstallerEngine.CurrentVersion + ")"));
                    page.Add(UiKit.Desc("Phát hiện bản cài đặt sẵn (v" + _existing.Version + "). Toàn bộ luồng đang phát không bị ngắt và dữ liệu giữ nguyên 100%."));
                }
            }
            else if (_legacyV1 != null)
            {
                page.Add(UiKit.Title("Nâng cấp từ bản cũ (v" + _legacyV1.VersionHint + ") lên v" + InstallerEngine.CurrentVersion));
                string streamInfo = _legacyV1.StreamCount > 0 ? " (" + _legacyV1.StreamCount + " luồng)" : "";
                page.Add(UiKit.Desc("Phát hiện dữ liệu bản cũ tại \"" + _legacyV1.DataDir + "\"" + streamInfo + ". Giữ nguyên 100% dữ liệu, tự gỡ Watchdog v1 cũ và không ngắt luồng đang phát."));
            }
            else
            {
                page.Add(UiKit.Title("Cài đặt Youtube Live Tool " + InstallerEngine.CurrentVersion));
                page.Add(UiKit.Desc("Cài đặt 1 bước, chạy ổn định lâu dài 24/7 trên Windows 7 SP1+ / Server 2012 R2+."));
            }

            var appCard = page.Add(new CardPanel());
            appCard.Add(UiKit.Body("Thư mục chương trình (cố định):"));
            appCard.Add(UiKit.Desc(_appDir));

            var dataCard = page.Add(new CardPanel());
            dataCard.Add(UiKit.Body("Thư mục dữ liệu (video, cấu hình luồng, nhật ký):"));

            string warn;
            string initialData = _existing != null && !string.IsNullOrWhiteSpace(_existing.DataDir)
                ? _existing.DataDir
                : (_legacyV1 != null && !string.IsNullOrWhiteSpace(_legacyV1.DataDir)
                    ? _legacyV1.DataDir
                    : DriveSelector.SuggestDataDir(_drives, out warn));

            if (_existing == null && _drives.Count > 0)
            {
                string initialRoot = Path.GetPathRoot(initialData);
                var driveRow = new FlowLayoutPanel
                {
                    FlowDirection = FlowDirection.LeftToRight,
                    WrapContents = true,
                    AutoSize = true,
                    AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    BackColor = Theme.Card,
                    Margin = new Padding(0)
                };
                foreach (var d in _drives)
                {
                    var radio = new FlatRadio(d.Root.TrimEnd('\\') + " (" + ProcessUtil.FormatSize(d.AvailableFreeBytes) + " trống" +
                        (string.Equals(d.Format, "NTFS", StringComparison.OrdinalIgnoreCase) ? "" : ", " + d.Format) + ")")
                    {
                        Tag = d.Root,
                        Checked = string.Equals(d.Root.TrimEnd('\\'), initialRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
                    };
                    radio.CheckedChanged += (s, e) =>
                    {
                        if (!radio.Checked || _updatingFromRadio) return;
                        _updatingFromRadio = true;
                        _dataDirBox.Text = Path.Combine((string)radio.Tag, "YoutubeLiveTool");
                        _updatingFromRadio = false;
                        ValidatePath(true);
                    };
                    _driveRadios.Add(radio);
                    driveRow.Controls.Add(radio);
                }
                dataCard.Add(driveRow);
            }

            _dataDirBox = UiKit.TextBox(initialData, 360);
            _dataDirBox.ReadOnly = _existing != null;
            var browse = new FluentButton("Chọn...", ButtonKind.Secondary) { Enabled = _existing == null };
            browse.Width = Math.Max(78, browse.Width);
            browse.Click += (s, e) =>
            {
                using (var dlg = new FolderBrowserDialog { Description = "Chọn thư mục lưu dữ liệu luồng live", SelectedPath = _dataDirBox.Text })
                {
                    if (dlg.ShowDialog(this) == DialogResult.OK)
                    {
                        _dataDirBox.Text = DriveSelector.AppendAppFolder(dlg.SelectedPath);
                        ValidatePath(true);
                    }
                }
            };
            var pathRow = new Panel { Width = 460, Height = _dataDirBox.Height, BackColor = Theme.Card };
            pathRow.Controls.Add(_dataDirBox);
            pathRow.Controls.Add(browse);
            pathRow.Layout += (s, e) =>
            {
                int gap = Theme.Scale(pathRow, 8);
                int btnW = browse.Width;
                int boxW = Math.Max(Theme.Scale(pathRow, 120), pathRow.ClientSize.Width - btnW - gap);
                _dataDirBox.SetBounds(0, 0, boxW, pathRow.ClientSize.Height);
                browse.SetBounds(pathRow.ClientSize.Width - btnW, 0, btnW, pathRow.ClientSize.Height);
            };
            dataCard.Add(pathRow);
            _dataDirBox.TextChanged += (s, e) =>
            {
                if (_updatingFromRadio) return;
                SyncRadioSelection();
                ValidatePath(false);
            };

            _statusLabel = dataCard.Add(UiKit.Desc(""));

            var optCard = page.Add(new CardPanel());
            optCard.Add(UiKit.Body("Tuỳ chọn cài đặt:"));
            var mainExe = Path.Combine(_appDir, StreamPaths.ToolExeName);
            bool svcOn = false;
            try { svcOn = _existing != null && !string.IsNullOrWhiteSpace(initialData) && ServiceManager.IsInstalled(initialData); } catch { }
            bool hasDesk = _existing == null || Shortcuts.PointsTo(Shortcuts.DesktopPath, mainExe);
            bool hasStart = _existing == null || Shortcuts.PointsTo(Shortcuts.StartMenuPath, mainExe) || Shortcuts.PointsTo(Shortcuts.LegacyStartMenuPath, mainExe);
            bool hasRec = _existing == null || svcOn;
            if (_existing != null && !svcOn && !string.IsNullOrWhiteSpace(initialData))
            {
                try { hasRec = Recovery.IsEnabled(initialData); } catch { hasRec = true; }
            }

            _chkDesktop = optCard.Add(new FlatCheck("Tạo biểu tượng trên Desktop") { Checked = hasDesk });
            _chkStartMenu = optCard.Add(new FlatCheck("Tạo thư mục trong Start Menu") { Checked = hasStart });
            _chkRecovery = optCard.Add(new FlatCheck(svcOn
                ? "Tự phục hồi luồng (đang dùng Windows Service, giữ nguyên)"
                : "Tự phục hồi luồng khi khởi động Windows (Task Scheduler)")
            {
                Checked = hasRec,
                Enabled = !svcOn
            });

            ValidatePath(true);
        }

        void SyncRadioSelection()
        {
            if (_driveRadios.Count == 0) return;
            _updatingFromRadio = true;
            try
            {
                var root = Path.GetPathRoot(_dataDirBox.Text.Trim());
                foreach (var r in _driveRadios)
                    r.Checked = string.Equals(((string)r.Tag).TrimEnd('\\'), (root ?? "").TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            }
            catch { }
            _updatingFromRadio = false;
        }

        bool ValidatePath(bool probeWrite)
        {
            string err, warn;
            bool ok = DriveSelector.ValidateDataDir(_dataDirBox.Text, out err, out warn, probeWrite);
            _dataDirBox.Invalid = !ok;
            _installBtn.Enabled = ok;
            if (!ok)
            {
                _statusLabel.Text = err;
                _statusLabel.ForeColor = Theme.Danger;
            }
            else if (!string.IsNullOrEmpty(warn))
            {
                _statusLabel.Text = "Lưu ý: " + warn;
                _statusLabel.ForeColor = Theme.Yellow;
            }
            else
            {
                _statusLabel.Text = (_existing != null || _legacyV1 != null)
                    ? "Sẵn sàng nâng cấp. Xoá file Setup sau khi cài không ảnh hưởng phần mềm."
                    : "Sẵn sàng cài đặt. Xoá file Setup sau khi cài không ảnh hưởng phần mềm.";
                _statusLabel.ForeColor = Theme.SubText;
            }
            return ok;
        }

        void DoInstall()
        {
            if (!ValidatePath(true)) return;
            var opts = new InstallOptions
            {
                AppDir = _appDir,
                DataDir = _dataDirBox.Text.Trim(),
                LaunchAfter = true,
                CreateDesktopShortcut = _chkDesktop.Checked,
                CreateStartMenuShortcut = _chkStartMenu.Checked,
                RegisterWindows = true,
                EnableWatchdog = _chkRecovery.Enabled && _chkRecovery.Checked
            };

            bool cancelled;
            bool isUpgrade = _existing != null || _legacyV1 != null;
            var err = ProgressDialog.Run(this, isUpgrade ? "Đang nâng cấp Youtube Live Tool" : "Đang cài đặt Youtube Live Tool", (dlg, ct) =>
            {
                InstallerEngine.InstallOrUpgrade(opts, (msg, pct) => dlg.Report(msg, pct));
            }, out cancelled, false);

            if (err != null)
            {
                FluentDialog.Error(this, "Cài đặt thất bại", err.Message);
                return;
            }
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
