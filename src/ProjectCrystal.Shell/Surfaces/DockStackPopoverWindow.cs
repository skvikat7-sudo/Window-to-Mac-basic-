using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using ProjectCrystal.Core.Configuration;
using ProjectCrystal.Native.Capture;
using ProjectCrystal.Native.Interop;
using ProjectCrystal.Rendering.Core;
using ProjectCrystal.Rendering.UI;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace ProjectCrystal.Shell.Surfaces;

public sealed record StackFileItem(string FullPath, string Name, string MetaText, bool IsDirectory);

/// <summary>
/// Floating Liquid Glass folder stack popover (Fan/Grid view) anchored cleanly near a clicked Dock Stack.
/// </summary>
public sealed class DockStackPopoverWindow : GlassWindowBase
{
    private readonly IconTextureRegistry _icons;
    private DockStackEntry? _stack;
    private string _expandedPath = "";
    private IReadOnlyList<StackFileItem> _files = Array.Empty<StackFileItem>();
    private readonly List<(RectangleF Rect, Action OnClick)> _clickZones = new();
    private string _hoverKey = "";

    protected override PanelMotionPreset MotionPreset => PanelMotionPreset.MacPopover;
    protected override bool ReleaseSurfaceWhenHidden => true;

    public DockStackPopoverWindow(
        GpuDeviceContext gpu,
        ConfigManager configMgr,
        IDesktopBackdropSource? backdrop,
        IconTextureRegistry icons)
        : base(gpu, configMgr, backdrop, noActivate: false, topMost: true)
    {
        _icons = icons;
        SetBounds(0, 0, 396, 386);
        KeyPreview = true;

        Deactivate += (_, __) => HideAnimated(12f);
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) HideAnimated(12f); };
        MouseMove += (_, e) =>
        {
            string hit = "";
            for (int i = 0; i < _clickZones.Count; i++)
            {
                if (_clickZones[i].Rect.Contains(e.X, e.Y)) { hit = $"z:{i}"; break; }
            }
            if (hit != _hoverKey) { _hoverKey = hit; MarkDirty(); }
        };
        MouseLeave += (_, __) => { _hoverKey = ""; MarkDirty(); };
        MouseClick += (_, e) =>
        {
            foreach (var z in _clickZones)
            {
                if (z.Rect.Contains(e.X, e.Y)) { z.OnClick(); return; }
            }
        };
    }

    public void ShowForStack(Point dockScreenAnchor, DockStackEntry stack)
    {
        if (Visible && PanelMotion.IsOpenOrOpening && _stack?.Id == stack.Id)
        {
            HideAnimated(12f);
            return;
        }

        _stack = stack;
        _expandedPath = Environment.ExpandEnvironmentVariables(stack.FolderPath);
        _files = LoadRecentItems(_expandedPath, maxCount: 9);
        foreach (var f in _files)
            _icons.PreloadIcon(f.FullPath);

        int rows = Math.Max(1, (int)Math.Ceiling(Math.Min(9, Math.Max(1, _files.Count)) / 3.0));
        int h = _files.Count == 0 ? 180 : (76 + rows * 98 + 20);
        var scr = Screen.FromPoint(dockScreenAnchor).Bounds;
        int x = Math.Clamp(dockScreenAnchor.X - Width / 2, scr.Left + 10, scr.Right - Width - 10);
        int y = Math.Clamp(dockScreenAnchor.Y - h - 14, scr.Top + Config.MenuBar.Height + 12, scr.Bottom - h - 18);

        SetBounds(x, y, Width, h);
        ShowAnimated(14f);
        if (IsHandleCreated)
        {
            Win32Interop.SetWindowPos(Handle, Win32Interop.HWND_TOPMOST, x, y, Width, h,
                Win32Interop.SWP_SHOWWINDOW);
        }
        Activate();
    }

    public static IReadOnlyList<StackFileItem> LoadRecentItems(string folderPath, int maxCount = 9)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
            return Array.Empty<StackFileItem>();

        try
        {
            DateTime now = DateTime.Now;
            return new DirectoryInfo(folderPath)
                .GetFileSystemInfos()
                .Where(f => (f.Attributes & FileAttributes.Hidden) == 0)
                .OrderByDescending(f => f.LastWriteTime)
                .Take(maxCount)
                .Select(f =>
                {
                    bool isDir = f is DirectoryInfo;
                    string meta = isDir ? "Folder" : FormatFileSize((f as FileInfo)?.Length ?? 0);
                    return new StackFileItem(f.FullName, f.Name, meta, isDir);
                })
                .ToArray();
        }
        catch
        {
            return Array.Empty<StackFileItem>();
        }
    }

    private static string FormatFileSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.#} KB";
        if (bytes < 1024L * 1024L * 1024L) return $"{bytes / (1024.0 * 1024.0):0.#} MB";
        return $"{bytes / (1024.0 * 1024.0 * 1024.0):0.##} GB";
    }

    protected override IReadOnlyList<GlassShapeItem> BuildGlassShapes() => new[]
    {
        new GlassShapeItem { X = 4, Y = 4, Width = Width - 8, Height = Height - 8, CornerRadius = 22, SquirclePower = 3.2f, HoverGlow = IsMouseInside ? 0.16f : 0.06f, BevelScale = 1.0f }
    };

    protected override void DrawForeground2D(ID2D1DeviceContext d2d)
    {
        _clickZones.Clear();
        var pal = GetSurfacePalette();
        Color4 goldOrAccent = IsRoyalModeActive() ? CrystalUIHelpers.RoyalTokens.AntiqueGold : pal.Accent;

        // Header
        CrystalUIHelpers.DrawFolderIcon(d2d, 28f, 30f, 18f, pal.Accent);
        CrystalUIHelpers.DrawTextCrisp(d2d, Gpu.DWriteFactory, _stack?.Name ?? "Stack", 46f, 16f, 200f, 26f, 15f, pal.PrimaryText, FontWeight.Bold);

        var openBtn = new RectangleF(Width - 134f, 17f, 114f, 26f);
        bool hovOpen = _hoverKey == "z:0";
        CrystalUIHelpers.DrawRoundedRect(d2d, openBtn.X, openBtn.Y, openBtn.Width, openBtn.Height, 10f,
            hovOpen ? pal.AccentSoft : pal.ControlSurface, pal.HairlineStroke, 0.8f);
        CrystalUIHelpers.DrawTextCrisp(d2d, Gpu.DWriteFactory, "Open Explorer ↗", openBtn.X, openBtn.Y, openBtn.Width, openBtn.Height, 10f, goldOrAccent, FontWeight.SemiBold, TextAlignment.Center, ParagraphAlignment.Center, false);
        _clickZones.Add((openBtn, () =>
        {
            HideAnimated(12f);
            try { if (!string.IsNullOrWhiteSpace(_expandedPath)) Process.Start(new ProcessStartInfo { FileName = _expandedPath, UseShellExecute = true }); } catch { }
        }));

        using (var div = d2d.CreateSolidColorBrush(pal.Divider))
            d2d.DrawLine(new System.Numerics.Vector2(18f, 54f), new System.Numerics.Vector2(Width - 18f, 54f), div, 1f);

        if (_files.Count == 0)
        {
            CrystalUIHelpers.DrawTextCrisp(d2d, Gpu.DWriteFactory, "Folder is empty", 24f, 92f, Width - 48f, 28f, 13f, pal.SecondaryText, FontWeight.Medium, TextAlignment.Center);
            return;
        }

        const int cols = 3;
        float padX = 18f, gap = 10f;
        float tileW = (Width - padX * 2f - gap * (cols - 1)) / cols;
        float tileH = 88f;
        float startY = 66f;

        for (int i = 0; i < _files.Count; i++)
        {
            var file = _files[i];
            int c = i % cols;
            int r = i / cols;
            var tr = new RectangleF(padX + c * (tileW + gap), startY + r * (tileH + gap), tileW, tileH);
            int zoneIdx = _clickZones.Count;
            bool hov = _hoverKey == $"z:{zoneIdx}";
            CrystalUIHelpers.DrawHairlineCard(d2d, tr.X, tr.Y, tr.Width, tr.Height, 14f, pal, hov);

            var iconObj = _icons.GetIconNonBlocking(d2d, file.FullPath, () =>
            {
                if (!IsDisposed && IsHandleCreated) BeginInvoke(MarkDirty);
            });
            if (iconObj != null)
            {
                CrystalUIHelpers.DrawBitmapRect(d2d, iconObj.Bitmap, tr.X + (tr.Width - 36f) * 0.5f, tr.Y + 10f, 36f, 36f, 1f, iconObj.HasOpaqueCorners);
            }
            else if (file.IsDirectory)
            {
                CrystalUIHelpers.DrawFolderIcon(d2d, tr.X + tr.Width * 0.5f, tr.Y + 28f, 26f, pal.Accent);
            }
            else
            {
                CrystalUIHelpers.DrawNoteIcon(d2d, tr.X + tr.Width * 0.5f, tr.Y + 28f, 24f, pal.PrimaryText);
            }

            CrystalUIHelpers.DrawTextCrisp(d2d, Gpu.DWriteFactory, file.Name, tr.X + 6f, tr.Y + 49f, tr.Width - 12f, 16f, 10.5f, pal.PrimaryText, FontWeight.SemiBold, TextAlignment.Center);
            CrystalUIHelpers.DrawTextCrisp(d2d, Gpu.DWriteFactory, file.MetaText, tr.X + 6f, tr.Y + 66f, tr.Width - 12f, 14f, 9.2f, pal.SubtleText, FontWeight.Regular, TextAlignment.Center);

            string capturedPath = file.FullPath;
            _clickZones.Add((tr, () =>
            {
                HideAnimated(12f);
                try { Process.Start(new ProcessStartInfo { FileName = capturedPath, UseShellExecute = true }); } catch { }
            }));
        }
    }
}
