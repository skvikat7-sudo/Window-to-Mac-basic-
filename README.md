# PROJECT CRYSTAL
### A macOS-Inspired Liquid Glass Desktop Environment for Windows 11

Project Crystal transforms the Windows desktop into a cohesive, fluid workspace powered by **Direct3D 11**, **HLSL optical refraction shaders**, **DirectComposition**, **Direct2D 1.1**, and **Windows Runtime / Win32 APIs**.

---

## Quick Start for Windows x64

This repository is under release testing. The executable committed in `dist` predates the current source fixes. For validation, build setup from the reviewed source using `package.ps1`.

### Option A — One-Click Setup (Recommended)
1. Click **Code → Download ZIP** (or clone this repository) and extract it.
2. Double-click **`Install-ProjectCrystal.bat`** (or run **`dist\ProjectCrystalSetup.exe`** directly).
   - `Install-ProjectCrystal.bat` automatically checks for the **.NET 8 Desktop Runtime (x64)** (installing it via `winget` if needed) and launches Setup.
3. Setup shows a **Live PC Readiness Check** against the minimum requirements below, installs Project Crystal user-scoped (~28 MB, no admin needed), and runs the built-in **Hardware & GPU Auto-Tuner** (`--auto-tune`) so animations and thermals fit your PC from the very first launch.

### Option B — Clone, Benchmark & Auto-Tune From Source
If you downloaded/cloned the source repository and want tests + per-PC calibration run automatically:
```powershell
.\scripts\Configure-ForThisPC.ps1
```
*(Optional: pass `-SwitchBalancedPowerPlan` on laptops currently using Windows `High performance` power mode to cut idle heat significantly while keeping 60 FPS glass animations.)*

---

## System Requirements (Minimum vs. Recommended)

