using System.Diagnostics;

namespace ProjectCrystal.Installer;

internal sealed class SetupForm : Form
{
    private readonly bool _remove;
    private readonly string _directory;
    private readonly Label _heading = new() { AutoSize = true, Font = new Font("Segoe UI", 22, FontStyle.Regular) };
    private readonly Label _description = new() { AutoSize = true, MaximumSize = new Size(440, 0) };
    private readonly Label _status = new() { AutoSize = true, MaximumSize = new Size(440, 0), AccessibleName = "Setup status" };
    private readonly CheckBox _startup = new() { AutoSize = true, Text = "Start Crystal when I sign in" };
    private readonly CheckBox _launch = new() { AutoSize = true, Text = "Open Crystal when setup finishes", Checked = true };
    private readonly Button _action = new() { AutoSize = true, MinimumSize = new Size(135, 36) };
    private readonly Button _close = new() { Text = "Close", AutoSize = true, MinimumSize = new Size(85, 36) };
    private bool _working, _finished;

    public SetupForm(bool isUninstall, string directory)
    {
        _remove = isUninstall;
        _directory = directory;
        Text = "Project Crystal";
        Font = new Font("Segoe UI", 10);
        BackColor = SystemColors.Window;
        ForeColor = SystemColors.WindowText;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        _heading.Text = _remove ? "Remove Crystal" : "Set up Crystal";
        _description.Text = _remove ? "Restore the Windows desktop and remove Crystal from this account."
            : "Setup measures how quickly this PC can draw the dock and a settings panel together. It installs Crystal only if a frame-rate profile passes.";
        _action.Text = _remove ? "Uninstall" : "Check and install";
        var layout = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Padding = new Padding(28), BackColor = BackColor };
        void Row(Control control, int bottom)
        {
            control.Margin = new Padding(0, 0, 0, bottom);
            layout.Controls.Add(control, 0, layout.RowCount++);
        }
        Row(_heading, 8);
        Row(_description, 22);
        Row(new Label { AutoSize = true, Text = "Installation folder", Font = new Font(Font, FontStyle.Bold) }, 4);
        Row(new Label { AutoSize = true, MaximumSize = new Size(440, 0), Text = directory }, 20);
        if (!_remove) { Row(_startup, 6); Row(_launch, 17); }
        Row(_status, 12);
        var actions = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill };
        actions.Controls.Add(_action);
        actions.Controls.Add(_close);
        Row(actions, 0);
        Controls.Add(layout);
        AcceptButton = _action;
        CancelButton = _close;
        _close.Click += (_, _) => Close();
        _action.Click += OnAction;
        FormClosing += (_, e) => e.Cancel = _working;
    }

    private async void OnAction(object? sender, EventArgs e)
    {
        if (_finished) { Close(); return; }
        if (_working) return;
        _working = true;
        _action.Enabled = _close.Enabled = _launch.Enabled = _startup.Enabled = false;
        bool startOnLogin = _startup.Checked;
        _status.Text = _remove ? "Restoring your desktop…" : "Preparing the local graphics check…";
        var progress = new Progress<string>(text => _status.Text = text);
        try
        {
            var result = await Task.Run(() =>
            {
                string detail;
                int code = _remove ? (Program.PerformUninstall(_directory, out detail) ? 0 : 1)
                    : Program.PerformInstall(_directory, startOnLogin, out detail, progress);
                return (code, detail);
            });
            _finished = result.code == 0;
            _heading.Text = _finished ? (_remove ? "Crystal removed" : "Crystal is ready")
                : result.code == 2 ? "This PC did not pass" : "Setup needs attention";
            _status.Text = result.detail;
            if (_finished && !_remove && _launch.Checked)
                Process.Start(new ProcessStartInfo(Path.Combine(_directory, "ProjectCrystal.exe")) { UseShellExecute = true });
        }
        catch (Exception ex) { _status.Text = ex.Message; }
        finally
        {
            _working = false;
            _action.Enabled = _close.Enabled = true;
            _startup.Enabled = _launch.Enabled = !_finished;
            _action.Text = _finished ? "Done" : "Try again";
            _close.Visible = !_finished;
        }
    }
}
