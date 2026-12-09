# PROJECT CRYSTAL — Troubleshooting & Safe Recovery

## Desktop recovery
- Windows Explorer (`explorer.exe`) is never terminated or replaced in the Winlogon registry.
- If Mode B Taskbar Auto-Hide was enabled, the original Windows Taskbar state is backed up to `%LocalAppData%\ProjectCrystal\taskbar_backup.json` before modification.
- On the next launch after an unclean exit or when a taskbar backup remains, Project Crystal automatically launches in **Safe Mode** (disabling WGC capture and skipping live Genie hooks for recovery).

## Quick Recovery Paths
1. **System Tray Exit**: Right-click the Project Crystal icon in the Windows notification tray and select **Safe Exit & Restore Windows Desktop**.
2. **Command-Line Desktop Restore**:
   Run:
   ```
   ProjectCrystal.exe --restore-desktop
   ```
   The command attempts restoration and returns a nonzero exit code on failure. A saved backup stays in place if restoration fails.
3. **Start Menu Safe Shortcuts**:
   - **Restore Windows Desktop**: Runs `--restore-desktop`.
   - **Project Crystal (Safe Mode)**: Runs `--safe-mode` (wallpaper backdrop mode, no taskbar hiding, no widgets).

## Common Issues
- **No optical refraction behind windows**:
  - Verify **Settings -> Glass Lab -> Capture Mode** is set to **Live Desktop Refraction (WGC)** and **Refraction Intensity** > `0`.
  - Check **Settings -> Diagnostics** for the active capture backend status and GPU adapter name.
- **High GPU/CPU usage on low-end hardware**:
  - Switch **Settings -> Performance -> Quality Preset** to **Balanced** or **Eco**, ensure **Pause Rendering When Idle** is enabled, and lower **Target FPS** to `30`.
- **Configuration corruption or unwanted visual tweaks**:
  - Open **Settings -> Glass Lab -> Reset Glass Defaults** or **Settings -> Diagnostics -> Factory Reset**.
  - Alternatively, delete `%LocalAppData%\ProjectCrystal\config.json` (the automatic `.bak` backup or clean defaults will regenerate on next launch).
- **Logs Location**:
  - `%LocalAppData%\ProjectCrystal\logs\crystal-YYYYMMDD.log`
