# PROJECT CRYSTAL
### A macOS-Inspired Liquid Glass Desktop Environment for Windows 11

Project Crystal transforms the Windows desktop into a cohesive, fluid workspace powered by **Direct3D 11**, **HLSL optical refraction shaders**, **DirectComposition**, **Direct2D 1.1**, and **Windows Runtime / Win32 APIs**.

---

## Quick Start (Download & Run on Any Windows 10/11 PC)

### Option A — One-Click Setup (Recommended)
1. Click **Code → Download ZIP** (or clone this repository) and extract it.
2. Double-click **`Install-ProjectCrystal.bat`** (or run **`dist\ProjectCrystalSetup.exe`** directly).
   - `Install-ProjectCrystal.bat` automatically checks for the **.NET 8 Desktop Runtime (x64)** (installing it via `winget` if needed) and launches the installer.
3. Follow the setup prompt to install and launch Project Crystal.

> **Requirements:** Windows 10/11 (x64), DirectX 11 capable GPU, and [.NET 8.0 Desktop Runtime (x64)](https://dotnet.microsoft.com/en-us/download/dotnet/8.0).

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
  - **Clipboard History Vault** (`Ctrl+Alt+V`) & **Region Snip Studio** (`Ctrl+Alt+S`): Real-time clipboard text vault with instant search, snippet pinning, and one-click paste (`AddClipboardFormatListener`), paired with an interactive frozen-frame region capture tool saving lossless PNGs to `Pictures\ProjectCrystal`.
  - **Unified Liquid Glass HUD & Live Notification Banners**: Floating spring-animated OSD pills for Volume/Mute, Brightness, Dark/Light mode, Do Not Disturb, DeskMinder completion, Keep Awake, Pin Top, Screenshot captures, Clipboard copies, Color swatches, and clickable live Windows notifications.
  - **Interactive Shutdown & Power Vibes** (`ShutdownVibeWindow`): Playful liquid-glass power dialog accessed from the Menu Bar, Control Center, or Crystal Menu — features dodging confirmation stages, press-and-hold charging ring, cancelable 3-second countdown, Sleep/Reboot, and safe taskbar-restoring Crystal Exit.
  - **Application Launcher** (`Alt+Space`): Instant search across installed Win32 & UWP applications (`shell:AppsFolder`), categories, recent apps, quick math (`=...`), unit conversions (`100 km to mi`, `32 c to f`, `16 px to rem`), hex color previews (`#4CC2FF`), `uuid` / `epoch` tokens, quick commands (`clip`, `shot`, `pick`, `awake`, `pin`, `split`, `switch`, `wall`, `timer 5m/15m/25m`, `dnd`, `power`, `lock`, `dark`, `light`), web search fallback (`g <query>`), and keyboard navigation.
  - **Control Center** (`Ctrl+Alt+C`): Real Windows audio volume & output device switching, DDC/CI monitor brightness, Wi-Fi/Ethernet & Bluetooth hardware status/toggles, Dark/Light mode switching, SMTC media controls, quick window tiling + **Split Top 2**, Pick/Pin/Clip/Snip quick triggers, Keep Awake toggle, and Power Vibes launcher.
  - **Notification Center** (`Ctrl+Alt+N`): Windows Action Center integration via `UserNotificationListener`, mini-calendar (full 6-row month support), DeskMinder focus timer (ticks cleanly in the background even when hidden) & checklist, app grouping, Do Not Disturb, individual dismissal, and Clear All.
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

# Run automated tests
dotnet test src\ProjectCrystal.Tests\ProjectCrystal.Tests.csproj --configuration Release

# Build standalone installer (dist\ProjectCrystalSetup.exe)
.\package.ps1
```

## Safe Recovery
If you ever need to restore the original Windows Taskbar immediately:
```powershell
"$env:LOCALAPPDATA\Programs\ProjectCrystal\ProjectCrystal.exe" --restore-desktop
```

## Documentation
- [Architecture & Rendering Pipeline](docs/ARCHITECTURE.md)
- [User Guide & Shortcuts](docs/USER_GUIDE.md)
- [Technical Limitations & Windows Composition Notes](docs/TECHNICAL_LIMITATIONS.md)
- [Troubleshooting & Safe Recovery](docs/TROUBLESHOOTING_AND_RECOVERY.md)
