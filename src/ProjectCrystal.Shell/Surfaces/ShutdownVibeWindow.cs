using ProjectCrystal.Core.Power;

namespace ProjectCrystal.Shell.Surfaces;

public sealed class ShutdownVibeWindow : Form
{
    private readonly Action<CrystalPowerAction> _execute;
    private readonly PowerConfirmation _confirmation = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 150 };
    private readonly Label _detail = new() { AutoSize = true, MaximumSize = new Size(380, 0) };
    private readonly GroupBox _choices = new() { Text = "Choose an action", AutoSize = true, Dock = DockStyle.Fill };
    private readonly Button _confirm = new() { Text = "Sleep", AutoSize = true, MinimumSize = new Size(104, 35) };
    private readonly Button _cancel = new() { Text = "Cancel", AutoSize = true, MinimumSize = new Size(90, 35) };
    private CrystalPowerAction _selected = CrystalPowerAction.Sleep;
    private string _actionLabel = "Sleep";

    public ShutdownVibeWindow(Action<CrystalPowerAction> execute)
    {
        _execute = execute;
        Text = "Crystal · Power";
        Font = new Font("Segoe UI", 10f);
        BackColor = SystemColors.Window;
        ForeColor = SystemColors.WindowText;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        StartPosition = FormStartPosition.Manual;
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        TopMost = true;

        var layout = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Padding = new Padding(22) };
        layout.Controls.Add(new Label { Text = "Power", AutoSize = true, Font = new Font(Font.FontFamily, 20) });
        _detail.Margin = new Padding(3, 5, 3, 16);
        layout.Controls.Add(_detail);
        var list = new FlowLayoutPanel { AutoSize = true, WrapContents = false, FlowDirection = FlowDirection.TopDown,
            Padding = new Padding(10, 5, 12, 6), Dock = DockStyle.Fill };
        foreach (var (action, label) in new[] { (CrystalPowerAction.Sleep, "Sleep"), (CrystalPowerAction.Restart, "Restart"),
            (CrystalPowerAction.Shutdown, "Shut down"), (CrystalPowerAction.ExitCrystalOnly, "Quit Crystal") })
        {
            var option = new RadioButton { Text = label, AutoSize = true, Checked = action == _selected };
            option.CheckedChanged += (_, _) =>
            {
                if (!option.Checked) return;
                _selected = action;
                _actionLabel = _confirm.Text = label;
            };
            list.Controls.Add(option);
        }
        _choices.Controls.Add(list);
        layout.Controls.Add(_choices);
        var actions = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill,
            Margin = new Padding(0, 14, 0, 0) };
        actions.Controls.Add(_confirm);
        actions.Controls.Add(_cancel);
        layout.Controls.Add(actions);
        Controls.Add(layout);
        AcceptButton = _cancel;
        CancelButton = _cancel;
        _cancel.Click += (_, _) => Hide();
        _confirm.Click += (_, _) =>
        {
            _confirmation.Confirm(_selected);
            _confirm.Enabled = _choices.Enabled = false;
            _cancel.Focus();
            ShowRemaining();
            _timer.Start();
        };
        _timer.Tick += (_, _) =>
        {
            if (_confirmation.TakeDueAction() is { } action) { Hide(); _execute(action); }
            else ShowRemaining();
        };
        VisibleChanged += (_, _) =>
        {
            if (Visible) return;
            _timer.Stop();
            _confirmation.Cancel();
        };
        FormClosing += (_, e) =>
        {
            if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); }
        };
    }

    private void ShowRemaining() => _detail.Text = $"{_actionLabel} in {_confirmation.RemainingSeconds} seconds. Choose Cancel to keep working.";

    public void ShowForDesktop(Rectangle bounds, int openWindowCount)
    {
        if (Visible) { Hide(); return; }
        _detail.Text = openWindowCount > 0 ? "Save any open work before restarting or shutting down." : "Choose what happens to this PC.";
        _confirm.Enabled = _choices.Enabled = true;
        Show();
        Location = new Point(bounds.Left + (bounds.Width - Width) / 2, bounds.Top + (bounds.Height - Height) / 2);
        Activate();
        _cancel.Focus();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _timer.Dispose();
        base.Dispose(disposing);
    }
}
