using System;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

namespace LiveTool.Ui
{
    public class FluentDialog : Form
    {
        public readonly StackPanel Body;
        protected readonly Panel _footer;

        public FluentDialog(string caption, int width)
        {
            Theme.ApplyForm(this);
            Text = caption;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(width, 200);
            BackColor = Theme.Card;

            _footer = new Panel { Dock = DockStyle.Bottom, Height = 54, BackColor = Theme.Window, Padding = new Padding(16, 12, 16, 12) };
            Body = new StackPanel { Dock = DockStyle.Top, Padding = new Padding(20, 16, 20, 14), Spacing = 8, BackColor = Theme.Card };
            Controls.Add(Body);
            Controls.Add(_footer);
        }

        public void SetButtons(params Button[] rightToLeft)
        {
            var row = UiKit.ButtonRow(true, rightToLeft);
            row.Dock = DockStyle.Right;
            _footer.Controls.Add(row);
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            FitHeight();
        }

        public void FitHeight()
        {
            Body.PerformLayout();
            var h = Body.GetPreferredSize(new Size(ClientSize.Width, 0)).Height;
            ClientSize = new Size(ClientSize.Width, h + _footer.Height);
        }

        public static bool Confirm(IWin32Window owner, string title, string message, string details, string confirmText, bool danger)
        {
            using (var d = new FluentDialog(title, 460))
            {
                if (owner == null) d.StartPosition = FormStartPosition.CenterScreen;
                d.Body.Add(UiKit.Subtitle(title));
                d.Body.Add(UiKit.Body(message));
                if (!string.IsNullOrEmpty(details))
                {
                    var det = UiKit.Body(details);
                    det.ForeColor = danger ? Theme.Danger : Theme.SubText;
                    d.Body.Add(det);
                }
                var ok = new FluentButton(confirmText, danger ? ButtonKind.Danger : ButtonKind.Primary) { DialogResult = DialogResult.OK };
                var cancel = new FluentButton("Huỷ", ButtonKind.Secondary) { DialogResult = DialogResult.Cancel };
                d.SetButtons(cancel, ok);
                d.CancelButton = cancel;
                d.AcceptButton = cancel;
                d.Shown += (s, e) => cancel.Focus();
                return owner == null ? d.ShowDialog() == DialogResult.OK : d.ShowDialog(owner) == DialogResult.OK;
            }
        }

        public static void Info(IWin32Window owner, string title, string message)
        {
            Show(owner, title, message, Theme.Text);
        }

        public static void Error(IWin32Window owner, string title, string message)
        {
            Show(owner, title, message, Theme.Danger);
        }

        public static string Prompt(IWin32Window owner, string title, string description, string initialValue, Func<string, string> validate, string confirmText = "Lưu")
        {
            using (var d = new FluentDialog(title, 460))
            {
                if (owner == null) d.StartPosition = FormStartPosition.CenterScreen;
                d.Body.Add(UiKit.Subtitle(title));
                if (!string.IsNullOrEmpty(description))
                    d.Body.Add(UiKit.Desc(description));
                var tb = d.Body.Add(UiKit.TextBox(initialValue ?? "", 416));
                var errLbl = d.Body.Add(UiKit.Desc(""));
                errLbl.ForeColor = Theme.Danger;
                errLbl.Visible = false;

                tb.TextChanged += (s, e) =>
                {
                    if (tb.Invalid) tb.Invalid = false;
                    if (errLbl.Visible)
                    {
                        errLbl.Visible = false;
                        d.FitHeight();
                    }
                };

                string result = null;
                var ok = new FluentButton(confirmText, ButtonKind.Primary);
                var cancel = new FluentButton("Huỷ", ButtonKind.Secondary) { DialogResult = DialogResult.Cancel };
                ok.Click += (s, e) =>
                {
                    var val = tb.Text ?? "";
                    var err = validate != null ? validate(val) : null;
                    if (!string.IsNullOrEmpty(err))
                    {
                        tb.Invalid = true;
                        errLbl.Text = err;
                        errLbl.Visible = true;
                        d.FitHeight();
                        tb.Focus();
                        tb.SelectAll();
                        return;
                    }
                    result = val.Trim();
                    d.DialogResult = DialogResult.OK;
                    d.Close();
                };
                d.SetButtons(cancel, ok);
                d.AcceptButton = ok;
                d.CancelButton = cancel;
                d.Shown += (s, e) => { tb.Focus(); tb.SelectAll(); };
                return (owner == null ? d.ShowDialog() : d.ShowDialog(owner)) == DialogResult.OK ? result : null;
            }
        }

