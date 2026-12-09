# PROJECT CRYSTAL — Setup & User Guide

## Installation
1. Run **`ProjectCrystalSetup.exe`** from `dist\ProjectCrystalSetup.exe`.
2. Setup uses `%LocalAppData%\Programs\ProjectCrystal` for the current account. Choose whether to enable startup, calibration, and launch after setup.
3. Click **Install & Tune**. Start Menu shortcuts and an entry in Windows **Apps & Features** are registered automatically.

## Desktop Behavior & Auto-Hide
- **Auto-Hide Top Bar & Dock (Default On)**: Both bars automatically retract completely (`Hide()`) when inactive so zero screen space or application title-bar controls (`Minimize` / `Maximize` / `Close`) are ever obstructed. Move the pointer to the top or bottom screen edge on any monitor to reveal them smoothly with spring physics. Both respect fullscreen applications and videos.
- **Original Windows Taskbar Integration**: New installations leave the Windows taskbar visible. To let Crystal hide it, choose **AutoHideAndReplace** under **Glass Lab → Shell**. Safe Mode uses the saved recovery information to restore the original taskbar.
- **Real Windows Pinned Apps**: On startup (and via **Sync Pinned Apps from Windows Taskbar** in Settings), Project Crystal imports your actual pinned Windows Taskbar shortcuts and Store/UWP apps (`%APPDATA%\...\User Pinned\TaskBar` and `Taskband\Favorites`), deduplicating multi-window instances cleanly.

- **Genie Minimize, Restore & Cold Launch**: Minimizing, restoring, closing, or launching apps from the Dock, Launcher, or Exposé plays a GPU-accelerated curved Genie transition directly to/from the app's live Dock slot across Bottom, Left, or Right Dock positions.
- **Hot Corners (`Window Mgmt -> Hot Corners`)**: Move and briefly dwell at any monitor corner to trigger configurable desktop actions (default: Top-Left = Exposé, Bottom-Right = Show Desktop; customizable across Exposé, Launcher, Clipboard Vault, Screen Capture, Control Center, Notification Center, Power options, Dark/Light toggle, or Glass Lab).
- **Clipboard History Vault (`Ctrl + Alt + V`)**: Turn on **Glass Lab → Window Mgmt → Enable Clipboard History Vault** to collect new text copies (up to 25 entries) with live search filtering, snippet pinning (`Clear Free` leaves pinned entries intact), and single-click copy & re-paste.
- **Screen Capture & Region Snip Studio (`Ctrl + Alt + S`)**: Freezes a crisp screen overlay so you can drag to select any region, saving lossless PNGs to `Pictures\ProjectCrystal` and copying the image to your clipboard with a clickable HUD notification pill.
- **Magnetic Drag-to-Snap Bar**: Drag any external window toward the top center of a monitor (while `EnableSnapBarOnDrag` is enabled) to reveal a 6-mode Liquid Glass snap bar (`Left ½`, `Right ½`, `Top ½`, `Bottom ½`, `Center Focus`, `Maximize`).
- **Grid Dock Stack Popovers & Unified HUD Banners**: Click Dock folder stacks (like Downloads) for a 3-column Liquid Glass file grid; toggle volume, brightness, dark/light theme, Do Not Disturb, DeskMinder focus sprints, or incoming Windows alerts to see floating Liquid Glass HUD pills and optional live notification banners.
- **Spotlight Quick Commands, Unit/Color Tools, DeskMinder & Quick Notes**: Type `clip`, `shot`, `pick`, `awake`, `pin`, `split`, `switch`, `wall`, `timer 5m/15m/25m`, `dnd`, `power`, `lock`, `dark`, `light`, `uuid`, `now`, unit conversions (`100 km to mi`, `32 c to f`), hex color previews (`#4CC2FF`), or `g <query>` inside Launcher (`Alt + Space`); track background focus countdowns right in the Menu Bar; and jot/paste thoughts in the **Quick Notes** desktop widget.
- **Liquid Glass App Switcher (`Ctrl + Alt + Tab`)**: Switch cleanly between running apps with window counts, live titles, Genie minimize (`M`), and close (`W`).
- **Color Eyedropper & Pixel Loupe (`Ctrl + Alt + P`)**: Inspect magnified screen pixels (`11x11` loupe), cycle `HEX`/`RGB`/`HSL` (`Space`), copy colors on click, or pick accents right inside **Glass Lab → Appearance**.
- **Wallpaper Studio, Always-on-Top Pin (`Ctrl + Alt + T`), Keep Awake (`Ctrl + Alt + A`) & Split Top 2**: Change wallpapers & auto-match accent color in Glass Lab, keep any window pinned above others or cycle opacity via the Menu Bar's active app menu, keep Windows awake cleanly, or arrange the top 2 open windows side-by-side.
- **Power options**: Click the top-right Power icon on the Menu Bar, the **Power options...** pill in Control Center, or Crystal Menu to sleep, restart, safely exit Crystal, or shut down Windows after restoring the taskbar cleanly.

- **Windows notifications** are off on new installations. Enable access under **Glass Lab → Notifications** and approve the Windows prompt if offered. Disabling access clears the in-memory notification list.
- **Weather** uses the refresh button to request Windows location for the session. If allowed, Crystal sends coordinates rounded to one decimal place directly to MET Norway, which can see the request IP address. Enter a city or “City, CC” to use the bundled GeoNames directory without requesting device location. The last forecast is cached on this PC and labelled offline when its refresh fails. A disabled widget makes no requests. Data attribution and licence links ship in Weather-credits.txt.

## Keyboard Shortcuts
| Shortcut | Action |
|---|---|
| `Alt + Space` | Toggle Application Launcher & Quick Commands |
| `Ctrl + Alt + Tab` | Toggle Liquid Glass App Switcher |
| `Ctrl + Alt + P` | Open Color Eyedropper & Pixel Loupe |
| `Ctrl + Alt + Up` | Toggle Exposé Window Overview |
| `Ctrl + Alt + V` | Toggle Clipboard History Vault |
| `Ctrl + Alt + S` | Open Screen Capture & Region Snip Studio |
| `Ctrl + Alt + T` | Pin / Unpin Active Window Always-on-Top |
| `Ctrl + Alt + A` | Toggle Keep Awake / Caffeine Mode |
| `Ctrl + Alt + C` | Toggle Control Center |
| `Ctrl + Alt + N` | Toggle Notification Center & DeskMinder |
| `Ctrl + Alt + Left` | Snap active window to Left Half |
| `Ctrl + Alt + Right` | Snap active window to Right Half |
| `Ctrl + Alt + M` | Maximize active window |

## Safe Exit & Uninstall
- Right-click the **Project Crystal** System Tray icon -> **Safe Exit & Restore Windows Desktop**, or use **Crystal Menu -> Safe Exit**, or run `ProjectCrystal.exe --restore-desktop`.
- Uninstall via Windows **Apps & Features** or Start Menu -> **Uninstall Project Crystal**.
