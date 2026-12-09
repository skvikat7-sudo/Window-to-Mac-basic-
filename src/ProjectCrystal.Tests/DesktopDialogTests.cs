using System.Runtime.ExceptionServices;
using System.Windows.Forms;
using ProjectCrystal.Installer;
using ProjectCrystal.Shell.Surfaces;
using Xunit;

namespace ProjectCrystal.Tests;

public sealed class DesktopDialogTests
{
    [Fact]
    public void SetupAndPowerSupportKeyboardAndCancellation()
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var setup = new SetupForm(false, @"C:\Users\Example\AppData\Local\Programs\ProjectCrystal");
                setup.Show();
                Assert.Equal("Check and install", ((Button)setup.AcceptButton!).Text);
                Assert.Equal("Close", ((Button)setup.CancelButton!).Text);
                SavePreview(setup, "setup");
                int executed = 0;
                using var power = new ShutdownVibeWindow(_ => executed++);
                power.ShowForDesktop(Screen.PrimaryScreen!.Bounds, 1);
                Assert.Same(power.AcceptButton, power.CancelButton);
                SavePreview(power, "power");
                power.CancelButton!.PerformClick();
                Assert.False(power.Visible);
                Assert.Equal(0, executed);
            }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)));
        if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
    }

    private static void SavePreview(Form form, string name)
    {
        var dir = Environment.GetEnvironmentVariable("CRYSTAL_UI_PROOFS");
        if (string.IsNullOrWhiteSpace(dir)) return;
        Directory.CreateDirectory(dir);
        using var bitmap = new System.Drawing.Bitmap(form.Width, form.Height);
        form.DrawToBitmap(bitmap, new System.Drawing.Rectangle(System.Drawing.Point.Empty, form.Size));
        bitmap.Save(Path.Combine(dir, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
    }
}