        static void Show(IWin32Window owner, string title, string message, Color color)
        {
            using (var d = new FluentDialog(title, 460))
            {
                if (owner == null) d.StartPosition = FormStartPosition.CenterScreen;
                d.Body.Add(UiKit.Subtitle(title));
                var m = UiKit.Body(message);
                m.ForeColor = color;
                d.Body.Add(m);
                var ok = new FluentButton("Đóng", ButtonKind.Primary) { DialogResult = DialogResult.OK };
                d.SetButtons(ok);
                d.AcceptButton = ok;
                d.CancelButton = ok;
                if (owner == null) d.ShowDialog();
                else d.ShowDialog(owner);
            }
        }
    }

    public class ProgressDialog : FluentDialog
    {
        readonly WrapLabel _status;
        readonly FlatProgress _bar;
        readonly CancellationTokenSource _cts = new CancellationTokenSource();
        readonly Action<ProgressDialog, CancellationToken> _work;
        Exception _error;
        bool _done;

        public ProgressDialog(string title, Action<ProgressDialog, CancellationToken> work, bool cancellable = true) : base(title, 520)
        {
            _work = work;
            Body.Add(UiKit.Subtitle(title));
            _status = Body.Add(UiKit.Body("Đang chuẩn bị..."));
            _bar = Body.Add(new FlatProgress());
            if (cancellable)
            {
                var cancel = new FluentButton("Huỷ", ButtonKind.Secondary);
                cancel.Click += (s, e) => { cancel.Enabled = false; _status.Text = "Đang huỷ..."; _cts.Cancel(); };
                SetButtons(cancel);
            }
            else
            {
                _footer.Visible = false;
                _footer.Height = 0;
                Body.Padding = new Padding(20, 16, 20, 20);
            }
            ControlBox = false;
        }

        public void Report(string text, int percent)
        {
            if (IsDisposed) return;
            try
            {
                BeginInvoke((Action)(() =>
                {
                    if (IsDisposed) return;
                    if (text != null) _status.Text = text;
                    if (percent >= 0) { _bar.Marquee = false; _bar.Value = percent; }
                    else _bar.Marquee = true;
                }));
            }
            catch { }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            var t = new Thread(() =>
            {
                try { _work(this, _cts.Token); }
                catch (Exception ex) { _error = ex; }
                _done = true;
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        if (!IsDisposed)
                        {
                            DialogResult = _cts.IsCancellationRequested ? DialogResult.Cancel : DialogResult.OK;
                            Close();
                        }
                    }));
                }
                catch { }
            }) { IsBackground = true };
            t.Start();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_done) { e.Cancel = true; return; }
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _cts.Dispose();
            base.Dispose(disposing);
        }

        public static Exception Run(IWin32Window owner, string title, Action<ProgressDialog, CancellationToken> work, out bool cancelled, bool cancellable = true)
        {
            using (var d = new ProgressDialog(title, work, cancellable))
            {
                if (owner == null) d.StartPosition = FormStartPosition.CenterScreen;
                if (owner == null) d.ShowDialog();
                else d.ShowDialog(owner);
                cancelled = d._cts.IsCancellationRequested;
                return d._error;
            }
        }
    }
}