| Component | Minimum (Smooth Eco / Balanced) | Recommended (Smooth Balanced / Ultra) |
|-----------|---------------------------------|---------------------------------------|
| **Operating System** | Windows 10 2004 (Build 19041) or Windows 11 **(64-bit)** | Windows 11 22H2+ **(64-bit)** |
| **Processor (CPU)** | 4+ logical threads (2+ threads Eco fallback) | 8+ logical threads (modern dual/quad+ core mobile/desktop CPU) |
| **Memory (RAM)** | **8 GB system RAM** (6 GB Eco fallback) | **16 GB+ system RAM** (Unified or Discrete) |
| **Graphics (GPU)** | Direct3D 11 Hardware GPU (Intel UHD / Iris Xe, AMD Radeon, NVIDIA) — *no WARP/Microsoft Basic Render Driver* | Direct3D 11 Hardware GPU with **2 GB+ VRAM / Shared Graphics** |
| **Display** | 1280×720+ @ 60 Hz | 1920×1080+ @ 60–120 Hz |
| **.NET Runtime** | [.NET 8.0 Desktop Runtime (x64)](https://dotnet.microsoft.com/en-us/download/dotnet/8.0) *(auto-installed by `Install-ProjectCrystal.bat`)* | .NET 8.0 Desktop Runtime (x64) |
| **Power / Thermals** | Windows **Balanced** Power Plan recommended on laptops | Windows **Balanced** Power Plan (avoids idle CPU boost heat) |

> **Why Unified-Memory (UMA) Laptops Run Cool Here:** Project Crystal uses idle-paused `Windows.Graphics.Capture` (`WGC`), lazy on-demand `IDXGISwapChain1` creation & disposal on hidden overlays, `IDXGIDevice3.Trim()`, cached `ID2D1Bitmap` / brush / stroke tables, early-out AABB culled HLSL optical refraction shaders, and adaptive timer pacing (`8 ms` active → `32–48 ms` settled → `120 ms` standby).

---

## Automatic Hardware Calibration Agent (`--auto-tune`)
Every time a new user installs Project Crystal, runs `.\scripts\Configure-ForThisPC.ps1`, launches for the first time, or clicks **Glass Lab → Performance → Re-Run GPU Calibration**, the built-in **Mini Calibration Agent (`HardwareAutoTuner`)**:
1. Inspects CPU thread count, physical RAM, Direct3D 11 GPU hardware vs. WARP fallback, active display refresh rate, and active Windows Power Plan.
2. Executes an offscreen **720×96 Liquid Glass HLSL + Direct2D 1.1 benchmark** against the user's actual GPU (`p50` and `p95` ms).
3. Automatically calibrates `Quality` (`Eco` / `Balanced` / `Ultra`), UI FPS (`30` / `60` / `90`), WGC capture cadence (`20` / `30` / `60` FPS), optical blur/dispersion intensity, Wallpaper Composited fallback (if a software adapter is detected), and low-RAM widget trimming — writing both `%LOCALAPPDATA%\ProjectCrystal\config.json` and a human-readable `%LOCALAPPDATA%\ProjectCrystal\autotune_report.txt`.

You can also run it anytime manually:
```powershell
& "$env:LOCALAPPDATA\Programs\ProjectCrystal\ProjectCrystal.exe" --auto-tune
```

---

## Key Capabilities
- **Genuine Liquid Glass Optical Engine**: Real-time screen-space refraction of live desktop windows via `Windows.Graphics.Capture` + `SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)` with analytic superellipse SDFs, 3D meniscus + convex dome surface normals, magnification, spectral R/G/B chromatic dispersion, Fresnel rim lighting, internal bounce reflections, and adaptive background luminance tinting.
- **Fluid 40×16 GPU Genie Effect**: VBlank-paced, DirectComposition-synchronized macOS-style Genie minimize, restore, cold-launch emerge, and close animations rendered via a 40×16 HLSL mesh ([`GenieEffect.hlsl`](src/ProjectCrystal.Rendering/Shaders/GenieEffect.hlsl)) with pure S-curve slice math ([`GenieMath.cs`](src/ProjectCrystal.Core/Animations/GenieMath.cs)), zero-copy WGC GPU texture snapshots, pre-warmed SwapChain presentation, curved drop shadows, and automatic Dock target tracking across Bottom/Left/Right edges.
- **Cohesive Desktop Shell**:
  - **Top Menu Bar**: Crystal system menu, active application menu (with Always-on-Top Pin, Window Opacity cycle, and Split Top 2), App Switcher trigger, quick Eyedropper / Capture / Clipboard triggers, Keep Awake indicator, DeskMinder countdown pill, media mini-pill, network/Bluetooth/volume/battery indicators, search, Control Center, Notification Center, Desktop toggle, Power Vibes trigger, and auto-updating clock.
  - **Liquid Glass App Switcher** (`Ctrl+Alt+Tab`): macOS-style horizontal application switcher showing grouped window counts, focus halo, live titles, Genie minimize (`M`), close (`W`), and wheel/arrow cycling.
  - **Screen Color Eyedropper & 11×11 Pixel Loupe** (`Ctrl+Alt+P`): Zoomed magnifier reticle over frozen screen pixels displaying live **HEX / RGB / HSL**, format cycling (`Space`), instant clipboard capture, and Glass Lab screen-color accent sampling.
  - **Wallpaper Studio, Always-On-Top Pin (`Ctrl+Alt+T`) & Keep Awake (`Ctrl+Alt+A`)**: Apply Crystal Aurora or Windows wallpapers inside Glass Lab with auto-accent matching; pin any window always-on-top, cycle opacity, split the top 2 windows side-by-side, or keep display & PC awake cleanly.
  - **Animated Liquid Glass Dock**: Spring-physics parabolic hover magnification, auto-fit overflow layout, running/active/minimized indicators, instant foreground/minimize state sync, drag-and-drop pinning/reordering, 3-column Liquid Glass folder stack popovers (`Downloads`), right-click context menus, Bottom/Left/Right positioning, and auto-hide.
  - **Hot Corners & Magnetic Snap Bar**: Configure any of the four monitor corners with dwell-hysteresis triggers (Exposé, App Switcher, Launcher, Clipboard Vault, Screen Capture, Color Picker, Keep Awake, Pin Window, Show Desktop, Power Vibes, Dark/Light mode) and drag external windows toward the top screen edge for a 6-mode magnetic Liquid Glass snap strip (`Left ½`, `Right ½`, `Top ½`, `Bottom ½`, `Center Focus`, `Maximize`).
  - **Clipboard History Vault** (`Ctrl+Alt+V`) & **Region Snip Studio** (`Ctrl+Alt+S`): Opt-in clipboard text vault with instant search, snippet pinning, and one-click paste (`AddClipboardFormatListener`), paired with an interactive frozen-frame region capture tool saving lossless PNGs to `Pictures\ProjectCrystal`.
  - **Unified Liquid Glass HUD & Live Notification Banners**: Floating spring-animated OSD pills for Volume/Mute, Brightness, Dark/Light mode, Do Not Disturb, DeskMinder completion, Keep Awake, Pin Top, Screenshot captures, Clipboard copies, Color swatches, and clickable live Windows notifications.
  - **Interactive Shutdown & Power Vibes** (`ShutdownVibeWindow`): Playful liquid-glass power dialog accessed from the Menu Bar, Control Center, or Crystal Menu — features dodging confirmation stages, press-and-hold charging ring, cancelable 3-second countdown, Sleep/Reboot, and safe taskbar-restoring Crystal Exit.
  - **Application Launcher** (`Alt+Space`): Instant search across installed Win32 & UWP applications (`shell:AppsFolder`), categories, recent apps, quick math (`=...`), unit conversions (`100 km to mi`, `32 c to f`, `16 px to rem`), hex color previews (`#4CC2FF`), `uuid` / `epoch` tokens, quick commands (`clip`, `shot`, `pick`, `awake`, `pin`, `split`, `switch`, `wall`, `timer 5m/15m/25m`, `dnd`, `power`, `lock`, `dark`, `light`), web search fallback (`g <query>`), and keyboard navigation.
  - **Control Center** (`Ctrl+Alt+C`): Real Windows audio volume & output device switching, DDC/CI monitor brightness, Wi-Fi/Ethernet & Bluetooth hardware status/toggles, Dark/Light mode switching, SMTC media controls, quick window tiling + **Split Top 2**, Pick/Pin/Clip/Snip quick triggers, Keep Awake toggle, and Power Vibes launcher.
  - **Notification Center** (`Ctrl+Alt+N`): Optional Windows Action Center integration via `UserNotificationListener`, mini-calendar (full 6-row month support), DeskMinder focus timer (ticks cleanly in the background even when hidden) & checklist, app grouping, Do Not Disturb, individual dismissal, and Clear All.
  - **Exposé & Window Management** (`Ctrl+Alt+Up`, `Ctrl+Alt+Left/Right/M`): Live `DwmRegisterThumbnail` window overview with Genie restore/close integration, window snapping, Split Top 2, and virtual desktop switching.
  - **Desktop Widgets**: Draggable Clock (smooth sweeping second hand when visible), Quick Notes (paste/edit/clear persistent scratchpad), Open-Meteo Live Weather, System Telemetry (CPU/RAM/Network/Disk), SMTC Media Player, and Calendar with occlusion-aware throttling.
  - **Glass Appearance Lab**: Real-time tuning of Transparency, Refraction, Distortion, Magnification, Blur, Dispersion, Tint, Reflections, Edge Lighting, Depth, Animation Speed, Wallpaper Studio, Eyedropper accent picker, and Hot Corners / Snap Drag / Live Banner settings with presets and a live GPU test lens.

---

## Keyboard Shortcuts
| Shortcut | Action |
|----------|--------|
| `Alt + Space` | Open Application Launcher & Quick Commands |
| `Ctrl + Alt + Tab` | Open Liquid Glass App Switcher |
| `Ctrl + Alt + P` | Open Screen Color Eyedropper & Pixel Loupe |
| `Ctrl + Alt + V` | Open Clipboard History Vault |
| `Ctrl + Alt + S` | Open Screen Capture & Region Snip Studio |
| `Ctrl + Alt + T` | Pin / Unpin Active Window Always-on-Top |
| `Ctrl + Alt + A` | Toggle Keep Awake / Caffeine Mode |
| `Ctrl + Alt + C` | Open Control Center |
| `Ctrl + Alt + N` | Open Notification Center & DeskMinder |
| `Ctrl + Alt + Up` | Open Exposé Window Overview |
| `Ctrl + Alt + Left / Right / M` | Snap / Maximize Active Window |
| `Esc` | Close active overlay / Glass Lab |

---

## Building From Source
Requires **.NET 8.0 SDK** on Windows x64:

```powershell
# Clone repository
git clone https://github.com/skvikat7-sudo/Window-to-Mac-basic-.git
cd Window-to-Mac-basic-

# Recommended: check this PC, run tests, and auto-tune config for your GPU/CPU/RAM
.\scripts\Configure-ForThisPC.ps1

# Or run tests manually
dotnet test src\ProjectCrystal.Tests\ProjectCrystal.Tests.csproj --configuration Release

# Build standalone installer (dist\ProjectCrystalSetup.exe)
.\package.ps1
```

## Safe Recovery
If you ever need to restore the original Windows Taskbar immediately:
```powershell
& "$env:LOCALAPPDATA\Programs\ProjectCrystal\ProjectCrystal.exe" --restore-desktop
```

## Documentation
- [Architecture & Rendering Pipeline](docs/ARCHITECTURE.md)
- [User Guide & Shortcuts](docs/USER_GUIDE.md)
- [Technical Limitations & Windows Composition Notes](docs/TECHNICAL_LIMITATIONS.md)
- [Troubleshooting & Safe Recovery](docs/TROUBLESHOOTING_AND_RECOVERY.md)
